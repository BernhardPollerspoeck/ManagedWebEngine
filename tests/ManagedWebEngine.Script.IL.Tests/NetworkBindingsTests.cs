using System.Text;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// The network and data APIs of a realm with a document (#1492): the shared JavaScript of Script.Bindings on the own engine's
/// native operations: encoding, URL, Blob, FormData, the streams with compression, AbortController, fetch and DataTransfer.
/// </summary>
public sealed class NetworkBindingsTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public NetworkBindingsTests()
    {
        var url = Url.TryParse("https://example.test/dir/page.html", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions(url.Href, _host) { Document = new Document(url) });
    }

    private string Run(string script)
    {
        _host.Lines.Clear();
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        _host.RunEventLoop(_realm);
        return string.Join("\n", _host.Lines);
    }

    [Fact]
    public void TextEncoderAndTextDecoder()
    {
        Assert.Equal("3,226,130,172 €|true|é|TypeError", Run("""
            const bytes = new TextEncoder().encode('€');
            const out = [bytes.length + ',' + Array.from(bytes).join(',') + ' ' + new TextDecoder().decode(bytes)];
            out.push(new TextDecoder('utf-16le').encoding === 'utf-16le');
            out.push(new TextDecoder('latin1').decode(new Uint8Array([0xE9])));
            try { new TextDecoder('utf-8', { fatal: true }).decode(new Uint8Array([0xFF])); } catch (e) { out.push(e.name); }
            console.log(out.join('|'));
            """));
    }

    [Fact]
    public void UrlAndUrlSearchParamsResolveAgainstTheDocument()
    {
        Assert.Equal("https://example.test/dir/a?x=1#h|example.test|a=1&b=2+3|2 3|TypeError", Run("""
            const out = [new URL('a?x=1#h').href];
            out.push(new URL('https://example.test:443/').host);
            const params = new URLSearchParams('a=1');
            params.append('b', '2 3');
            out.push(params.toString(), params.get('b'));
            try { new URL('http://[bad'); } catch (e) { out.push(e.name); }
            console.log(out.join('|'));
            """));
    }

    [Fact]
    public void BlobFileAndFormData()
    {
        Assert.Equal("5 text/plain hello|a.txt 2|x=1 f=a.txt", Run("""
            (async () => {
              const blob = new Blob(['hel', new TextEncoder().encode('lo')], { type: 'text/plain' });
              const file = new File(['hi'], 'a.txt');
              const form = new FormData();
              form.append('x', '1');
              form.append('f', file);
              const entries = [...form].map(([k, v]) => k + '=' + (typeof v === 'string' ? v : v.name)).join(' ');
              console.log([blob.size + ' ' + blob.type + ' ' + await blob.text(), file.name + ' ' + file.size, entries].join('|'));
            })();
            """));
    }

    [Fact]
    public void CompressionStreamRoundTripsThroughDecompressionStream()
    {
        Assert.Equal("gzip: compressed and back|deflate-raw: compressed and back", Run("""
            (async () => {
              const out = [];
              for (const format of ['gzip', 'deflate-raw']) {
                const input = new Blob(['compressed and back']).stream();
                const text = await new Response(input.pipeThrough(new CompressionStream(format)).pipeThrough(new DecompressionStream(format))).text();
                out.push(format + ': ' + text);
              }
              console.log(out.join('|'));
            })();
            """));
    }

    [Fact]
    public void AbortControllerAbortsItsSignalAndRemovesTheListenersRegisteredWithIt()
    {
        Assert.Equal("abort AbortError true|listener removed", Run("""
            const controller = new AbortController();
            const target = new EventTarget();
            let calls = 0;
            target.addEventListener('ping', () => calls++, { signal: controller.signal });
            controller.signal.addEventListener('abort', (e) => console.log(e.type, controller.signal.reason.name, controller.signal.aborted));
            controller.abort();
            target.dispatchEvent(new Event('ping'));
            console.log(calls === 0 ? 'listener removed' : 'listener called');
            """).Replace("\n", "|", StringComparison.Ordinal));
    }

    [Fact]
    public void AbortSignalKeepsANullReasonAndCallsItsOnabortHandler()
    {
        Assert.Equal("onabort true|null true|null|null", Run("""
            const out = [];
            const controller = new AbortController();
            controller.signal.onabort = function (e) { out.push(e.type.replace('abort', 'onabort') + ' ' + (this === controller.signal)); };
            controller.abort(null);
            try { controller.signal.throwIfAborted(); } catch (e) { out.push(e + ' ' + (controller.signal.reason === null)); }
            const quiet = new AbortController();
            quiet.signal.onabort = () => out.push('called');
            quiet.signal.onabort = null;
            quiet.abort();
            out.push(String(quiet.signal.onabort));
            out.push(String(new AbortController().signal.onabort));
            console.log(out.join('|'));
            """));
    }

    [Fact]
    public void FileReaderAndTheTextStreams()
    {
        Assert.Equal("text: hé|buffer: 3|url: data:text/plain;base64,aMOp|streams: hé!", Run("""
            (async () => {
              const out = [];
              const blob = new Blob(['hé'], { type: 'text/plain' });
              const read = (method) => new Promise((resolve) => { const reader = new FileReader(); reader.onload = () => resolve(reader.result); reader[method](blob); });
              out.push('text: ' + await read('readAsText'));
              out.push('buffer: ' + (await read('readAsArrayBuffer')).byteLength);
              out.push('url: ' + await read('readAsDataURL'));
              const encoded = new Blob(['hé!']).stream().pipeThrough(new TextDecoderStream()).pipeThrough(new TextEncoderStream()).pipeThrough(new TextDecoderStream());
              let text = '';
              for await (const chunk of encoded) text += chunk;
              out.push('streams: ' + text);
              console.log(out.join('|'));
            })();
            """));
    }

    [Fact]
    public void EventSourceReadsTheStreamTheHostReports()
    {
        Run("""
            const source = new EventSource('events');
            source.onopen = () => console.log('open ' + source.readyState);
            source.onmessage = (e) => { console.log('message ' + e.data + ' ' + e.lastEventId); source.close(); };
            """);
        var (request, onEvent) = Assert.Single(_host.Streams);
        Assert.Equal(("GET", "https://example.test/dir/events"), (request.Method, request.Url));
        Assert.Contains(request.Headers, header => header.Key == "Accept" && header.Value == "text/event-stream");
        Assert.True(_realm.Invoke(onEvent, ["response", 200, "text/event-stream"]).Succeeded);
        _host.RunEventLoop(_realm);
        // The body in two chunks, split inside the UTF-8 bytes of the é, as binary strings.
        var body = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes("id: 7\ndata: hé\n\n"));
        Assert.True(_realm.Invoke(onEvent, ["data", body[..12]]).Succeeded);
        Assert.True(_realm.Invoke(onEvent, ["data", body[12..]]).Succeeded);
        _host.RunEventLoop(_realm);
        Assert.Equal("open 1\nmessage hé 7", string.Join("\n", _host.Lines));
        Assert.Equal(1, _host.ClosedStreams);
    }

    [Fact]
    public void TheBindingsSetUpUnderLimitsThatStopThePagesScript()
    {
        // A limit far shorter than the bindings' install scripts take: only the page's own script may be stopped by it.
        var url = Url.TryParse("https://example.test/", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        var host = new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions(url.Href, host)
        {
            Document = new Document(url),
            Limits = new ScriptLimits { Timeout = TimeSpan.FromTicks(1), MaxStatements = 10 },
        });
        Assert.True(realm.Evaluate(new ScriptSource("console.log(typeof fetch, typeof ReadableStream)", "test.js")).Succeeded);
        Assert.Equal("function function", string.Join("\n", host.Lines));
        Assert.Equal(ScriptErrorKind.Limit, realm.Evaluate(new ScriptSource("for (;;) {}", "loop.js")).Error?.Kind);
    }

    [Fact]
    public void FetchSendsThroughTheHostAndReadsTheResponse()
    {
        _host.FetchResponse = request => new ScriptResponse(201, "Created", request.Url, false,
            [new("Content-Type", "application/json")], Encoding.UTF8.GetBytes("""{"ok":true}"""));
        Assert.Equal("201 Created application/json true", Run("""
            fetch('data.json', { method: 'POST', headers: { 'X-Test': 'yes' }, body: 'payload' })
              .then(async (r) => console.log(r.status, r.statusText, r.headers.get('content-type'), (await r.json()).ok));
            """));
        var request = Assert.Single(_host.Requests);
        Assert.Equal(("POST", "https://example.test/dir/data.json", "payload"), (request.Method, request.Url, Encoding.UTF8.GetString(request.Body)));
        Assert.Contains(request.Headers, header => header.Key.Equals("x-test", StringComparison.OrdinalIgnoreCase) && header.Value == "yes");
    }

    [Fact]
    public void XmlHttpRequestLoadsThroughTheHost()
    {
        _host.FetchResponse = request => new ScriptResponse(200, "OK", request.Url, false, [new("Content-Type", "text/plain")], Encoding.UTF8.GetBytes("text body"));
        Assert.Equal("4 200 text body", Run("""
            const xhr = new XMLHttpRequest();
            xhr.open('GET', '/file.txt');
            xhr.onload = () => console.log(xhr.readyState, xhr.status, xhr.responseText);
            xhr.send();
            """));
        Assert.Equal("https://example.test/file.txt", Assert.Single(_host.Requests).Url);
    }

    [Fact]
    public void WebSocketOpensSendsAndReceivesThroughTheHost()
    {
        Run("""
            const socket = new WebSocket('wss://example.test/chat');
            socket.onopen = () => socket.send('hello');
            socket.onmessage = (e) => { console.log('message ' + e.data); socket.close(1000, 'done'); };
            """);
        var (url, onEvent, sent) = Assert.Single(_host.Sockets);
        Assert.Equal("wss://example.test/chat", url);
        Assert.True(_realm.Invoke(onEvent, ["open", "", ""]).Succeeded);
        Assert.True(_realm.Invoke(onEvent, ["message", "text", "answer"]).Succeeded);
        _host.RunEventLoop(_realm);
        Assert.Equal("message answer", string.Join("\n", _host.Lines));
        Assert.Equal(["text hello", "close 1000 done"], sent);
    }

    [Fact]
    public void DataTransferKeepsItsItems()
    {
        Assert.Equal("text/plain,Files|hello|1 a.txt", Run("""
            const transfer = new DataTransfer();
            transfer.setData('text/plain', 'hello');
            transfer.items.add(new File(['x'], 'a.txt', { type: 'text/plain' }));
            console.log([transfer.types.join(','), transfer.getData('text/plain'), transfer.files.length + ' ' + transfer.files[0].name].join('|'));
            """));
    }

    [Fact]
    public void FileInputTakesTheFilesOfADataTransfer()
    {
        // The files of a file input (#1640): a FileList a script assigns lands in the element's state and comes back as one
        // FileList object until the files change.
        Assert.Equal("0 true|2 a.txt 1 b.bin 3 true|null", Run("""
            const input = document.createElement('input');
            input.type = 'file';
            const out = [input.files.length + ' ' + (input.files === input.files)];
            const transfer = new DataTransfer();
            transfer.items.add(new File(['x'], 'a.txt', { type: 'text/plain' }));
            transfer.items.add(new File([new Uint8Array([1, 2, 3])], 'b.bin'));
            input.files = transfer.files;
            const files = input.files;
            out.push([files.length, files[0].name, files[0].size, files[1].name, files[1].size, files === input.files].join(' '));
            const text = document.createElement('input');
            out.push(String(text.files));
            console.log(out.join('|'));
            """));
    }
}
