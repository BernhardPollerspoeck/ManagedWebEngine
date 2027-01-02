using ManagedWebEngine.Dom;
using ManagedWebEngine.Script;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Wasm;
using ManagedWebEngine.Wasm.Compiler;

namespace ManagedWebEngine.Contracts.Tests.Script;

/// <summary>
/// The contract of <see cref="IScriptEngine"/> and its realm, against a recording host; with the tool values and the first
/// binding interfaces of <see cref="ScriptToolValueContract"/>, which the own engine meets already (#1473).
/// </summary>
public abstract class ScriptEngineContract : ScriptToolValueContract
{
    private const string Url = "https://example.test/page.html";

    [Fact]
    public void Console_methods_reach_the_host_with_level_text_and_position()
    {
        var (realm, host) = CreateRealm();

        var result = realm.Evaluate(new ScriptSource(
            "console.log('a', 1, true);\nconsole.info('i');\nconsole.warn('w');\nconsole.error('e');\nconsole.debug('d', {x: 1});",
            "https://example.test/app.js"));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(
        [
            "Log a 1 true @https://example.test/app.js:1", "Info i @https://example.test/app.js:2", "Warn w @https://example.test/app.js:3",
            "Error e @https://example.test/app.js:4", "Debug d {\"x\":1} @https://example.test/app.js:5",
        ], host.Console);
    }

    [Fact]
    public void The_line_offset_moves_reported_lines()
    {
        var (realm, host) = CreateRealm();

        realm.Evaluate(new ScriptSource("console.log('x');", Url, LineOffset: 9));
        var result = realm.Evaluate(new ScriptSource("\nnull.x;", Url, LineOffset: 9));

        Assert.Equal(["Log x @https://example.test/page.html:10"], host.Console);
        Assert.Equal(11, result.Error!.Line);
    }

