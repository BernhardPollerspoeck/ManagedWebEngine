using System.Collections.Concurrent;
using System.Net;
using ManagedWebEngine.Core;
using ManagedWebEngine.Host.Headless;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManagedWebEngine.Host.Web;

/// <summary>
/// The test browser's server on Kestrel: serves the client page (<c>/</c>, <c>/app.js</c>, <c>/app.css</c>) and the WebSocket
/// <c>/ws</c>. Every WebSocket (browser tab) gets its own page on one shared engine; the page is closed with the socket.
/// One pump reads the engine's messages and hands them to the tab of their page (its own page or its split view's test page).
/// The server keeps the engine-wide User-Agent mask list (#1276) in memory for its lifetime: every tab sends it to its page at
/// creation and on every change.
/// </summary>
internal sealed class WebHostServer : IAsyncDisposable
{
    /// <summary>The largest upload of chosen or dropped files (#1424).</summary>
    private const long MaxUploadBytes = 2L * 1024 * 1024 * 1024;

    private static readonly Dictionary<string, string> ClientFiles = new()
    {
        ["/"] = "index.html",
        ["/index.html"] = "index.html",
        ["/app.js"] = "app.js",
        ["/app.css"] = "app.css",
    };

    private readonly WebApplication _app;
    private readonly IEngineConnection _engine;
    private readonly ConcurrentDictionary<int, BrowserTab> _tabs = new();
    // The split views' mask test pages, by page: their messages go to the tab that opened them.
    private readonly ConcurrentDictionary<int, BrowserTab> _testPages = new();
    private readonly Lock _masksLock = new();
    // Guarded by _masksLock.
    private readonly SortedSet<string> _maskSites = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private readonly string _address;
    private Task _pump = Task.CompletedTask;
    private int _nextPage;

    private WebHostServer(WebApplication app, IEngineConnection engine, string address)
    {
        _app = app;
        _engine = engine;
        _address = address;
    }

    /// <summary>The port the server listens on.</summary>
    public int Port { get; private set; }

    /// <summary>The URL to open in a browser.</summary>
    public string Url => $"http://{(_address.Contains(':') ? $"[{_address}]" : _address)}:{Port}/";

    /// <summary>The pages open right now: one per connected browser tab.</summary>
    public int PageCount => _tabs.Count;

    /// <summary>The split views' mask test pages open right now.</summary>
    public int TestPageCount => _testPages.Count;

    /// <summary>The mask list: the sites whose pages every tab loads with the masked (Firefox) identity.</summary>
    public UserAgentMaskSite[] MaskSites
    {
        get
        {
            lock (_masksLock)
            {
                return [.. _maskSites.Select(site => new UserAgentMaskSite(site))];
            }
        }
    }

