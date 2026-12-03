using System.Text;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.Cache;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// fetch and XMLHttpRequest (#1174) on a real page with the real HTTP transport against a local server, without network.
/// Every request but the page's own waits until the page is complete: so the tests also show that the load of a page does
/// not wait for its pending requests.
/// </summary>
public sealed class FetchTests
{
    private static readonly PageId Page = new(1);

    /// <param name="crossPort">The port of a second server: another origin of the same site, which /cross redirects to.</param>
    private static LocalHttpServer Server(string script, TaskCompletionSource complete, int crossPort = 0)
    {
        var cachedRequests = 0;
        return new(async (request, socket) =>
    {
        if (request.Target == "/page")
        {
            await socket.SendAsync(LocalHttpServer.Response("HTTP/1.1 200 OK",
                "<!DOCTYPE html><script>function log(...a) { console.log(a.join(' ')); }\n"
                + $"const crossOrigin = 'http://127.0.0.1:{crossPort}';\n" + script + "</script>",
                ("Content-Type", "text/html; charset=utf-8")));
            return;
        }

        await complete.Task;
        var cookie = request.Header("Cookie") ?? "-";
        var response = request.Target switch
        {
            "/json" => LocalHttpServer.Response("HTTP/1.1 200 OK", "{\"a\":1,\"b\":[\"x\"]}",
                ("Content-Type", "application/json"), ("Set-Cookie", "sid=abc; Path=/")),
            "/redirect" => LocalHttpServer.Response("HTTP/1.1 302 Found", "", ("Location", "/json")),
            "/missing" => LocalHttpServer.Response("HTTP/1.1 404 Not Found", "nope", ("Content-Type", "text/plain")),
            "/cached" => LocalHttpServer.Response("HTTP/1.1 200 Fine", $"n={Interlocked.Increment(ref cachedRequests)}",
                ("Content-Type", "text/plain"), ("Cache-Control", "max-age=60")),
            "/cross" => LocalHttpServer.Response("HTTP/1.1 302 Found", "", ("Location", $"http://127.0.0.1:{crossPort}/echo")),
            "/expose" => LocalHttpServer.Response("HTTP/1.1 200 OK", "exposed", ("Content-Type", "text/plain"), ("X-Public", "p"),
                ("X-Secret", "s"), ("Access-Control-Allow-Origin", "*"), ("Access-Control-Expose-Headers", "X-Public")),
            "/denied" => LocalHttpServer.Response("HTTP/1.1 200 OK", "secret", ("Content-Type", "text/plain")),
            // The echo allows a CORS request with credentials from the origin it names (the other server's page).
            _ when request.Header("Origin") is { } origin => LocalHttpServer.Response("HTTP/1.1 200 OK",
                $"{request.Method} {request.Header("Content-Type") ?? "-"} cookie={cookie} {Encoding.UTF8.GetString(request.Body)}",
                ("Content-Type", "text/plain; charset=utf-8"), ("X-Echo", "yes"), ("Access-Control-Allow-Origin", origin),
                ("Access-Control-Allow-Credentials", "true")),
            _ => LocalHttpServer.Response("HTTP/1.1 200 OK",
                $"{request.Method} {request.Header("Content-Type") ?? "-"} cookie={cookie} {Encoding.UTF8.GetString(request.Body)}",
                ("Content-Type", "text/plain; charset=utf-8"), ("X-Echo", "yes")),
        };
        await socket.SendAsync(response);
    });
    }

