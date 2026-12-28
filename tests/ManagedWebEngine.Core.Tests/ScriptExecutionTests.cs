using System.Text;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>Script loading and execution order, errors, timers and limits, with local pages served by a fake transport.</summary>
public sealed class ScriptExecutionTests : IAsyncDisposable
{
    private const string Origin = "https://scripts.test/";

    [Fact]
    public async Task Inline_external_defer_and_async_scripts_run_in_order_and_load_states_follow_the_phases()
    {
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>console.log('inline 1')</script>
                <script async src="async.js"></script>
                <script defer src="defer.js"></script>
                <script src="slow.js"></script>
                <script>console.log('inline 2')</script>
                """),
            ["slow.js"] = Js("console.log('blocking external')", delayMs: 200),
            ["defer.js"] = Js("console.log('defer')"),
            ["async.js"] = Js("console.log('async')", delayMs: 600),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete });

        Assert.Equal(["inline 1", "blocking external", "inline 2", "defer", "async"], Texts(messages));
        var order = messages.Select(m => m switch
        {
            ConsoleMessage c => c.Text,
            LoadStateChanged s => s.State.ToString(),
            _ => null,
        }).OfType<string>().ToList();
        Assert.True(order.IndexOf("Interactive") > order.IndexOf("defer"));
        Assert.True(order.IndexOf("Complete") > order.IndexOf("async"));
    }

    [Fact]
    public async Task Classic_scripts_see_themselves_as_currentScript_and_the_ready_state_follows_the_phases()
    {
        // Blazor's blazor.webassembly.js starts only when document.currentScript is set (#1258).
        var site = new Site
        {
            ["index.html"] = Html("""
                <script id="inline">console.log('inline ' + document.currentScript.id + ' ' + document.readyState)</script>
                <script id="external" src="external.js"></script>
                <script type="module">console.log('module ' + document.currentScript)</script>
                <script>
                document.addEventListener('readystatechange', () => console.log('state ' + document.readyState + ' ' + document.currentScript));
                </script>
                """),
            ["external.js"] = Js("console.log('external ' + document.currentScript.getAttribute('src'))"),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "state complete null" });

        Assert.Equal(["inline inline loading", "external external.js", "module null", "state interactive null", "state complete null"],
            Texts(messages));
    }

    [Fact]
    public async Task Syntax_and_runtime_errors_are_console_errors_and_later_scripts_still_run()
    {
        var site = new Site
        {
            ["index.html"] = Html("<script>var = ;</script><script>\nnull.x;</script><script src=\"missing.js\"></script><script>console.log('still running')</script>"),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete });

        // A failed load is reported when the fetch fails, which may be before the inline scripts run.
        var all = messages.OfType<ConsoleMessage>().ToList();
        var loadError = Assert.Single(all, m => m.Text.Contains("missing.js", StringComparison.Ordinal));
        Assert.Equal(ConsoleLevel.Error, loadError.Level);
        var console = all.Where(m => m != loadError).ToList();
        Assert.Equal(3, console.Count);
        Assert.Equal(ConsoleLevel.Error, console[0].Level);
        Assert.StartsWith("Uncaught SyntaxError", console[0].Text, StringComparison.Ordinal);
        Assert.Equal((ConsoleLevel.Error, Origin + "index.html", 2), (console[1].Level, console[1].Source, console[1].Line));
        Assert.StartsWith("Uncaught TypeError", console[1].Text, StringComparison.Ordinal);
        Assert.Equal((ConsoleLevel.Log, "still running"), (console[2].Level, console[2].Text));
    }

    [Fact]
    public async Task Compound_bitwise_and_shift_assignments_work_on_BigInts()
    {
        // Cloudflare Turnstile's challenge script stopped on these (#1449): Jint 4.6.2 threw "Cannot convert a BigInt value
        // to a number" for &=, |=, ^=, <<= and >>= on BigInts; >>>= on a BigInt is a TypeError by the standard (13.15.2). The
        // BigInts come from a DataView, and the script has no BigInt literal and no "BigInt", so the rewrite of #1447
        // (BigIntAssignmentRewriter) leaves it alone and the test checks Jint's own evaluation.
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                const view = new DataView(new ArrayBuffer(16));
                view.setUint8(7, 6); view.setUint8(15, 3);
                const six = () => view.getBigUint64(0), three = view.getBigUint64(8), one = three / three;
                let x = six(); x &= three;
                const o = { v: six() }; o.v |= three;
                const a = [six()]; a[0] ^= three;
                let l = six(); l <<= three;
                let r = -six(); r >>= one;
                let u = six(); let unsigned = 'no error';
                try { u >>>= one; } catch (e) { unsigned = e.constructor.name; }
                let mixed = six(); let mixedError = 'no error';
                try { mixed &= 1; } catch (e) { mixedError = e.constructor.name; }
                console.log([x, o.v, a[0], l, r, typeof x, unsigned, mixedError].join(' '));
                </script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete });

        Assert.Equal(["2 7 5 48 -3 bigint TypeError TypeError"], messages.OfType<ConsoleMessage>().Select(m => m.Text));
    }

    [Fact]
    public async Task A_script_Jint_cannot_prepare_reports_an_error_and_still_fires_load()
    {
        // reCAPTCHA's recaptcha__en.js (#1453): Jint (4.7 and later) refuses to prepare code nested deeper than 256 levels,
        // with an exception that was no script error, so the inserted script ended without a console line and without its
        // load event. Reduced case: an expression of 300 nested additions in a script a script inserts.
        var deep = "var deep = " + string.Concat(Enumerable.Repeat("(", 300)) + "1" + string.Concat(Enumerable.Repeat("+1)", 300)) + ";";
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                const script = document.createElement('script');
                script.src = 'deep.js';
                script.addEventListener('load', () => console.log('load ' + typeof deep));
                script.addEventListener('error', () => console.log('error'));
                document.head.appendChild(script);
                </script>
                """),
            ["deep.js"] = Js(deep),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "load undefined" or "error" });

        Assert.Equal(["Uncaught RangeError: Script nesting exceeds maximum depth of 256 levels.", "load undefined"],
            messages.OfType<ConsoleMessage>().Select(m => m.Text));
    }

    [Fact]
    public async Task Uncaught_errors_of_scripts_listeners_and_timers_show_their_stack_in_the_console()
    {
        var site = new Site
        {
            ["index.html"] = Html("""
                <script src="app.js"></script>
                <script>
                document.addEventListener('ping', function onPing() { app.fail('listener'); });
                setTimeout(function onTimer() { app.fail('timer'); }, 0);
                setTimeout(function onEvalTimer() { eval("(function fromEval() { app.fail('eval'); })()"); }, 20);
                document.dispatchEvent(new Event('ping'));
                app.fail('script');
                </script>
                """),
            ["app.js"] = Js("var app = {\n  fail: function fail(where) {\n    throw new TypeError('in ' + where);\n  }\n};"),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: var text } && text.Contains("in eval", StringComparison.Ordinal));

        var errors = messages.OfType<ConsoleMessage>().Where(m => m.Level == ConsoleLevel.Error).Select(m => m.Text).ToList();
        Assert.Equal(4, errors.Count);
        // Lines count from the start of the inline script, as the console line's own position does.
        Assert.StartsWith("Uncaught TypeError: in listener\n    at fail (" + Origin + "app.js:3:11)\n    at onPing (" + Origin + "index.html:2:55)",
            errors[0], StringComparison.Ordinal);
        Assert.StartsWith("Uncaught TypeError: in script\n    at fail (" + Origin + "app.js:3:11)\n    at " + Origin + "index.html:6:1",
            errors[1], StringComparison.Ordinal);
        Assert.StartsWith("Uncaught TypeError: in timer\n    at fail (" + Origin + "app.js:3:11)\n    at onTimer (" + Origin + "index.html:3:33)",
            errors[2], StringComparison.Ordinal);
        // Code without a URL (eval, the console's input) is <anonymous>, as in Chrome.
        Assert.StartsWith("Uncaught TypeError: in eval\n    at fail (" + Origin + "app.js:3:11)\n    at fromEval (<anonymous>:1:24)",
            errors[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timers_and_microtasks_run_on_the_event_loop_in_order()
    {
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                setTimeout(function () { console.log('timeout 300'); }, 300);
                setTimeout(function () {
                  console.log('timeout 0');
                  queueMicrotask(function () { console.log('microtask in timeout'); });
                }, 0);
                var cleared = setTimeout(function () { console.log('cleared'); }, 1);
                clearTimeout(cleared);
                var n = 0;
                var interval = setInterval(function () {
                  n++;
                  console.log('interval ' + n);
                  if (n === 2) { clearInterval(interval); }
                }, 5);
                queueMicrotask(function () { console.log('microtask'); });
                console.log('sync');
                </script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "timeout 300" });
        var later = await LoadMoreAsync(TimeSpan.FromMilliseconds(100));

        Assert.Equal(["sync", "microtask", "timeout 0", "microtask in timeout", "interval 1", "interval 2", "timeout 300"],
            Texts(messages));
        Assert.Empty(Texts(later));
    }

    [Fact]
    public async Task Async_functions_resume_in_the_branch_they_took_when_the_test_changed_before_the_await()
    {
        // Jint 4.6.2 evaluates these tests again when it resumes after an await (#1258); the realm rewrites async functions.
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                const g = {};
                async function ifElse() { if (g.a) console.log('if WRONG'); else { g.a = true; await null; console.log('if ok'); } }
                async function elseIf() { if (g.b === 1) console.log('else-if WRONG'); else if ((g.b = 1) /* ) */) { await null; console.log('else-if ok'); } }
                async function loop() { let n = 0; while (!g.c) { n++; g.c = true; await null; } console.log('while ' + n); }
                async function choose() { g.d = 1; switch (g.d) { case 1: g.d = 2; await null; console.log('switch ok'); break; case 2: console.log('switch WRONG'); } }
                async function conditional() { g.e = false; const v = g.e ? 'WRONG' : (g.e = true, await null, 'ok'); console.log('conditional ' + v); }
                async function logical() { g.f = 0; const v = (g.f++, g.f === 1) && await 'ok'; console.log('logical ' + v + ' ' + g.f); }
                async function nested() { g.i = 0; const v = (g.i++ === 0 && await true) ? (g.i++, await 'ok') : 'WRONG'; console.log('nested ' + v + ' ' + g.i); }
                const arrow = async () => (g.h ? 'WRONG' : (g.h = true, await null, 'ok'));
                (async () => {
                  await ifElse(); await elseIf(); await loop(); await choose(); await conditional(); await logical(); await nested();
                  console.log('arrow ' + await arrow());
                })();
                </script>
                <script type="module">
                let flag = false;
                async function inModule() { if (flag) console.log('module WRONG'); else { flag = true; await null; console.log('module ok'); } }
                await inModule();
                console.log('done');
                </script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "done" });

        Assert.Equal(["if ok", "else-if ok", "while 1", "switch ok", "conditional ok", "logical ok 1", "nested ok 2", "arrow ok", "module ok", "done"],
            Texts(messages));
    }

    [Fact]
    public async Task Focus_and_blur_move_the_engines_focus_and_activeElement_follows()
    {
        // Blazor focuses the heading after each navigation (tabIndex = -1, then focus(); #1258).
        var site = new Site
        {
            ["index.html"] = Html("""
                <a id="i" href="#x">a</a><div id="b" tabindex="0">b</div><h1 id="h">x</h1>
                <script>
                const i = document.getElementById('i'), b = document.getElementById('b'), h = document.getElementById('h');
                i.addEventListener('focus', () => console.log('focus i'));
                i.addEventListener('blur', () => console.log('blur i'));
                console.log(document.activeElement === document.body, i.tabIndex, b.tabIndex, h.tabIndex);
                i.focus();
                console.log(document.activeElement.id);
                h.focus();
                console.log(document.activeElement.id);
                h.tabIndex = -1;
                h.focus();
                console.log(document.activeElement.id + ' ' + h.getAttribute('tabindex') + ' ' + h.tabIndex);
                h.blur();
                b.blur();
                console.log(document.activeElement === document.body);
                console.log('done');
                </script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "done" });

        Assert.Equal(["true 0 0 -1", "focus i", "i", "i", "blur i", "h -1 -1", "true", "done"], Texts(messages));
    }

    [Fact]
    public async Task Readable_streams_and_the_body_stream_of_a_fetched_response()
    {
        // .NET's HttpClient reads fetch responses through response.body.getReader() (#1258).
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                (async () => {
                  let n = 0;
                  const counted = new ReadableStream({ pull(c) { n++; if (n <= 2) c.enqueue('chunk' + n); else c.close(); } });
                  const reader = counted.getReader();
                  const seen = [];
                  for (;;) { const r = await reader.read(); if (r.done) break; seen.push(r.value); }
                  await reader.closed;
                  console.log(seen.join(',') + ' ' + counted.locked + ' ' + typeof ReadableStream);
                  const failing = new ReadableStream({ start(c) { c.error(new TypeError('broken')); } });
                  try { await failing.getReader().read(); } catch (e) { console.log('error ' + e.message); }
                  const response = await fetch('data.json');
                  const body = response.body;
                  console.log((body instanceof ReadableStream) + ' ' + response.bodyUsed + ' ' + (response.body === body));
                  const bodyReader = body.getReader();
                  const parts = [];
                  for (;;) { const r = await bodyReader.read(); if (r.done) break; parts.push(new TextDecoder().decode(r.value)); }
                  console.log(parts.join('') + ' ' + response.bodyUsed);
                  try { await response.text(); } catch (e) { console.log(e.name); }
                  console.log(new Response(null).body + ' ' + await new Response('x').clone().text());
                  console.log('done');
                })().catch((e) => { console.log('failed ' + e + ' ' + e.stack); console.log('done'); });
                </script>
                """),
            ["data.json"] = new Resource("{\"a\":1}"u8.ToArray(), "application/json"),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "done" });

        Assert.Equal(["chunk1,chunk2 true function", "error broken", "true false true", "{\"a\":1} true", "TypeError", "null x", "done"],
            Texts(messages));
    }

    [Fact]
    public async Task A_fetched_response_piped_through_a_text_decoder_and_a_line_splitter_gives_its_lines()
    {
        // Streaming responses (NDJSON, AI chat UIs) through TextDecoderStream and a TransformStream (#1430).
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                (async () => {
                  const response = await fetch('lines.ndjson');
                  let rest = '';
                  const splitter = new TransformStream({
                    transform(chunk, controller) {
                      const parts = (rest + chunk).split('\n');
                      rest = parts.pop();
                      for (const line of parts) if (line) controller.enqueue(JSON.parse(line).n);
                    },
                    flush(controller) { if (rest) controller.enqueue(JSON.parse(rest).n); },
                  });
                  const numbers = [];
                  for await (const n of response.body.pipeThrough(new TextDecoderStream()).pipeThrough(splitter)) numbers.push(n);
                  console.log(numbers.join(',') + ' ' + response.bodyUsed);
                  const byob = (await fetch('lines.ndjson')).body.getReader({ mode: 'byob' });
                  const first = await byob.read(new Uint8Array(4));
                  console.log(first.value.length + ' ' + new TextDecoder().decode(first.value));
                  console.log('done');
                })().catch((e) => { console.log('failed ' + e + ' ' + e.stack); console.log('done'); });
                </script>
                """),
            ["lines.ndjson"] = new Resource("{\"n\":1}\n{\"n\":2}\n{\"n\":\"ä\"}"u8.ToArray(), "application/x-ndjson"),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "done" });

        Assert.Equal(["1,2,ä true", "4 {\"n\"", "done"], Texts(messages));
    }

    [Fact]
    public async Task Gzip_round_trip_tee_at_two_speeds_and_a_writable_stream_with_backpressure()
    {
        // CompressionStream and DecompressionStream on System.IO.Compression, tee and WritableStream (#1430).
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                (async () => {
                  const text = 'streams '.repeat(1000);
                  const compressed = await new Response(new Blob([text]).stream().pipeThrough(new CompressionStream('gzip'))).arrayBuffer();
                  const back = await new Response(new Blob([compressed]).stream().pipeThrough(new DecompressionStream('gzip'))).text();
                  console.log((compressed.byteLength < 200) + ' ' + (back === text) + ' ' + new Uint8Array(compressed)[0]);
                  const roundTrip = async (format) => {
                    const c = await new Response(new Blob([text]).stream().pipeThrough(new CompressionStream(format))).arrayBuffer();
                    return await new Response(new Blob([c]).stream().pipeThrough(new DecompressionStream(format))).text() === text;
                  };
                  console.log('deflate ' + await roundTrip('deflate'));
                  console.log('deflate-raw ' + await roundTrip('deflate-raw'));
                  try { await new Response(new Blob([new Uint8Array([1, 2, 3])]).stream().pipeThrough(new DecompressionStream('gzip'))).text(); }
                  catch (e) { console.log('damaged ' + e.name); }
                  const deflated = await new Response(new Blob([text]).stream().pipeThrough(new CompressionStream('deflate'))).arrayBuffer();
                  try { await new Response(new Blob([deflated.slice(0, deflated.byteLength - 2)]).stream().pipeThrough(new DecompressionStream('deflate'))).text(); }
                  catch (e) { console.log('cut off ' + e.name); }
                  const corrupt = new Uint8Array(deflated).slice();
                  for (let k = 10; k < corrupt.length - 6; k++) corrupt[k] ^= 0x5a;
                  try { await new Response(new Blob([corrupt]).stream().pipeThrough(new DecompressionStream('deflate'))).text(); }
                  catch (e) { console.log('corrupt ' + e.name); }
                  const gzipped = new Uint8Array(compressed).slice();
                  gzipped[20] ^= 0xff;
                  try { await new Response(new Blob([gzipped]).stream().pipeThrough(new DecompressionStream('gzip'))).text(); }
                  catch (e) { console.log('corrupt gzip ' + e.name); }
                  const extra = new DecompressionStream('deflate');
                  const extraReader = extra.readable.getReader();
                  extra.writable.getWriter().write(new Uint8Array([...new Uint8Array(deflated), 0])).catch(() => {});
                  const first = await extraReader.read();
                  try { await extraReader.read(); } catch (e) { console.log('extra ' + (new TextDecoder().decode(first.value) === text) + ' ' + e.name); }
                  const controller = new AbortController();
                  const upload = fetch('/upload', { method: 'POST', body: new ReadableStream({ cancel(r) { console.log('body cancelled ' + r.name); } }), duplex: 'half', signal: controller.signal });
                  controller.abort();
                  try { await upload; } catch (e) { console.log('upload ' + e.name); }

                  let i = 0;
                  const source = new ReadableStream({ pull(c) { if (i < 5) c.enqueue(++i); else c.close(); } });
                  const [fast, slow] = source.tee();
                  const fastSeen = [];
                  for await (const v of fast) fastSeen.push(v);
                  const slowReader = slow.getReader();
                  const slowSeen = [];
                  for (;;) { await new Promise((r) => setTimeout(r, 1)); const r = await slowReader.read(); if (r.done) break; slowSeen.push(r.value); }
                  console.log(fastSeen.join(',') + ' ' + slowSeen.join(','));

                  const written = [];
                  const writable = new WritableStream({ write(chunk) { return new Promise((r) => setTimeout(() => { written.push(chunk); r(); }, 1)); } },
                    new CountQueuingStrategy({ highWaterMark: 2 }));
                  const writer = writable.getWriter();
                  const sizes = [writer.desiredSize];
                  writer.write('a'); sizes.push(writer.desiredSize);
                  writer.write('b'); sizes.push(writer.desiredSize);
                  await writer.ready;
                  await writer.close();
                  console.log(sizes.join(',') + ' ' + written.join(''));
                  const piped = [];
                  await ReadableStream.from(['x', 'y', 'z']).pipeTo(new WritableStream({ write(c) { piped.push(c); } }));
                  console.log(piped.join(''));
                  console.log('done');
                })().catch((e) => { console.log('failed ' + e + ' ' + e.stack); console.log('done'); });
                </script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "done" });

        Assert.Equal(["true true 31", "deflate true", "deflate-raw true", "damaged TypeError", "cut off TypeError", "corrupt TypeError", "corrupt gzip TypeError", "extra true TypeError", "body cancelled AbortError", "upload AbortError", "1,2,3,4,5 1,2,3,4,5", "2,1,0 ab", "xyz", "done"],
            Texts(messages));
    }

    [Fact]
    public async Task A_generator_that_delegates_to_itself_ends()
    {
        // Jint 4.6.2 restarts the loop of a generator that yield*s to itself after it resumes; the temporary rewrite (#1258).
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                const tree = { v: 'root', c: [{ v: 'a', c: [] }, { v: 'b', c: [{ v: 'b1', c: [] }] }] };
                function* walk(n) { for (const x of n.c) yield* walk(x); yield n.v; }
                function take(iterable) { const out = []; for (const v of iterable) { out.push(v); if (out.length > 8) break; } return out.join(','); }
                console.log(take(walk(tree)));
                const nested = function* inner(n) { for (const x of n.c) { yield* inner(x); } yield n.v; };
                console.log(take(nested(tree)) + ' ' + String(walk).includes('for(const __mweYield'));
                function* other() { yield* [1, 2]; return yield 3; }
                console.log(take(other()));
                console.log('done');
                </script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "done" });

        Assert.Equal(["a,b1,b,root", "a,b1,b,root true", "1,2,3", "done"], Texts(messages));
    }

    [Fact]
    public async Task Atob_and_btoa_convert_latin1_strings_with_forgiving_base64()
    {
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                function fails(f) { try { f(); return 'no error'; } catch (e) { return e.name; } }
                console.log(btoa('Hello, ÿ!'));
                console.log(atob(' SGVs bG8s IP8h ') + '|' + atob('YQ') + '|' + atob('YQ==') + '|' + atob(''));
                console.log(fails(() => btoa('Ā')) + ' ' + fails(() => atob('YQ=')) + ' ' + fails(() => atob('a')) + ' ' + fails(() => atob('Y*Q=')));
                console.log('done');
                </script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "done" });

        Assert.Equal(["SGVsbG8sIP8h", "Hello, ÿ!|a|a|", "InvalidCharacterError InvalidCharacterError InvalidCharacterError InvalidCharacterError", "done"],
            Texts(messages));
    }

    [Fact]
    public async Task Bound_functions_are_event_listeners_and_timer_handlers()
    {
        // Blazor's event delegator listens with a bound function (#1258).
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                const owner = { name: 'owner', on(e) { console.log('listener ' + this.name + ' ' + e.type); },
                                tick(x) { console.log('timer ' + this.name + ' ' + x); console.log('done'); } };
                document.addEventListener('ping', owner.on.bind(owner));
                document.dispatchEvent(new Event('ping'));
                setTimeout(owner.tick.bind(owner), 0, 7);
                </script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "done" });

        Assert.Equal(["listener owner ping", "timer owner 7", "done"], Texts(messages));
    }

    [Fact]
    public async Task TextEncoder_encodeInto_writes_the_whole_code_points_that_fit()
    {
        // The .NET WebAssembly runtime's jiterpreter writes its names with encodeInto (#1258).
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                const encoder = new TextEncoder();
                const show = (r, a) => r.read + ' ' + r.written + ' ' + Array.from(a).join(',');
                let a = new Uint8Array(8);
                console.log(show(encoder.encodeInto('hi', a), a));
                a = new Uint8Array(4);
                console.log(show(encoder.encodeInto('aé€', a), a));
                a = new Uint8Array(4);
                console.log(show(encoder.encodeInto('😀x', a), a) + ' | ' + show(encoder.encodeInto('x😀', new Uint8Array(3)), new Uint8Array(0)));
                try { encoder.encodeInto('a', []); } catch (e) { console.log(e.name); }
                console.log('done');
                </script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "done" });

        Assert.Equal(["2 2 104,105,0,0,0,0,0,0", "2 3 97,195,169,0", "2 4 240,159,152,128 | 1 1 ", "TypeError", "done"],
            Texts(messages));
    }

    [Fact]
    public async Task Function_to_string_returns_the_source_text_of_script_and_module_functions()
    {
        // The .NET WebAssembly runtime finds its imports by the text of emscripten's placeholders (#1258).
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                function placeholder(){return{runtime_idx:16}}
                console.log(placeholder.toString());
                console.log(String(x => x * 2) + ' | ' + ({ m(a) { return a; } }).m.toString());
                console.log(Math.max.toString());
                </script>
                <script type="module">
                import { f } from './m.js';
                console.log(f.toString());
                console.log('done');
                </script>
                """),
            ["m.js"] = Js("export function f(a, b) { return a + b; }"),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "done" });

        Assert.Equal(["function placeholder(){return{runtime_idx:16}}", "x => x * 2 | m(a) { return a; }", "function max() { [native code] }",
            "function f(a, b) { return a + b; }", "done"], Texts(messages));
    }

    [Fact]
    public async Task Deep_recursion_on_the_engine_thread_is_a_range_error_the_page_catches_at_a_browser_like_depth()
    {
        // #1450: the engine thread's stack (EngineThread.StackSize) gives a depth as in Chrome, and the page goes on.
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                  var depth = 0;
                  function f() { depth++; f(); }
                  try { f(); } catch (e) { console.log(e instanceof RangeError, e.message, depth >= 10000); }
                  console.log('after');
                </script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "after" });

        Assert.Equal(["true Maximum call stack size exceeded true", "after"], Texts(messages));
    }

    [Fact]
    public async Task An_infinite_loop_is_stopped_by_the_limit_and_the_page_still_renders()
    {
        var site = new Site
        {
            ["index.html"] = Html("<p>text</p><script>while (true) {}</script><script>console.log('after')</script>"),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete },
            new ScriptLimits { Timeout = TimeSpan.FromMilliseconds(300) });
        var frame = await LoadMoreAsync(TimeSpan.FromSeconds(5), stopAt: m => m is FrameReady);

        var console = messages.OfType<ConsoleMessage>().ToList();
        Assert.Equal(2, console.Count);
        Assert.Equal(ConsoleLevel.Error, console[0].Level);
        Assert.Contains("time limit", console[0].Text, StringComparison.Ordinal);
        Assert.Equal("after", console[1].Text);
        Assert.Contains(messages.Concat(frame), m => m is FrameReady);
    }

    [Fact]
    public async Task Module_scripts_run_deferred_in_document_order_with_imports_import_maps_and_dynamic_import()
    {
        var site = new Site
        {
            ["index.html"] = Html("""
                <script type="importmap">{"imports": {"lib": "./lib/index.js", "pkg/": "./vendor/pkg/"}}</script>
                <script type="module" async src="async.js"></script>
                <script type="module" src="main.js"></script>
                <script defer src="defer.js"></script>
                <script type="module">import { name } from 'lib'; console.log('inline module sees ' + name);</script>
                <script>console.log('classic')</script>
                <script nomodule>console.log('nomodule')</script>
                """),
            ["main.js"] = Js("""
                import { name } from 'lib';
                import './cycle-a.js';
                import './shared.js';
                console.log('main sees ' + name);
                import('pkg/dynamic.js').then(m => console.log('dynamic ' + m.value));
                """, delayMs: 100),
            ["lib/index.js"] = Js("import '../shared.js'; export const name = 'lib';"),
            // import.meta.url is the module's URL (Jint 4.11 leaves it to the host, #1449).
            ["shared.js"] = Js("console.log('shared ' + import.meta.url);"),
            ["cycle-a.js"] = Js("import { b } from './cycle-b.js'; export const a = 'a'; console.log('cycle a, ' + b());"),
            ["cycle-b.js"] = Js("import { a } from './cycle-a.js'; console.log('cycle b'); export function b() { return 'b sees ' + a; }"),
            ["vendor/pkg/dynamic.js"] = Js("export const value = 'from the import map';"),
            ["defer.js"] = Js("console.log('defer')"),
            ["async.js"] = Js("console.log('async module')", delayMs: 600),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete });

        Assert.Equal(
        [
            "classic", "shared " + Origin + "shared.js", "cycle b", "cycle a, b sees a", "main sees lib", "dynamic from the import map", "defer",
            "inline module sees lib", "async module",
        ], Texts(messages));
        Assert.All(messages.OfType<ConsoleMessage>(), m => Assert.Equal(ConsoleLevel.Log, m.Level));
        // Each module was fetched once, although main.js, lib/index.js and the inline module import it more than once.
        Assert.Equal(1, site.Requests.Count(path => path == "shared.js"));
        Assert.Equal(1, site.Requests.Count(path => path == "lib/index.js"));
        Assert.Equal(1, site.Requests.Count(path => path == "cycle-a.js"));
    }

    [Fact]
    public async Task A_failing_module_reports_a_console_error_with_its_source_and_the_other_scripts_still_run()
    {
        var site = new Site
        {
            ["index.html"] = Html("""
                <script type="module">import './missing.js'; console.log('not reached 1');</script>
                <script type="module">import 'unmapped'; console.log('not reached 2');</script>
                <script type="module" src="uses-broken.js"></script>
                <script>console.log('classic')</script>
                <script defer src="defer.js"></script>
                """),
            ["uses-broken.js"] = Js("import './broken.js';"),
            ["broken.js"] = Js("console.log('ok');\nexport const = ;"),
            ["defer.js"] = Js("console.log('defer')"),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete });

        var console = messages.OfType<ConsoleMessage>().ToList();
        Assert.Equal(6, console.Count);
        Assert.Equal("classic", console[0].Text);
        Assert.Equal((ConsoleLevel.Error, Origin + "missing.js"), (console[1].Level, console[1].Source));
        Assert.Contains("Failed to load the module script", console[1].Text, StringComparison.Ordinal);
        Assert.Equal((ConsoleLevel.Error, Origin + "index.html"), (console[2].Level, console[2].Source));
        Assert.StartsWith("Uncaught TypeError: Failed to fetch the module script " + Origin + "missing.js", console[2].Text, StringComparison.Ordinal);
        Assert.Equal((ConsoleLevel.Error, Origin + "index.html"), (console[3].Level, console[3].Source));
        Assert.StartsWith("Uncaught TypeError: Failed to resolve module specifier \"unmapped\"", console[3].Text, StringComparison.Ordinal);
        Assert.Equal((ConsoleLevel.Error, Origin + "broken.js", 2), (console[4].Level, console[4].Source, console[4].Line));
        Assert.StartsWith("Uncaught SyntaxError", console[4].Text, StringComparison.Ordinal);
        Assert.Equal("defer", console[5].Text);
    }

    [Fact]
    public async Task A_module_slower_than_the_time_limit_is_a_console_error_and_does_not_hold_the_engine()
    {
        var site = new Site
        {
            ["index.html"] = Html("""
                <script type="module">import './slow.js'; console.log('not reached');</script>
                <script type="module">console.log('next module');</script>
                <script>console.log('classic')</script>
                """),
            ["slow.js"] = Js("console.log('slow arrived');", delayMs: 10_000),
        };
        var started = System.Diagnostics.Stopwatch.StartNew();

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Interactive },
            new ScriptLimits { Timeout = TimeSpan.FromMilliseconds(300) });

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), $"The page waited {started.Elapsed} for the slow module.");
        var console = messages.OfType<ConsoleMessage>().ToList();
        Assert.Equal(4, console.Count);
        Assert.Equal("classic", console[0].Text);
        Assert.Equal((ConsoleLevel.Error, Origin + "slow.js"), (console[1].Level, console[1].Source));
        Assert.Contains("no response within the script time limit", console[1].Text, StringComparison.Ordinal);
        Assert.StartsWith("Uncaught TypeError: Failed to fetch the module script " + Origin + "slow.js", console[2].Text, StringComparison.Ordinal);
        Assert.Equal("next module", console[3].Text);
    }

    [Fact]
    public async Task A_redirected_module_is_keyed_by_its_requested_url_and_imports_relative_to_the_response_url()
    {
        var site = new Site
        {
            ["index.html"] = Html("""
                <script type="module" src="old/entry.js"></script>
                <script type="module">import 'https://scripts.test/old/entry.js'; import './old/lib.js'; console.log('inline done ' + import.meta.url);</script>
                """),
            ["old/entry.js"] = new Resource([], "text/plain", Status: 302, Location: Origin + "new/entry.js"),
            // import.meta.url is the module's base URL: the response URL after a redirect, the document's for an inline module.
            ["new/entry.js"] = Js("import './dep.js'; console.log('entry ' + import.meta.url);"),
            ["old/lib.js"] = new Resource([], "text/plain", Status: 302, Location: Origin + "new/lib.js"),
            ["new/lib.js"] = Js("import './dep.js'; console.log('lib');"),
            ["new/dep.js"] = Js("console.log('dep');"),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete });

        // entry.js runs once (first as an entry, then imported by its requested URL); both redirected modules import new/dep.js.
        Assert.Equal(["dep", "entry " + Origin + "new/entry.js", "lib", "inline done " + Origin + "index.html"], Texts(messages));
        Assert.Equal(1, site.Requests.Count(path => path == "old/entry.js"));
        Assert.DoesNotContain("old/dep.js", site.Requests);
    }

    [Fact]
    public async Task Module_scripts_load_from_local_files()
    {
        var folder = Directory.CreateTempSubdirectory("mwe-modules-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "index.html"),
                "<!DOCTYPE html><script type=\"module\" src=\"app/main.js\"></script><script defer src=\"app/classic.js\"></script>");
            Directory.CreateDirectory(Path.Combine(folder.FullName, "app"));
            File.WriteAllText(Path.Combine(folder.FullName, "app", "main.js"),
                "import { greet } from '../lib/greet.js'; console.log(greet('file')); import('./later.js').then(m => console.log(m.default));");
            File.WriteAllText(Path.Combine(folder.FullName, "app", "later.js"), "export default 'dynamic from a file';");
            File.WriteAllText(Path.Combine(folder.FullName, "app", "classic.js"), "console.log('classic defer');");
            Directory.CreateDirectory(Path.Combine(folder.FullName, "lib"));
            File.WriteAllText(Path.Combine(folder.FullName, "lib", "greet.js"), "export function greet(who) { return 'hello ' + who; }");

            var messages = await LoadAsync(new Site(), until: m => m is LoadStateChanged { State: LoadState.Complete },
                url: new Uri(Path.Combine(folder.FullName, "index.html")).AbsoluteUri);

            Assert.Equal(["hello file", "dynamic from a file", "classic defer"], Texts(messages));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task External_scripts_are_decoded_with_the_response_charset_else_the_charset_attribute()
    {
        var latin1 = Encoding.Latin1.GetBytes("console.log('café')");
        var site = new Site
        {
            ["index.html"] = Html("<script src=\"header.js\"></script><script src=\"attribute.js\" charset=\"iso-8859-1\"></script>"),
            ["header.js"] = new Resource(latin1, "text/javascript; charset=iso-8859-1"),
            ["attribute.js"] = new Resource(latin1, "text/javascript"),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete });

        var console = messages.OfType<ConsoleMessage>().ToList();
        Assert.Equal(["café", "café"], console.Select(c => c.Text));
        Assert.Equal(Origin + "header.js", console[0].Source);
        Assert.Equal(1, console[0].Line);
    }

    private IEngineConnection? _connection;

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }

    [Fact]
    public async Task Scripts_a_script_inserts_run_fire_load_or_error_and_delay_the_load()
    {
        // HTML "prepare the script element" for script-inserted scripts (#1432): TinyMCE loads its theme and plugins this way.
        var site = new Site
        {
            ["index.html"] = new(Encoding.UTF8.GetBytes("""
                <!DOCTYPE html><html><head><meta http-equiv="Content-Security-Policy" content="script-src 'self' 'unsafe-inline'"></head>
                <body><script>
                const add = (attributes, text) => {
                  const script = document.createElement('script');
                  for (const [name, value] of Object.entries(attributes)) script.setAttribute(name, value);
                  if (text) script.textContent = text;
                  const what = attributes.src || attributes.type || (text ? 'inline' : 'empty');
                  script.onload = () => console.log('load ' + what);
                  script.onerror = () => console.log('error ' + what);
                  document.head.appendChild(script);
                  return script;
                };
                add({ src: 'slow.js' });
                add({ src: 'missing.js' });
                add({ src: 'https://elsewhere.test/refused.js' });
                add({ src: 'https://[' });
                add({}, "console.log('inline inserted ran')");
                add({ type: 'importmap' }, '{"imports":{}}');
                add({ type: 'text/plain' }, "console.log('data block ran')");
                add({ nomodule: '' }, "console.log('nomodule ran')");
                add({}).textContent = "console.log('text given later ran')";
                window.addEventListener('load', () => console.log('window load'));
                console.log('inserter done');
                </script></body></html>
                """), "text/html; charset=utf-8"),
            ["slow.js"] = Js("console.log('slow ran')", delayMs: 300),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete });

        var logs = messages.OfType<ConsoleMessage>().Where(m => m.Level == ConsoleLevel.Log).Select(m => m.Text).ToList();
        Assert.Equal(
            ["error https://[", "error https://elsewhere.test/refused.js", "error missing.js", "inline inserted ran", "inserter done",
                "load slow.js", "slow ran", "text given later ran", "window load"],
            logs.Order(StringComparer.Ordinal));
        Assert.Equal("inserter done", logs[0]);
        Assert.True(logs.IndexOf("slow ran") < logs.IndexOf("load slow.js"));
        // The window's load waits for the inserted scripts, the slow one included.
        Assert.Equal("window load", logs[^1]);
        Assert.Contains(messages, m => m is ConsoleMessage { Level: ConsoleLevel.Error } error && error.Text.Contains("missing.js", StringComparison.Ordinal));
        Assert.DoesNotContain("refused.js", site.Requests);
    }

    [Fact]
    public async Task Scripts_that_started_or_came_from_parsed_markup_never_run_when_inserted()
    {
        // The "already started" flag (#1432): parsed scripts, their clones, and scripts of markup a script parsed.
        var site = new Site
        {
            ["index.html"] = Html("""
                <script id="parsed">console.log('parsed ran')</script>
                <script>
                const parsedScript = document.getElementById('parsed');
                document.body.appendChild(parsedScript.cloneNode(true));
                document.body.appendChild(parsedScript);
                const fresh = document.createElement('script');
                fresh.textContent = "console.log('clone of a fresh script ran')";
                document.body.appendChild(fresh.cloneNode(true));
                const fromParser = new DOMParser().parseFromString("<script>console.log('DOMParser script ran')<\/script>", 'text/html');
                document.body.appendChild(fromParser.querySelector('script'));
                const created = document.implementation.createHTMLDocument();
                created.body.innerHTML = "<script>console.log('createHTMLDocument script ran')<\/script>";
                document.body.appendChild(created.body.firstChild);
                document.body.insertAdjacentHTML('beforeend', "<script>console.log('markup script ran')<\/script>");
                console.log('done');
                </script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete }, realCss: true);

        Assert.Equal(["parsed ran", "done", "clone of a fresh script ran"], Texts(messages));
    }

    [Fact]
    public async Task Style_sheet_links_a_script_inserts_apply_fire_load_or_error_and_load_again_on_an_href_change()
    {
        var site = new Site
        {
            ["index.html"] = Html("""
                <div id="t">text</div>
                <script>
                const color = () => getComputedStyle(document.getElementById('t')).color;
                const link = (href) => {
                  const element = document.createElement('link');
                  element.setAttribute('rel', 'stylesheet');
                  element.setAttribute('href', href);
                  element.onload = () => console.log('load ' + element.getAttribute('href') + ' ' + color());
                  element.onerror = () => console.log('error ' + element.getAttribute('href'));
                  document.head.appendChild(element);
                  return element;
                };
                const first = link('a.css');
                first.addEventListener('load', () => first.setAttribute('href', 'b.css'), { once: true });
                link('missing.css');
                window.addEventListener('load', () => console.log('window load ' + color()));
                console.log('before ' + color());
                </script>
                """),
            ["a.css"] = new(Encoding.UTF8.GetBytes("#t { color: rgb(1, 2, 3) }"), "text/css", DelayMs: 100),
            ["b.css"] = new(Encoding.UTF8.GetBytes("#t { color: rgb(4, 5, 6) }"), "text/css", DelayMs: 100),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete }, realCss: true);

        var logs = Texts(messages);
        Assert.Equal(["before rgb(0, 0, 0)", "error missing.css", "load a.css rgb(1, 2, 3)", "load b.css rgb(4, 5, 6)", "window load rgb(4, 5, 6)"],
            logs.Where(text => !text.StartsWith("Failed", StringComparison.Ordinal)));
    }

    private static Resource Html(string body) => new(Encoding.UTF8.GetBytes($"<!DOCTYPE html><html><body>{body}</body></html>"), "text/html; charset=utf-8");

    private static Resource Js(string body, int delayMs = 0) => new(Encoding.UTF8.GetBytes(body), "text/javascript", delayMs);

    private static List<string> Texts(IEnumerable<EngineMessage> messages) =>
        messages.OfType<ConsoleMessage>().Select(m => m.Text).ToList();

    /// <summary>Navigates to index.html of the site and collects the messages (acknowledging frames) until one matches.</summary>
    private async Task<List<EngineMessage>> LoadAsync(Site site, Func<EngineMessage, bool> until, ScriptLimits? limits = null,
        string? url = null, bool realCss = false)
    {
        var services = Fakes.Services() with
        {
            Http = site,
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
            ScriptLimits = limits ?? ScriptLimits.Default,
        };
        if (realCss)
        {
            // Selector queries and computed styles need the real CSS parser and style engine.
            services = services with { CssParser = new AngleSharpCssParser(), StyleEngine = parser => new AngleSharpStyleEngine(parser) };
        }

        _connection = InProcessEngine.Start(services);
        await _connection.SendAsync(new CreatePage(Page, 400, 300, 1), TestContext.Current.CancellationToken);
        await _connection.SendAsync(new Navigate(Page, new NavigationId(1), url ?? Origin + "index.html"), TestContext.Current.CancellationToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var messages = new List<EngineMessage>();
        await foreach (var message in _connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.False(message is EngineFault, message.ToString());
            messages.Add(message);
            await AcknowledgeAsync(message);
            if (until(message))
            {
                return messages;
            }
        }

        return messages;
    }

    /// <summary>The messages of the same page within the time span, or until one matches <paramref name="stopAt"/>.</summary>
    private async Task<List<EngineMessage>> LoadMoreAsync(TimeSpan duration, Func<EngineMessage, bool>? stopAt = null)
    {
        var messages = new List<EngineMessage>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(duration);
        try
        {
            await foreach (var message in _connection!.ReadMessagesAsync(timeout.Token))
            {
                messages.Add(message);
                await AcknowledgeAsync(message);
                if (stopAt?.Invoke(message) == true)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
        }

        return messages;
    }

    private async Task AcknowledgeAsync(EngineMessage message)
    {
        if (message is FrameReady frame)
        {
            await _connection!.SendAsync(new FrameAck(Page, frame.FrameId), TestContext.Current.CancellationToken);
        }
    }

    private static readonly PageId Page = new(1);

    private sealed record Resource(byte[] Body, string ContentType, int DelayMs = 0, int Status = 200, string? Location = null);

    /// <summary>Serves the resources below <see cref="Origin"/>; anything else is a 404.</summary>
    private sealed class Site : Dictionary<string, Resource>, IHttpTransport
    {
        /// <summary>The requested paths, in order (module scripts are fetched off the engine thread).</summary>
        public System.Collections.Concurrent.ConcurrentQueue<string> Requests { get; } = new();

        public async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            var path = request.Url.Href[Origin.Length..];
            Requests.Enqueue(path);
            var found = TryGetValue(path, out var resource);
            if (resource is { DelayMs: > 0 })
            {
                await Task.Delay(resource.DelayMs, cancellationToken);
            }

            var headers = new HeaderList();
            headers.Add("Content-Type", resource?.ContentType ?? "text/plain");
            if (resource?.Location is { } location)
            {
                headers.Add("Location", location);
            }

            return new HttpResponse
            {
                Url = request.Url,
                Status = resource?.Status ?? 404,
                StatusText = found ? "OK" : "Not Found",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(resource?.Body ?? []),
            };
        }
    }
}
