using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Security;
using ManagedWebEngine.WebApi.Storage;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Cross-origin isolation (#1256) with the real HTTP transport against local servers: a real page with Jint whose server
/// sends COOP and COEP or not (the console lines of the page and its worker are collected until "done"), and the resource
/// loader's CORP check of an image from another origin (another port) under the document's embedder policy.
/// </summary>
public sealed class CrossOriginIsolationTests
{
    private static readonly PageId Page = new(1);

    private static async Task<List<string>> RunAsync(string pageScript, (string Name, string Value)[] pageHeaders, string worker = "")
    {
        await using var server = LocalHttpServer.Respond(request => request.Target switch
        {
            "/page" => LocalHttpServer.Response("HTTP/1.1 200 OK",
                "<!DOCTYPE html><body><script>"
                + "function log(...a) { console.log(a.join(' ')); }\n" + pageScript + "</script>",
                [("Content-Type", "text/html; charset=utf-8"), .. pageHeaders]),
            "/worker.js" => LocalHttpServer.Response("HTTP/1.1 200 OK", worker, ("Content-Type", "text/javascript")),
            _ => LocalHttpServer.Response("HTTP/1.1 404 Not Found", "", ("Content-Type", "text/plain")),
        });
        var services = Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
            IndexedDb = new MemoryIndexedDbBackend(),
        };
        await using var connection = InProcessEngine.Start(services);
        var token = TestContext.Current.CancellationToken;
        await connection.SendAsync(new CreatePage(Page, 400, 300, 1), token);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), server.Url("/page")), token);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var lines = new List<string>();
        try
        {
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
                    lines.Add(console.Text);
                    break;
            }
        }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
        }

        throw new TimeoutException("The page did not log \"done\"; it logged: " + string.Join(" | ", lines));
    }

    private static readonly (string, string)[] Isolating = [("Cross-Origin-Opener-Policy", "same-origin"), ("Cross-Origin-Embedder-Policy", "require-corp")];

    [Fact]
    public async Task An_isolated_page_and_its_worker_have_shared_array_buffers_and_only_the_worker_may_wait()
    {
        var lines = await RunAsync("""
            log('page', crossOriginIsolated, typeof SharedArrayBuffer);
            const cell = new Int32Array(new SharedArrayBuffer(4));
            try { Atomics.wait(cell, 0, 0, 0); log('page waited'); } catch (e) { log('page wait', e.name); }
            const w = new Worker('/worker.js');
            w.onmessage = e => { log(e.data); console.log('done'); };
            """, Isolating, """
            const cell = new Int32Array(new SharedArrayBuffer(4));
            postMessage(['worker', crossOriginIsolated, typeof SharedArrayBuffer, Atomics.wait(cell, 0, 0, 10)].join(' '));
            """);

        Assert.Equal(["page true function", "page wait TypeError", "worker true function timed-out"], lines);
    }

    [Fact]
    public async Task A_shared_memory_reaches_a_worker_that_waits_and_gets_notified()
    {
        // IndexedDB refuses to store it. The worker waits on cell 0; the page notifies until one waiter woke (it may not have started waiting yet), after
        // writing 42 into cell 1, which the worker reads through the same memory.
        var lines = await RunAsync("""
            const cells = new Int32Array(new SharedArrayBuffer(8));
            const open = indexedDB.open('db', 1);
            open.onupgradeneeded = () => open.result.createObjectStore('s');
            open.onsuccess = () => {
              try { open.result.transaction('s', 'readwrite').objectStore('s').put(cells, 1); log('stored'); } catch (e) { log('store', e.name); }
              start();
            };
            function start() {
            const w = new Worker('/worker.js');
            w.onmessage = e => {
              log(e.data);
              if (e.data === 'waiting') {
                Atomics.store(cells, 1, 42);
                const poke = () => { const woken = Atomics.notify(cells, 0, 1); if (woken === 0) setTimeout(poke, 5); else log('notified', woken); };
                poke();
              } else {
                console.log('done');
              }
            };
            w.postMessage(cells);
            }
            """, Isolating, """
            onmessage = e => {
              const cells = e.data;
              postMessage('waiting');
              const result = Atomics.wait(cells, 0, 0, 10000);
              postMessage(['woke', result, Atomics.load(cells, 1), cells.buffer instanceof SharedArrayBuffer].join(' '));
            };
            """);

        Assert.Equal(["store DataCloneError", "waiting", "notified 1", "woke ok 42 true"], lines);
    }

    [Fact]
    public async Task Without_coop_and_coep_shared_array_buffers_are_not_exposed()
    {
        var lines = await RunAsync("""
            log('page', crossOriginIsolated, typeof SharedArrayBuffer, 'SharedArrayBuffer' in globalThis);
            const w = new Worker('/worker.js');
            w.onmessage = e => { log(e.data); console.log('done'); };
            """, [("Cross-Origin-Embedder-Policy", "require-corp")], """
            postMessage(['worker', crossOriginIsolated, typeof SharedArrayBuffer].join(' '));
            """);

        Assert.Equal(["page false undefined false", "worker false undefined"], lines);
    }

    /// <summary>
    /// Navigates a page whose server sends <paramref name="coep"/> and whose body is <paramref name="body"/> (with "OTHER"
    /// standing for a second local server, another origin), and returns the URLs of the failed requests and the console
    /// errors (addresses as OTHER/ and SELF/) until the page is complete. The images answer 404, so a response that passes
    /// the checks is never decoded.
    /// </summary>
    private static async Task<(List<string> FailedRequests, List<string> ConsoleErrors)> LoadPageAsync(string? coep, string body)
    {
        await using var other = LocalHttpServer.Respond(request => request.Target switch
        {
            "/corp.png" => LocalHttpServer.Response("HTTP/1.1 404 Not Found", "", ("Content-Type", "image/png"), ("Cross-Origin-Resource-Policy", "cross-origin")),
            "/frame" => LocalHttpServer.Response("HTTP/1.1 200 OK", "<p>frame", ("Content-Type", "text/html")),
            "/frame-coep" => LocalHttpServer.Response("HTTP/1.1 200 OK", "<p>frame", ("Content-Type", "text/html"),
                ("Cross-Origin-Embedder-Policy", "require-corp")),
            "/frame-coep-corp" => LocalHttpServer.Response("HTTP/1.1 200 OK", "<p>frame", ("Content-Type", "text/html"),
                ("Cross-Origin-Embedder-Policy", "require-corp"), ("Cross-Origin-Resource-Policy", "cross-origin")),
            _ => LocalHttpServer.Response("HTTP/1.1 404 Not Found", "", ("Content-Type", "image/png")),
        });
        await using var server = LocalHttpServer.Respond(request => request.Target switch
        {
            "/page" => LocalHttpServer.Response("HTTP/1.1 200 OK", body.Replace("OTHER", other.Url(""), StringComparison.Ordinal),
                [("Content-Type", "text/html; charset=utf-8"), .. coep is null ? [] : new[] { ("Cross-Origin-Embedder-Policy", coep) }]),
            "/frame" => LocalHttpServer.Response("HTTP/1.1 200 OK", "<p>frame", ("Content-Type", "text/html")),
            "/frame-coep" => LocalHttpServer.Response("HTTP/1.1 200 OK", "<p>frame", ("Content-Type", "text/html"),
                ("Cross-Origin-Embedder-Policy", "require-corp")),
            _ => LocalHttpServer.Response("HTTP/1.1 200 OK", "<p>start", ("Content-Type", "text/html")),
        });
        await using var session = await TextSelectionTests.Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/"));
        await session.SendAsync(new SetNetworkEnabled(TextSelectionTests.Page, true));
        await session.SendAsync(new Navigate(TextSelectionTests.Page, new NavigationId(2), server.Url("/page")));
        var seen = new List<EngineMessage>();
        await session.ReadUntilAsync<EngineMessage>(m =>
        {
            seen.Add(m);
            return m is LoadStateChanged { State: LoadState.Complete, Navigation: var navigation } && navigation == new NavigationId(2);
        });

        var urls = seen.OfType<NetworkRequestStarted>().ToDictionary(r => r.NetworkRequestId, r => r.Url);
        return (
            seen.OfType<NetworkRequestFailed>().Select(f => urls[f.NetworkRequestId].Replace(other.Url("/"), "OTHER/", StringComparison.Ordinal)).Order().ToList(),
            seen.OfType<ConsoleMessage>().Where(m => m.Level == ConsoleLevel.Error)
                .Select(m => m.Text.Replace(other.Url("/"), "OTHER/", StringComparison.Ordinal).Replace(server.Url("/"), "SELF/", StringComparison.Ordinal))
                .ToList());
    }

    // A frame document with COEP and CORP that logs its query and whether it is cross-origin isolated.
    private static byte[] IsolatedFrame() => LocalHttpServer.Response("HTTP/1.1 200 OK",
        "<script>console.log(location.search + ' ' + crossOriginIsolated)</script>", ("Content-Type", "text/html"),
        ("Cross-Origin-Embedder-Policy", "require-corp"), ("Cross-Origin-Resource-Policy", "cross-origin"));

    [Theory]
    [InlineData("require-corp", "OTHER/plain.png")]
    [InlineData("credentialless", "")]
    [InlineData(null, "")]
    public async Task A_require_corp_page_blocks_a_cross_origin_image_without_corp(string? coep, string blocked)
    {
        var (failed, _) = await LoadPageAsync(coep, "<p>images<img src=\"OTHER/plain.png\"><img src=\"OTHER/corp.png\">");

        Assert.Equal(blocked.Length == 0 ? [] : [blocked], failed);
    }

    [Fact]
    public async Task Under_require_corp_a_frame_needs_its_own_coep_and_from_another_origin_corp()
    {
        var (_, errors) = await LoadPageAsync("require-corp",
            "<iframe src=/frame></iframe><iframe src=/frame-coep></iframe>"
            + "<iframe src=\"OTHER/frame\"></iframe><iframe src=\"OTHER/frame-coep\"></iframe><iframe src=\"OTHER/frame-coep-corp\"></iframe>");

        // Blocked: the same-origin frame without COEP, the cross-origin one without COEP, the cross-origin one without CORP.
        Assert.Equal(["OTHER/frame", "OTHER/frame-coep", "SELF/frame"],
            errors.Select(e => e[..e.IndexOf(" was blocked", StringComparison.Ordinal)]).Order());
    }

    [Fact]
    public async Task A_cross_origin_frame_of_an_isolated_page_is_isolated_only_with_the_permissions_policy()
    {
        // As Chrome: "cross-origin-isolated" has the default allowlist 'self'; a cross-origin iframe needs allow= to get it.
        await using var other = LocalHttpServer.Respond(_ => IsolatedFrame());
        await using var server = LocalHttpServer.Respond(request => request.Target == "/page"
            ? LocalHttpServer.Response("HTTP/1.1 200 OK",
                $"<iframe src=/isolated-frame?same></iframe><iframe src=\"{other.Url("/isolated-frame?plain")}\"></iframe>"
                + $"<iframe src=\"{other.Url("/isolated-frame?allowed")}\" allow=\"cross-origin-isolated\"></iframe>",
                [("Content-Type", "text/html; charset=utf-8"), .. Isolating])
            : IsolatedFrame());
        await using var connection = InProcessEngine.Start(Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
        });
        var token = TestContext.Current.CancellationToken;
        await connection.SendAsync(new CreatePage(Page, 400, 300, 1), token);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), server.Url("/page")), token);

        // The top-level load completes after its frames, whose scripts run while they load.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var lines = new List<string>();
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.IsNotType<EngineFault>(message);
            if (message is FrameReady frame)
            {
                await connection.SendAsync(new FrameAck(Page, frame.FrameId), token);
            }
            else if (message is ConsoleMessage console)
            {
                lines.Add(console.Text);
            }
            else if (message is LoadStateChanged { State: LoadState.Complete })
            {
                break;
            }
        }

        Assert.Equal(["?allowed true", "?plain false", "?same true"], lines.Order());
    }

    [Theory]
    [InlineData(CrossOriginEmbedderPolicy.RequireCorp, "/plain.png", false)]
    [InlineData(CrossOriginEmbedderPolicy.RequireCorp, "/corp.png", true)]
    [InlineData(CrossOriginEmbedderPolicy.Credentialless, "/plain.png", true)]
    [InlineData(CrossOriginEmbedderPolicy.UnsafeNone, "/plain.png", true)]
    public async Task The_loader_checks_corp_of_a_no_cors_response_under_the_embedder_policy(CrossOriginEmbedderPolicy embedder, string path, bool loads)
    {
        await using var other = LocalHttpServer.Respond(request => request.Target == "/corp.png"
            ? LocalHttpServer.Response("HTTP/1.1 200 OK", "png", ("Content-Type", "image/png"), ("Cross-Origin-Resource-Policy", "cross-origin"))
            : LocalHttpServer.Response("HTTP/1.1 200 OK", "png", ("Content-Type", "image/png")));
        var page = Fakes.Url("http://127.0.0.1:1/page.html");
        var loader = new ResourceLoader(new HttpClientTransport(), new InMemoryCookieStore());
        // An img without crossorigin: no-cors with credentials (credentialless sends cross-origin ones without).
        var credentials = embedder == CrossOriginEmbedderPolicy.Credentialless ? RequestCredentials.SameOrigin : RequestCredentials.Include;
        var policy = new RequestPolicy(page.Origin, RequestMode.NoCors, credentials) { Referrer = page, EmbedderPolicy = embedder };

        var load = loader.LoadAsync(Fakes.Url(other.Url(path)), RequestDestination.Image, CookieContext.Subresource(page),
            TestContext.Current.CancellationToken, null, policy);

        if (loads)
        {
            Assert.Equal(200, (await load).Status);
        }
        else
        {
            Assert.Contains("Cross-Origin-Resource-Policy", (await Assert.ThrowsAsync<NetException>(() => load)).Message);
        }
    }
}