    [Fact]
    public void Global_object_is_globalThis_window_and_self_and_location_href_is_read_only()
    {
        var (realm, host) = CreateRealm();

        var result = realm.Evaluate(new ScriptSource(
            "var g = 1; location.href = 'other';" +
            "console.log(window === globalThis, self === globalThis, window.g, location.href, String(location));", Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([$"Log true true 1 {Url} {Url} @{Url}:1"], host.Console);
    }

    [Fact]
    public void A_syntax_error_is_reported_and_the_realm_runs_the_next_script()
    {
        var (realm, host) = CreateRealm();

        var broken = realm.Evaluate(new ScriptSource("var = ;", Url));
        var next = realm.Evaluate(new ScriptSource("console.log('next')", Url));

        Assert.Equal(ScriptErrorKind.Syntax, broken.Error!.Kind);
        Assert.StartsWith("SyntaxError", broken.Error.Message, StringComparison.Ordinal);
        Assert.Equal(1, broken.Error.Line);
        Assert.True(next.Succeeded);
        Assert.Single(host.Console);
    }

    [Fact]
    public void A_runtime_error_carries_name_message_stack_and_position()
    {
        var (realm, _) = CreateRealm();

        var result = realm.Evaluate(new ScriptSource("function f() {\n  undefinedThing();\n}\nf();", "https://example.test/x.js"));

        var error = result.Error!;
        Assert.Equal(ScriptErrorKind.Runtime, error.Kind);
        Assert.StartsWith("ReferenceError", error.Message, StringComparison.Ordinal);
        Assert.Contains("undefinedThing", error.Message, StringComparison.Ordinal);
        Assert.Equal("https://example.test/x.js", error.Url);
        Assert.Equal(2, error.Line);
        Assert.Contains("x.js", error.Stack ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void A_syntax_error_carries_the_name_SyntaxError()
    {
        var (realm, _) = CreateRealm();

        var result = realm.Evaluate(new ScriptSource("var = ;", Url));

        Assert.Equal("SyntaxError", result.Error!.Name);
    }

    [Theory]
    [InlineData("null.x;", "TypeError")]
    [InlineData("undefinedThing;", "ReferenceError")]
    [InlineData("new Array(-1);", "RangeError")]
    [InlineData("eval('var = ;');", "SyntaxError")]
    [InlineData("throw new URIError('u');", "URIError")]
    [InlineData("class MyError extends Error {} MyError.prototype.name = 'MyError'; throw new MyError('m');", "MyError")]
    public void A_runtime_error_carries_the_constructor_name(string script, string name)
    {
        var (realm, _) = CreateRealm();

        var result = realm.Evaluate(new ScriptSource(script, Url));

        Assert.Equal(name, result.Error!.Name);
    }

    [Fact]
    public void An_error_class_without_a_name_property_is_named_by_its_constructor()
    {
        var (realm, _) = CreateRealm();

        var result = realm.Evaluate(new ScriptSource("function Custom(m) { this.message = m; } throw new Custom('c');", Url));

        Assert.Equal("Custom", result.Error!.Name);
    }

    [Fact]
    public void A_thrown_primitive_and_the_time_limit_have_no_name()
    {
        var (realm, _) = CreateRealm(new ScriptLimits { Timeout = TimeSpan.FromMilliseconds(200) });

        Assert.Null(realm.Evaluate(new ScriptSource("throw 1;", Url)).Error!.Name);
        Assert.Null(realm.Evaluate(new ScriptSource("while (true) {}", Url)).Error!.Name);
    }

    [Fact]
    public void A_throwing_callback_carries_the_name_too()
    {
        var (realm, _) = CreateRealm();
        realm.Evaluate(new ScriptSource("queueMicrotask(function () { throw new TypeError('boom'); });", Url));

        Assert.Equal("TypeError", realm.Invoke(Microtask(realm)).Error!.Name);
    }

    [Fact]
    public void Globals_of_one_script_are_seen_by_the_next()
    {
        var (realm, host) = CreateRealm();

        realm.Evaluate(new ScriptSource("var shared = 'yes';", Url));
        realm.Evaluate(new ScriptSource("console.log(shared)", Url));

        Assert.Equal([$"Log yes @{Url}:1"], host.Console);
    }

    [Fact]
    public void Timers_and_microtasks_go_to_the_host_and_run_through_invoke()
    {
        var (realm, host) = CreateRealm();

        realm.Evaluate(new ScriptSource(
            "var t = setTimeout(function (a) { console.log('timeout', a); }, 25, 'arg');" +
            "var i = setInterval(function () { console.log('interval'); }, 10);" +
            "queueMicrotask(function () { console.log('micro'); });" +
            "clearInterval(i);", Url));

        Assert.Equal([(1, 25d, false), (2, 10d, true)], host.Timers.Select(t => (t.Id, t.Delay, t.Repeat)));
        Assert.Equal([2], host.Cleared);
        Assert.Single(host.Microtasks);
        Assert.True(realm.Invoke(host.Microtasks[0]).Succeeded);
        Assert.True(realm.Invoke(host.Timers[0].Callback).Succeeded);
        Assert.Equal([$"Log micro @{Url}:1", $"Log timeout arg @{Url}:1"], host.Console);
    }

    [Fact]
    public void An_async_function_resumed_by_a_callback_can_call_a_function_whose_default_parameter_names_a_binding()
    {
        var (realm, host) = CreateRealm();
        realm.Evaluate(new ScriptSource(
            "const EMPTY = {}; function g(a, b = EMPTY) { return a + (b === EMPTY ? 1 : 0); }" +
            "(async () => { await new Promise(function (resolve) { setTimeout(resolve, 0); }); console.log('resumed', g(1)); })();", Url));

        Assert.True(realm.Invoke(host.Timers[0].Callback).Succeeded);

        Assert.Equal([$"Log resumed 2 @{Url}:1"], host.Console);
    }

    [Fact]
    public void Compound_bitwise_and_shift_assignments_compute_bigints()
    {
        // Cloudflare's challenge script shifts BigInts with >>= (#1447); numbers keep working the same, a parenthesised value
        // is rewritten too, a target with side effects of its own (r[f()]) is left alone and so evaluated once, and modules
        // go through the same rewrite.
        var (realm, host) = CreateRealm();
        var result = realm.Evaluate(new ScriptSource("""
            let a = 0x10n, b = 6n, c = 5n, d = 1n, e = -8n;
            const o = { p: 3n }, q = [0n, 2n], k = 0;
            a >>= 2n; b |= 1n; c &= 4n; d <<= 70n; e >>= 1n; o.p ^= 1n; q[k ^ 1] <<= (1n);
            let n = 12; n >>= 1; n |= 1; n &= 6; n <<= 2; n ^= 3;
            let calls = 0; const r = [8]; function f() { calls++; return 0; } r[f()] >>= 1;
            console.log(a, b, c, d, e, o.p, q[1], n, typeof a, r[0], calls);
            """, Url));
        Assert.True(result.Succeeded, result.Error?.Message);
        host.Modules["https://example.test/bits.js"] = "let m = 6n; m ^= 3n; export const bits = m;";
        var module = realm.EvaluateModule(new ScriptSource(
            "import { bits } from './bits.js'; let s = 1n; s <<= 3n; console.log('module', bits, s);", Url), inline: true);

        Assert.True(module.Succeeded, module.Error?.Message);
        Assert.Equal([$"Log 4 7 4 1180591620717411303424 -4 2 4 27 bigint 4 1 @{Url}:6", $"Log module 5 8 @{Url}:1"], host.Console);
    }

    [Fact]
    public void A_throwing_callback_is_reported_by_invoke()
    {
        var (realm, _) = CreateRealm();
        realm.Evaluate(new ScriptSource("queueMicrotask(function () { throw new TypeError('boom'); });", Url));

        var result = realm.Invoke(Microtask(realm));

        Assert.Equal("TypeError: boom", result.Error!.Message);
    }

    [Fact]
    public void An_infinite_loop_is_stopped_by_the_time_limit()
    {
        var (realm, host) = CreateRealm(new ScriptLimits { Timeout = TimeSpan.FromMilliseconds(200) });

        var result = realm.Evaluate(new ScriptSource("while (true) {}", Url));
        var next = realm.Evaluate(new ScriptSource("console.log('after')", Url));

        Assert.Equal(ScriptErrorKind.Limit, result.Error!.Kind);
        Assert.True(next.Succeeded, next.Error?.Message);
        Assert.Single(host.Console);
    }

    [Fact]
    public void The_statement_limit_stops_a_script()
    {
        var (realm, _) = CreateRealm(new ScriptLimits { MaxStatements = 1000 });

        var result = realm.Evaluate(new ScriptSource("for (var i = 0; i < 100000; i++) {}", Url));

        Assert.Equal(ScriptErrorKind.Limit, result.Error!.Kind);
    }

    [Fact]
    public void Endless_recursion_is_stopped_by_the_recursion_limit()
    {
        var (realm, _) = CreateRealm(new ScriptLimits { MaxRecursionDepth = 100 });

        var result = realm.Evaluate(new ScriptSource("function f() { return f(); } f();", Url));

        Assert.NotNull(result.Error);
        Assert.NotEqual(ScriptErrorKind.Syntax, result.Error.Kind);
    }

    [Fact]
    public void Deep_recursion_is_a_range_error_the_script_catches_and_goes_on()
    {
        // #1450: the realm runs on a thread with the engine thread's stack (16 MB, EngineThread.StackSize), as in a page.
        var (realm, host) = CreateRealm();
        ScriptResult? result = null;
        var thread = new Thread(() => result = realm.Evaluate(new ScriptSource("""
            var depth = 0, ok;
            function f() { depth++; f(); }
            try { f(); } catch (e) { ok = e instanceof RangeError; }
            console.log(ok, depth >= 10000);
            var getterOk, o = {};
            Object.defineProperty(o, 'x', { get: () => o.x });
            try { o.x; } catch (e) { getterOk = e instanceof RangeError && e.message === 'Maximum call stack size exceeded'; }
            console.log(getterOk);
            """, Url)), 16 * 1024 * 1024);
        thread.Start();
        thread.Join();

        Assert.True(result!.Succeeded, result.Error?.Message);
        Assert.Equal([$"Log true true @{Url}:4", $"Log true @{Url}:8"], host.Console);
    }

    [Fact]
    public void A_callback_gets_a_fresh_time_budget()
    {
        var (realm, host) = CreateRealm(new ScriptLimits { Timeout = TimeSpan.FromMilliseconds(300) });
        realm.Evaluate(new ScriptSource("setTimeout(function () { var end = Date.now() + 150; while (Date.now() < end) {} console.log('done'); }, 0);", Url));

        Thread.Sleep(400);
        var result = realm.Invoke(host.Timers[0].Callback);

        Assert.True(result.Succeeded, result.Error?.Message);
    }

    [Fact]
    public void The_realms_own_setup_is_not_stopped_by_the_time_limit_and_the_pages_script_is()
    {
        // A limit far shorter than the bindings' install scripts take: only the page's own script may be stopped by it (on a
        // busy machine a short limit stopped the setup of a document's realm and failed its navigation).
        var (realm, _) = CreateRealm(new ScriptLimits { Timeout = TimeSpan.FromTicks(1) }, DocumentWithBody());

        var result = realm.Evaluate(new ScriptSource("for (;;) {}", PageUrl));

        Assert.Equal(ScriptErrorKind.Limit, result.Error?.Kind);
    }

    [Fact]
    public void Host_globals_are_callable_and_convert_values()
    {
        var (realm, host) = CreateRealm();
        var received = new List<object?>();
        realm.DefineGlobal("hostAnswer", 42);
        realm.DefineGlobal("hostName", "engine");
        realm.DefineGlobal("hostCall", new ScriptFunction(args =>
        {
            received.AddRange(args);
            return "from host";
        }));

        var result = realm.Evaluate(new ScriptSource(
            "console.log(hostAnswer, hostName, hostCall('s', 2, false, null, undefined, function () {}));", Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([$"Log 42 engine from host @{Url}:1"], host.Console);
        Assert.Equal(["s", 2d, false, null, null], received.Take(5));
        Assert.IsAssignableFrom<ScriptCallback>(received[5]);
    }

    [Fact]
    public void A_realm_without_a_document_has_no_document_global()
    {
        var (realm, host) = CreateRealm();

        var result = realm.Evaluate(new ScriptSource("console.log(typeof document, typeof Node);", Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([$"Log undefined undefined @{Url}:1"], host.Console);
    }

    [Fact]
    public void The_document_of_the_options_is_document_in_script_and_changes_reach_the_dom()
    {
        var document = new Document(Primitives.Url.TryParse(PageUrl, null, out var url) ? url! : throw new InvalidOperationException());
        var html = document.AppendChild(document.CreateElement("html"));
        var body = html.AppendChild(document.CreateElement("body"));
        var (realm, host) = CreateRealm(document: document);

        var result = realm.Evaluate(new ScriptSource("""
            const p = document.createElement('p');
            p.textContent = 'hi';
            document.body.appendChild(p);
            console.log(document.body === document.body, p instanceof HTMLParagraphElement, document.URL);
            """, PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([$"Log true true {PageUrl} @{PageUrl}:4"], host.Console);
        var p = Assert.IsType<Element>(body.FirstChild);
        Assert.Equal(("p", "hi"), (p.LocalName, p.TextContent));
    }

    [Fact]
    public void New_image_makes_an_img_element_with_width_and_height()
    {
        // #1450: Microsoft's sign-in page preloads its background with new Image().
        var document = new Document(Primitives.Url.TryParse(PageUrl, null, out var url) ? url! : throw new InvalidOperationException());
        document.AppendChild(document.CreateElement("html")).AppendChild(document.CreateElement("body"));
        var (realm, host) = CreateRealm(document: document);

        var result = realm.Evaluate(new ScriptSource("""
            const image = new Image(40, 30);
            console.log(image instanceof HTMLImageElement, image.localName, image.width, image.getAttribute('height'), new Image().hasAttribute('width'));
            """, PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([$"Log true img 40 30 false @{PageUrl}:2"], host.Console);
    }

    [Fact]
    public void Img_current_src_comes_from_the_host_and_srcset_sizes_and_the_source_attributes_reflect()
    {
        // #1290: the host chooses the source; the bindings only reflect the attributes and ask for currentSrc.
        var (realm, host) = CreateRealm(document: DocumentWithBody());

        var result = realm.Evaluate(new ScriptSource("""
            const picture = document.createElement('picture');
            const source = document.createElement('source');
            const img = document.createElement('img');
            img.setAttribute('id', 'hero');
            picture.appendChild(source);
            picture.appendChild(img);
            document.body.appendChild(picture);
            img.srcset = 'a.png 1x, b.png 2x';
            img.sizes = '50vw';
            source.srcset = 'c.webp';
            source.sizes = '100vw';
            source.media = '(min-width: 600px)';
            source.type = 'image/webp';
            source.src = 'd.png';
            console.log(img.currentSrc, img.getAttribute('srcset'), img.getAttribute('sizes'), img.srcset, img.sizes);
            console.log(picture instanceof HTMLPictureElement, source instanceof HTMLSourceElement, source.getAttribute('srcset'),
              source.getAttribute('sizes'), source.getAttribute('media'), source.getAttribute('type'), source.src);
            """, PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.StartsWith("Log https://example.test/chosen/hero.png a.png 1x, b.png 2x 50vw a.png 1x, b.png 2x 50vw @", host.Console[0],
            StringComparison.Ordinal);
        Assert.StartsWith("Log true true c.webp 100vw (min-width: 600px) image/webp https://example.test/d.png @", host.Console[1],
            StringComparison.Ordinal);
    }

    [Fact]
    public void Window_layout_location_and_history_go_through_the_host()
    {
        var (realm, host) = CreateRealm(document: DocumentWithBody());

        var result = realm.Evaluate(new ScriptSource("""
            const r = document.body.getBoundingClientRect();
            console.log(r.x, r.y, r.width, r.height, r.bottom, document.body.offsetWidth, document.body.clientWidth);
            console.log(getComputedStyle(document.body).color, innerWidth, devicePixelRatio, scrollY, matchMedia('(min-width: 600px)').matches);
            console.log(location.pathname, location.search, location.hash, history.length);
            history.pushState({ a: [1, 2] }, '', '?x');
            console.log(location.href, history.state.a[1]);
            location.assign('other.html');
            location.reload();
            history.go(-2);
            scrollTo(0, 50);
            requestAnimationFrame(time => console.log('frame', time));
            """, PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("Log 10 20 100 50 70 100 98", host.Console[0][..host.Console[0].IndexOf(" @", StringComparison.Ordinal)]);
        Assert.StartsWith("Log rgb(0, 128, 0) 800 2 30 true", host.Console[1], StringComparison.Ordinal);
        Assert.StartsWith("Log /dir/page.html ?q=1 #top 3", host.Console[2], StringComparison.Ordinal);
        Assert.StartsWith("Log https://example.test/dir/page.html?x 2", host.Console[3], StringComparison.Ordinal);
        Assert.Equal(
        [
            "pushHistory https://example.test/dir/page.html?x {\"a\":[1,2]} False",
            "navigate https://example.test/dir/other.html False", "reload", "traverse -2", "scrollViewport 0 50",
        ], host.Window);
        var frame = Assert.Single(host.AnimationFrames);
        Assert.True(realm.Invoke(frame, [16.5]).Succeeded);
        Assert.StartsWith("Log frame 16.5", host.Console[4], StringComparison.Ordinal);
    }

    [Fact]
    public void Scroll_calls_pass_their_behavior_option_on()
    {
        var (realm, host) = CreateRealm(document: DocumentWithBody());

        var result = realm.Evaluate(new ScriptSource("""
            scrollTo({ top: 50, behavior: 'smooth' });
            scrollBy({ top: 10, behavior: 'instant' });
            scroll({ left: 5 });
            document.body.scrollTo({ top: 7, behavior: 'smooth' });
            document.body.scrollIntoView({ behavior: 'smooth' });
            document.body.scrollIntoView(true);
            """, PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(
        [
            "scrollViewport 0 50 smooth", "scrollViewport 0 40 instant", "scrollViewport 5 30", "scrollElement 0 7 smooth",
            "scrollIntoView True smooth", "scrollIntoView True",
        ], host.Window);
    }

    [Fact]
    public void Observers_and_idle_callbacks_go_through_the_host_and_get_the_hosts_entries()
    {
        var document = DocumentWithBody();
        var body = document.Body!;
        body.SetAttribute("id", "b");
        var (realm, host) = CreateRealm(document: document);

        var result = realm.Evaluate(new ScriptSource("""
            const r = (rect) => [rect.x, rect.y, rect.width, rect.height].join(',');
            const io = new IntersectionObserver((entries, observer) => {
              const e = entries[0];
              console.log('io', e.target === document.body, e.isIntersecting, e.intersectionRatio, r(e.intersectionRect), e.rootBounds, observer === io);
            }, { root: document, rootMargin: '10px 5%', threshold: [1, 0.25] });
            io.observe(document.body);
            const ro = new ResizeObserver(entries => {
              const e = entries[0];
              console.log('ro', r(e.contentRect), e.borderBoxSize[0].inlineSize, e.contentBoxSize[0].blockSize, e.devicePixelContentBoxSize[0].inlineSize);
            });
            ro.observe(document.body, { box: 'border-box' });
            requestIdleCallback(deadline => console.log('idle', deadline.didTimeout, deadline.timeRemaining() > 0), { timeout: 500 });
            """, PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(["io #document 10px,5%,10px,5% 0.25,1", "io observe 1 b", "ro observe 2 b BorderBox", "idle 500"], host.Window);
        Assert.True(realm.Invoke(host.Observers[1],
            [new List<ScriptIntersectionEntry> { new(body, 5, null, new Primitives.Rect(0, 0, 10, 10), new Primitives.Rect(0, 5, 10, 5), true, 0.5) }]).Succeeded);
        Assert.True(realm.Invoke(host.Observers[2],
            [new List<ScriptResizeEntry> { new(body, new Primitives.Rect(1, 2, 30, 40), new Primitives.Size(34, 44), new Primitives.Size(30, 40), new Primitives.Size(60, 80)) }]).Succeeded);
        // timeRemaining() counts down on the realm's performance.now(), the real clock (neither engine injects one): the host's
        // time left is a minute, so no delay of a loaded machine between the call and the check can use it up (#1607).
        Assert.True(realm.Invoke(host.Observers[3], [false, 60_000d]).Succeeded);
        Assert.StartsWith("Log io true true 0.5 0,5,10,5 null true", host.Console[0], StringComparison.Ordinal);
        Assert.StartsWith("Log ro 1,2,30,40 34 40 60", host.Console[1], StringComparison.Ordinal);
        Assert.StartsWith("Log idle false true", host.Console[2], StringComparison.Ordinal);
    }

    [Fact]
    public void Mutation_records_of_several_changes_arrive_in_one_microtask_queued_with_the_host()
    {
        var (realm, host) = CreateRealm(document: DocumentWithBody());

        var result = realm.Evaluate(new ScriptSource("""
            console.log(typeof MutationObserver, typeof MutationRecord);
            new MutationObserver((records, observer) => console.log(records.length, records[0] instanceof MutationRecord,
              records.map(r => r.type).join(), observer instanceof MutationObserver)).observe(document.body, { childList: true, attributes: true });
            document.body.appendChild(document.createElement('p'));
            document.body.setAttribute('class', 'x');
            """, PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([$"Log function function @{PageUrl}:1"], host.Console);
        var notify = Assert.Single(host.Microtasks);
        Assert.True(realm.Invoke(notify).Succeeded);
        Assert.Equal($"Log 2 true childList,attributes true @{PageUrl}:2", host.Console[1]);
        Assert.Single(host.Microtasks);
    }

    [Fact]
    public void Observers_stay_notified_after_a_callback_hits_a_limit_and_after_the_host_dropped_the_notify_microtask()
    {
        var (realm, host) = CreateRealm(ScriptLimits.Default with { MaxStatements = 10_000 }, DocumentWithBody());
        Assert.True(realm.Evaluate(new ScriptSource("""
            var runaway = new MutationObserver(() => { while (true) {} });
            runaway.observe(document.body, { attributes: true });
            new MutationObserver(r => console.log('second', r.length)).observe(document.body, { attributes: true });
            document.body.setAttribute('a', '1');
            """, PageUrl)).Succeeded);

        // The first callback is stopped by the limit; the second observer gets a microtask of its own.
        Assert.Equal(ScriptErrorKind.Limit, realm.Invoke(host.Microtasks[0]).Error?.Kind);
        Assert.Equal(2, host.Microtasks.Count);
        Assert.True(realm.Invoke(host.Microtasks[1]).Succeeded);
        Assert.Equal([$"Log second 1 @{PageUrl}:3"], host.Console);

        // The host drops the next notify microtask (as Core does past the time limit): the next script queues a new one.
        Assert.True(realm.Evaluate(new ScriptSource("runaway.disconnect(); document.body.setAttribute('b', '2');", PageUrl)).Succeeded);
        Assert.Equal(3, host.Microtasks.Count);
        Assert.True(realm.Evaluate(new ScriptSource("document.body.setAttribute('c', '3');", PageUrl)).Succeeded);
        Assert.Equal(4, host.Microtasks.Count);
        Assert.True(realm.Invoke(host.Microtasks[3]).Succeeded);
        Assert.Equal([$"Log second 1 @{PageUrl}:3", $"Log second 2 @{PageUrl}:3"], host.Console);
    }

    [Fact]
    public void Eval_and_the_Function_constructor_throw_an_EvalError_when_the_host_refuses_to_compile_strings()
    {
        var (realm, host) = CreateRealm();
        Assert.True(realm.Evaluate(new ScriptSource("console.log(eval('1 + 1'), new Function('return 3')());", Url)).Succeeded);

        host.CompilationRefusal = "Refused to evaluate a string as JavaScript.";
        var result = realm.Evaluate(new ScriptSource(
            "for (const code of [() => eval('1'), () => new Function('return 1'), () => Function('return 1')]) {" +
            " try { code(); console.log('ran'); } catch (e) { console.log(e instanceof EvalError, e.message); } }", Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(
        [
            $"Log 2 3 @{Url}:1",
            $"Log true Refused to evaluate a string as JavaScript. @{Url}:1",
            $"Log true Refused to evaluate a string as JavaScript. @{Url}:1",
            $"Log true Refused to evaluate a string as JavaScript. @{Url}:1",
        ], host.Console);
    }

    [Fact]
    public void An_event_handler_attribute_the_host_refuses_stays_null_and_never_runs()
    {
        var document = DocumentWithBody();
        var body = (Element)document.DocumentElement!.LastChild!;
        var button = (Element)body.AppendChild(document.CreateElement("button"));
        button.SetAttribute("onclick", "console.log('clicked')");
        var (realm, host) = CreateRealm(document: document);
        host.AllowHandlers = false;

        var result = realm.Evaluate(new ScriptSource(
            "const b = document.body.firstChild; console.log(b.onclick); b.dispatchEvent(new Event('click'));", PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(["button console.log('clicked')"], host.HandlerChecks);
        Assert.Equal([$"Log null @{PageUrl}:1"], host.Console);
    }

    [Fact]
    public void Create_event_makes_an_uninitialized_event_that_init_event_sets_up_for_dispatch()
    {
        // #1517: Knockout's triggerEvent (createEvent, initEvent with its extra arguments, dispatchEvent).
        var (realm, host) = CreateRealm(document: DocumentWithBody());

        var result = realm.Evaluate(new ScriptSource("""
            const kinds = ['Event', 'Events', 'HTMLEvents', 'UIEvents', 'MouseEvents', 'CustomEvent', 'keyboardevent'];
            console.log(kinds.map(k => document.createEvent(k).constructor.name).join());
            const e = document.createEvent('HTMLEvents');
            console.log(JSON.stringify(e.type), e.bubbles, e.cancelable, e.isTrusted);
            try { document.body.dispatchEvent(e); } catch (x) { console.log(x.name); }
            try { document.createEvent('NoSuchEvent'); } catch (x) { console.log(x.name, x instanceof DOMException); }
            const m = document.createEvent('MouseEvents');
            m.initEvent('click', true, true, window, 0, 0, 0, 0, 0, false, false, false, false, 0, document.body);
            console.log(m.type, m.bubbles, m.cancelable);
            document.addEventListener('click', ev => {
              ev.initEvent('changed', false, false);
              console.log('bubbled', ev.type, ev.bubbles, ev.target === document.body);
              ev.preventDefault();
            });
            console.log(document.body.dispatchEvent(m), m.defaultPrevented);
            m.initEvent('again', false, false);
            console.log(m.type, m.bubbles, m.cancelable, m.defaultPrevented, m.target);
            """, PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(
        [
            "Log Event,Event,Event,UIEvent,MouseEvent,CustomEvent,KeyboardEvent",
            "Log \"\" false false false",
            "Log InvalidStateError",
            "Log NotSupportedError true",
            "Log click true true",
            "Log bubbled click true true",
            "Log false true",
            "Log again false false false null",
        ], host.Console.Select(line => line[..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Fact]
    public void The_url_parts_of_a_and_area_read_and_write_the_href()
    {
        // #1517: HTMLHyperlinkElementUtils; Microsoft's login page computes its postMessage target origin with them.
        var (realm, host) = CreateRealm(document: DocumentWithBody());

        var result = realm.Evaluate(new ScriptSource("""
            const a = document.createElement('a');
            const parts = (l) => [l.origin, l.protocol, l.host, l.hostname, l.port, l.pathname, l.search, l.hash].join('|');
            console.log(parts(a));
            a.href = 'https://user:pw@login.example.test:8443/common/oauth2?x=1#frag';
            console.log(parts(a), a.username, a.password);
            a.setAttribute('href', 'sub/page?q');
            console.log(parts(a), String(a));
            a.protocol = 'http'; a.hostname = 'other.test'; a.port = '81'; a.pathname = 'p q'; a.search = '?a=b'; a.hash = 'h';
            console.log(a.href);
            a.host = 'third.test:90'; a.port = ''; a.search = ''; a.hash = '';
            console.log(a.href);
            a.protocol = 'mailto'; a.port = 'x';
            console.log(a.href);
            const area = document.createElement('area');
            area.href = 'https://example.test:443/map';
            console.log(parts(area));
            area.href = 'mailto:someone@example.test';
            console.log(area.origin, area.protocol, area.pathname);
            area.pathname = 'nobody'; area.host = 'x.test';
            console.log(area.href);
            """, PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(
        [
            "Log |:||||||",
            "Log https://login.example.test:8443|https:|login.example.test:8443|login.example.test|8443|/common/oauth2|?x=1|#frag user pw",
            "Log https://example.test|https:|example.test|example.test||/sub/page|?q| https://example.test/sub/page?q",
            "Log http://other.test:81/p%20q?a=b#h",
            "Log http://third.test/p%20q",
            "Log http://third.test/p%20q",
            "Log https://example.test|https:|example.test|example.test||/map||",
            "Log null mailto: someone@example.test",
            "Log mailto:someone@example.test",
        ], host.Console.Select(line => line[..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Fact]
    public void The_form_api_hands_submission_reset_reported_validity_and_the_entry_list_to_the_host()
    {
        // #1315: the realm checks the submitter and fires reset and invalid; the host submits, resets, shows the bubble and
        // builds the entry list.
        var (realm, host) = CreateRealm(document: DocumentWithBody());
        host.FormEntries = [new ScriptFormEntry("q", "v", null), new ScriptFormEntry("doc", "a.txt", new SelectedFile("a.txt", "text/plain", 5, [104, 105]))];

        var result = realm.Evaluate(new ScriptSource("""
            const form = document.createElement('form');
            form.id = 'f';
            const field = document.createElement('input');
            field.id = 'field';
            field.setAttribute('required', '');
            const go = document.createElement('button');
            go.id = 'go';
            const other = document.createElement('button');
            form.append(field, go);
            document.body.append(form, other);
            form.submit();
            try { form.requestSubmit(field); } catch (e) { console.log(e.name); }
            try { form.requestSubmit(other); } catch (e) { console.log(e.name); }
            form.requestSubmit(go);
            form.requestSubmit();
            let cancel = true;
            form.addEventListener('reset', e => { if (cancel) e.preventDefault(); });
            form.reset();
            cancel = false;
            form.reset();
            cancel = true;
            field.addEventListener('invalid', e => { if (cancel) e.preventDefault(); });
            console.log(field.reportValidity());
            cancel = false;
            console.log(field.reportValidity(), form.reportValidity(), form.checkValidity());
            const data = new FormData(form, go);
            const file = data.get('doc');
            console.log([...data.keys()].join(), data.get('q'), file instanceof File, file.name, file.type, file.size);
            """, PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(["TypeError", "NotFoundError", "false", "false false false", "q,doc v true a.txt text/plain 2"],
            host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
        Assert.Equal(["submit f null False", "submit f go True", "submit f null True", "reset f",
            "reportValidity field Please fill in this field.", "reportValidity field Please fill in this field.", "entries f go"],
            host.Window.Where(line => line.Split(' ')[0] is "submit" or "reset" or "reportValidity" or "entries"));
    }

    private static Document DocumentWithBody()
    {
        var document = new Document(Primitives.Url.TryParse(PageUrl, null, out var url) ? url! : throw new InvalidOperationException());
        document.AppendChild(document.CreateElement("html")).AppendChild(document.CreateElement("body"));
        return document;
    }

    [Fact]
    public void Selector_operations_go_to_the_host_and_its_syntax_error_becomes_a_DOMException()
    {
        var document = new Document(Primitives.Url.TryParse(PageUrl, null, out var url) ? url! : throw new InvalidOperationException());
        var html = document.AppendChild(document.CreateElement("html"));
        html.AppendChild(document.CreateElement("body"));
        var (realm, host) = CreateRealm(document: document);

        var result = realm.Evaluate(new ScriptSource("""
            const matched = document.body.matches('body'), found = document.querySelector('body') === document.body;
            console.log(matched, found, document.querySelectorAll('body').length);
            try { document.querySelector('!!'); } catch (e) { console.log(e instanceof DOMException, e.name, e.code); }
            """, PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([$"Log true true 1 @{PageUrl}:2", $"Log true SyntaxError 12 @{PageUrl}:3"], host.Console);
        Assert.Equal(["matches body", "querySelector body", "querySelectorAll body", "querySelector !!"], host.Selectors);
    }

    [Fact]
    public void Static_imports_in_a_graph_with_a_cycle_run_each_module_once_in_post_order()
    {
        var (realm, host) = CreateRealm();
        host.Modules["https://example.test/a.js"] = "import { b } from './b.js'; export const a = 'A'; console.log('a', b());";
        host.Modules["https://example.test/b.js"] = "import { a } from './a.js'; import './c.js'; console.log('b');" +
                                                     "export function b() { return 'b sees ' + a; }";
        host.Modules["https://example.test/c.js"] = "console.log('c');";

        var result = realm.EvaluateModule(new ScriptSource(host.Modules["https://example.test/a.js"], "https://example.test/a.js"));
        var again = realm.EvaluateModule(new ScriptSource(host.Modules["https://example.test/a.js"], "https://example.test/a.js"));
        var inline = realm.EvaluateModule(new ScriptSource("import './c.js'; import { a } from './a.js'; console.log('inline', a);", Url),
            inline: true);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.True(again.Succeeded, again.Error?.Message);
        Assert.True(inline.Succeeded, inline.Error?.Message);
        Assert.Equal(
        [
            "Log c @https://example.test/c.js:1", "Log b @https://example.test/b.js:1", "Log a b sees A @https://example.test/a.js:1",
            $"Log inline A @{Url}:1",
        ], host.Console);
        // The entry came with its text; b and c were fetched once each.
        Assert.Equal(["https://example.test/b.js", "https://example.test/c.js"], host.Loaded);
    }

    [Fact]
    public void Dynamic_import_resolves_from_a_module_and_from_a_classic_script()
    {
        var (realm, host) = CreateRealm();
        host.Modules["https://example.test/lib/d.js"] = "export default 42; console.log('d evaluated');";

        var module = realm.EvaluateModule(new ScriptSource(
            "import('./lib/d.js').then(m => console.log('module got', m.default));", Url), inline: true);
        var classic = realm.Evaluate(new ScriptSource(
            "import('https://example.test/lib/d.js').then(function (m) { console.log('classic got', m.default); });", Url));

        Assert.True(module.Succeeded, module.Error?.Message);
        Assert.True(classic.Succeeded, classic.Error?.Message);
        Assert.Equal(["d evaluated", "module got 42", "classic got 42"], host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
        Assert.Equal(["https://example.test/lib/d.js"], host.Loaded);
    }

    [Fact]
    public void A_failing_import_is_an_error_with_its_url_and_the_realm_runs_the_next_script()
    {
        var (realm, host) = CreateRealm();
        host.Modules["https://example.test/broken.js"] = "export const = 1;";
        host.Modules["https://example.test/throws.js"] = "\nnull.x;";

        var bare = realm.EvaluateModule(new ScriptSource("import 'lodash';", Url), inline: true);
        var missing = realm.EvaluateModule(new ScriptSource("import './missing.js';", Url), inline: true);
        var syntax = realm.EvaluateModule(new ScriptSource("import './broken.js';", Url), inline: true);
        var thrown = realm.EvaluateModule(new ScriptSource("import './throws.js';", Url), inline: true);
        var dynamic = realm.EvaluateModule(new ScriptSource("import('./missing.js').catch(e => console.log('caught', e.name));", Url),
            inline: true);
        var next = realm.EvaluateModule(new ScriptSource("console.log('next');", Url), inline: true);

        Assert.Equal(ScriptErrorKind.Runtime, bare.Error!.Kind);
        Assert.Contains("Failed to resolve module specifier \"lodash\"", bare.Error.Message, StringComparison.Ordinal);
        Assert.Equal(Url, bare.Error.Url);
        Assert.StartsWith("TypeError", missing.Error!.Message, StringComparison.Ordinal);
        Assert.Contains("https://example.test/missing.js", missing.Error.Message, StringComparison.Ordinal);
        Assert.Equal(ScriptErrorKind.Syntax, syntax.Error!.Kind);
        Assert.Equal(("https://example.test/broken.js", 1), (syntax.Error.Url, syntax.Error.Line));
        Assert.StartsWith("TypeError", thrown.Error!.Message, StringComparison.Ordinal);
        Assert.Equal(("https://example.test/throws.js", 2), (thrown.Error.Url, thrown.Error.Line));
        Assert.True(dynamic.Succeeded, dynamic.Error?.Message);
        Assert.True(next.Succeeded, next.Error?.Message);
        Assert.Equal([$"Log caught TypeError @{Url}:1", $"Log next @{Url}:1"], host.Console);
    }

    [Fact]
    public void Module_errors_carry_the_constructor_name()
    {
        var (realm, host) = CreateRealm();
        host.Modules["https://example.test/broken.js"] = "export const = 1;";

        var syntax = realm.EvaluateModule(new ScriptSource("import './broken.js';", Url), inline: true);
        var thrown = realm.EvaluateModule(new ScriptSource("null.x;", Url), inline: true);
        var rejected = realm.EvaluateModule(new ScriptSource("await Promise.reject(new RangeError('r'));", Url), inline: true);

        Assert.Equal("SyntaxError", syntax.Error!.Name);
        Assert.Equal("TypeError", thrown.Error!.Name);
        Assert.Equal("RangeError", rejected.Error!.Name);
    }

    [Fact]
    public void A_module_with_a_base_url_imports_relative_to_it_and_stays_keyed_by_its_url()
    {
        var (realm, host) = CreateRealm();
        host.Modules["https://example.test/old/lib.js"] = "import './dep.js'; console.log('lib');";
        host.BaseUrls["https://example.test/old/lib.js"] = "https://example.test/new/lib.js";
        host.Modules["https://example.test/new/dep.js"] = "console.log('dep');";
        host.Modules["https://example.test/new/entry.js"] = "console.log('entry dep');";

        var entry = realm.EvaluateModule(new ScriptSource("import './entry.js'; console.log('entry');", "https://example.test/old/entry.js",
            BaseUrl: "https://example.test/new/entry.js"));
        var inline = realm.EvaluateModule(new ScriptSource(
            "import './old/entry.js'; import './old/lib.js'; console.log('inline');", Url), inline: true);

        Assert.True(entry.Succeeded, entry.Error?.Message);
        Assert.True(inline.Succeeded, inline.Error?.Message);
        Assert.Equal(["entry dep", "entry", "dep", "lib", "inline"],
            host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
        Assert.Equal(["https://example.test/new/entry.js", "https://example.test/old/lib.js", "https://example.test/new/dep.js"], host.Loaded);
    }

    /// <summary>The value of <paramref name="expression"/> in <paramref name="from"/>, cloned into a new realm (#1197).</summary>
    private (IScriptRealm Realm, ScriptValue Value) CloneIntoNewRealm(IScriptRealm from, string expression)
    {
        var source = from.EvaluateValue(expression, new ScriptValueOptions(ObjectGroup: "clone")).Settled().Value!;
        var data = from.Serialize(new ScriptArgument(ObjectId: source.ObjectId));
        var (to, _) = CreateRealm();
        return (to, to.Deserialize(data, new ScriptValueOptions(ObjectGroup: "clone")));
    }

    private static string Check(IScriptRealm realm, ScriptValue value, string function) =>
        realm.CallFunction(function, ScriptArgument.Undefined, [new ScriptArgument(ObjectId: value.ObjectId)],
            new ScriptValueOptions(ReturnByValue: true)).Settled().Value!.Json!;

    [Fact]
    public void Structured_clone_round_trips_every_supported_type_into_another_realm()
    {
        var (from, _) = CreateRealm();
        var (to, clone) = CloneIntoNewRealm(from, """
            ({ n: -1.5, nan: NaN, s: 'ä', t: true, f: false, nil: null, u: undefined, big: 12345678901234567890n,
               d: new Date(86400000), r: /a+b/gi, m: new Map([[1, 'one'], ['k', { x: 1 }]]), set: new Set(['a', 2]),
               arr: [1, , 'x'], buf: new Uint8Array([1, 2, 255]).buffer, f64: new Float64Array([0.5, -2]),
               view: new Int16Array(new Int16Array([1, 2, 3, 4]).buffer, 2, 2), nested: { deep: [{ v: 'w' }] } })
            """);

        var json = Check(to, clone, """
            (v) => [
              v.n, Number.isNaN(v.nan), v.s, v.t, v.f, v.nil, 'u' in v && v.u === undefined, typeof v.big, String(v.big),
              v.d instanceof Date, v.d.getTime(), v.r instanceof RegExp, v.r.source, v.r.flags,
              v.m instanceof Map, [...v.m.keys()], v.m.get('k').x, v.set instanceof Set, [...v.set],
              Array.isArray(v.arr), v.arr.length, 1 in v.arr, v.arr[2],
              v.buf instanceof ArrayBuffer, [...new Uint8Array(v.buf)], v.f64 instanceof Float64Array, [...v.f64],
              v.view instanceof Int16Array, v.view.byteOffset, [...v.view], v.view.buffer.byteLength, v.nested.deep[0].v]
            """);

        Assert.Equal("[-1.5,true,\"ä\",true,false,null,true,\"bigint\",\"12345678901234567890\",true,86400000,true,\"a+b\",\"gi\","
            + "true,[1,\"k\"],1,true,[\"a\",2],true,3,false,\"x\",true,[1,2,255],true,[0.5,-2],true,2,[2,3],8,\"w\"]", json);
    }

    [Fact]
    public void Structured_clone_keeps_cycles_and_shared_references()
    {
        var (from, _) = CreateRealm();
        var (to, clone) = CloneIntoNewRealm(from,
            "(() => { const o = { name: 'o' }; const shared = [1]; o.self = o; o.a = shared; o.b = shared; o.m = new Map([[o, o]]); return o; })()");

        Assert.Equal("[true,true,true,\"o\"]", Check(to, clone,
            "(v) => [v.self === v, v.a === v.b, v.m.get(v) === v, v.self.self.name]"));
    }

    [Fact]
    public void Transferring_an_array_buffer_detaches_it_in_the_sender()
    {
        var (from, _) = CreateRealm();
        var buffer = from.EvaluateValue("globalThis.buf = new Uint8Array([7, 8]).buffer", new ScriptValueOptions(ObjectGroup: "g")).Settled().Value!;
        var argument = new ScriptArgument(ObjectId: buffer.ObjectId);

        var data = from.Serialize(argument, [argument]);

        Assert.Equal("[0,true]", from.EvaluateValue("[buf.byteLength, buf.detached]", new ScriptValueOptions(true)).Settled().Value!.Json);
        var (to, _) = CreateRealm();
        var clone = to.Deserialize(data, new ScriptValueOptions(ObjectGroup: "g"));
        Assert.Equal("[7,8]", Check(to, clone, "(v) => [...new Uint8Array(v)]"));
        var again = Assert.Throws<DomException>(() => from.Serialize(argument));
        Assert.Equal("DataCloneError", again.Name);
    }

    [Theory]
    [InlineData("(() => function () {})")]
    [InlineData("({ s: Symbol('s') })")]
    [InlineData("({ ok: 1, bad: new WeakMap() })")]
    [InlineData("document.body")]
    public void Values_that_cannot_be_cloned_throw_a_data_clone_error(string expression)
    {
        var (realm, _) = CreateRealm(document: DocumentWithBody());
        var value = realm.EvaluateValue(expression, new ScriptValueOptions(ObjectGroup: "g")).Settled().Value!;
        var argument = value.ObjectId is { } id ? new ScriptArgument(ObjectId: id) : new ScriptArgument(Unserializable: value.Unserializable);

        var error = Assert.Throws<DomException>(() => realm.Serialize(argument));

        Assert.Equal("DataCloneError", error.Name);
    }

    [Fact]
    public void A_canceled_token_stops_the_running_script_and_every_later_one_as_a_limit()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new RecordingHost();
        using var realm = CreateEngine().CreateRealm(new ScriptRealmOptions(Url, host)
        {
            Limits = ScriptLimits.Default with { Timeout = TimeSpan.FromSeconds(30) },
            Cancellation = cancellation.Token,
        });
        realm.DefineGlobal("cancel", new ScriptFunction(_ =>
        {
            cancellation.Cancel();
            return null;
        }));

        var running = realm.Evaluate(new ScriptSource("cancel(); while (true) {}", "https://example.test/busy.js"));
        var later = realm.Evaluate(new ScriptSource("1 + 1", "https://example.test/later.js"));

        Assert.Equal((ScriptErrorKind.Limit, "The script was terminated."), (running.Error?.Kind, running.Error?.Message));
        Assert.Equal(ScriptErrorKind.Limit, later.Error?.Kind);
    }

    [Fact]
    public void A_worker_scope_has_self_name_postMessage_onmessage_close_and_importScripts_but_no_window_or_document()
    {
        var host = new RecordingHost();
        var port = new RecordingPort();
        host.Imports["https://example.test/lib.js"] = "var fromLib = 'lib';";
        using var realm = CreateEngine().CreateRealm(new ScriptRealmOptions("https://example.test/worker.js", host)
        {
            Worker = new ScriptWorkerScope(port, "w1"),
        });

        var result = realm.Evaluate(new ScriptSource("""
            console.log(typeof window, typeof document, self === globalThis, name, typeof postMessage, typeof close, typeof fetch, String(self));
            importScripts('lib.js');
            onmessage = (e) => console.log('got', e.data.x, e instanceof MessageEvent);
            postMessage({ from: fromLib });
            """, "https://example.test/worker.js"));
        Assert.True(result.Succeeded, result.Error?.Message);

        // The scope's own port is started at once; a message on it becomes a message event at the global object.
        var (startedPort, onMessage) = Assert.Single(host.StartedPorts);
        Assert.Same(port, startedPort);
        var incoming = new ClonedObject();
        incoming.Properties.Add(new KeyValuePair<string, object?>("x", 7.0));
        Assert.True(realm.Invoke(onMessage!, [new StructuredData(incoming, [])]).Succeeded);
        realm.Evaluate(new ScriptSource("close();", "https://example.test/worker.js"));

        Assert.Equal([
            "Log undefined undefined true w1 function function function [object DedicatedWorkerGlobalScope] @https://example.test/worker.js:1",
            "Log got 7 true @https://example.test/worker.js:3",
        ], host.Console);
        var sent = Assert.IsType<ClonedObject>(Assert.Single(port.Sent).Value);
        Assert.Equal([new KeyValuePair<string, object?>("from", "lib")], sent.Properties);
        Assert.True(host.WorkerClosed);
    }

    [Fact]
    public void An_uncaught_error_of_a_listener_is_reported_to_the_host()
    {
        var (realm, host) = CreateRealm(document: DocumentWithBody());

        var result = realm.Evaluate(new ScriptSource(
            "document.body.addEventListener('x', () => { throw new TypeError('boom'); });\ndocument.body.dispatchEvent(new Event('x'));\nconsole.log('after');",
            "https://example.test/app.js"));

        Assert.True(result.Succeeded, result.Error?.Message);
        var error = Assert.Single(host.Errors);
        Assert.Equal(("TypeError: boom", "https://example.test/app.js", 1), (error.Message, error.Url, error.Line));
        Assert.Equal("Log after @https://example.test/app.js:3", host.Console[^1]);
    }

    /// <summary>A message port that records what is posted on it.</summary>
    internal sealed class RecordingPort : IScriptMessagePort
    {
        public List<StructuredData> Sent { get; } = [];

        public void PostMessage(StructuredData message) => Sent.Add(message);

        public void Close()
        {
        }
    }

    private const string PageUrl = "https://example.test/dom.html";

    private (IScriptRealm Realm, RecordingHost Host) CreateRealm(ScriptLimits? limits = null, Document? document = null)
    {
        var host = new RecordingHost();
        var options = new ScriptRealmOptions(Url, host) { Limits = limits ?? ScriptLimits.Default, Document = document };
        var realm = CreateEngine().CreateRealm(options);
        _hosts[realm] = host;
        return (realm, host);
    }

    [Fact]
    public void Markup_and_style_bindings_go_through_the_host()
    {
        var document = new Document(ManagedWebEngine.Primitives.Url.TryParse(Url, null, out var url) ? url! : throw new InvalidOperationException());
        var body = document.AppendChild(document.CreateElement("html")).AppendChild(document.CreateElement("body"));
        var engine = CreateEngine();
        var host = new RecordingHost();
        using var realm = engine.CreateRealm(new ScriptRealmOptions(Url, host) { Document = document });

        var result = realm.Evaluate(new ScriptSource("""
            const body = document.body;
            console.log(body.innerHTML, body.outerHTML);
            body.innerHTML = '<b>x</b>';
            body.style.color = 'red';
            body.style.width = '10px';
            console.log(body.style.cssText, body.style.width);
            """, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("<b>x</b>", body.FirstChild!.TextContent);
        Assert.Equal("color: red;", ((Element)body).GetAttribute("style"));
        // width is no property this host knows: it stays an ordinary property of the object.
        Assert.Equal(["inner BODY outer BODY", "color: red; 10px"], host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Fact]
    public void Declarative_shadow_dom_markup_goes_through_the_host()
    {
        var document = new Document(ManagedWebEngine.Primitives.Url.TryParse(Url, null, out var url) ? url! : throw new InvalidOperationException());
        var body = (Element)document.AppendChild(document.CreateElement("html")).AppendChild(document.CreateElement("body"));
        var engine = CreateEngine();
        var host = new RecordingHost();
        using var realm = engine.CreateRealm(new ScriptRealmOptions(Url, host) { Document = document });

        var result = realm.Evaluate(new ScriptSource("""
            const host = document.createElement('div');
            document.body.appendChild(host);
            const root = host.attachShadow({ mode: 'open', clonable: true, serializable: true });
            root.setHTMLUnsafe('<i>r</i>');
            document.body.setHTMLUnsafe('<b>x</b>');
            document.body.appendChild(host);
            const parsed = Document.parseHTMLUnsafe('<p>doc</p>');
            console.log(root.clonable, root.serializable, root.textContent, parsed.documentElement.textContent);
            console.log(document.body.getHTML(), document.body.getHTML({ serializableShadowRoots: true, shadowRoots: [root] }), root.getHTML());
            """, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("declarative <b>x</b>", body.FirstChild!.TextContent);
        Assert.Equal(
            ["true true declarative <i>r</i> <p>doc</p>", "html BODY False 0 html BODY True 1 html #document-fragment False 0"],
            host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Theory]
    [InlineData(true, "true function function object function")]
    [InlineData(false, "false function function undefined undefined")]
    public void Crypto_has_random_values_everywhere_and_subtle_only_in_a_secure_context(bool secure, string expected)
    {
        var document = new Document(ManagedWebEngine.Primitives.Url.TryParse(Url, null, out var url) ? url! : throw new InvalidOperationException());
        var host = new RecordingHost { Document = document };
        using var realm = CreateEngine().CreateRealm(new ScriptRealmOptions(Url, host) { Document = document, SecureContext = secure });

        var result = realm.Evaluate(new ScriptSource("""
            console.log(isSecureContext, typeof crypto.getRandomValues, typeof crypto.randomUUID, typeof crypto.subtle, typeof CryptoKey);
            console.log(crypto.getRandomValues(new Uint32Array(4)).length, crypto.randomUUID().length);
            """, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([expected, "4 36"], host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    // WebCodecs (#1512) is [SecureContext], as in Chrome: an http page reaches no codec of the media process.
    [Theory]
    [InlineData(true, "function function function function function function function function")]
    [InlineData(false, "undefined undefined undefined undefined undefined undefined undefined undefined")]
    public void WebCodecs_exist_only_in_a_secure_context(bool secure, string expected)
    {
        var document = new Document(ManagedWebEngine.Primitives.Url.TryParse(Url, null, out var url) ? url! : throw new InvalidOperationException());
        var host = new RecordingHost { Document = document };
        using var realm = CreateEngine().CreateRealm(new ScriptRealmOptions(Url, host) { Document = document, SecureContext = secure });

        var result = realm.Evaluate(new ScriptSource("""
            console.log(typeof VideoDecoder, typeof VideoEncoder, typeof AudioDecoder, typeof AudioEncoder,
              typeof EncodedVideoChunk, typeof EncodedAudioChunk, typeof VideoFrame, typeof AudioData);
            """, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([expected], host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    // Script dialogs (#1271): IScriptHost.ShowDialog, ScriptDialogKind, ScriptDialogAnswer and beforeunload.

    [Fact]
    public void Alert_confirm_and_prompt_ask_the_host_and_return_its_answer()
    {
        var (realm, host) = CreateRealm(document: DocumentWithBody());
        var answers = new Queue<ScriptDialogAnswer>([new(true, null), new(true, null), new(false, null), new(true, "Bob"), new(false, "ignored"),
            new(true, null)]);
        host.AnswerDialog = (_, _, _) => answers.Dequeue();

        var result = realm.Evaluate(new ScriptSource("""
            console.log(String(alert('Hi')));
            console.log(confirm('Sure?'), confirm('Really?'));
            console.log(prompt('Name?', 'Ann'), prompt('Again?'), JSON.stringify(prompt()));
            console.log(String(print()), typeof print);
            """, PageUrl));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([
            (ScriptDialogKind.Alert, "Hi", (string?)null), (ScriptDialogKind.Confirm, "Sure?", null), (ScriptDialogKind.Confirm, "Really?", null),
            (ScriptDialogKind.Prompt, "Name?", "Ann"), (ScriptDialogKind.Prompt, "Again?", ""), (ScriptDialogKind.Prompt, "", ""),
        ], host.Dialogs);
        // An accepted prompt without text returns an empty string; print shows no dialog, it asks the host to print (#1301).
        Assert.Equal(["undefined", "true false", "Bob null \"\"", "undefined function"],
            host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
        Assert.Equal(1, host.PrintCalls);
    }

    [Fact]
    public void A_worker_has_no_dialogs_and_no_beforeunload()
    {
        using var realm = IsolationRealm(isolated: false, window: false, out var host);

        var result = realm.Evaluate(new ScriptSource("""
            console.log(typeof alert, typeof confirm, typeof prompt, typeof print, typeof BeforeUnloadEvent, 'onbeforeunload' in self);
            """, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(["undefined undefined undefined undefined undefined false"],
            host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
        Assert.Empty(host.Dialogs);
    }

    [Theory]
    [InlineData("onbeforeunload = () => 'Unsaved changes';", true, "Unsaved changes")]
    [InlineData("onbeforeunload = () => undefined;", false, "")]
    [InlineData("onbeforeunload = () => null;", false, "")]
    [InlineData("addEventListener('beforeunload', e => { e.returnValue = 'kept'; });", false, "kept")]
    [InlineData("addEventListener('beforeunload', e => e.preventDefault());", true, "")]
    [InlineData("document.body.setAttribute('onbeforeunload', 'return 1');", true, "1")]
    public void Beforeunload_handlers_cancel_the_event_and_set_its_return_value(string script, bool canceled, string returnValue)
    {
        var document = DocumentWithBody();
        var (realm, host) = CreateRealm(document: document);
        var result = realm.Evaluate(new ScriptSource(script + """

            addEventListener('beforeunload', e => console.log(e instanceof BeforeUnloadEvent, e.cancelable, typeof e.returnValue));
            """, PageUrl));
        Assert.True(result.Succeeded, result.Error?.Message);

        var @event = new BeforeUnloadEvent("beforeunload") { Cancelable = true, IsTrusted = true };
        document.DefaultView!.DispatchEvent(@event);

        Assert.Equal((canceled, returnValue), (@event.DefaultPrevented, @event.ReturnValue));
        Assert.Equal(["true true string"], host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
        Assert.Empty(host.Dialogs);
    }

    // navigator.language and navigator.languages (#1295): the host's languages, in windows and in workers.

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Navigator_languages_are_the_hosts_list_and_language_is_its_first_entry(bool window)
    {
        using var realm = IsolationRealm(false, window, out var host);
        host.Navigator = host.Navigator with { Languages = ["de-AT", "de", "en"] };

        var result = realm.Evaluate(new ScriptSource(
            "console.log(navigator.language, navigator.languages.join(), Object.isFrozen(navigator.languages), navigator.languages === navigator.languages);", Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(["de-AT de-AT,de,en true true"], host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    // Cross-origin isolation (#1256): ScriptRealmOptions.CrossOriginIsolated and ClonedArrayBuffer.Shared.

    /// <summary>A window realm (with a document) or a worker realm, isolated or not.</summary>
    private IScriptRealm IsolationRealm(bool isolated, bool window, out RecordingHost host, IWasmEngine? wasm = null)
    {
        var document = new Document(ManagedWebEngine.Primitives.Url.TryParse(Url, null, out var url) ? url! : throw new InvalidOperationException());
        host = new RecordingHost { Document = document, Wasm = wasm };
        return CreateEngine().CreateRealm(new ScriptRealmOptions(Url, host)
        {
            Document = window ? document : null,
            Worker = window ? null : new ScriptWorkerScope(new RecordingPort(), "w"),
            SecureContext = true,
            CrossOriginIsolated = isolated,
        });
    }

    [Theory]
    [InlineData(true, true, "true function function TypeError")]
    [InlineData(true, false, "true function function timed-out")]
    [InlineData(false, true, "false undefined function -")]
    [InlineData(false, false, "false undefined function -")]
    public void Only_an_isolated_realm_has_shared_array_buffers_and_only_a_worker_may_wait(bool isolated, bool window, string expected)
    {
        using var realm = IsolationRealm(isolated, window, out var host);

        var result = realm.Evaluate(new ScriptSource("""
            let wait = '-';
            if (typeof SharedArrayBuffer === 'function') {
              try { wait = Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 0); } catch (e) { wait = e.name; }
            }
            console.log(crossOriginIsolated, typeof SharedArrayBuffer, typeof Atomics.wait, wait);
            """, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([expected], host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    // An AudioWorkletGlobalScope (#1511) may not block: Atomics.wait throws, and only an isolated one has SharedArrayBuffer.
    [Theory]
    [InlineData(true, "\"true function TypeError\"")]
    [InlineData(false, "\"false undefined -\"")]
    public void An_audio_worklet_realm_never_waits_and_has_shared_array_buffers_only_when_isolated(bool isolated, string expected)
    {
        using var realm = CreateEngine().CreateRealm(new ScriptRealmOptions(Url, new RecordingHost())
        {
            AudioWorklet = new ScriptAudioWorkletScope(48000, () => 0, (_, _) => { }),
            SecureContext = true,
            CrossOriginIsolated = isolated,
        });

        var value = realm.EvaluateValue("""
            (() => {
              let wait = '-';
              if (typeof SharedArrayBuffer === 'function') {
                try { wait = Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0); } catch (e) { wait = e.name; }
              }
              return [crossOriginIsolated, typeof SharedArrayBuffer, wait].join(' ');
            })()
            """, new ScriptValueOptions(true)).Settled().Value!;

        Assert.Equal(expected, value.Json);
    }

    [Fact]
    public void A_shared_array_buffer_is_cloned_as_its_memory_and_only_into_an_isolated_realm()
    {
        using var from = IsolationRealm(isolated: true, window: true, out _);
        using var to = IsolationRealm(isolated: true, window: false, out _);
        using var closed = IsolationRealm(isolated: false, window: false, out _);
        var cells = from.EvaluateValue("globalThis.cells = new Int32Array(new SharedArrayBuffer(8))", new ScriptValueOptions(ObjectGroup: "g"))
            .Settled().Value!;

        var data = from.Serialize(new ScriptArgument(ObjectId: cells.ObjectId));

        var buffer = Assert.IsType<ClonedTypedArray>(data.Value).Buffer;
        Assert.True(buffer.Shared);
        var clone = to.Deserialize(data, new ScriptValueOptions(ObjectGroup: "g"));
        Assert.Equal("[true,0]", Check(to, clone, "(v) => { const old = Atomics.exchange(v, 1, 42); return [v.buffer instanceof SharedArrayBuffer, old]; }"));
        Assert.Equal("42", from.EvaluateValue("Atomics.load(cells, 1)", new ScriptValueOptions(true)).Settled().Value!.Json);
        Assert.Equal("DataCloneError", Assert.Throws<DomException>(() => closed.Deserialize(data, new ScriptValueOptions())).Name);
    }

    [Fact]
    public void A_shared_webassembly_memory_is_cloned_as_the_same_memory_and_only_between_isolated_realms()
    {
        // #1312: the memory itself crosses (ClonedWasmMemory), as a SharedArrayBuffer's does.
        var wasm = new WasmCompilerEngine();
        using var from = IsolationRealm(isolated: true, window: true, out _, wasm);
        using var to = IsolationRealm(isolated: true, window: false, out _, wasm);
        using var closed = IsolationRealm(isolated: false, window: false, out _, wasm);
        var memory = from.EvaluateValue(
            "globalThis.memory = new WebAssembly.Memory({ initial: 1, maximum: 2, shared: true }); new Int32Array(memory.buffer)[1] = 42; memory",
            new ScriptValueOptions(ObjectGroup: "g")).Settled().Value!;

        var data = from.Serialize(new ScriptArgument(ObjectId: memory.ObjectId));

        Assert.True(Assert.IsType<ClonedWasmMemory>(data.Value).Memory.Type.Shared);
        var clone = to.Deserialize(data, new ScriptValueOptions(ObjectGroup: "g"));
        Assert.Equal("[true,true,42]", Check(to, clone,
            "m => { const v = new Int32Array(m.buffer); v[2] = 7; return [m instanceof WebAssembly.Memory, m.buffer instanceof SharedArrayBuffer, v[1]]; }"));
        Assert.Equal("7", from.EvaluateValue("new Int32Array(memory.buffer)[2]", new ScriptValueOptions(true)).Settled().Value!.Json);
        Assert.Equal("DataCloneError", Assert.Throws<DomException>(() => closed.Deserialize(data, new ScriptValueOptions())).Name);

        var unisolated = closed.EvaluateValue("new WebAssembly.Memory({ initial: 1, maximum: 1, shared: true })", new ScriptValueOptions(ObjectGroup: "g"))
            .Settled().Value!;
        Assert.Equal("DataCloneError", Assert.Throws<DomException>(() => closed.Serialize(new ScriptArgument(ObjectId: unisolated.ObjectId))).Name);
    }

    [Fact]
    public void An_ordinary_array_buffer_is_not_shared_and_a_realm_without_options_is_not_isolated()
    {
        var (realm, _) = CreateRealm();
        var bytes = realm.EvaluateValue("new Uint8Array([1, 2])", new ScriptValueOptions(ObjectGroup: "g")).Settled().Value!;

        var data = realm.Serialize(new ScriptArgument(ObjectId: bytes.ObjectId));

        Assert.False(Assert.IsType<ClonedTypedArray>(data.Value).Buffer.Shared);
        Assert.False(new ScriptRealmOptions(Url, new RecordingHost()).CrossOriginIsolated);
    }

    private IScriptRealm CreateDomRealm(out RecordingHost host)
    {
        var document = new Document(ManagedWebEngine.Primitives.Url.TryParse(Url, null, out var url) ? url! : throw new InvalidOperationException());
        document.AppendChild(document.CreateElement("html")).AppendChild(document.CreateElement("body"));
        host = new RecordingHost { Document = document };
        return CreateEngine().CreateRealm(new ScriptRealmOptions(Url, host) { Document = document });
    }

    [Fact]
    public void Create_object_url_hands_a_blobs_bytes_and_type_to_the_host_and_revoke_passes_the_url_on()
    {
        using var realm = CreateDomRealm(out var host);
        var result = realm.Evaluate(new ScriptSource("""
            const url = URL.createObjectURL(new Blob(['h', new Uint8Array([0xE9, 0])], { type: 'Text/CSV' }));
            URL.revokeObjectURL(url);
            let refused = '';
            try { URL.createObjectURL('text'); } catch (e) { refused = e.name; }
            console.log(url, refused);
            """, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.StartsWith("Log blob:test/1 TypeError @", Assert.Single(host.Console));
        Assert.Equal([(byte)'h', 0xE9, 0], host.Blobs[0].Bytes);
        Assert.Equal("text/csv", host.Blobs[0].Type);
        Assert.Equal(["blob:test/1"], host.Revoked);
    }

    [Fact]
    public void Fetch_sends_through_the_host_and_settles_when_the_host_runs_the_completion()
    {
        using var realm = CreateDomRealm(out var host);
        var result = realm.Evaluate(new ScriptSource("""
            fetch('/api?x=1', { method: 'POST', headers: { 'X-A': 'b', Cookie: 'c=1', Host: 'evil.test', 'Sec-X': '1' }, body: 'hi', credentials: 'include' })
              .then(r => r.json().then(j => console.log(r.status, r.ok, r.headers.get('content-type'), j.v)));
            fetch('/broken').catch(e => console.log(e.name));
            const controller = new AbortController();
            fetch('/slow', { signal: controller.signal }).catch(e => console.log(e.name));
            controller.abort();
            """, Url));
        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(3, host.Requests.Count);

        var (request, outcome, completion, _) = host.Requests[0];
        Assert.Equal(("POST", "https://example.test/api?x=1", ScriptCredentials.Include, "hi"),
            (request.Method, request.Url, request.Credentials, System.Text.Encoding.UTF8.GetString(request.Body)));
        // The forbidden request headers are dropped: only the loader sets Cookie, Host and their kin.
        Assert.Equal(["X-A", "Content-Type"], request.Headers.Select(header => header.Key));
        Assert.Contains(new KeyValuePair<string, string>("X-A", "b"), request.Headers);
        Assert.Contains(new KeyValuePair<string, string>("Content-Type", "text/plain;charset=UTF-8"), request.Headers);
        Assert.Equal(ScriptCredentials.SameOrigin, host.Requests[1].Request.Credentials);
        Assert.True(host.Requests[2].Abort.IsCancellationRequested);

        outcome.SetResult(new ScriptResponse(200, "OK", "https://example.test/api?x=1", false,
            [new("Content-Type", "application/json")], "{\"v\":7}"u8.ToArray()));
        Assert.True(realm.Invoke(completion).Succeeded);
        host.Requests[1].Outcome.SetException(new InvalidOperationException("refused"));
        Assert.True(realm.Invoke(host.Requests[1].Completion).Succeeded);

        Assert.Equal(["AbortError", "200 true application/json 7", "TypeError"],
            host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Fact]
    public void Structured_clone_and_broadcast_channel_go_through_the_realms_clone_and_the_host()
    {
        using var realm = CreateDomRealm(out var host);
        var result = realm.Evaluate(new ScriptSource("""
            const log = (...a) => console.log(a.join(' '));
            const copy = structuredClone({ list: [1, 2], when: new Date(3) });
            log('clone', copy.list.join(), copy.when.getTime());
            try { structuredClone(document); } catch (e) { log('clone', e.name); }
            const bc = new BroadcastChannel('auth');
            bc.onmessage = (e) => log('message', e.data.user, e instanceof MessageEvent);
            bc.postMessage({ user: 'ann' });
            globalThis.bc = bc;
            """, Url));
        Assert.True(result.Succeeded, result.Error?.Message);
        var (name, onMessage, channel) = Assert.Single(host.Channels);
        Assert.Equal("auth", name);
        var posted = Assert.Single(channel.Posted);

        Assert.True(realm.Invoke(onMessage, [posted]).Succeeded);
        Assert.True(realm.Evaluate(new ScriptSource("bc.close(); try { bc.postMessage(1); } catch (e) { console.log('closed ' + e.name); }", Url)).Succeeded);
        Assert.True(realm.Invoke(onMessage, [posted]).Succeeded);

        Assert.True(channel.Closed);
        Assert.Equal(["clone 1,2 3", "clone DataCloneError", "message ann true", "closed InvalidStateError"],
            host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Fact]
    public void Event_source_parses_the_streamed_chunks_the_host_reports_and_reconnects_with_the_last_event_id()
    {
        using var realm = CreateDomRealm(out var host);
        var result = realm.Evaluate(new ScriptSource("""
            const log = (...a) => console.log(a.join(' '));
            const es = new EventSource('/events', { withCredentials: true });
            es.onopen = () => log('open', es.readyState);
            es.onmessage = (e) => log('message', JSON.stringify(e.data), e.lastEventId);
            es.addEventListener('ping', (e) => log('ping', e.data));
            es.onerror = () => log('error', es.readyState);
            globalThis.es = es;
            """, Url));
        Assert.True(result.Succeeded, result.Error?.Message);
        var (request, onEvent, stream) = host.Streams[0];
        Assert.Equal("GET", request.Method);
        Assert.Equal(ScriptCredentials.Include, request.Credentials);
        Assert.Contains(new KeyValuePair<string, string>("Accept", "text/event-stream"), request.Headers);

        Assert.True(realm.Invoke(onEvent, ["response", 200, "text/event-stream; charset=utf-8"]).Succeeded);
        Assert.True(realm.Invoke(onEvent, ["data", "ï»¿data: hÃ"]).Succeeded);
        Assert.True(realm.Invoke(onEvent, ["data", "©\r\ndata: two\r\nid: 4\r\n\r\n: comment\nevent: ping\ndata: p\n\nretry: 0\n\ndata: lost"]).Succeeded);
        Assert.True(realm.Invoke(onEvent, ["end"]).Succeeded);
        var (_, retry, delay, _) = host.Timers[^1];
        Assert.Equal(0d, delay);
        Assert.True(realm.Invoke(retry).Succeeded);

        var (again, _, _) = host.Streams[1];
        Assert.Contains(new KeyValuePair<string, string>("Last-Event-ID", "4"), again.Headers);
        Assert.True(realm.Evaluate(new ScriptSource("es.close(); console.log('closed ' + es.readyState);", Url)).Succeeded);
        Assert.True(host.Streams[1].Stream.Closed);
        Assert.Equal(["open 1", "message \"hé\\ntwo\" 4", "ping p", "error 0", "closed 2"],
            host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Fact]
    public void WebSocket_reports_open_messages_and_close_in_order_and_sends_through_the_host()
    {
        using var realm = CreateDomRealm(out var host);
        var result = realm.Evaluate(new ScriptSource("""
            const ws = new WebSocket('wss://chat.test/live', ['chat', 'v2']);
            ws.binaryType = 'arraybuffer';
            ws.binaryType = 'nonsense';
            const log = (...a) => console.log(a.join(' '));
            log('created', ws.readyState, ws.url, ws.binaryType);
            ws.onopen = () => {
              log('open', ws.readyState, ws.protocol);
              ws.send('hé');
              ws.send(new Uint8Array([1, 2]));
              log('buffered', ws.bufferedAmount);
            };
            ws.addEventListener('message', (e) => log('message', e instanceof MessageEvent,
              typeof e.data === 'string' ? e.data : new Uint8Array(e.data).join(','), e.origin));
            ws.addEventListener('error', () => log('error'));
            ws.onclose = (e) => log('close', e instanceof CloseEvent, e.code, e.reason, e.wasClean, ws.readyState);
            globalThis.ws = ws;
            """, Url));
        Assert.True(result.Succeeded, result.Error?.Message);
        var (url, protocols, onEvent, socket) = Assert.Single(host.WebSockets);
        Assert.Equal("wss://chat.test/live", url);
        Assert.Equal(["chat", "v2"], protocols);

        Assert.True(realm.Invoke(onEvent, ["open", "chat", ""]).Succeeded);
        Assert.True(realm.Invoke(onEvent, ["message", "text", "hi"]).Succeeded);
        Assert.True(realm.Invoke(onEvent, ["message", "binary", "\u0001\u00ff"]).Succeeded);
        Assert.True(realm.Invoke(onEvent, ["sent", 3d]).Succeeded);
        Assert.True(realm.Evaluate(new ScriptSource("console.log('after sent', ws.bufferedAmount); ws.close(1000, 'done'); console.log('closing', ws.readyState); ws.send('late'); ws.close();", Url)).Succeeded);
        Assert.True(realm.Invoke(onEvent, ["message", "text", "dropped while closing"]).Succeeded);
        Assert.True(realm.Invoke(onEvent, ["close", 1000d, "done", true]).Succeeded);

        Assert.Equal(["send text 68C3A9", "send binary 0102", "close 1000 done"], socket.Calls);
        Assert.Equal(
            [
                "created 0 wss://chat.test/live arraybuffer", "open 1 chat", "buffered 5", "message true hi wss://chat.test",
                "message true 1,255 wss://chat.test", "after sent 2", "closing 2", "close true 1000 done true 3",
            ],
            host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Fact]
    public void WebSocket_throws_for_bad_arguments_and_reports_a_failed_connection_as_error_then_close()
    {
        using var realm = CreateDomRealm(out var host);
        var result = realm.Evaluate(new ScriptSource("""
            const attempt = (f) => { try { f(); console.log('ok'); } catch (e) { console.log(e.name); } };
            attempt(() => new WebSocket('ftp://chat.test/'));
            attempt(() => new WebSocket('ws://chat.test/#part'));
            attempt(() => new WebSocket('ws://chat.test/', ['a', 'a']));
            attempt(() => new WebSocket('ws://chat.test/', 'bad protocol'));
            const ws = new WebSocket('/socket');
            console.log(ws.url);
            attempt(() => ws.send('too early'));
            attempt(() => ws.close(1001));
            attempt(() => ws.close(1000, 'x'.repeat(124)));
            ws.onerror = () => console.log('error', ws.readyState);
            ws.onclose = (e) => console.log('close', e.code, e.wasClean);
            ws.close();
            console.log('closing', ws.readyState);
            """, Url));
        Assert.True(result.Succeeded, result.Error?.Message);
        var (_, _, onEvent, socket) = Assert.Single(host.WebSockets);
        Assert.Equal(["close none "], socket.Calls);

        Assert.True(realm.Invoke(onEvent, ["error", "WebSocket connection failed."]).Succeeded);
        Assert.True(realm.Invoke(onEvent, ["close", 1006d, "", false]).Succeeded);

        Assert.Equal(
            [
                "SyntaxError", "SyntaxError", "SyntaxError", "SyntaxError", "wss://example.test/socket", "InvalidStateError",
                "InvalidAccessError", "SyntaxError", "closing 2", "error 3", "close 1006 false",
            ],
            host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Fact]
    public void Synchronous_xhr_throws_an_invalid_access_error_and_the_url_and_text_interfaces_need_no_host()
    {
        using var realm = CreateDomRealm(out var host);
        var result = realm.Evaluate(new ScriptSource("""
            try { new XMLHttpRequest().open('GET', '/x', false); } catch (e) { console.log(e.name); }
            const u = new URL('../b?c=1#d', 'https://h.test:8080/a/x');
            u.searchParams.append('e', 'f g');
            console.log(u.href, u.origin, u.pathname);
            console.log(new TextDecoder().decode(new TextEncoder().encode('ä€')), new Headers([['A', '1'], ['a', '2']]).get('a'));
            """, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Empty(host.Requests);
        Assert.Equal(["InvalidAccessError", "https://h.test:8080/b?c=1&e=f+g#d https://h.test:8080 /b", "ä€ 1, 2"],
            host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Fact]
    public void Evaluate_value_returns_primitives_by_value_and_objects_by_value_or_as_handles()
    {
        var (realm, _) = CreateRealm();
        ScriptValue Value(string expression, bool byValue = false)
        {
            var evaluation = realm.EvaluateValue(expression, new ScriptValueOptions(byValue)).Settled();
            Assert.Null(evaluation.Exception);
            return evaluation.Value!;
        }

        Assert.Equal(new ScriptValue("number", Description: "3", Json: "3"), Value("1 + 2"));
        Assert.Equal(new ScriptValue("string", Json: "\"a\""), Value("'a'"));
        Assert.Equal(new ScriptValue("boolean", Json: "true"), Value("true"));
        Assert.Equal(new ScriptValue("undefined"), Value("undefined"));
        Assert.Equal(new ScriptValue("object", Subtype: "null", Json: "null"), Value("null"));
        Assert.Equal(new ScriptValue("number", Description: "NaN", Unserializable: "NaN"), Value("0 / 0"));
        Assert.Equal("-0", Value("-0").Unserializable);
        Assert.Equal("-Infinity", Value("-1 / 0").Unserializable);
        Assert.Equal(new ScriptValue("bigint", Description: "5n", Unserializable: "5n"), Value("5n"));
        Assert.Equal(new ScriptValue("object", ClassName: "Object", Description: "Object", Json: "{\"a\":[1,\"x\"]}"), Value("({ a: [1, 'x'] })", byValue: true));

        var array = Value("[10, 20]");
        Assert.Equal(("object", "array", "Array", "Array(2)"), (array.Type, array.Subtype, array.ClassName, array.Description));
        Assert.NotNull(array.ObjectId);
        Assert.Null(array.Json);
        var function = Value("(function named() {})");
        Assert.Equal(("function", "Function"), (function.Type, function.ClassName));
        Assert.Equal("promise", Value("Promise.resolve(1)").Subtype);
        Assert.Equal("error", Value("new RangeError('r')").Subtype);
    }

    [Fact]
    public void Handles_are_called_on_listed_and_released_singly_and_by_group()
    {
        var (realm, _) = CreateRealm();
        var array = realm.EvaluateValue("[10, 20]", new ScriptValueOptions(ObjectGroup: "g")).Settled().Value!;
        var other = realm.EvaluateValue("({ k: 'v' })", new ScriptValueOptions(ObjectGroup: "g")).Settled().Value!;
        var single = realm.EvaluateValue("({ s: 1 })", new ScriptValueOptions()).Settled().Value!;

        var sum = realm.CallFunction("function(a, b, c) { return this[0] + a + b + (c === undefined ? 0 : 1000); }",
            new ScriptArgument(ObjectId: array.ObjectId), [new ScriptArgument(Json: "1"), new ScriptArgument(Unserializable: "-0"),
                ScriptArgument.Undefined], new ScriptValueOptions(ReturnByValue: true)).Settled();
        Assert.Equal("11", sum.Value!.Json);
        var keys = realm.CallFunction("(o) => Object.keys(o)", ScriptArgument.Undefined, [new ScriptArgument(ObjectId: other.ObjectId)],
            new ScriptValueOptions(ReturnByValue: true)).Settled();
        Assert.Equal("[\"k\"]", keys.Value!.Json);
        var notAFunction = realm.CallFunction("42", ScriptArgument.Undefined, [], new ScriptValueOptions()).Settled();
        Assert.Equal("TypeError", notAFunction.Exception!.Name);

        var own = realm.GetProperties(array.ObjectId!, ownProperties: true, null)!;
        Assert.Equal(["0", "1", "length"], own.Select(p => p.Name));
        Assert.Equal("20", own[1].Value.Json);
        Assert.All(own, p => Assert.True(p.IsOwn));
        var all = realm.GetProperties(array.ObjectId!, ownProperties: false, null)!;
        Assert.Contains(all, p => p.Name == "push" && !p.IsOwn && p.Value.Type == "function");

        realm.ReleaseObject(single.ObjectId!);
        Assert.Null(realm.GetProperties(single.ObjectId!, true, null));
        Assert.NotNull(realm.GetProperties(array.ObjectId!, true, null));
        realm.ReleaseObjectGroup("g");
        Assert.Null(realm.GetProperties(array.ObjectId!, true, null));
        Assert.Null(realm.GetProperties(other.ObjectId!, true, null));
        var released = realm.CallFunction("function() { return 1; }", new ScriptArgument(ObjectId: array.ObjectId), [], new ScriptValueOptions()).Settled();
        Assert.NotNull(released.Exception);
    }

    [Fact]
    public void Thrown_and_rejected_values_come_back_as_the_exception_with_the_thrown_value()
    {
        var (realm, _) = CreateRealm();

        var thrown = realm.EvaluateValue("null.x", new ScriptValueOptions()).Settled();
        Assert.Null(thrown.Value);
        Assert.Equal(("TypeError", ScriptErrorKind.Runtime), (thrown.Exception!.Name, thrown.Exception.Kind));
        Assert.Equal(("object", "error", "TypeError"), (thrown.ExceptionValue!.Type, thrown.ExceptionValue.Subtype, thrown.ExceptionValue.ClassName));
        Assert.StartsWith("TypeError: ", thrown.ExceptionValue.Description, StringComparison.Ordinal);

        var number = realm.EvaluateValue("throw 1", new ScriptValueOptions()).Settled();
        Assert.Equal(new ScriptValue("number", Description: "1", Json: "1"), number.ExceptionValue);

        var syntax = realm.EvaluateValue("1 +", new ScriptValueOptions()).Settled();
        Assert.Equal(ScriptErrorKind.Syntax, syntax.Exception!.Kind);

        var rejected = realm.EvaluateValue("Promise.reject(new Error('no'))", new ScriptValueOptions(AwaitPromise: true));
        Assert.True(rejected.IsCompleted);
        Assert.Equal("Uncaught (in promise) Error: no", rejected.Settled().Exception!.Message);
        Assert.Equal("Error: no", rejected.Settled().ExceptionValue!.Description!.Split('\n')[0]);
    }

    [Fact]
    public void An_awaited_promise_settles_when_the_timer_that_resolves_it_runs_and_fails_when_the_realm_is_disposed()
    {
        var (realm, host) = CreateRealm();

        var awaited = realm.EvaluateValue("new Promise(r => setTimeout(() => r(7), 5))", new ScriptValueOptions(ReturnByValue: true, AwaitPromise: true));
        Assert.False(awaited.IsCompleted);
        Assert.True(realm.Invoke(host.Timers[0].Callback).Succeeded);
        Assert.True(awaited.IsCompleted);
        Assert.Equal("7", awaited.Settled().Value!.Json);

        var call = realm.CallFunction("async () => { await null; return 'done'; }", ScriptArgument.Undefined, [],
            new ScriptValueOptions(ReturnByValue: true, AwaitPromise: true));
        Assert.True(call.IsCompleted);
        Assert.Equal("\"done\"", call.Settled().Value!.Json);

        var never = realm.EvaluateValue("new Promise(() => {})", new ScriptValueOptions(AwaitPromise: true));
        Assert.False(never.IsCompleted);
        realm.Dispose();
        Assert.True(never.IsCompleted);
        Assert.Equal("Execution context was destroyed.", never.Settled().Exception!.Message);
    }

    [Fact]
    public void Promise_jobs_a_callback_queues_run_after_it()
    {
        var (realm, host) = CreateRealm();
        realm.Evaluate(new ScriptSource("setTimeout(() => Promise.resolve().then(() => console.log('then')), 0);", Url));

        Assert.True(realm.Invoke(host.Timers[0].Callback).Succeeded);

        Assert.Equal(["then"], host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Fact]
    public void Nodes_hit_testing_visibility_and_performance_now_go_through_the_host()
    {
        using var realm = CreateDomRealm(out var host);
        var node = realm.EvaluateValue("document.body", new ScriptValueOptions()).Settled().Value!;
        Assert.Equal(("node", "HTMLBodyElement", "body"), (node.Subtype, node.ClassName, node.Description));

        var result = realm.Evaluate(new ScriptSource("""
            const box = document.createElement('div');
            document.body.appendChild(box);
            box.setAttribute('data-nobox', '');
            console.log(document.elementFromPoint(3, 4).localName, document.elementsFromPoint(3, 4).map(e => e.localName).join(','));
            console.log(document.body.checkVisibility(), box.checkVisibility());
            console.log(typeof performance.now(), performance.now() >= 0);
            """, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(["point 3 4", "point 3 4"], host.Window);
        Assert.Equal(["body body,html", "true false", "number true"],
            host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Fact]
    public void Inner_text_reads_through_the_host_and_its_setters_put_text_nodes_and_br_in_place()
    {
        // #1403: the getters ask IScriptHost.GetInnerText; the setters follow HTML's "set the inner text" and "set the
        // outer text" steps (LF, CR and CR LF each one <br>, null as the empty string, neighbouring text nodes merged).
        using var realm = CreateDomRealm(out var host);
        var result = realm.Evaluate(new ScriptSource("""
            const box = document.createElement('div');
            box.setAttribute('data-rendered', 'as rendered');
            box.textContent = 'raw';
            document.body.appendChild(box);
            console.log(box.innerText, box.outerText, document.body.innerText);
            // The host's serializer is a stand-in: the children are described here instead of innerHTML.
            const children = () => Array.from(box.childNodes, n => n.nodeType === 3 ? JSON.stringify(n.data) : n.localName).join(',');
            box.innerText = 'a\nb\r\nc\rd';
            console.log(children());
            box.innerText = null;
            console.log(box.childNodes.length);
            box.textContent = 'x';
            box.appendChild(document.createElement('span'));
            box.appendChild(document.createTextNode('y'));
            box.childNodes[1].outerText = 'one\ntwo';
            console.log(children());
            box.textContent = '';
            box.appendChild(document.createElement('b')).outerText = '';
            console.log(children());
            try { document.createElement('span').outerText = 'x'; } catch (e) { console.log(e.name); }
            """, Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(["as rendered as rendered raw", "\"a\",br,\"b\",br,\"c\",br,\"d\"", "0", "\"xone\",br,\"twoy\"", "\"\"",
            "NoModificationAllowedError"], host.Console.Select(line => line[4..line.IndexOf(" @", StringComparison.Ordinal)]));
        Assert.Equal(["div", "div", "body"], host.InnerTextReads.Select(element => element.LocalName));
    }

    private readonly Dictionary<IScriptRealm, RecordingHost> _hosts = [];

    private ScriptCallback Microtask(IScriptRealm realm) => Assert.Single(_hosts[realm].Microtasks);

    // WebAssembly (#1253): a module with f() -> 42, an exported memory and store(address, byte), as a JS Uint8Array literal.
    private static readonly string WasmBytes = "new Uint8Array([" + string.Join(",", BuildWasmModule()) + "])";

    private static byte[] BuildWasmModule()
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        builder.Export("memory", WasmExternKind.Memory, 0);
        builder.AddExportedFunction("f", new WasmFunctionType([], [WasmValueType.I32]), new WasmCode().I32Const(42));
        builder.AddExportedFunction("store", new WasmFunctionType([WasmValueType.I32, WasmValueType.I32], []),
            new WasmCode().LocalGet(0).LocalGet(1).Memory(0x3A));
        return builder.Build();
    }

    // wait(ms): spins in WebAssembly (a million turns between two looks at the clock) until the imported env.now()
    // (milliseconds) has moved on by ms, so nearly all its time is WebAssembly time.
    private static readonly string WaitBytes = "new Uint8Array([" + string.Join(",", BuildWaitModule()) + "])";

    private static byte[] BuildWaitModule()
    {
        var builder = new WasmModuleBuilder();
        var now = builder.ImportFunction("env", "now", new WasmFunctionType([], [WasmValueType.F64]));
        builder.AddExportedFunction("wait", new WasmFunctionType([WasmValueType.I32], []), new WasmCode()
            .Call(now).LocalSet(1)
            .Loop()
            .I32Const(1_000_000).LocalSet(2)
            // i32.sub
            .Loop().LocalGet(2).I32Const(1).Op(0x6B).LocalTee(2).BrIf(0).End()
            // f64.sub, f64.convert_i32_s, f64.lt
            .Call(now).LocalGet(1).Op(0xA1).LocalGet(0).Op(0xB7).Op(0x63).BrIf(0)
            .End(), WasmValueType.F64, WasmValueType.I32);
        return builder.Build();
    }

    [Fact]
    public void WebAssembly_time_counts_to_its_own_call_and_not_to_the_script_around_it()
    {
        // A .NET runtime starts across many WebAssembly calls in one task (#1258): each call has the time limit of its own.
        var host = new RecordingHost { Wasm = new WasmCompilerEngine() };
        var realm = CreateEngine().CreateRealm(new ScriptRealmOptions(Url, host)
        {
            Document = DocumentWithBody(),
            Limits = new ScriptLimits { Timeout = TimeSpan.FromMilliseconds(1500), WasmCallTimeout = TimeSpan.FromMilliseconds(1500) },
        });
        _hosts[realm] = host;
        var instance = $"const i = new WebAssembly.Instance(new WebAssembly.Module({WaitBytes}), {{ env: {{ now: () => Date.now() }} }});";

        var calls = realm.Evaluate(new ScriptSource($"{{ {instance} for (let k = 0; k < 4; k++) i.exports.wait(400); console.log('four waits'); }}", Url));
        var tooLong = realm.Evaluate(new ScriptSource($"{{ {instance} i.exports.wait(4000); console.log('not reached'); }}", Url));
        var script = realm.Evaluate(new ScriptSource("{ const end = Date.now() + 4000; while (Date.now() < end) {} console.log('not reached'); }", Url));
        // The scripts WebAssembly calls count to the script around it: a slow import in every turn is stopped too.
        var imports = realm.Evaluate(new ScriptSource(
            $"{{ const i = new WebAssembly.Instance(new WebAssembly.Module({WaitBytes}), {{ env: {{ now: () => {{ for (let n = 0; n < 2000; n++) {{}} return Date.now(); }} }} }}); i.exports.wait(100000); }}", Url));

        Assert.True(calls.Succeeded, calls.Error?.Message);
        // By default a WebAssembly call may run longer than a script (a .NET runtime starting on a busy machine, #1258).
        Assert.Equal(TimeSpan.FromSeconds(5), ScriptLimits.Default.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(30), ScriptLimits.Default.WasmCallTimeout);
        Assert.Equal(ScriptErrorKind.Limit, tooLong.Error?.Kind);
        Assert.Contains("WebAssembly code ran longer than the time limit", tooLong.Error!.Message, StringComparison.Ordinal);
        Assert.Equal(ScriptErrorKind.Limit, script.Error?.Kind);
        Assert.Contains("script ran longer than the time limit", script.Error!.Message, StringComparison.Ordinal);
        Assert.Equal(ScriptErrorKind.Limit, imports.Error?.Kind);
        Assert.Equal([$"Log four waits @{Url}:1"], host.Console);
    }

    // outer() calls the imported env.callback(); spin() loops forever.
    private static readonly string CallbackBytes = "new Uint8Array([" + string.Join(",", BuildCallbackModule()) + "])";

    private static byte[] BuildCallbackModule()
    {
        var builder = new WasmModuleBuilder();
        var callback = builder.ImportFunction("env", "callback", new WasmFunctionType([], []));
        builder.AddExportedFunction("outer", new WasmFunctionType([], []), new WasmCode().Call(callback));
        builder.AddExportedFunction("spin", new WasmFunctionType([], []), new WasmCode().Loop().Br(0).End());
        return builder.Build();
    }

    [Fact]
    public void An_endless_loop_in_WebAssembly_that_a_script_called_from_WebAssembly_started_is_stopped()
    {
        // WebAssembly -> imported script -> exported WebAssembly that never ends (emscripten and .NET call back like this).
        var host = new RecordingHost { Wasm = new WasmCompilerEngine() };
        var realm = CreateEngine().CreateRealm(new ScriptRealmOptions(Url, host)
        {
            Document = DocumentWithBody(),
            Limits = new ScriptLimits { Timeout = TimeSpan.FromSeconds(5), WasmCallTimeout = TimeSpan.FromMilliseconds(500) },
        });
        _hosts[realm] = host;

        var result = realm.Evaluate(new ScriptSource(
            $"const i = new WebAssembly.Instance(new WebAssembly.Module({CallbackBytes}), {{ env: {{ callback: () => i.exports.spin() }} }}); i.exports.outer();", Url));

        Assert.Equal(ScriptErrorKind.Limit, result.Error?.Kind);
        Assert.Contains("WebAssembly code ran longer than the time limit", result.Error!.Message, StringComparison.Ordinal);
    }

    /// <summary>A realm with a document whose host has the own WebAssembly compiler, or none.</summary>
    private (IScriptRealm Realm, RecordingHost Host) CreateWasmRealm(bool withEngine = true)
    {
        var host = new RecordingHost { Wasm = withEngine ? new WasmCompilerEngine() : null };
        var realm = CreateEngine().CreateRealm(new ScriptRealmOptions(Url, host) { Document = DocumentWithBody() });
        _hosts[realm] = host;
        return (realm, host);
    }

    [Fact]
    public void The_webassembly_global_passes_through_to_the_hosts_engine_and_is_missing_without_one()
    {
        var (realm, host) = CreateWasmRealm();
        var (without, withoutHost) = CreateWasmRealm(withEngine: false);

        var result = realm.Evaluate(new ScriptSource(
            $"const i = new WebAssembly.Instance(new WebAssembly.Module({WasmBytes})); i.exports.store(3, 9);" +
            $"console.log(i.exports.f(), new Uint8Array(i.exports.memory.buffer)[3], WebAssembly.validate({WasmBytes}));", Url));
        without.Evaluate(new ScriptSource("console.log(typeof WebAssembly);", Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([$"Log 42 9 true @{Url}:1"], host.Console);
        Assert.Equal([$"Log undefined @{Url}:1"], withoutHost.Console);
        Assert.Empty(host.WasmCompilations);
    }

    [Fact]
    public void Asynchronous_compilation_goes_through_the_host_and_resolves_in_its_completion()
    {
        var (realm, host) = CreateWasmRealm();

        var result = realm.Evaluate(new ScriptSource(
            $"WebAssembly.compile({WasmBytes}).then(m => console.log('compiled', m instanceof WebAssembly.Module));", Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Empty(host.Console);
        var completion = Assert.Single(host.WasmCompilations);
        Assert.True(realm.Invoke(completion).Succeeded);
        Assert.Equal(["Log compiled true"], host.Console.Select(line => line[..line.IndexOf(" @", StringComparison.Ordinal)]));
    }

    [Fact]
    public void A_compilation_the_host_refuses_is_a_compile_error_and_validate_is_not_asked()
    {
        var (realm, host) = CreateWasmRealm();
        host.WasmRefusal = "Refused by the policy.";

        var result = realm.Evaluate(new ScriptSource(
            $"try {{ new WebAssembly.Module({WasmBytes}); }} catch (e) {{ console.log(e instanceof WebAssembly.CompileError, e.message); }}" +
            $"WebAssembly.compile({WasmBytes}); console.log(WebAssembly.validate({WasmBytes}));", Url));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal([$"Log true Refused by the policy. @{Url}:1", $"Log true @{Url}:1"], host.Console);
        Assert.Empty(host.WasmCompilations);
    }

    [Fact]
    public void A_module_clones_into_another_realm_as_the_same_compiled_module_and_a_memory_does_not_clone()
    {
        var (from, _) = CreateWasmRealm();
        var (to, _) = CreateWasmRealm();
        var module = from.EvaluateValue($"new WebAssembly.Module({WasmBytes})", new ScriptValueOptions(ObjectGroup: "clone")).Settled().Value!;
        var memory = from.EvaluateValue("new WebAssembly.Memory({ initial: 1 })", new ScriptValueOptions(ObjectGroup: "clone")).Settled().Value!;

        var data = from.Serialize(new ScriptArgument(ObjectId: module.ObjectId));
        var clone = to.Deserialize(data, new ScriptValueOptions(ObjectGroup: "clone"));

        Assert.IsType<ClonedWasmModule>(data.Value);
        Assert.Equal("\"true 42\"", Check(to, clone, "m => (m instanceof WebAssembly.Module) + ' ' + new WebAssembly.Instance(m).exports.f()"));
        Assert.Equal("DataCloneError", Assert.Throws<DomException>(() => from.Serialize(new ScriptArgument(ObjectId: memory.ObjectId))).Name);
    }

    internal sealed class RecordingHost : IScriptHost
    {
        public List<string> Console { get; } = [];

        /// <summary>The dialogs scripts asked for (#1271), answered by <see cref="AnswerDialog"/> (else the defaults).</summary>
        public List<(ScriptDialogKind Kind, string Message, string? DefaultText)> Dialogs { get; } = [];

        public Func<ScriptDialogKind, string, string?, ScriptDialogAnswer>? AnswerDialog { get; set; }

        /// <summary>How often scripts called print() (#1301).</summary>
        public int PrintCalls { get; private set; }

        public void Print() => PrintCalls++;

        public ScriptDialogAnswer ShowDialog(ScriptDialogKind kind, string message, string? defaultText)
        {
            Dialogs.Add((kind, message, defaultText));
            return AnswerDialog?.Invoke(kind, message, defaultText) ?? new ScriptDialogAnswer(kind == ScriptDialogKind.Alert, null);
        }

        /// <summary>Set: the realm must refuse to compile strings with this message (CheckStringCompilation).</summary>
        public string? CompilationRefusal { get; set; }

        /// <summary>False: every event handler attribute is refused; the asked sources are kept in <see cref="HandlerChecks"/>.</summary>
        public bool AllowHandlers { get; set; } = true;

        public List<string> HandlerChecks { get; } = [];

        public string? CheckStringCompilation() => CompilationRefusal;

        /// <summary>The WebAssembly engine the realm's WebAssembly global uses (#1253); null: no WebAssembly global.</summary>
        public IWasmEngine? Wasm { get; set; }

        /// <summary>Set: every WebAssembly compilation is refused with this message (CheckWasmCompilation).</summary>
        public string? WasmRefusal { get; set; }

        /// <summary>The completions of <see cref="CompileWasm"/>, which compiles at once; the test invokes them as the host's tasks.</summary>
        public List<ScriptCallback> WasmCompilations { get; } = [];

        public string? CheckWasmCompilation() => WasmRefusal;

        public Task<IWasmModule> CompileWasm(byte[] bytes, ScriptCallback completion)
        {
            WasmCompilations.Add(completion);
            try
            {
                return Task.FromResult(Wasm!.Compile(bytes));
            }
            catch (WasmCompileError error)
            {
                return Task.FromException<IWasmModule>(error);
            }
        }

        public bool AllowsEventHandlerAttribute(Element element, string source)
        {
            HandlerChecks.Add($"{element.LocalName} {source}");
            return AllowHandlers;
        }

        public List<(int Id, ScriptCallback Callback, double Delay, bool Repeat)> Timers { get; } = [];
        public List<int> Cleared { get; } = [];
        public List<ScriptCallback> Microtasks { get; } = [];
        public Dictionary<string, string> Modules { get; } = [];
        public List<string> Loaded { get; } = [];
        public Dictionary<string, string> BaseUrls { get; } = [];

        void IScriptHost.Console(ScriptConsoleLevel level, string text, string url, int line) => Console.Add($"{level} {text} @{url}:{line}");

        /// <summary>The errors the realm reported (ReportError), also written to <see cref="Console"/> as the default does.</summary>
        public List<ScriptError> Errors { get; } = [];

        public void ReportError(ScriptError error)
        {
            Errors.Add(error);
            Console.Add($"Error Uncaught {error.Message} @{error.Url}:{error.Line}");
        }

        public List<(IScriptMessagePort Port, ScriptCallback? Callback)> StartedPorts { get; } = [];

        public void StartPort(IScriptMessagePort port, ScriptCallback? onMessage) => StartedPorts.Add((port, onMessage));

        public Dictionary<string, string> Imports { get; } = [];

        public ScriptSource? ImportScript(string url) => Imports.TryGetValue(url, out var text) ? new ScriptSource(text, url) : null;

        public bool WorkerClosed { get; private set; }

        public List<(byte[] Bytes, string Type)> Blobs { get; } = [];

        public List<string> Revoked { get; } = [];

        public string CreateBlobUrl(byte[] bytes, string type)
        {
            Blobs.Add((bytes, type));
            return $"blob:test/{Blobs.Count}";
        }

        public void RevokeObjectUrl(string url) => Revoked.Add(url);

        public void CloseWorker() => WorkerClosed = true;

        public int SetTimer(ScriptCallback callback, double delayMilliseconds, bool repeat)
        {
            Timers.Add((Timers.Count + 1, callback, delayMilliseconds, repeat));
            return Timers.Count;
        }

        public void ClearTimer(int id) => Cleared.Add(id);

        public void QueueMicrotask(ScriptCallback callback) => Microtasks.Add(callback);

        /// <summary>The selector calls; this host matches only the selector "body" (by local name) and rejects anything else.</summary>
        public List<string> Selectors { get; } = [];

        public bool MatchesSelector(Element element, string selectors)
        {
            Selectors.Add($"matches {selectors}");
            return Match(element, selectors);
        }

        public Element? QuerySelector(Node root, string selectors)
        {
            Selectors.Add($"querySelector {selectors}");
            return Descendants(root).FirstOrDefault(element => Match(element, selectors));
        }

        public IReadOnlyList<Element> QuerySelectorAll(Node root, string selectors)
        {
            Selectors.Add($"querySelectorAll {selectors}");
            return Descendants(root).Where(element => Match(element, selectors)).ToList();
        }

        private static bool Match(Element element, string selectors) =>
            selectors == "body" ? element.LocalName == "body" : throw new DomException("SyntaxError", "Not a selector this host knows.");

        private static IEnumerable<Element> Descendants(Node node)
        {
            for (var child = node.FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is Element element)
                {
                    yield return element;
                }

                foreach (var descendant in Descendants(child))
                {
                    yield return descendant;
                }
            }
        }

        /// <summary>
        /// Markup becomes one text node with the markup as its data (prefixed "declarative " when declarative shadow roots
        /// are allowed); serialization names the node.
        /// </summary>
        public DocumentFragment ParseFragment(string markup, Element context, bool allowDeclarativeShadowRoots)
        {
            var fragment = context.NodeDocument.CreateDocumentFragment();
            fragment.AppendChild(context.NodeDocument.CreateTextNode((allowDeclarativeShadowRoots ? "declarative " : string.Empty) + markup));
            return fragment;
        }

        /// <summary>A new document with the markup as the text of its one element.</summary>
        public Document ParseHtmlUnsafe(string html)
        {
            var document = new Document(ManagedWebEngine.Primitives.Url.TryParse("about:blank", null, out var url) ? url! : throw new InvalidOperationException());
            document.AppendChild(document.CreateElement("html")).AppendChild(document.CreateTextNode(html));
            return document;
        }

        public string SerializeNode(Node node, bool includeNode) => (includeNode ? "outer " : "inner ") + node.NodeName;

        public string GetHtml(Node node, bool serializableShadowRoots, IReadOnlyCollection<ShadowRoot> shadowRoots) =>
            $"html {node.NodeName} {serializableShadowRoots} {shadowRoots.Count}";

        /// <summary>Only the property color is known; every value of it is valid.</summary>
        public IReadOnlyList<StyleDeclaration> ParseStyleDeclarations(string text) =>
            text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => part.Split(':', 2, StringSplitOptions.TrimEntries))
                .Where(pair => pair is ["color", { Length: > 0 }])
                .Select(pair => new StyleDeclaration(pair[0], pair[1], false))
                .ToList();

        // Relative and absolute URLs only: a bare specifier does not resolve (there is no import map here).
        public string? ResolveModule(string specifier, string referrerUrl) =>
            specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal)
            || specifier.StartsWith('/') || Uri.IsWellFormedUriString(specifier, UriKind.Absolute)
                ? new Uri(new Uri(referrerUrl), specifier).AbsoluteUri
                : null;

        public ScriptSource? LoadModule(string url)
        {
            Loaded.Add(url);
            return Modules.TryGetValue(url, out var text) ? new ScriptSource(text, url, BaseUrl: BaseUrls.GetValueOrDefault(url)) : null;
        }

        // The window and layout members (#1173): fixed values, and what the realm asked for is recorded in Window.

        public List<string> Window { get; } = [];

        public List<ScriptCallback> AnimationFrames { get; } = [];

        public IReadOnlyDictionary<string, string> GetComputedStyle(Element element, string? pseudoElement) =>
            new Dictionary<string, string> { ["color"] = "rgb(0, 128, 0)", ["display"] = "block" };

        /// <summary>The document of a DOM realm; this host's hit test finds its body at every point.</summary>
        public Document? Document { get; set; }

        public Element? ElementFromPoint(double x, double y)
        {
            Window.Add($"point {x} {y}");
            return Document?.Body;
        }

        /// <summary>The elements whose innerText or outerText scripts read (#1403).</summary>
        public List<Element> InnerTextReads { get; } = [];

        /// <summary>The rendered text of an element with a data-rendered attribute is its value; others give their text content.</summary>
        public string GetInnerText(Element element)
        {
            InnerTextReads.Add(element);
            return element.GetAttribute("data-rendered") ?? element.TextContent ?? string.Empty;
        }

        public ElementLayout? GetElementLayout(Element element) => element.HasAttribute("data-nobox") ? null :
            new([new Primitives.Rect(10, 20, 100, 50)], null, new Primitives.Rect(10, 20, 100, 50), new Primitives.Rect(1, 1, 98, 48), 0, 0, 98, 48);

        public void ScrollElement(Element element, double left, double top, ScriptScrollBehavior behavior, bool relative) =>
            Window.Add($"scrollElement {left} {top}" + Behavior(behavior));

        public void ScrollIntoView(Element element, bool alignToTop, ScriptScrollBehavior behavior) =>
            Window.Add($"scrollIntoView {alignToTop}" + Behavior(behavior));

        public ScriptViewport GetViewport() => new(800, 600, 2, 0, 30);

        public void ScrollViewport(double x, double y, ScriptScrollBehavior behavior, bool relative) =>
            Window.Add($"scrollViewport {x} {y}" + Behavior(behavior));

        // The call's behavior when it is not auto (#1292), so the older expectations keep their text.
        private static string Behavior(ScriptScrollBehavior behavior) => behavior == ScriptScrollBehavior.Auto ? "" : " " + behavior.ToString().ToLowerInvariant();

        public int RequestAnimationFrame(ScriptCallback callback)
        {
            AnimationFrames.Add(callback);
            return AnimationFrames.Count;
        }

        public void CancelAnimationFrame(int id) => Window.Add($"cancelAnimationFrame {id}");

        /// <summary>The observer callbacks and idle callbacks the realm handed over (#1245), by id.</summary>
        public Dictionary<int, ScriptCallback> Observers { get; } = [];

        public int CreateIntersectionObserver(ScriptIntersectionOptions options, ScriptCallback callback)
        {
            Observers[Observers.Count + 1] = callback;
            Window.Add($"io {options.Root?.NodeName ?? "null"} {string.Join(",", options.RootMargin.Select(m => m.Value + (m.Percent ? "%" : "px")))} {string.Join(",", options.Thresholds)}");
            return Observers.Count;
        }

        public void ObserveIntersection(int observer, Element target) => Window.Add($"io observe {observer} {target.Id}");

        public IReadOnlyList<ScriptIntersectionEntry> TakeIntersectionRecords(int observer) => [];

        public int CreateResizeObserver(ScriptCallback callback)
        {
            Observers[Observers.Count + 1] = callback;
            return Observers.Count;
        }

        public void ObserveResize(int observer, Element target, ScriptResizeBox box) => Window.Add($"ro observe {observer} {target.Id} {box}");

        public int RequestIdleCallback(ScriptCallback callback, double timeoutMilliseconds)
        {
            Observers[Observers.Count + 1] = callback;
            Window.Add($"idle {timeoutMilliseconds}");
            return Observers.Count;
        }

        public bool MatchMedia(string query) => query == "(min-width: 600px)";

        public string ImageCurrentSrc(Element img) => "https://example.test/chosen/" + img.GetAttribute("id") + ".png";

        // The form members (#1315): recorded in Window; the entry list is what the test puts in FormEntries.

        public IReadOnlyList<ScriptFormEntry> FormEntries { get; set; } = [];

        public void SubmitForm(Element form, Element? submitter, bool requested) =>
            Window.Add($"submit {form.Id} {submitter?.Id ?? "null"} {requested}");

        public void ResetForm(Element form) => Window.Add($"reset {form.Id}");

        public IReadOnlyList<ScriptFormEntry> FormEntryList(Element form, Element? submitter)
        {
            Window.Add($"entries {form.Id} {submitter?.Id ?? "null"}");
            return FormEntries;
        }

        public void ReportValidity(Element control, string message) => Window.Add($"reportValidity {control.Id} {message}");

        public string DocumentUrl { get; set; } = "https://example.test/dir/page.html?q=1#top";

        public void Navigate(string url, bool replace) => Window.Add($"navigate {url} {replace}");

        public void Reload() => Window.Add("reload");

        public void PushHistory(string url, string? state, bool replace)
        {
            Window.Add($"pushHistory {url} {state ?? "null"} {replace}");
            DocumentUrl = url;
            HistoryState = state;
        }

        public void TraverseHistory(int delta) => Window.Add($"traverse {delta}");

        public int HistoryLength => 3;

        public ScriptNavigator Navigator { get; set; } = new("ManagedWebEngine/0.1 (Linux; x86_64)", "5.0 (Linux)", "Linux x86_64", null, ["en-US", "en"]);

        public string? HistoryState { get; private set; }

        /// <summary>The requests the realm sent: each with its outcome, which the test sets before it runs the completion.</summary>
        public List<(ScriptRequest Request, TaskCompletionSource<ScriptResponse> Outcome, ScriptCallback Completion, CancellationToken Abort)> Requests { get; } = [];

        public Task<ScriptResponse> Fetch(ScriptRequest request, ScriptCallback completion, CancellationToken abort)
        {
            var outcome = new TaskCompletionSource<ScriptResponse>();
            Requests.Add((request, outcome, completion, abort));
            return outcome.Task;
        }

        public List<(string Url, IReadOnlyList<string> Protocols, ScriptCallback OnEvent, RecordedWebSocket Socket)> WebSockets { get; } = [];

        public List<(string Name, ScriptCallback OnMessage, RecordedChannel Channel)> Channels { get; } = [];

        public IScriptBroadcastChannel OpenBroadcastChannel(string name, ScriptCallback onMessage)
        {
            var channel = new RecordedChannel();
            Channels.Add((name, onMessage, channel));
            return channel;
        }

        public List<(ScriptRequest Request, ScriptCallback OnEvent, RecordedStream Stream)> Streams { get; } = [];

        public IScriptStream FetchStream(ScriptRequest request, ScriptCallback onEvent)
        {
            var stream = new RecordedStream();
            Streams.Add((request, onEvent, stream));
            return stream;
        }

        public IScriptWebSocket OpenWebSocket(string url, IReadOnlyList<string> protocols, ScriptCallback onEvent)
        {
            var socket = new RecordedWebSocket();
            WebSockets.Add((url, protocols, onEvent, socket));
            return socket;
        }
    }

    internal sealed class RecordedChannel : IScriptBroadcastChannel
    {
        public List<StructuredData> Posted { get; } = [];

        public bool Closed { get; private set; }

        public void PostMessage(StructuredData data) => Posted.Add(data);

        public void Close() => Closed = true;
    }

    internal sealed class RecordedStream : IScriptStream
    {
        public bool Closed { get; private set; }

        public void Close() => Closed = true;
    }

    internal sealed class RecordedWebSocket : IScriptWebSocket
    {
        public List<string> Calls { get; } = [];

        public void Send(bool text, byte[] data) => Calls.Add($"send {(text ? "text" : "binary")} {Convert.ToHexString(data)}");

        public void Close(int? code, string reason) => Calls.Add($"close {code?.ToString() ?? "none"} {reason}");
    }
}

public sealed class JintScriptEngineContract : ScriptEngineContract
{
    protected override IScriptEngine CreateEngine() => new ManagedWebEngine.Script.Jint.JintScriptEngine();
}

/// <summary>The evaluation of a task that must have completed already (the realm settles it synchronously or in a callback).</summary>
internal static class ScriptEvaluationTasks
{
    public static ScriptEvaluation Settled(this Task<ScriptEvaluation> task)
    {
        Assert.True(task.IsCompleted, "The evaluation has not settled.");
        return task.GetAwaiter().GetResult();
    }
}
