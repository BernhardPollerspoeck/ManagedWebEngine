using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// structuredClone and BroadcastChannel (#1247) on real pages of a local server: the clone of the realm's structured clone
/// with transfer, and channel messages between two pages and a worker of one engine, never to another origin (127.0.0.1 and
/// localhost are two origins on the same server) or back to the sender.
/// </summary>
public sealed class BroadcastChannelTests
{
    [Fact]
    public async Task Structured_clone_copies_the_codecs_types_refuses_functions_and_nodes_and_transfers_buffers_and_ports()
    {
        const string script = """
            const src = { a: 1, d: new Date(5), m: new Map([[1, 'x']]), s: new Set([2]), r: /x/g, nested: { arr: [1, 2] }, big: 10n, u8: new Uint8Array([1, 2, 3]) };
            src.self = src;
            const c = structuredClone(src);
            console.log([c !== src, c.self === c, c.d.getTime(), c.m.get(1), c.s.has(2), c.r.source + c.r.flags, c.nested.arr.join(), c.big === 10n, c.u8[2], c.u8 !== src.u8].join(' '));
            try { structuredClone(() => 1); } catch (e) { console.log('function ' + e.name + ' ' + (e instanceof DOMException)); }
            try { structuredClone(document.body); } catch (e) { console.log('node ' + e.name); }
            try { structuredClone(); } catch (e) { console.log('none ' + e.name); }
            const buffer = new ArrayBuffer(8);
            const moved = structuredClone(buffer, { transfer: [buffer] });
            console.log('buffer ' + buffer.byteLength + ' ' + moved.byteLength);
            const { port1, port2 } = new MessageChannel();
            const port = structuredClone(port1, { transfer: [port1] });
            console.log('port ' + (port instanceof MessagePort) + ' ' + (port !== port1));
            port1.postMessage('lost');
            port2.onmessage = (e) => { console.log('received ' + e.data); console.log('done'); };
            port.postMessage('through the clone');
            """;
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK",
            "<!DOCTYPE html><body><script>" + script + "</script>", ("Content-Type", "text/html; charset=utf-8")));
        await using var connection = InProcessEngine.Start(Services());
        var token = TestContext.Current.CancellationToken;
        var log = new List<string>();

        await connection.SendAsync(new CreatePage(new PageId(1), 400, 300, 1), token);
        await connection.SendAsync(new Navigate(new PageId(1), new NavigationId(1), server.Url("/")), token);
        await ReadUntil(connection, log, m => m.Text == "done", token);

        Assert.Equal([
            "1: true true 5 x true xg 1,2 true 3 true",
            "1: function DataCloneError true",
            "1: node DataCloneError",
            "1: none TypeError",
            "1: buffer 0 8",
            "1: port true true",
            "1: received through the clone",
        ], log);
    }

    [Fact]
    public async Task Broadcast_channel_messages_reach_the_other_pages_and_workers_of_the_origin_only()
    {
        var pages = new Dictionary<string, string>
        {
            ["/a"] = """
                <!DOCTYPE html><script>
                const bc = new BroadcastChannel('auth');
                bc.onmessage = (e) => console.log('a got ' + JSON.stringify(e.data) + ' ' + (e.origin === location.origin) + ' ' + (e instanceof MessageEvent));
                const worker = new Worker('/worker.js');
                worker.onmessage = (e) => { console.log(e.data); console.log('ready'); };
                </script>
                """,
            ["/worker.js"] = """
                const bc = new BroadcastChannel('auth');
                bc.onmessage = (e) => { if (e.data.type === 'logout') bc.postMessage({ from: 'worker', seen: e.data.type }); };
                postMessage('worker joined ' + typeof structuredClone);
                """,
            ["/c"] = """
                <!DOCTYPE html><script>
                const bc = new BroadcastChannel('auth');
                bc.onmessage = (e) => console.log('c got ' + JSON.stringify(e.data));
                console.log('ready');
                </script>
                """,
            ["/b"] = """
                <!DOCTYPE html><script>
                const bc = new BroadcastChannel('auth');
                const other = new BroadcastChannel('other');
                other.onmessage = (e) => console.log('other got ' + JSON.stringify(e.data));
                const second = new BroadcastChannel('auth');
                second.onmessage = (e) => console.log('b second got ' + e.data.type);
                bc.onmessage = (e) => console.log('b got ' + JSON.stringify(e.data));
                bc.postMessage({ type: 'logout', when: new Date(0), list: [1, 2] });
                try { bc.postMessage(() => 1); } catch (e) { console.log('b ' + e.name); }
                const closed = new BroadcastChannel('auth');
                closed.onmessage = () => console.log('closed channel got a message');
                closed.close();
                try { closed.postMessage(1); } catch (e) { console.log('b closed ' + e.name); }
                console.log(bc.name + ' ' + String(bc));
                console.log('ready');
                </script>
                """,
        };
        await using var server = LocalHttpServer.Respond(request => LocalHttpServer.Response("HTTP/1.1 200 OK", pages[request.Target],
            ("Content-Type", request.Target.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript" : "text/html; charset=utf-8")));
        await using var connection = InProcessEngine.Start(Services());
        var token = TestContext.Current.CancellationToken;
        var log = new List<string>();

        await Open(connection, 1, server.Url("/a"), log, token);
        await Open(connection, 2, $"http://localhost:{server.Port}/c", log, token);
        await Open(connection, 3, server.Url("/b"), log, token);
        const string fromWorker = """{"from":"worker","seen":"logout"}""";
        const string aGotLogout = "1: a got {\"type\":\"logout\",\"when\":\"1970-01-01T00:00:00.000Z\",\"list\":[1,2]} true true";
        // Every delivery is a task of its own on the receiving thread: the worker may answer before b's second channel got the
        // logout, so the test reads on until every message it checks for has arrived.
        await ReadUntil(connection, log, _ => log.Contains("1: a got " + fromWorker + " true true") && log.Contains("3: b got " + fromWorker)
            && log.Contains(aGotLogout) && log.Contains("3: b second got logout"), token);

        Assert.Equal(["1: worker joined function", "1: ready", "2: ready"], log.Take(3));
        Assert.Equal(["3: b DataCloneError", "3: b closed InvalidStateError", "3: auth [object BroadcastChannel]", "3: ready"],
            log.Where(line => line.StartsWith("3: b ", StringComparison.Ordinal) && !line.Contains("got") || line.StartsWith("3: auth") || line == "3: ready"));
        Assert.Contains(aGotLogout, log);
        Assert.Contains("3: b second got logout", log);
        Assert.DoesNotContain(log, line => line.StartsWith("2: c got", StringComparison.Ordinal));
        Assert.DoesNotContain(log, line => line.Contains("other got") || line.Contains("closed channel got"));
        Assert.DoesNotContain(log, line => line.StartsWith("3: b got {\"type\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_relay_passes_messages_out_and_in_and_drops_bytes_another_process_made_up()
    {
        // #1487: the BroadcastChannels of the other renderer processes, as the process manager's renderers have them.
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", """
            <!DOCTYPE html><script>
            const bc = new BroadcastChannel('news');
            bc.onmessage = (e) => console.log('got ' + JSON.stringify(e.data));
            console.log('ready');
            bc.postMessage({ text: 'out', list: [1, 2] });
            </script>
            """, ("Content-Type", "text/html; charset=utf-8")));
        var posted = new TaskCompletionSource<(string Origin, string Name, byte[] Data)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var relay = new BroadcastRelay((origin, name, data) => posted.TrySetResult((origin, name, data)));
        await using var connection = InProcessEngine.Start(Services() with { BroadcastRelay = relay });
        var token = TestContext.Current.CancellationToken;
        var log = new List<string>();
        await Open(connection, 1, server.Url("/"), log, token);

        var (origin, name, bytes) = await posted.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
        Assert.Equal((server.Url("/").TrimEnd('/'), "news"), (origin, name));

        // Bytes another renderer made up are dropped: a count beyond the bytes, a reference to nothing, cut bytes, a string's
        // invalid and negative length prefix, a typed array of an unknown type, one beyond its buffer and a nesting deeper
        // than the stack; so is a message of another origin.
        var deep = new List<byte>();
        for (var i = 0; i < 200_000; i++)
        {
            deep.AddRange([8, 1, 0, 0, 0, 0]);
        }

        deep.Add(0);
        byte[] TypedArray(string type, long offset, long length) =>
        [
            15, (byte)type.Length, .. System.Text.Encoding.ASCII.GetBytes(type), 14, 4, 0, 0, 0, 1, 2, 3, 4,
            .. BitConverter.GetBytes(offset), .. BitConverter.GetBytes(length),
        ];
        foreach (var madeUp in (byte[][])[[8, 255, 255, 255, 127], [7, 5, 0, 0, 0], bytes[..^1], [5, 0x80, 0x80, 0x80, 0x80, 0x80],
            [5, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F], TypedArray("Foo", 0, 1), TypedArray("Int32Array", 0, 2), TypedArray("Int16Array", 1, 1), [.. deep]])
        {
            relay.Deliver(origin, name, madeUp);
        }

        relay.Deliver("http://other.test", name, bytes);
        relay.Deliver(origin, name, bytes);
        await ReadUntil(connection, log, m => m.Text.StartsWith("got", StringComparison.Ordinal), token);

        Assert.Equal(["1: ready", "1: got {\"text\":\"out\",\"list\":[1,2]}"], log);
    }

    private static EngineServices Services() => Fakes.Services() with
    {
        Http = new HttpClientTransport(),
        Html = new AngleSharpHtmlParser(),
        Script = new JintScriptEngine(),
    };

    private static async Task Open(IEngineConnection connection, int page, string url, List<string> log, CancellationToken token)
    {
        await connection.SendAsync(new CreatePage(new PageId(page), 400, 300, 1), token);
        await connection.SendAsync(new Navigate(new PageId(page), new NavigationId(page), url), token);
        await ReadUntil(connection, log, m => m.Page.Value == page && m.Text == "ready", token);
    }

    /// <summary>Collects the console lines of every page as "page: text" until <paramref name="stop"/> matches one (not collected if "done").</summary>
    internal static async Task ReadUntil(IEngineConnection connection, List<string> log, Func<ConsoleMessage, bool> stop,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.IsNotType<EngineFault>(message);
            switch (message)
            {
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(frame.Page, frame.FrameId), token);
                    break;
                case ConsoleMessage console:
                    if (console.Text != "done")
                    {
                        log.Add($"{console.Page.Value}: {console.Text}");
                    }

                    if (stop(console))
                    {
                        return;
                    }

                    break;
            }
        }

        throw new TimeoutException("The page did not log what the test waits for.");
    }
}
