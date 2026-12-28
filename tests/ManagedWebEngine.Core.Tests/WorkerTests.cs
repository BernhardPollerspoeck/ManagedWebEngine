using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.Cache;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Dedicated workers, postMessage and MessageChannel (#1197) on a real page with Jint and the real HTTP transport against a
/// local server: the page's script and the worker scripts come from the server; the console lines of the page and of its
/// workers are collected until "done". The tests that are theories run on Jint and on the own engine (Script.IL, #1493).
/// </summary>
public sealed class WorkerTests
{
    private static readonly PageId Page = new(1);

    private static Task<List<string>> RunAsync(string pageScript, params (string Path, string Script)[] workers) =>
        RunOnAsync("jint", pageScript, workers);

    /// <summary>The page on the script engine <paramref name="engine"/>: jint or il.</summary>
    private static async Task<List<string>> RunOnAsync(string engine, string pageScript, params (string Path, string Script)[] workers)
    {
        var scripts = workers.ToDictionary(w => w.Path, w => w.Script);
        await using var server = new LocalHttpServer(async (request, socket) =>
        {
            var response = request.Target switch
            {
                "/page" => LocalHttpServer.Response("HTTP/1.1 200 OK",
                    "<!DOCTYPE html><body><p id=out>0</p><script>function log(...a) { console.log(a.join(' ')); }\n" + pageScript + "</script>",
                    ("Content-Type", "text/html; charset=utf-8")),
                var path when path.StartsWith("/data", StringComparison.Ordinal) => LocalHttpServer.Response("HTTP/1.1 200 OK",
                    "data" + path[5..], ("Content-Type", "text/plain")),
                var path when scripts.TryGetValue(path, out var script) => LocalHttpServer.Response("HTTP/1.1 200 OK", script,
                    ("Content-Type", "text/javascript")),
                _ => LocalHttpServer.Response("HTTP/1.1 404 Not Found", "", ("Content-Type", "text/plain")),
            };
            await socket.SendAsync(response);
        });
        var services = Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            HttpCache = new MemoryHttpCache(),
            Html = new AngleSharpHtmlParser(),
            Script = engine == "il" ? new ILScriptEngine() : new JintScriptEngine(),
        };
        await using var connection = InProcessEngine.Start(services);
        var token = TestContext.Current.CancellationToken;
        await connection.SendAsync(new CreatePage(Page, 400, 300, 1), token);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), server.Url("/page")), token);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var lines = new List<string>();
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.IsNotType<EngineFault>(message);
            switch (message)
            {
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(Page, frame.FrameId), token);
                    break;
                case ConsoleMessage { Text: "done" }:
                    return lines;
                case ConsoleMessage console:
                    // A worker's line names the worker's script.
                    var source = Url.TryParse(console.Source, null, out var url) ? url!.Path : console.Source;
                    // The frames of an uncaught error's stack name the scripts by path, without the server's port.
                    var text = console.Text.Replace(server.Url("/"), "/", StringComparison.Ordinal);
                    lines.Add(source.EndsWith(".js", StringComparison.Ordinal) ? $"{text} [{source}]" : text);
                    break;
            }
        }

        throw new TimeoutException("The page did not log \"done\".");
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task An_echo_worker_answers_in_order_and_ping_pong_alternates(string engine)
    {
        var lines = await RunOnAsync(engine, """
            const w = new Worker('/echo.js', { name: 'echo' });
            let pongs = 0;
            w.onmessage = (e) => {
              log('page got', e.data, e instanceof MessageEvent);
              if (e.data.startsWith('pong') && ++pongs < 3) w.postMessage('ping ' + (pongs + 1));
              if (e.data === 'burst 3') { w.postMessage('ping 1'); }
              if (pongs === 3) log('done');
            };
            w.postMessage('burst 1'); w.postMessage('burst 2'); w.postMessage('burst 3');
            log('page script end');
            """, ("/echo.js", """
            console.log('worker', self.name, typeof window, typeof document, self === globalThis);
            onmessage = (e) => postMessage(e.data.replace('ping', 'pong'));
            """));

        Assert.Equal([
            "page script end",
            "worker echo undefined undefined true [/echo.js]",
            "page got burst 1 true", "page got burst 2 true", "page got burst 3 true",
            "page got pong 1 true", "page got pong 2 true", "page got pong 3 true",
        ], lines);
    }

    [Fact]
    public async Task A_readable_stream_transferred_to_a_worker_is_read_there_and_a_writable_stream_written_back()
    {
        // Transferable streams (#1430): the worker reads the page's stream through the page's transform stream and writes
        // into the page's writable stream.
        var lines = await RunAsync("""
            const w = new Worker('/streams.js');
            let i = 0;
            const readable = new ReadableStream({ pull(c) { if (i < 3) c.enqueue('chunk ' + ++i); else c.close(); } });
            const received = [];
            const writable = new WritableStream({ write(chunk) { received.push(chunk); }, close() { log('page got', received.join(', ')); log('done'); } });
            const transform = new TransformStream({ transform(chunk, c) { c.enqueue(chunk.toUpperCase()); } });
            const unsent = new ReadableStream();
            try { w.postMessage({ unsent, f() {} }, [unsent]); } catch (e) { log('failed', e.name, unsent.locked); }
            w.postMessage({ readable, writable, transform }, [readable, writable, transform]);
            log('locked', readable.locked, writable.locked, transform.readable.locked, transform.writable.locked);
            try { structuredClone(readable, { transfer: [readable] }); } catch (e) { log('again', e.name); }
            """, ("/streams.js", """
            onmessage = async (e) => {
              const { readable, writable, transform } = e.data;
              const seen = [];
              for await (const chunk of readable.pipeThrough(transform)) seen.push(chunk);
              console.log('worker read', seen.join(', '), readable instanceof ReadableStream, transform instanceof TransformStream, 'ports ' + e.ports.length);
              const writer = writable.getWriter();
              for (const chunk of seen) await writer.write(chunk);
              await writer.close();
            };
            """));

        Assert.Equal([
            "failed DataCloneError false",
            "locked true true true true",
            "again DataCloneError",
            "worker read CHUNK 1, CHUNK 2, CHUNK 3 true true ports 0 [/streams.js]",
            "page got CHUNK 1, CHUNK 2, CHUNK 3",
        ], lines);
    }

    [Fact]
    public async Task A_stream_transferred_with_a_message_port_leaves_the_port_in_the_event_ports()
    {
        // #1430: only the script's own MessagePorts are in event.ports, in either order of the transfer list; the port works.
        var lines = await RunAsync("""
            const w = new Worker('/ports.js');
            const stream = () => new ReadableStream({ start(c) { c.enqueue('chunk'); c.close(); } });
            let answers = 0;
            const toWorker = (order) => {
              const channel = new MessageChannel();
              const s = stream();
              channel.port1.onmessage = (e) => { log(order, e.data); if (++answers === 2) log('done'); };
              w.postMessage({ s, port: channel.port2 }, order === 'stream first' ? [s, channel.port2] : [channel.port2, s]);
            };
            try { postMessage({ s: stream() }, '*'); } catch (e) { log('not serializable', e.name); }
            const self = stream();
            const own = new MessageChannel();
            addEventListener('message', (e) => {
              log('window', e.ports.length, e.ports[0] instanceof MessagePort, e.data.s instanceof ReadableStream);
              e.ports[0].postMessage('via port');
            }, { once: true });
            own.port2.onmessage = (e) => {
              log('window port', e.data);
              toWorker('stream first');
              toWorker('port first');
            };
            postMessage({ s: self, port: own.port1 }, '*', [self, own.port1]);
            """, ("/ports.js", """
            onmessage = async (e) => {
              const reader = e.data.s.getReader();
              const { value } = await reader.read();
              e.ports[0].postMessage(e.ports.length + ' ' + (e.ports[0] === e.data.port) + ' ' + value);
            };
            """));

        Assert.Equal([
            "not serializable DataCloneError",
            "window 1 true true",
            "window port via port",
            "stream first 1 true chunk",
            "port first 1 true chunk",
        ], lines);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task Messages_clone_every_supported_type_transfer_buffers_and_ports_and_reject_nodes(string engine)
    {
        var lines = await RunOnAsync(engine, """
            const w = new Worker('/clone.js');
            const value = { n: 1.5, s: 'ä', b: true, nil: null, u: undefined, big: 10n, d: new Date(5), r: /a+/gi,
              m: new Map([[1, 'one']]), set: new Set([1, 2]), arr: [1, , 3], buf: new Uint8Array([1, 2, 3]).buffer, f64: new Float64Array([1.5]) };
            value.self = value;
            const buffer = new ArrayBuffer(8);
            const channel = new MessageChannel();
            channel.port1.onmessage = (e) => { log('via port', e.data); log('done'); };
            w.onmessage = (e) => {
              if (e.data.kind !== 'clone') { log('worker says', e.data.text); return; }
              const v = e.data.value;
              log('round trip', v !== value, v.self === v, v.n, v.s, v.b, String(v.nil), 'u' in v, String(v.big), v.d.getTime(), String(v.r),
                v.m.get(1), [...v.set].join('+'), v.arr.length, 1 in v.arr, [...new Uint8Array(v.buf)].join('+'), v.f64[0]);
              w.postMessage(buffer, [buffer]);
              log('sender byteLength', buffer.byteLength);
              try { w.postMessage(document.body); } catch (error) { log('node', error.name, error instanceof DOMException); }
              try { w.postMessage({ f() {} }); } catch (error) { log('function', error.name); }
              w.postMessage('port', [channel.port2]);
            };
            w.postMessage(value);
            """, ("/clone.js", """
            onmessage = (e) => {
              if (e.data instanceof ArrayBuffer) postMessage({ kind: 'text', text: 'got buffer ' + e.data.byteLength });
              else if (e.data === 'port') e.ports[0].postMessage('hello from the worker');
              else postMessage({ kind: 'clone', value: e.data });
            };
            """));

        Assert.Equal([
            "round trip true true 1.5 ä true null true 10 5 /a+/gi one 1+2 3 false 1+2+3 1.5",
            "sender byteLength 0",
            "node DataCloneError true",
            "function DataCloneError",
            "worker says got buffer 8",
            "via port hello from the worker",
        ], lines);
    }

    [Fact]
    public async Task An_uncaught_error_fires_an_error_event_at_the_worker_and_reaches_the_console_with_the_worker_url()
    {
        var lines = await RunAsync("""
            const w = new Worker('/throw.js');
            let errors = 0;
            w.onerror = (e) => {
              log('error event', e instanceof ErrorEvent, e.message, new URL(e.filename).pathname, e.lineno, e.cancelable);
              if (++errors === 1) w.postMessage('throw in the handler');
              else log('done');
            };
            """, ("/throw.js", "console.warn('about to throw');\nonmessage = () => { throw new TypeError('in handler'); };\nthrow new Error('boom');"));

        Assert.Equal([
            "about to throw [/throw.js]",
            "Uncaught Error: boom\n    at /throw.js:3:7 [/throw.js]",
            "error event true Uncaught Error: boom /throw.js 3 true",
            "Uncaught TypeError: in handler\n    at call (/throw.js:2:27) [/throw.js]",
            "error event true Uncaught TypeError: in handler /throw.js 2 true",
        ], lines);
    }

    [Fact]
    public async Task ReportError_in_a_worker_fires_a_cancelable_error_event_at_its_global_and_logs_unless_canceled()
    {
        var lines = await RunAsync("""
            const w = new Worker('/report.js');
            w.onerror = (e) => log('error event at the worker', e.message, new URL(e.filename).pathname, e.lineno);
            w.onmessage = () => setTimeout(() => log('done'), 50);
            """, ("/report.js", """
            addEventListener('error', (e) => console.log(e instanceof ErrorEvent, e.cancelable, e.message, new URL(e.filename).pathname, e.lineno, e.error.message));
            onerror = (message, filename, lineno, colno, error) => error.message === 'canceled';
            reportError(new Error('x'));
            reportError(new Error('canceled'));
            postMessage('end');
            """));

        Assert.Equal([
            "true true Uncaught Error: x /report.js 3 x [/report.js]",
            "Uncaught Error: x\n    at /report.js:3:13 [/report.js]",
            "true true Uncaught Error: canceled /report.js 4 canceled [/report.js]",
        ], lines.Where(line => line.EndsWith("[/report.js]", StringComparison.Ordinal)));
        Assert.Equal(["error event at the worker Uncaught Error: x /report.js 3"],
            lines.Where(line => !line.EndsWith("[/report.js]", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Errors_and_reportError_in_a_worker_of_the_own_engine_reach_its_global_the_worker_and_the_console()
    {
        // The own engine (#1493): the error events and reports of the two tests above; the console shows the frames (#1497),
        // where the error was made, without those of the engine's own messaging script.
        var lines = await RunOnAsync("il", """
            const w = new Worker('/throw.js');
            let errors = 0;
            let ended = false;
            const finish = () => { if (errors === 3 && ended) log('done'); };
            w.onerror = (e) => {
              log('error event', e instanceof ErrorEvent, e.message, new URL(e.filename).pathname, e.cancelable);
              if (++errors === 1) w.postMessage('throw');
              else if (errors === 2) w.postMessage('report');
              finish();
            };
            w.onmessage = () => { ended = true; finish(); };
            """, ("/throw.js", """
            onmessage = (e) => {
              if (e.data === 'throw') throw new TypeError('in handler');
              addEventListener('error', (event) => console.log('global', event instanceof ErrorEvent, event.cancelable, event.message));
              onerror = (message, filename, lineno, colno, error) => error.message === 'canceled';
              reportError(new Error('x'));
              reportError(new Error('canceled'));
              postMessage('end');
            };
            throw new Error('boom');
            """));

        Assert.Contains("Uncaught Error: boom\n    at /throw.js:9:7 [/throw.js]", lines);
        Assert.Contains("error event true Uncaught Error: boom /throw.js true", lines);
        Assert.Contains("Uncaught TypeError: in handler\n    at onmessage (/throw.js:2:33) [/throw.js]", lines);
        Assert.Contains("error event true Uncaught TypeError: in handler /throw.js true", lines);
        Assert.Contains("global true true Uncaught Error: x [/throw.js]", lines);
        Assert.Contains("Uncaught Error: x\n    at onmessage (/throw.js:5:15) [/throw.js]", lines);
        Assert.Contains("global true true Uncaught Error: canceled [/throw.js]", lines);
        Assert.Contains("error event true Uncaught Error: x /throw.js true", lines);
        Assert.DoesNotContain(lines, line => line.StartsWith("Uncaught Error: canceled", StringComparison.Ordinal));
        Assert.Equal(3, lines.Count(line => line.StartsWith("error event", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task ImportScripts_nests_and_module_workers_import(string engine)
    {
        var lines = await RunOnAsync(engine, """
            let answers = 0;
            const done = () => { if (++answers === 2) log('done'); };
            new Worker('/classic.js').onmessage = (e) => { log('classic', e.data); done(); };
            new Worker('/module.js', { type: 'module' }).onmessage = (e) => { log('module', e.data); done(); };
            """,
            ("/classic.js", "importScripts('a.js');\npostMessage(A + B + typeof importScripts);"),
            ("/a.js", "var A = 'a'; importScripts('/b.js');"),
            // BigInt compound assignments in imported scripts and modules go through the Jint workaround too (#1447).
            ("/b.js", "let n = 16n; n >>= 2n; var B = 'b' + n;"),
            ("/module.js", "import { value } from './lib.js';\npostMessage(value);"),
            ("/lib.js", "let v = 6n; v |= 1n; export const value = 'imported' + v;"));

        Assert.Equal(2, lines.Count);
        Assert.Contains("classic ab4function", lines);
        Assert.Contains("module imported7", lines);
    }

    [Fact]
    public async Task Functions_of_an_imported_script_of_the_own_engine_have_its_frames()
    {
        // The own engine (#1497): code importScripts loads is a script of its own in Error.prototype.stack, not the binding script.
        var lines = await RunOnAsync("il", """
            new Worker('/imports.js').onmessage = (e) => { log(e.data); log('done'); };
            """,
            ("/imports.js", "importScripts('/lib.js');\npostMessage(made().stack.split('\\n').slice(1, 3).map(l => l.trim().replace(location.origin, '')).join(' | '));"),
            ("/lib.js", "function made() {\n  return new Error('x');\n}"));

        Assert.Equal(["at made (/lib.js:2:10) | at /imports.js:2:13"], lines);
    }

    [Fact]
    public async Task Two_workers_fetch_while_the_page_renders()
    {
        var lines = await RunAsync("""
            let frames = 0;
            const tick = () => { document.getElementById('out').textContent = String(++frames); requestAnimationFrame(tick); };
            requestAnimationFrame(tick);
            const results = [];
            for (const name of ['a', 'b']) {
              new Worker('/fetcher.js', { name }).onmessage = (e) => {
                results.push(e.data);
                if (results.length === 2) { log(results.sort().join(' | ')); log('done'); }
              };
            }
            """, ("/fetcher.js", """
            Promise.all([1, 2, 3].map((i) => fetch('/data-' + self.name + i).then((r) => r.text())))
              .then((texts) => postMessage(self.name + ': ' + texts.join(',')));
            """));

        Assert.Equal(["a: data-a1,data-a2,data-a3 | b: data-b1,data-b2,data-b3"], lines);
    }

    [Fact]
    public async Task Terminate_stops_a_busy_loop_long_before_the_time_limit()
    {
        var limits = ScriptLimits.Default with { Timeout = TimeSpan.FromSeconds(30) };
        var cssParser = new AngleSharpCssParser();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (pagePort, workerPort) = ScriptMessagePort.CreatePair();
        var worker = new DedicatedWorker("https://example.test/busy.js", new ScriptWorkerOptions(false, string.Empty), pagePort, workerPort,
            created => new ScriptRunner(new JintScriptEngine(), new Document(Url.TryParse("https://example.test/busy.js", null, out var url) ? url! : throw new InvalidOperationException()), new AngleSharpHtmlParser(),
                cssParser, new AngleSharpStyleEngine(cssParser), limits,
                (_, text, _, _) =>
                {
                    // Logged by the script itself, right before it enters the loop.
                    if (text == "looping")
                    {
                        started.TrySetResult();
                    }
                },
                (_, _) => null, (_, _) => null,
                (_, _) => Task.FromException<ScriptResponse>(new InvalidOperationException("No network in this test.")),
                _ => Task.FromResult<ScriptSource?>(null), worker: created),
            _ => Task.FromResult<ScriptSource?>(new ScriptSource("console.log('looping'); while (true) {}", "https://example.test/busy.js")),
            _ => { }, _ => { });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(worker.Join(TimeSpan.Zero), "The worker's script ended on its own.");

        var clock = System.Diagnostics.Stopwatch.StartNew();
        worker.Terminate();

        Assert.True(worker.Join(TimeSpan.FromSeconds(5)), "The worker's thread still runs.");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
    }
}
