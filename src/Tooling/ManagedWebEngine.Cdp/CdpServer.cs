using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ManagedWebEngine.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManagedWebEngine.Cdp;

/// <summary>Where the server listens and the viewport of new targets in CSS px.</summary>
public sealed record CdpServerOptions
{
    /// <summary>The IP address to bind to; only the local machine by default.</summary>
    public string Address { get; init; } = "127.0.0.1";

    /// <summary>The TCP port; 0 picks a free one (see <see cref="CdpServer.Port"/>).</summary>
    public int Port { get; init; } = 9222;

    public int Width { get; init; } = 1024;

    public int Height { get; init; } = 768;

    /// <summary>
    /// The user agent Browser.getVersion and /json/version report: the engine's own identity (#1274); the host passes the one
    /// of its engine's options, so both are the same string.
    /// </summary>
    public string UserAgent { get; init; } = UserAgents.Own(new UserAgentOptions()).UserAgent;
}

/// <summary>
/// A minimal Chrome DevTools Protocol server on Kestrel: the HTTP endpoints <c>/json/version</c>, <c>/json/list</c> (also
/// <c>/json</c>) and <c>/json/new</c>, the browser WebSocket and one WebSocket per page. Every target is a page of the
/// given engine, reached only through the host messages.
/// </summary>
public sealed class CdpServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly CdpBrowser _browser;

    private readonly string _address;

    private CdpServer(WebApplication app, CdpBrowser browser, string address)
    {
        _app = app;
        _browser = browser;
        _address = address;
    }

    /// <summary>The port the server listens on.</summary>
    public int Port { get; private set; }

    /// <summary>The URL of the browser WebSocket.</summary>
    public string BrowserWebSocketUrl => $"ws://{HostAndPort}/devtools/browser/{_browser.Id}";

    /// <summary>Completes when a client sent <c>Browser.close</c>.</summary>
    public Task Closed => _browser.Closed;

    private string HostAndPort => $"{_address}:{Port}";

    /// <summary>Starts the server; it uses the engine connection's one reader until disposed.</summary>
    public static async Task<CdpServer> StartAsync(IEngineConnection engine, CdpServerOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(options);
        var address = IPAddress.Parse(options.Address);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        // A library server leaves Ctrl+C and SIGTERM to the program (the default console lifetime would take them over).
        builder.Services.AddSingleton<IHostLifetime, NoLifetime>();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(address, options.Port));
        var app = builder.Build();
        app.UseWebSockets();

        var browser = new CdpBrowser(engine, options.Width, options.Height, options.UserAgent);
        var server = new CdpServer(app, browser, options.Address);
        app.Run(server.HandleAsync);
        await app.StartAsync(cancellationToken).ConfigureAwait(false);

        var bound = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        server.Port = new Uri(bound).Port;
        browser.Start();
        return server;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync().ConfigureAwait(false);
        await _browser.DisposeAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }

    private async Task HandleAsync(HttpContext context)
    {
        // As Chrome's debugging server: against DNS rebinding only an IP literal or localhost as Host, and no WebSocket from
        // a web page (browsers always send Origin, CDP clients do not).
        if (!IsAllowedHost(context.Request.Host.Host))
        {
            await WriteErrorAsync(context, StatusCodes.Status403Forbidden,
                "Host header is specified and is not an IP address or localhost.").ConfigureAwait(false);
            return;
        }

        var path = context.Request.Path.Value?.TrimEnd('/') ?? string.Empty;
        if (context.WebSockets.IsWebSocketRequest)
        {
            if (context.Request.Headers.Origin.Count > 0)
            {
                await WriteErrorAsync(context, StatusCodes.Status403Forbidden,
                    "Rejected a WebSocket connection with an Origin header; connections from web pages are not allowed.")
                    .ConfigureAwait(false);
                return;
            }

            CdpTarget? target = null;
            if (path == $"/devtools/browser/{_browser.Id}"
                || (path.StartsWith("/devtools/page/", StringComparison.Ordinal)
                    && (target = _browser.FindTarget(path["/devtools/page/".Length..])) is not null))
            {
                using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
                await _browser.RunClientAsync(socket, target, context.RequestAborted).ConfigureAwait(false);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        switch (path)
        {
            case "/json/version":
                await WriteJsonAsync(context, new JsonObject
                {
                    ["Browser"] = CdpBrowser.Product,
                    ["Protocol-Version"] = CdpBrowser.ProtocolVersion,
                    ["User-Agent"] = _browser.UserAgent,
                    ["V8-Version"] = string.Empty,
                    ["WebKit-Version"] = string.Empty,
                    ["webSocketDebuggerUrl"] = BrowserWebSocketUrl,
                }).ConfigureAwait(false);
                break;

            case "/json" or "/json/list":
                await WriteJsonAsync(context, new JsonArray([.. _browser.Targets().Select(TargetJson)])).ConfigureAwait(false);
                break;

            case "/json/new" when !HttpMethods.IsPut(context.Request.Method):
                // PUT only (as Chrome since version 111), so a web page cannot open targets with a plain cross-site GET.
                await WriteErrorAsync(context, StatusCodes.Status405MethodNotAllowed,
                    "Using unsafe HTTP verb GET to invoke /json/new. This action supports only PUT verb.").ConfigureAwait(false);
                break;

            case "/json/new":
                // As in Chrome: the whole query string is the URL, e.g. /json/new?https://example.org/.
                var query = context.Request.QueryString.Value;
                var url = string.IsNullOrEmpty(query) || query == "?" ? "about:blank" : Uri.UnescapeDataString(query[1..]);
                var (created, _) = await _browser.CreateTargetAsync(url, null, null).ConfigureAwait(false);
                await WriteJsonAsync(context, TargetJson(created)).ConfigureAwait(false);
                break;

            default:
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                break;
        }
    }

    private JsonObject TargetJson(CdpTarget target)
    {
        var info = target.Info();
        return new JsonObject
        {
            ["description"] = string.Empty,
            ["devtoolsFrontendUrl"] = string.Empty,
            ["id"] = target.Id,
            ["title"] = info.Title,
            ["type"] = "page",
            ["url"] = info.Url,
            ["webSocketDebuggerUrl"] = $"ws://{HostAndPort}/devtools/page/{target.Id}",
        };
    }

    private static bool IsAllowedHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(host.Trim('[', ']'), out _);

    private static Task WriteErrorAsync(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/plain; charset=UTF-8";
        return context.Response.WriteAsync(message, Encoding.UTF8);
    }

    private static Task WriteJsonAsync(HttpContext context, JsonNode json)
    {
        context.Response.ContentType = "application/json; charset=UTF-8";
        return context.Response.WriteAsync(json.ToJsonString(), Encoding.UTF8);
    }
}

/// <summary>A host lifetime that does nothing: the server starts and stops only through <see cref="CdpServer"/>.</summary>
internal sealed class NoLifetime : IHostLifetime
{
    public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
