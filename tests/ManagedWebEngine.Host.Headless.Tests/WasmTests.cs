using System.Net;
using System.Net.Sockets;
using System.Text;
using ManagedWebEngine.Host;
using ManagedWebEngine.Script;
using ManagedWebEngine.Wasm.Text;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The WebAssembly JS API through the whole engine (#1253): pages and a worker load a module (written as text and encoded
/// with ManagedWebEngine.Wasm.Text) from a local HTTP server and report what they saw on the console.
/// </summary>
public sealed class WasmTests
{
    private const string Module = """
        (module
          (import "env" "add" (func $add (param i32 i32) (result i32)))
          (memory (export "memory") 1 4)
          (func (export "addTwice") (param i32 i32) (result i32)
            (call $add (call $add (local.get 0) (local.get 1)) (local.get 1)))
          (func (export "store") (param i32 i32) (i32.store8 (local.get 0) (local.get 1)))
          (func (export "load") (param i32) (result i32) (i32.load8_u (local.get 0)))
          (func (export "next") (param i64) (result i64) (i64.add (local.get 0) (i64.const 1)))
          (func (export "trap") unreachable)
          (func (export "spin") (loop $again (br $again))))
        """;

    private static readonly byte[] ModuleBytes = WatParser.ParseToBinary(Module);

    // Exception handling (#1255): a tag, an export that throws it, and one that catches it around a JavaScript import.
    private const string ThrowingModule = """
        (module
          (import "env" "boom" (func $boom))
          (tag $e (export "e") (param i32))
          (func (export "throwIt") (param i32) (throw $e (local.get 0)))
          (func (export "catchIt") (result i32)
            (block $caught (result i32)
              (try_table (catch $e $caught) (call $boom))
              (i32.const -1))))
        """;

    private const string Load = "const response = await fetch('/module.wasm');\nconst bytes = await response.arrayBuffer();\n" +
        "const imports = { env: { add: (a, b) => a + b } };\n";

    [Fact]
    public async Task A_page_instantiates_with_imports_calls_exports_reads_and_grows_memory_and_a_trap_is_a_runtime_error()
    {
        var console = await RunPage("""
            const { module, instance } = await WebAssembly.instantiate(bytes, imports);
            const e = instance.exports;
            const results = [module instanceof WebAssembly.Module, e.addTwice(2, 3), e.addTwice.length];
            e.store(7, 42);
            const old = e.memory.buffer;
            results.push(new Uint8Array(old)[7]);
            new Uint8Array(old)[8] = 99;
            results.push(e.load(8));
            results.push(e.memory.grow(1), old.byteLength, e.memory.buffer.byteLength, new Uint8Array(e.memory.buffer)[7]);
            results.push(e.next(41n) === 42n, Object.isFrozen(e));
            try { e.next(1); } catch (error) { results.push(error.constructor.name); }
            try { new WebAssembly.Instance(module, { env: { add: 1 } }); } catch (error) { results.push(error instanceof WebAssembly.LinkError); }
            const unchanged = e.memory.buffer;
            results.push(e.memory.grow(0), unchanged.byteLength, e.memory.buffer !== unchanged, e.memory.buffer.byteLength);
            console.log('wasm result ' + results.join(','));
            setTimeout(() => e.trap(), 0);
            """, until: text => text.Contains("RuntimeError", StringComparison.Ordinal));

        Assert.Contains("wasm result true,8,2,42,99,1,0,131072,42,true,true,TypeError,true,2,0,true,131072", console);
        var trap = Assert.Single(console, line => line.Contains("RuntimeError", StringComparison.Ordinal));
        Assert.Contains("Uncaught RuntimeError: unreachable", trap, StringComparison.Ordinal);
        Assert.Contains("\n", trap, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstantiateStreaming_compiles_a_response_and_refuses_a_wrong_mime_type()
    {
        var console = await RunPage("""
            const { instance } = await WebAssembly.instantiateStreaming(fetch('/module.wasm'), imports);
            let refused = 'no';
            try { await WebAssembly.compileStreaming(fetch('/module.bin')); } catch (error) { refused = error.constructor.name; }
            console.log('wasm result ' + instance.exports.addTwice(1, 1) + ',' + refused);
            """);

        Assert.Contains("wasm result 3,TypeError", console);
    }

    [Fact]
    public async Task A_module_posted_to_a_worker_runs_there()
    {
        var console = await RunPage("""
            const module = await WebAssembly.compile(bytes);
            const worker = new Worker('/worker.js');
            worker.onmessage = event => console.log('wasm result ' + event.data);
            worker.postMessage(module);
            """);

        Assert.Contains("wasm result worker 21", console);
    }

    [Fact]
    public async Task A_csp_without_wasm_unsafe_eval_blocks_compilation()
    {
        var console = await RunPage("""
            let outcome;
            try { await WebAssembly.compile(bytes); outcome = 'compiled'; } catch (error) { outcome = error.constructor.name; }
            let sync;
            try { new WebAssembly.Module(bytes); sync = 'compiled'; } catch (error) { sync = error.constructor.name; }
            console.log('wasm result ' + outcome + ',' + sync + ',' + WebAssembly.validate(bytes));
            """, csp: "script-src 'self' 'unsafe-inline'");

        Assert.Contains("wasm result CompileError,CompileError,true", console);
        Assert.Contains(console, line => line.Contains("'wasm-unsafe-eval'", StringComparison.Ordinal));

        var allowed = await RunPage("""
            const module = await WebAssembly.compile(bytes);
            console.log('wasm result ' + (module instanceof WebAssembly.Module));
            """, csp: "script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'");

        Assert.Contains("wasm result true", allowed);
    }

    [Fact]
    public async Task The_time_limit_stops_an_endless_loop()
    {
        var console = await RunPage("""
            const { instance } = await WebAssembly.instantiate(bytes, imports);
            setTimeout(() => {
              setTimeout(() => console.log('wasm result still running'), 0);
              instance.exports.spin();
            }, 0);
            """, until: text => text.StartsWith("wasm result", StringComparison.Ordinal),
            // The default of a WebAssembly call is 30 s (#1258); the test's own wait is 30 s.
            limits: ScriptLimits.Default with { WasmCallTimeout = TimeSpan.FromSeconds(5) });

        Assert.Contains(console, line => line.Contains("WebAssembly code ran longer than the time limit", StringComparison.Ordinal));
        Assert.Contains("wasm result still running", console);
    }

    [Fact]
    public async Task Exceptions_pass_between_javascript_and_webassembly_by_their_tag()
    {
        var console = await RunPage("""
            let mode = 'wasm';
            const { instance } = await WebAssembly.instantiate(bytes, { env: { boom: () => {
              if (mode === 'wasm') throw new WebAssembly.Exception(instance.exports.e, [7]);
              throw new RangeError('from JavaScript');
            } } });
            const e = instance.exports;
            const results = [e.e instanceof WebAssembly.Tag];
            try { e.throwIt(5); } catch (x) { results.push(x instanceof WebAssembly.Exception, x.is(e.e), x.getArg(e.e, 0)); }
            results.push(e.catchIt());
            mode = 'js';
            try { e.catchIt(); } catch (x) { results.push(x instanceof RangeError ? x.message : 'other'); }
            const own = new WebAssembly.Tag({ parameters: ['i32'] });
            const thrown = new WebAssembly.Exception(own, [3]);
            results.push(thrown.is(own), thrown.is(e.e));
            console.log('wasm result ' + results.join(','));
            """, module: WatParser.ParseToBinary(ThrowingModule));

        Assert.Contains("wasm result true,true,true,5,7,from JavaScript,true,false", console);
    }

    /// <summary>
    /// Loads a page whose async script runs <paramref name="body"/> after fetching the module, and returns the console lines
    /// until one that <paramref name="until"/> accepts (by default the first "wasm result" line) or an uncaught error.
    /// </summary>
    private static async Task<List<string>> RunPage(string body, Func<string, bool>? until = null, string? csp = null,
        byte[]? module = null, ScriptLimits? limits = null)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var page = $$"""
            <!DOCTYPE html><html><head>{{(csp is null ? "" : $"<meta http-equiv=\"Content-Security-Policy\" content=\"{csp}\">")}}</head><body>
            <script>
            (async () => {
            {{Load}}{{body}}
            })().catch(error => console.log('wasm failed ' + error));
            </script></body></html>
            """;
        var worker = """
            onmessage = async event => {
              const instance = await WebAssembly.instantiate(event.data, { env: { add: (a, b) => a * b } });
              postMessage('worker ' + instance.exports.addTwice(3, 7) / 7);
            };
            """;
        await using var server = new Server(new()
        {
            ["/index.html"] = ("text/html; charset=utf-8", Encoding.UTF8.GetBytes(page)),
            ["/worker.js"] = ("text/javascript", Encoding.UTF8.GetBytes(worker)),
            ["/module.wasm"] = ("application/wasm", module ?? ModuleBytes),
            ["/module.bin"] = ("application/octet-stream", ModuleBytes),
        });
        until ??= text => text.StartsWith("wasm result", StringComparison.Ordinal);

        await using var connection = HeadlessEngine.Start(scriptLimits: limits);
        var id = new PageId(1);
        await connection.SendAsync(new CreatePage(id, 320, 200, 1), cancellationToken);
        await connection.SendAsync(new Navigate(id, new NavigationId(1), server.Url("/index.html")), cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var console = new List<string>();
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            switch (message)
            {
                case ConsoleMessage { Text: var text }:
                    console.Add(text);
                    if (until(text) || text.StartsWith("wasm failed", StringComparison.Ordinal))
                    {
                        return console;
                    }

                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(id, frame.FrameId), cancellationToken);
                    break;
            }
        }

        return console;
    }

    /// <summary>An in-process HTTP server on a free loopback port that serves fixed files with their content types.</summary>
    private sealed class Server : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Dictionary<string, (string ContentType, byte[] Body)> _files;
        private readonly Task _loop;
        private readonly int _port;

        public Server(Dictionary<string, (string ContentType, byte[] Body)> files)
        {
            _files = files;
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public string Url(string path) => $"http://127.0.0.1:{_port}{path}";

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            _listener.Close();
            try
            {
                await _loop;
            }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
            {
            }
        }

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                try
                {
                    if (_files.TryGetValue(context.Request.Url!.AbsolutePath, out var file))
                    {
                        context.Response.ContentType = file.ContentType;
                        context.Response.ContentLength64 = file.Body.Length;
                        await context.Response.OutputStream.WriteAsync(file.Body);
                    }
                    else
                    {
                        context.Response.StatusCode = 404;
                    }

                    context.Response.Close();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or IOException)
                {
                }
            }
        }
    }
}
