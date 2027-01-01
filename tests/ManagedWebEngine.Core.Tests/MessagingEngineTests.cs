using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// structuredClone, MessageChannel with a transferred port and a transferred ReadableStream (#1640), BroadcastChannel
/// between two pages and window.postMessage on a real page of a local server (#1493): the shared messaging JavaScript gives
/// the same results on Jint and on the own engine.
/// </summary>
public sealed class MessagingEngineTests
{
    private const string Script = """
        const log = (...a) => console.log(a.join(' '));
        const shared = { n: 1 };
        const buffer = new ArrayBuffer(4);
        const copy = structuredClone({ a: shared, b: shared, d: new Date(0), m: new Map([[1, 'x']]), buffer }, { transfer: [buffer] });
        log('clone', copy.a === copy.b, copy.a !== shared, copy.d.getTime(), copy.m.get(1), copy.buffer.byteLength, buffer.byteLength);
        try { structuredClone(() => 1); } catch (e) { log('function', e.name); }
        try { structuredClone(Symbol('s')); } catch (e) { log('symbol', e.name); }
        try { structuredClone(new ReadableStream()); } catch (e) { log('stream', e.name); }
        const steps = [];
        const finish = () => { if (steps.length === 4) { log(...steps.sort()); console.log('done'); } };
        const outer = new MessageChannel();
        const inner = new MessageChannel();
        outer.port2.onmessage = (e) => {
          log('port', e.data.text, e.ports.length, e.ports[0] instanceof MessagePort);
          e.ports[0].postMessage('through the transferred port');
        };
        inner.port1.onmessage = (e) => { steps.push('inner:' + e.data.split(' ').length); finish(); };
        outer.port1.postMessage({ text: 'hello' }, [inner.port2]);
        const stream = new ReadableStream({ start(c) { c.enqueue('chunk'); c.close(); } });
        const streams = new MessageChannel();
        streams.port2.onmessage = async (e) => {
          const { value } = await e.data.getReader().read();
          steps.push('stream:' + value + ':' + (e.data instanceof ReadableStream) + ':' + (e.data !== stream));
          finish();
        };
        streams.port1.postMessage(stream, [stream]);
        const a = new BroadcastChannel('room');
        const b = new BroadcastChannel('room');
        b.onmessage = (e) => { steps.push('broadcast:' + e.data.value + ':' + (e.origin === location.origin)); b.close(); finish(); };
        a.postMessage({ value: 7 });
        addEventListener('message', (e) => { steps.push('window:' + e.data + ':' + (e.origin === location.origin) + ':' + (e.source === window)); finish(); });
        postMessage('self', '*');
        log('types', typeof MessagePort, typeof BroadcastChannel, String(a));
        """;

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task Clone_ports_broadcast_channels_and_window_messages_work(string engine)
    {
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", "<!DOCTYPE html><script>" + Script + "</script>",
            ("Content-Type", "text/html; charset=utf-8")));
        await using var connection = InProcessEngine.Start(Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            Html = new AngleSharpHtmlParser(),
            Script = engine == "il" ? new ILScriptEngine() : new JintScriptEngine(),
        });
        var token = TestContext.Current.CancellationToken;
        await connection.SendAsync(new CreatePage(new PageId(1), 400, 300, 1), token);
        await connection.SendAsync(new Navigate(new PageId(1), new NavigationId(1), server.Url("/")), token);
        var log = new List<string>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.IsNotType<EngineFault>(message);
            if (message is FrameReady frame)
            {
                await connection.SendAsync(new FrameAck(frame.Page, frame.FrameId), token);
            }
            else if (message is ConsoleMessage { Text: "done" })
            {
                break;
            }
            else if (message is ConsoleMessage console)
            {
                log.Add(console.Text);
            }
        }

        Assert.Equal(
        [
            "clone true true 0 x 4 0",
            "function DataCloneError",
            "symbol DataCloneError",
            "stream DataCloneError",
            "types function function [object BroadcastChannel]",
            "port hello 1 true",
            "broadcast:7:true inner:4 stream:chunk:true:true window:self:true:true",
        ], log);
    }
}