    /// <summary>Opens the page, lets the requests through once it is complete, and returns its console lines until "done".</summary>
    private static async Task<List<string>> RunAsync(string script)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var other = Server(string.Empty, complete);
        await using var server = Server(script, complete, other.Port);
        var services = Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            HttpCache = new MemoryHttpCache(),
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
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
                case LoadStateChanged { State: LoadState.Complete }:
                    lines.Add("complete");
                    complete.TrySetResult();
                    break;
                case ConsoleMessage { Text: "done" }:
                    return lines;
                case ConsoleMessage console:
                    lines.Add(console.Text);
                    break;
            }
        }

        throw new TimeoutException("The page did not log \"done\".");
    }

    [Fact]
    public async Task Get_follows_redirects_reads_json_and_stores_and_sends_cookies_after_the_page_is_complete()
    {
        var lines = await RunAsync("""
            (async () => {
              const r = await fetch('/redirect');
              log('json', r.status, r.ok, r.redirected, new URL(r.url).pathname, r.headers.get('content-type'), JSON.stringify(await r.json()));
              const echo = await fetch('/echo');
              log('echo', await echo.text(), echo.headers.get('x-echo'));
              const omit = await fetch('/echo', { credentials: 'omit' });
              log('omit', await omit.text());
              const missing = await fetch('/missing');
              log('missing', missing.status, missing.ok, await missing.text());
            })().catch(e => log('failed', e)).finally(() => log('done'));
            log('script end');
            """);

        Assert.Equal([
            "script end",
            "complete",
            "json 200 true true /json application/json {\"a\":1,\"b\":[\"x\"]}",
            "echo GET - cookie=sid=abc  yes",
            "omit GET - cookie=- ",
            "missing 404 false nope",
        ], lines);
    }

    [Fact]
    public async Task Post_sends_json_form_data_and_url_search_params()
    {
        var lines = await RunAsync("""
            (async () => {
              let r = await fetch('/echo', { method: 'post', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ q: 'ä' }) });
              log(await r.text());
              const form = new FormData();
              form.append('name', 'Ann');
              form.append('file', new Blob(['hi'], { type: 'text/plain' }), 'a.txt');
              r = await fetch(new Request('/echo', { method: 'POST', body: form }));
              const text = await r.text();
              const boundary = text.match(/boundary=(\S+)/)[1];
              log(text.split(boundary).join('B').replace(/\r\n/g, '|'));
              r = await fetch('/echo', { method: 'PUT', body: new URLSearchParams({ a: '1 2', b: '&' }) });
              log(await r.text());
            })().catch(e => log('failed', e)).finally(() => log('done'));
            """);

        Assert.Equal([
            "complete",
            "POST application/json cookie=- {\"q\":\"ä\"}",
            "POST multipart/form-data; boundary=B cookie=- --B|Content-Disposition: form-data; name=\"name\"||Ann|--B|"
            + "Content-Disposition: form-data; name=\"file\"; filename=\"a.txt\"|Content-Type: text/plain||hi|--B--|",
            "PUT application/x-www-form-urlencoded;charset=UTF-8 cookie=- a=1+2&b=%26",
        ], lines);
    }

    [Fact]
    public async Task Abort_rejects_with_an_abort_error_and_a_network_error_with_a_type_error()
    {
        var lines = await RunAsync("""
            const controller = new AbortController();
            const aborted = fetch('/echo', { signal: controller.signal }).then(() => log('resolved'), e => log('abort', e.name, e instanceof DOMException));
            controller.abort();
            const refused = fetch('http://127.0.0.1:1/').then(() => log('resolved'), e => log('network', e.name, e instanceof TypeError));
            Promise.all([aborted, refused]).finally(() => log('done'));
            """);

        Assert.Contains("abort AbortError true", lines);
        Assert.Contains("network TypeError true", lines);
        Assert.DoesNotContain("resolved", lines);
    }

    [Fact]
    public async Task Same_origin_credentials_end_at_a_cross_origin_redirect_cached_responses_keep_their_status_text_and_file_urls_fail()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("mwe-fetch-").FullName, "secret.txt");
        await File.WriteAllTextAsync(path, "secret", TestContext.Current.CancellationToken);
        var lines = await RunAsync($"const secretUrl = '{new Uri(path).AbsoluteUri}';\n" + """
            (async () => {
              await fetch('/json');
              const included = await fetch(crossOrigin + '/echo', { credentials: 'include' });
              log('include', await included.text());
              const redirected = await fetch('/cross');
              log('redirected', redirected.redirected, await redirected.text());
              const first = await fetch('/cached');
              const second = await fetch('/cached');
              log('cached', first.statusText, await first.text(), second.statusText, await second.text());
              await fetch(secretUrl).then(async r => log('file read', await r.text()), e => log('file', e.name));
            })().catch(e => log('failed', e)).finally(() => log('done'));
            """);

        Assert.Equal([
            "complete",
            "include GET - cookie=sid=abc ",
            "redirected true GET - cookie=- ",
            "cached Fine n=1 Fine n=1",
            "file TypeError",
        ], lines);
    }

    [Fact]
    public async Task A_cross_origin_response_is_readable_only_when_allowed_and_then_only_its_exposed_headers()
    {
        var lines = await RunAsync("""
            (async () => {
              const allowed = await fetch(crossOrigin + '/expose');
              log('allowed', await allowed.text(), allowed.headers.get('x-public'), allowed.headers.get('x-secret'), allowed.headers.get('content-type'));
              await fetch(crossOrigin + '/denied').then(async r => log('read', await r.text()), e => log('denied', e.name));
              const xhr = new XMLHttpRequest();
              xhr.open('GET', crossOrigin + '/denied');
              xhr.onerror = () => { log('xhr error', xhr.status); log('done'); };
              xhr.onload = () => { log('xhr read', xhr.responseText); log('done'); };
              xhr.send();
            })().catch(e => { log('failed', e); log('done'); });
            """);

        Assert.Equal(["complete", "allowed exposed p null text/plain", "denied TypeError", "xhr error 0"], lines);
    }

    [Fact]
    public async Task Xhr_goes_through_its_ready_states_and_events_in_order()
    {
        var lines = await RunAsync("""
            const xhr = new XMLHttpRequest();
            const seen = [];
            xhr.onreadystatechange = () => seen.push('rs' + xhr.readyState);
            for (const type of ['loadstart', 'progress', 'load', 'loadend']) xhr.addEventListener(type, e => seen.push(type + ':' + e.loaded));
            try { xhr.open('GET', '/echo', false); } catch (e) { log('sync', e.name); }
            xhr.open('POST', '/echo');
            xhr.setRequestHeader('Content-Type', 'text/plain');
            xhr.send('body');
            log('sent', xhr.readyState);
            xhr.onloadend = () => {
              log(seen.join(' '));
              log(xhr.status, xhr.statusText, xhr.responseText, xhr.getResponseHeader('X-Echo'));
              log('done');
            };
            """);

        Assert.Equal([
            "sync InvalidAccessError",
            "sent 1",
            "complete",
            "rs1 loadstart:0 rs2 rs3 progress:29 rs4 load:29 loadend:29",
            "200 OK POST text/plain cookie=- body yes",
        ], lines);
    }
}