    /// <summary>
    /// Puts a site on the mask list or takes it off; on a change every tab sends the new list to its page. The distribution
    /// ends only with the server, not with the tab that asked, so no tab keeps an old list.
    /// </summary>
    public async Task SetMaskedAsync(string site, bool masked)
    {
        site = site.Trim().TrimEnd('.').ToLowerInvariant();
        bool changed;
        lock (_masksLock)
        {
            changed = site.Length > 0 && (masked ? _maskSites.Add(site) : _maskSites.Remove(site));
        }

        if (changed)
        {
            foreach (var tab in _tabs.Values)
            {
                await tab.SendMasksAsync(_stop.Token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A new page for the split view of <paramref name="tab"/>: its messages go to the tab.</summary>
    public PageId OpenTestPage(BrowserTab tab)
    {
        var page = new PageId(Interlocked.Increment(ref _nextPage));
        _testPages[page.Value] = tab;
        return page;
    }

    /// <summary>The test page is closed: its messages still on the way are dropped (frames released by the pump).</summary>
    public void CloseTestPage(PageId page) => _testPages.TryRemove(page.Value, out _);

    /// <summary>The <c>file:</c> URL of the start page next to the program.</summary>
    public static string StartPageUrl => new Uri(Path.Combine(AppContext.BaseDirectory, "StartPage.html")).AbsoluteUri;

    public static async Task<WebHostServer> StartAsync(WebHostOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var address = IPAddress.Parse(options.Address);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        // The program owns Ctrl+C and SIGTERM (the default console lifetime would take them over).
        builder.Services.AddSingleton<IHostLifetime, NoLifetime>();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(address, options.Port));
        var app = builder.Build();
        app.UseWebSockets();

        WebHostServer? server = null;
        var engine = HeadlessEngine.Start(options.SystemFonts, (page, timings) => server?.OnTimings(page, timings));
        server = new WebHostServer(app, engine, options.Address);
        app.Run(server.HandleAsync);
        try
        {
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await engine.DisposeAsync().ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        var bound = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        server.Port = new Uri(bound).Port;
        server._pump = Task.Run(server.PumpAsync);
        return server;
    }

    public async ValueTask DisposeAsync()
    {
        // The stop token ends the open tabs (their WebSocket handlers) and the pump first, so Kestrel does not wait for
        // open browser tabs until its shutdown timeout.
        await _stop.CancelAsync().ConfigureAwait(false);
        await _app.StopAsync().ConfigureAwait(false);
        try
        {
            await _pump.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        await _engine.DisposeAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "/";
        if (path == "/ws")
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            // Only the client page served here may connect: a page of another site must not drive the engine.
            var origin = context.Request.Headers.Origin.ToString();
            if (origin.Length > 0 && (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri)
                    || !string.Equals(originUri.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
            var page = new PageId(Interlocked.Increment(ref _nextPage));
            // A popup of the tab (#1270) becomes another page of the session, registered here so its messages reach it.
            var tab = new BrowserTab(this, _engine, page, socket, StartPageUrl)
            {
                NextPage = () => new PageId(Interlocked.Increment(ref _nextPage)),
                Register = (popup, popupTab) => _tabs[popup.Value] = popupTab,
                Unregister = popup => _tabs.TryRemove(popup.Value, out _),
            };
            _tabs[page.Value] = tab;
            try
            {
                using var stopOrAbort = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, _stop.Token);
                await tab.RunAsync(stopOrAbort.Token).ConfigureAwait(false);
            }
            finally
            {
                await tab.CloseAsync().ConfigureAwait(false);
                _tabs.TryRemove(page.Value, out _);
            }

            return;
        }

        if (path.StartsWith("/upload/", StringComparison.Ordinal))
        {
            // The client's files for the page's open file request (#1273), multipart; only from the client page served here.
            var uploadOrigin = context.Request.Headers.Origin.ToString();
            if (!HttpMethods.IsPost(context.Request.Method) || !context.Request.HasFormContentType
                || (uploadOrigin.Length > 0 && (!Uri.TryCreate(uploadOrigin, UriKind.Absolute, out var uploadUri)
                    || !string.Equals(uploadUri.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase))))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            // Uploads up to 2 GB (#1424: a dropped video), about what the engine can hold of a file in memory; Kestrel's default
            // of 30 MB and the form's 128 MB would refuse them.
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodySize)
            {
                bodySize.MaxRequestBodySize = MaxUploadBytes;
            }

            var form = await context.Request.ReadFormAsync(
                new Microsoft.AspNetCore.Http.Features.FormOptions { MultipartBodyLengthLimit = MaxUploadBytes }, context.RequestAborted).ConfigureAwait(false);
            var token = path["/upload/".Length..];
            foreach (var tab in _tabs.Values)
            {
                if (await tab.UploadAsync(token, form.Files, context.RequestAborted).ConfigureAwait(false))
                {
                    context.Response.StatusCode = StatusCodes.Status204NoContent;
                    return;
                }
            }

            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!ClientFiles.TryGetValue(path, out var file))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await using var resource = typeof(WebHostServer).Assembly.GetManifestResourceStream($"ManagedWebEngine.Host.Web.wwwroot.{file}")!;
        context.Response.ContentType = Path.GetExtension(file) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            _ => "text/css; charset=utf-8",
        };
        context.Response.Headers.CacheControl = "no-cache";
        await resource.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
    }

    private void OnTimings(PageId page, RenderTimings timings)
    {
        if (_tabs.TryGetValue(page.Value, out var tab))
        {
            tab.Post(timings);
        }
    }

    private async Task PumpAsync()
    {
        await foreach (var message in _engine.ReadMessagesAsync(_stop.Token).ConfigureAwait(false))
        {
            if (_tabs.TryGetValue(message.Page.Value, out var tab) || _testPages.TryGetValue(message.Page.Value, out tab))
            {
                tab.Post(message);
            }
            else if (message is FrameReady frame)
            {
                // The tab is gone: release the buffer so the engine is not left waiting.
                await _engine.SendAsync(new FrameAck(frame.Page, frame.FrameId), _stop.Token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A host lifetime that does nothing: the server starts and stops only through <see cref="WebHostServer"/>.</summary>
    private sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
