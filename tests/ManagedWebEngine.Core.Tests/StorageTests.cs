using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.WebApi.Storage;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// localStorage, sessionStorage and document.cookie (#1195) on real pages of a local server: areas per origin
/// (127.0.0.1 and localhost are two origins on the same server), the Storage interface with named properties, the 5 MiB
/// quota, storage events to the other pages of the engine and origin only, sessionStorage per page, and cookies a script
/// reads and writes without HttpOnly ones, with path and expiry; each on Jint and on the own engine (#1493).
/// </summary>
public sealed class StorageTests
{
    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task Local_storage_is_shared_per_origin_with_quota_and_storage_events_and_session_storage_is_per_page(string engine)
    {
        var pages = new Dictionary<string, string>
        {
            ["/first"] = """
                localStorage.clear();
                localStorage.setItem('shared', 'one');
                sessionStorage.setItem('mine', 'first');
                addEventListener('storage', (e) => {
                  console.log(['event', e.key, e.oldValue, e.newValue, new URL(e.url).pathname, e.storageArea === localStorage, e instanceof StorageEvent].join(' '));
                  console.log(['now', localStorage.length, localStorage.key(0), localStorage.key(1), localStorage.second].join(' '));
                  console.log('done');
                });
                console.log('ready');
                """,
            ["/other-origin"] = """
                console.log(['other', localStorage.length, localStorage.getItem('shared')].join(' '));
                localStorage.setItem('elsewhere', '1');
                try { localStorage.setItem('big', 'x'.repeat(3 * 1024 * 1024)); } catch (e) { console.log('quota ' + e.name + ' ' + (e instanceof DOMException)); }
                localStorage.setItem('big', 'x'.repeat(2 * 1024 * 1024));
                console.log('fits ' + localStorage.getItem('big').length);
                console.log('ready');
                """,
            ["/second"] = """
                console.log(['second', localStorage.getItem('shared'), localStorage.shared, 'shared' in localStorage, sessionStorage.getItem('mine'), sessionStorage.length].join(' '));
                localStorage.second = 'two';
                console.log(['keys', Object.keys(localStorage).join(','), String(localStorage), typeof localStorage.getItem].join(' '));
                delete localStorage.nothing;
                localStorage.removeItem('nothing');
                console.log('ready');
                """,
        };
        await using var server = LocalHttpServer.Respond(request => LocalHttpServer.Response("HTTP/1.1 200 OK",
            "<!DOCTYPE html><script>" + pages[request.Target] + "</script>", ("Content-Type", "text/html; charset=utf-8")));
        await using var connection = InProcessEngine.Start(Services(engine));
        var token = TestContext.Current.CancellationToken;
        var log = new List<string>();

        await Open(connection, 1, server.Url("/first"), log, token);
        await Open(connection, 2, $"http://localhost:{server.Port}/other-origin", log, token);
        await Open(connection, 3, server.Url("/second"), log, token);
        await ReadUntil(connection, log, m => m is { Page.Value: 1, Text: "done" }, token);

        Assert.Equal([
            "1: ready",
            "2: other 0 ",
            "2: quota QuotaExceededError true",
            "2: fits 2097152",
            "2: ready",
            "3: second one one true  0",
            "3: keys shared,second [object Storage] function",
            "3: ready",
            "1: event second  two /second true true",
            "1: now 2 shared second two",
        ], log);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task Document_cookie_hides_http_only_cookies_and_respects_path_and_expiry(string engine)
    {
        const string script = """
            const log = (...a) => console.log(a.join(' '));
            log('read', document.cookie);
            document.cookie = 'sid=2';
            document.cookie = 'token=3; HttpOnly';
            document.cookie = 'lang=de';
            document.cookie = 'scoped=1; path=/other';
            document.cookie = 'old=1; expires=Thu, 01 Jan 1970 00:00:00 GMT';
            document.cookie = 'temp=1';
            document.cookie = 'temp=; max-age=0';
            log('after', document.cookie);
            fetch('/echo').then(r => r.text()).then(t => log('sent', t))
              .then(() => fetch('/other/echo')).then(r => r.text()).then(t => { log('sent other', t); console.log('done'); });
            """;
        await using var server = LocalHttpServer.Respond(request => request.Target.EndsWith("/echo", StringComparison.Ordinal)
            ? LocalHttpServer.Response("HTTP/1.1 200 OK",
                request.Headers.FirstOrDefault(h => h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)).Value ?? "",
                ("Content-Type", "text/plain"))
            : LocalHttpServer.Response("HTTP/1.1 200 OK", "<!DOCTYPE html><script>" + script + "</script>",
                ("Content-Type", "text/html; charset=utf-8"), ("Set-Cookie", "sid=1; HttpOnly"), ("Set-Cookie", "theme=dark")));
        await using var connection = InProcessEngine.Start(Services(engine));
        var token = TestContext.Current.CancellationToken;
        var log = new List<string>();

        await connection.SendAsync(new CreatePage(new PageId(1), 400, 300, 1), token);
        await connection.SendAsync(new Navigate(new PageId(1), new NavigationId(1), server.Url("/page")), token);
        await ReadUntil(connection, log, m => m.Text == "done", token);

        Assert.Equal([
            "1: read theme=dark",
            "1: after theme=dark; lang=de",
            "1: sent sid=1; theme=dark; lang=de",
            "1: sent other scoped=1; sid=1; theme=dark; lang=de",
        ], log);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task An_opaque_origin_has_no_storage_and_no_cookies(string engine)
    {
        const string page = "data:text/html,<script>try { localStorage.length } catch (e) { console.log(e.name) } "
            + "try { sessionStorage.length } catch (e) { console.log(e.name) } document.cookie = 'a=1'; console.log('cookie [' + document.cookie + ']'); console.log('done')</script>";
        await using var connection = InProcessEngine.Start(Services(engine));
        var token = TestContext.Current.CancellationToken;
        var log = new List<string>();

        await connection.SendAsync(new CreatePage(new PageId(1), 400, 300, 1), token);
        await connection.SendAsync(new Navigate(new PageId(1), new NavigationId(1), page), token);
        await ReadUntil(connection, log, m => m.Text == "done", token);

        Assert.Equal(["1: SecurityError", "1: SecurityError", "1: cookie []"], log);
    }

    // Jint and the own engine (#1493) run the same storage JavaScript and give the same results.
    private static EngineServices Services(string engine) => Fakes.Services() with
    {
        Http = new HttpClientTransport(),
        Html = new AngleSharpHtmlParser(),
        Script = engine == "il" ? new ILScriptEngine() : new JintScriptEngine(),
        Storage = new MemoryStorageBackend(),
    };

    private static async Task Open(IEngineConnection connection, int page, string url, List<string> log, CancellationToken token)
    {
        await connection.SendAsync(new CreatePage(new PageId(page), 400, 300, 1), token);
        await connection.SendAsync(new Navigate(new PageId(page), new NavigationId(page), url), token);
        await ReadUntil(connection, log, m => m.Page.Value == page && m.Text == "ready", token);
    }

    /// <summary>Collects the console lines of every page as "page: text" until <paramref name="stop"/> matches one (not collected unless "ready").</summary>
    private static async Task ReadUntil(IEngineConnection connection, List<string> log, Func<ConsoleMessage, bool> stop,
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
