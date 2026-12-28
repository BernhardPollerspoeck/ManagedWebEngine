using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cache;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.WebApi.Storage;
using ManagedWebEngine.UrlCheck;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Service workers and the Cache API (#1199) on real pages with Jint and the real HTTP transport against a local server on
/// localhost (a secure context): the files of the server can change between navigations, and the server can be stopped.
/// Each navigation's console lines are collected until the page logs "done". The theories also run on the own engine
/// (Script.IL, #1493): its page and worker realms get the same service worker hooks.
/// </summary>
public sealed class ServiceWorkerTests
{
    private static readonly PageId Page = new(1);

    // {port} is the site's port: the style sheet comes from another origin (localhost instead of 127.0.0.1), without CORS headers.
    private const string PageHtml = """
        <!DOCTYPE html><link rel=stylesheet href="http://localhost:{port}/style.css"><body><script>
        const log = (...a) => console.log(a.join(' '));
        const text = async (url) => (await fetch(url)).text();
        const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
        </script><script src="/page.js"></script><script>
        (async () => {
          try { await window.run(); } catch (e) { log('failed', e.message); }
          log('done');
        })();
        </script>
        """;

    // The offline worker: its install caches the page and its script, its activate claims the open page, its fetch answers
    // from the cache and else from the network (fetch passes through); /live it leaves alone (no respondWith).
    private const string OfflineWorker = """
        self.addEventListener('install', (e) => {
          e.waitUntil(caches.open('v1').then((cache) => cache.addAll(['/page', '/page.js', '/data.txt'])));
        });
        self.addEventListener('activate', (e) => e.waitUntil(self.clients.claim()));
        self.addEventListener('fetch', (e) => {
          if (new URL(e.request.url).pathname === '/live') return;
          e.respondWith(caches.match(e.request).then((cached) => cached || fetch(e.request)));
        });
        """;

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_worker_registers_activates_claims_the_page_and_serves_it_offline(string engine)
    {
        await using var site = new Site();
        site.Files["/sw.js"] = OfflineWorker;
        site.Files["/page.js"] = """
            window.run = async () => {
              const container = navigator.serviceWorker;
              if (container.controller) {
                log('controlled', container.controller.state);
                log('cached', await text('/data.txt'));
                log('passed through', await text('/other.txt'));
                for (let i = 0; i < 100 && getComputedStyle(document.body).color !== 'rgb(1, 2, 3)'; i++) await sleep(20);
                log('foreign style', getComputedStyle(document.body).color);
                const posted = await fetch('/echo', { method: 'POST', headers: { 'Content-Type': 'text/plain' }, body: 'hello' });
                const echo = await posted.text();
                log('posted', echo);
                const omitted = await fetch('/cookie', { credentials: 'omit' });
                const omittedText = await omitted.text();
                const sent = await fetch('/cookie');
                const sentText = await sent.text();
                log('cookies', omittedText, sentText);
                try { log('live', await text('/live')); } catch (e) { log('live failed'); }
                return;
              }
              const claimed = new Promise((resolve) => container.addEventListener('controllerchange', resolve));
              const registration = await container.register('/sw.js');
              log('registered', new URL(registration.scope).pathname);
              const ready = await container.ready;
              log('ready', ready === registration);
              await claimed;
              log('controller', new URL(container.controller.scriptURL).pathname);
              while (registration.active.state !== 'activated') await sleep(20);
              log('state', registration.active.state, String(registration.installing), String(registration.waiting));
              const names = await caches.keys();
              const page = await caches.match('/page');
              log('caches', JSON.stringify(names), page.status, (await page.text()).startsWith('<!DOCTYPE html>'));
              log('live', await text('/live'));
            };
            """;
        await using var session = await Session.StartAsync(site, script: engine == "il" ? new ILScriptEngine() : null);

        var first = await session.NavigateAsync(site.Url("/page"));

        Assert.Equal(["registered /", "ready true", "controller /sw.js", "state activated null null", "caches [\"v1\"] 200 true", "live live-1"], first);

        var online = await session.NavigateAsync(site.Url("/page"));

        // The worker passes every request on with fetch(e.request): the foreign style sheet without CORS headers still loads, as
        // it does without a service worker, and a POST reaches the server with its body and Content-Type.
        Assert.Equal(["controlled activated", "cached data", "passed through other", "foreign style rgb(1, 2, 3)", "posted text/plain|hello",
            "cookies none k=v", "live live-2"], online);
        Assert.Equal(1, site.Count("/data.txt"));
        Assert.Equal(1, site.Count("/other.txt"));

        await site.StopAsync();
        var offline = await session.NavigateAsync(site.Url("/page"));

        Assert.Equal(["controlled activated", "cached data"], offline[..2]);
        Assert.Equal(3, offline.Count);
        Assert.StartsWith("failed", offline[2]);
    }

    [Fact]
    public async Task The_hosts_html_after_a_controlled_page_loads_from_the_network_and_not_through_its_worker()
    {
        await using var site = new Site();
        site.Files["/sw.js"] = OfflineWorker;
        site.Files["/page.js"] = """
            window.run = async () => {
              const container = navigator.serviceWorker;
              const claimed = new Promise((resolve) => container.addEventListener('controllerchange', resolve));
              const registration = await container.register('/sw.js');
              await claimed;
              while (registration.active.state !== 'activated') await sleep(20);
              log('controlled');
            };
            """;
        await using var session = await Session.StartAsync(site);
        Assert.Equal(["controlled"], await session.NavigateAsync(site.Url("/page")));
        Assert.Equal(1, site.Count("/data.txt"));

        // The host's HTML (LoadHtml, #1458) has an opaque origin and no worker: its style sheet of the worker's site, which the
        // worker would answer from its cache, comes from the network.
        await session.LoadHtmlAsync("<link rel=stylesheet href='data.txt'><script>onload = () => console.log('done');</script>", site.Url("/"));

        Assert.Equal(2, site.Count("/data.txt"));
    }

    [Fact]
    public async Task A_page_with_a_proxy_uses_no_service_worker_but_keeps_the_cache_api()
    {
        // #1481: the workers belong to the whole engine and load directly, so a page with a proxy has none. The proxy is on
        // localhost, which connects directly anyway: only the page's having a proxy counts.
        await using var site = new Site();
        site.Files["/sw.js"] = OfflineWorker;
        site.Files["/page.js"] = """
            window.run = async () => {
              log('worker', typeof navigator.serviceWorker, 'caches', typeof caches);
              if (!navigator.serviceWorker) return;
              if (navigator.serviceWorker.controller) { log('controlled'); return; }
              const claimed = new Promise((resolve) => navigator.serviceWorker.addEventListener('controllerchange', resolve));
              await navigator.serviceWorker.register('/sw.js');
              await claimed;
              log('registered');
            };
            """;
        await using var session = await Session.StartAsync(site);

        Assert.Equal(["worker object caches object", "registered"], await session.NavigateAsync(site.Url("/page")));
        var pageLoads = site.Count("/page");

        await session.SendAsync(new SetProxy(Page, new ProxySettings(ProxyScheme.Http, "127.0.0.1", 1)));
        Assert.Equal(["worker undefined caches object"], await session.NavigateAsync(site.Url("/page")));
        // The worker caches the page and answers its navigations; with the proxy the page came from the server.
        Assert.Equal(pageLoads + 1, site.Count("/page"));

        await session.SendAsync(new SetProxy(Page, null));
        Assert.Equal(["worker object caches object", "controlled"], await session.NavigateAsync(site.Url("/page")));
        Assert.Equal(pageLoads + 1, site.Count("/page"));
    }

    [Fact]
    public async Task A_changed_script_installs_on_navigation_waits_and_activates_with_skip_waiting()
    {
        await using var site = new Site();
        site.Files["/sw.js"] = Versioned("v1", skipWaiting: false);
        site.Files["/page.js"] = """
            window.run = async () => {
              const container = navigator.serviceWorker;
              if (location.hostname === 'localhost') {
                const version = await fetch('/version');
                log('landing', String(container.controller), 'version', version.status);
                return;
              }
              const registration = container.controller ? await container.getRegistration() : await container.register('/sw.js');
              const wanted = new URL(location.href).search.slice(1);
              if (!container.controller) await new Promise((resolve) => container.addEventListener('controllerchange', resolve));
              if (wanted === 'waiting') {
                while (!registration.waiting || registration.waiting.state !== 'installed') await sleep(20);
                log('waiting', registration.waiting.state, 'answers', await text('/version'));
                return;
              }
              for (;;) {
                const answer = await text('/version');
                if (answer === wanted) break;
                await sleep(20);
              }
              log('answers', wanted, 'active', registration.active.state === 'activated' || registration.active.state === 'activating');
            };
            """;
        await using var session = await Session.StartAsync(site, new ScriptedUrlCheck().Flag(site.Url("/flagged"), UrlVerdict.Phishing));

        Assert.Equal(["answers v1 active true"], await session.NavigateAsync(site.Url("/page?v1")));

        // A response whose url property claims another origin: the document keeps the address it was requested under.
        Assert.Equal([$"document {site.Url("/forged")}"], await session.NavigateAsync(site.Url("/forged")));

        // The worker's own fetch follows the server's redirect to a flagged address: the URL check still shows its warning.
        var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() => session.NavigateAsync(site.Url("/redirect")));
        Assert.Contains($"(UnsafeUrl, {site.Url("/flagged")})", blocked.Message);

        // The update check of the next navigation finds a new script: without skipWaiting it waits while v1 controls the page.
        site.Files["/sw.js"] = Versioned("v2", skipWaiting: false);
        Assert.Equal(["waiting installed answers v1"], await session.NavigateAsync(site.Url("/page?waiting")));

        // With skipWaiting the new version takes over the page at once.
        site.Files["/sw.js"] = Versioned("v3", skipWaiting: true);
        Assert.Equal(["answers v3 active true"], await session.NavigateAsync(site.Url("/page?v3")));

        // The worker lets /go through and the server redirects it to another origin (localhost instead of 127.0.0.1): the
        // document there is not controlled by the worker, which therefore never sees its requests.
        Assert.Equal(["landing null version 404"], await session.NavigateAsync(site.Url("/go")));
    }

    [Fact]
    public async Task Service_workers_and_caches_are_missing_on_an_http_page_that_is_not_localhost()
    {
        var page = Encoding.UTF8.GetBytes("""
            <!DOCTYPE html><script>
            console.log('serviceWorker' in navigator, typeof caches, typeof ServiceWorkerRegistration);
            console.log('done');
            </script>
            """);
        var services = Services(new SinglePage(page));
        await using var connection = InProcessEngine.Start(services);
        await connection.SendAsync(new CreatePage(Page, 400, 300, 1), TestContext.Current.CancellationToken);

        var lines = await Session.ReadUntilDoneAsync(connection, new NavigationId(1), "http://example.test/page");

        Assert.Equal(["false undefined undefined"], lines);
    }

    [Fact]
    public async Task ImportScripts_of_a_worker_never_reads_a_local_file()
    {
        var file = Path.Combine(Path.GetTempPath(), $"mwe-sw-{Guid.NewGuid():N}.js");
        await File.WriteAllTextAsync(file, "self.leak = 'read';", TestContext.Current.CancellationToken);
        try
        {
            await using var site = new Site();
            site.Files["/lib.js"] = "self.lib = 'lib';";
            site.Files["/sw.js"] = $$"""
                importScripts('/lib.js');
                let outcome;
                try { importScripts('{{new Uri(file).AbsoluteUri}}'); outcome = 'imported'; } catch (e) { outcome = 'refused'; }
                self.onfetch = (e) => e.respondWith(new Response(self.lib + ' ' + outcome + ' ' + String(self.leak)));
                """;
            using var workers = new ServiceWorkers(Services(new HttpClientTransport()));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var token = timeout.Token;
            var registration = await workers.RegisterAsync(Url(site.Url("/")), Url(site.Url("/sw.js")), Url(site.Url("/"))).WaitAsync(token);
            while (workers.Workers(registration).Active is not { State: ServiceWorkerState.Activated })
            {
                await Task.Delay(10, token);
            }

            var answer = await workers.Workers(registration).Active!.FetchAsync(Url(site.Url("/x")), "GET", [], "cors", string.Empty, null,
                "same-origin", token).WaitAsync(token);

            // The script of the worker's own origin is imported, the local file is not.
            Assert.Equal("lib refused undefined", Encoding.UTF8.GetString(answer!.Body));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task An_idle_worker_stops_and_starts_again_for_the_next_event()
    {
        await using var site = new Site();
        site.Files["/sw.js"] = "let starts = 0; self.onfetch = (e) => e.respondWith(new Response('fresh ' + (++starts)));";
        // The idle timer runs on a clock the test moves: the worker stops exactly when the test lets the idle time pass, never
        // in between because the machine is busy.
        var time = new ManualTime();
        using var workers = new ServiceWorkers(Services(new HttpClientTransport())) { IdleTimeout = TimeSpan.FromSeconds(30), Time = time };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        // Each worker start creates a realm with all bindings: on a busy machine a step can take several seconds.
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var registration = await workers.RegisterAsync(Url(site.Url("/")), Url(site.Url("/sw.js")), Url(site.Url("/"))).WaitAsync(token);
        while (workers.Workers(registration).Active is not { State: ServiceWorkerState.Activated })
        {
            Assert.NotEqual(ServiceWorkerState.Redundant, workers.Workers(registration).Installing?.State);
            await Task.Delay(10, token);
        }

        var active = workers.Workers(registration).Active!;
        var first = await active.FetchAsync(Url(site.Url("/x")), "GET", [], "cors", string.Empty, null, "same-origin", token).WaitAsync(token);
        var second = await active.FetchAsync(Url(site.Url("/x")), "GET", [], "cors", string.Empty, null, "same-origin", token).WaitAsync(token);
        Assert.True(active.IsRunning);
        time.Advance(TimeSpan.FromSeconds(29));
        Assert.True(active.IsRunning);
        time.Advance(TimeSpan.FromSeconds(1));
        while (active.IsRunning)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(10, token);
        }

        var afterRestart = await active.FetchAsync(Url(site.Url("/x")), "GET", [], "cors", string.Empty, null, "same-origin", token).WaitAsync(token);

        Assert.Equal("fresh 1", Encoding.UTF8.GetString(first!.Body));
        Assert.Equal("fresh 2", Encoding.UTF8.GetString(second!.Body));
        Assert.Equal("fresh 1", Encoding.UTF8.GetString(afterRestart!.Body));
        Assert.Equal(2, active.Starts);
        Assert.Equal(1, site.Count("/sw.js"));
    }

    [Fact]
    public void Only_https_and_localhost_are_secure_contexts()
    {
        Assert.True(ServiceWorkers.IsSecure(Url("https://example.com/")));
        Assert.True(ServiceWorkers.IsSecure(Url("http://localhost:8080/")));
        Assert.True(ServiceWorkers.IsSecure(Url("http://app.localhost/")));
        Assert.True(ServiceWorkers.IsSecure(Url("http://127.0.0.1:5000/")));
        Assert.True(ServiceWorkers.IsSecure(Url("http://[::1]/")));
        Assert.False(ServiceWorkers.IsSecure(Url("http://example.com/")));
        Assert.False(ServiceWorkers.IsSecure(Url("http://192.168.1.2/")));
        Assert.False(ServiceWorkers.IsSecure(Url("file:///tmp/a.html")));
    }

    private static string Versioned(string version, bool skipWaiting) => $$"""
        self.addEventListener('install', (e) => { {{(skipWaiting ? "self.skipWaiting();" : string.Empty)}} });
        self.addEventListener('activate', (e) => e.waitUntil(self.clients.claim()));
        self.addEventListener('fetch', (e) => {
          const path = new URL(e.request.url).pathname;
          if (path === '/version') e.respondWith(new Response('{{version}}'));
          if (path === '/redirect') e.respondWith(fetch(e.request));
          if (path === '/forged') {
            // A response whose url claims another origin.
            const response = new Response('<!DOCTYPE html><script>console.log("document " + location.href); console.log("done");</script>',
              { headers: { 'Content-Type': 'text/html' } });
            Object.defineProperty(response, 'url', { value: 'http://localhost:' + new URL(e.request.url).port + '/elsewhere' });
            e.respondWith(response);
          }
        });
        """;

    private static Url Url(string href) => Fakes.Url(href);

    private static EngineServices Services(IHttpTransport http) => Fakes.Services() with
    {
        Http = http,
        Html = new AngleSharpHtmlParser(),
        HttpCache = new MemoryHttpCache(),
        CssParser = new AngleSharpCssParser(),
        StyleEngine = parser => new AngleSharpStyleEngine(parser),
        Script = new JintScriptEngine(),
        CacheStore = new MemoryCacheStore(),
    };

    /// <summary>A clock the test moves: its timers fire on <see cref="Advance"/>, on the test's thread; timers may be created
    /// and disposed on any thread.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly Lock _lock = new();
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock)
            {
                return _now;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            lock (_lock)
            {
                var timer = new ManualTimer(this, callback, state, _now + dueTime);
                _timers.Add(timer);
                return timer;
            }
        }

        /// <summary>Moves the clock and fires the one-shot timers that are due, outside the clock's lock.</summary>
        public void Advance(TimeSpan time)
        {
            List<ManualTimer> due;
            lock (_lock)
            {
                _now += time;
                due = _timers.Where(t => t.Due <= _now).ToList();
                _timers.RemoveAll(due.Contains);
            }

            foreach (var timer in due)
            {
                timer.Fire();
            }
        }

        private sealed class ManualTimer(ManualTime owner, TimerCallback callback, object? state, DateTimeOffset due) : ITimer
        {
            public DateTimeOffset Due { get; } = due;

            public void Fire() => callback(state);

            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

            public void Dispose()
            {
                lock (owner._lock)
                {
                    owner._timers.Remove(this);
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>The local server: its files by path (changeable), "data" and "other" text files, and /live with a counter.</summary>
    private sealed class Site : IAsyncDisposable
    {
        private readonly ConcurrentDictionary<string, int> _counts = new();
        private LocalHttpServer? _server;
        private int _live;

        public Site()
        {
            _server = new LocalHttpServer(async (request, socket) =>
            {
                var path = request.Target.Split('?')[0];
                _counts.AddOrUpdate(path, 1, (_, n) => n + 1);
                var response = path switch
                {
                    "/page" => LocalHttpServer.Response("HTTP/1.1 200 OK", PageHtml.Replace("{port}", Port.ToString(CultureInfo.InvariantCulture)),
                        ("Content-Type", "text/html; charset=utf-8"), ("Set-Cookie", "k=v")),
                    "/redirect" => LocalHttpServer.Response("HTTP/1.1 302 Found", "", ("Location", "/flagged")),
                    "/flagged" => LocalHttpServer.Response("HTTP/1.1 200 OK", "<!DOCTYPE html><p>flagged", ("Content-Type", "text/html")),
                    "/cookie" => LocalHttpServer.Response("HTTP/1.1 200 OK", request.Header("Cookie") ?? "none", ("Content-Type", "text/plain")),
                    "/go" => LocalHttpServer.Response("HTTP/1.1 302 Found", "",
                        ("Location", $"http://localhost:{Port.ToString(CultureInfo.InvariantCulture)}/page?landing")),
                    "/echo" => LocalHttpServer.Response("HTTP/1.1 200 OK", $"{request.Header("Content-Type")}|{Encoding.UTF8.GetString(request.Body)}",
                        ("Content-Type", "text/plain")),
                    "/style.css" => LocalHttpServer.Response("HTTP/1.1 200 OK", "body { color: rgb(1, 2, 3); }", ("Content-Type", "text/css")),
                    "/data.txt" => LocalHttpServer.Response("HTTP/1.1 200 OK", "data", ("Content-Type", "text/plain")),
                    "/other.txt" => LocalHttpServer.Response("HTTP/1.1 200 OK", "other", ("Content-Type", "text/plain")),
                    "/live" => LocalHttpServer.Response("HTTP/1.1 200 OK", $"live-{Interlocked.Increment(ref _live)}",
                        ("Content-Type", "text/plain"), ("Cache-Control", "no-store")),
                    // Fresh for an hour in the HTTP cache: the update check must still see a changed worker script.
                    _ when Files.TryGetValue(path, out var script) => LocalHttpServer.Response("HTTP/1.1 200 OK", script,
                        ("Content-Type", "text/javascript"), ("Cache-Control", "max-age=3600")),
                    _ => LocalHttpServer.Response("HTTP/1.1 404 Not Found", "", ("Content-Type", "text/plain")),
                };
                await socket.SendAsync(response);
            });
            Port = _server.Port;
        }

        public ConcurrentDictionary<string, string> Files { get; } = new();

        public int Port { get; }

        public string Url(string path) => $"http://127.0.0.1:{Port}{path}";

        public int Count(string path) => _counts.GetValueOrDefault(path);

        public async Task StopAsync()
        {
            if (_server is { } server)
            {
                _server = null;
                await server.DisposeAsync();
            }
        }

        public async ValueTask DisposeAsync() => await StopAsync();
    }

    /// <summary>One engine with one page; each navigation collects the page's console lines until "done".</summary>
    private sealed class Session : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private int _navigation;

        private Session(IEngineConnection connection) => _connection = connection;

        /// <summary>A page of an engine on <paramref name="script"/> (Jint without one).</summary>
        public static async Task<Session> StartAsync(Site site, IUrlCheck? urlCheck = null, IScriptEngine? script = null)
        {
            var services = Services(new HttpClientTransport());
            var connection = InProcessEngine.Start(services with { UrlCheck = urlCheck, Script = script ?? services.Script });
            await connection.SendAsync(new CreatePage(Page, 400, 300, 1), TestContext.Current.CancellationToken);
            return new Session(connection);
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        public Task<List<string>> NavigateAsync(string url) => ReadUntilDoneAsync(_connection, new NavigationId(++_navigation), url);

        /// <summary>Shows the host's HTML (#1458) and collects its console lines until it logs "done".</summary>
        public async Task<List<string>> LoadHtmlAsync(string html, string baseUrl)
        {
            var navigation = new NavigationId(++_navigation);
            await _connection.SendAsync(new LoadHtml(Page, navigation, html, baseUrl), TestContext.Current.CancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            return await ReadAsync(_connection, navigation, [], timeout.Token);
        }

        public static async Task<List<string>> ReadUntilDoneAsync(IEngineConnection connection, NavigationId navigation, string url)
        {
            var token = TestContext.Current.CancellationToken;
            await connection.SendAsync(new Navigate(Page, navigation, url), token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            // Each worker start creates a realm with all bindings: on a busy machine (test assemblies in parallel) a step can
            // take several seconds.
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var lines = new List<string>();
            try
            {
                return await ReadAsync(connection, navigation, lines, timeout.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException($"The page did not log \"done\"; it logged: {string.Join(" | ", lines)}");
            }
        }

        private static async Task<List<string>> ReadAsync(IEngineConnection connection, NavigationId navigation, List<string> lines,
            CancellationToken timeout)
        {
            var token = TestContext.Current.CancellationToken;
            await foreach (var message in connection.ReadMessagesAsync(timeout))
            {
                Assert.False(message is EngineFault, $"The engine faulted: {message}");
                switch (message)
                {
                    case FrameReady frame:
                        await connection.SendAsync(new FrameAck(Page, frame.FrameId), token);
                        break;
                    case NavigationFailed failed when failed.Navigation == navigation:
                        throw new InvalidOperationException($"The navigation failed ({failed.Error}, {failed.Url}): {failed.Message}");
                    case ConsoleMessage { Text: "done" }:
                        return lines;
                    case ConsoleMessage console:
                        lines.Add(console.Text);
                        break;
                }
            }

            throw new TimeoutException($"The page did not log \"done\"; it logged: {string.Join(" | ", lines)}");
        }

        public async ValueTask DisposeAsync() => await _connection.DisposeAsync();
    }

    /// <summary>A transport that answers every URL with the same HTML page.</summary>
    private sealed class SinglePage(byte[] html) : IHttpTransport
    {
        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            var headers = new HeaderList();
            headers.Add("Content-Type", "text/html; charset=utf-8");
            return Task.FromResult(new HttpResponse
            {
                Url = request.Url, Status = 200, StatusText = "OK", Headers = headers, Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(html),
            });
        }
    }
}
