using System.Text;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Images;
using ManagedWebEngine.Net;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The page's icon (#1298): which link the engine chooses, the /favicon.ico fallback, a missing or broken icon, a script that
/// changes the icon, and the schemes that fetch none. Local pages from a fake transport, the real parser and Jint; the fake
/// image decoder reads the size of a square icon from its bytes ("icon:48"), anything else is undecodable.
/// </summary>
public sealed class FaviconTests : IAsyncDisposable
{
    private const string Origin = "https://icon.test/";

    [Fact]
    public void The_smallest_icon_at_least_32_px_wins_then_one_without_sizes_then_the_largest_smaller_one()
    {
        var links = """
            <link rel="icon" href="16.png" sizes="16x16">
            <link rel="shortcut icon" href="48.png" sizes="48x48">
            <link rel="icon" href="any.png">
            <link rel="icon" href="128.png" sizes="128x128 256x256">
            <link rel="apple-touch-icon" href="touch.png" sizes="32x32">
            """;

        Assert.Equal(Origin + "48.png", Choose(links));
        Assert.Equal(Origin + "128.png", Choose(links, deviceScale: 2));
        Assert.Equal(Origin + "any.png", Choose("<link rel=icon href=16.png sizes=16x16><link rel=icon href=any.png>"));
        Assert.Equal(Origin + "24.png", Choose("<link rel=icon href=16.png sizes=16x16><link rel=icon href=24.png sizes=24x24>"));
        Assert.Equal(Origin + "second.png", Choose("<link rel=icon href=first.png><link rel=icon href=second.png>"));
    }

    [Fact]
    public void An_svg_icon_is_preferred_and_a_link_of_an_unknown_type_is_skipped()
    {
        var links = """
            <link rel="icon" href="32.png" sizes="32x32" type="image/png">
            <link rel="icon" href="icon.svg" type="image/svg+xml">
            <link rel="icon" href="icon.xyz" type="image/x-unknown" sizes="32x32">
            """;

        Assert.Equal(Origin + "icon.svg", Choose(links));
        Assert.Equal(Origin + "32.png", Choose(links, svgSupported: false));
        Assert.Equal(Origin + "plain.svg", Choose("<link rel=icon href=32.png sizes=32x32><link rel=icon href=plain.svg>"));
        Assert.Equal(Origin + "32.png", Choose("<link rel=icon href=icon.xyz type=image/x-unknown><link rel=icon href=32.png type=image/png>"));
    }

    [Fact]
    public void An_http_page_without_icon_links_falls_back_to_favicon_ico_of_its_origin()
    {
        Assert.Equal(Origin + "favicon.ico", Choose("<link rel=stylesheet href=a.css>", page: Origin + "deep/page.html"));
        Assert.Equal("http://plain.test:8080/favicon.ico", Choose("", page: "http://plain.test:8080/a/b"));
    }

    [Fact]
    public void A_file_data_or_about_page_fetches_no_icon_except_a_data_icon_of_a_link()
    {
        const string dataIcon = "data:image/png;base64,aWNvbjozMg==";
        foreach (var page in new[] { "file:///home/me/page.html", "data:text/html,page", "about:blank" })
        {
            Assert.Null(Choose("", page: page));
            Assert.Null(Choose("<link rel=icon href=https://icon.test/a.png>", page: page));
            Assert.Equal(dataIcon, Choose($"<link rel=icon href=https://icon.test/a.png><link rel=icon href=\"{dataIcon}\" sizes=16x16>", page: page));
        }
    }

    [Fact]
    public void A_large_icon_is_scaled_down_to_64_px_keeping_its_aspect_ratio()
    {
        var scaled = Favicons.ScaleDown(new Bitmap(256, 128, 256 * 4, Enumerable.Repeat((byte)200, 256 * 128 * 4).ToArray()), 64);

        Assert.Equal((64, 32), (scaled.Width, scaled.Height));
        Assert.All(scaled.Pixels.ToArray(), value => Assert.Equal(200, value));
        var small = new Bitmap(16, 16, 64, new byte[16 * 64]);
        Assert.Same(small, Favicons.ScaleDown(small, 64));
    }

    [Fact]
    public async Task The_chosen_icon_is_fetched_decoded_scaled_and_sent_as_png()
    {
        var site = new Site
        {
            [Origin + "index.html"] = Html("<link rel=icon href=small.png sizes=16x16><link rel=icon href=big.png sizes=100x100>"),
            [Origin + "small.png"] = Icon(16),
            [Origin + "big.png"] = Icon(100),
        };

        var (icons, console) = await LoadAsync(site, expectedIcons: 1);

        var icon = Assert.Single(icons);
        Assert.Equal(Origin + "big.png", icon.Url);
        Assert.Equal((64, 64), PngSize(icon.Png));
        Assert.DoesNotContain(Origin + "small.png", site.Requests);
        Assert.DoesNotContain(Origin + "favicon.ico", site.Requests);
        Assert.Empty(console);
    }

    [Fact]
    public async Task Without_icon_links_the_page_gets_its_favicon_ico()
    {
        var site = new Site
        {
            [Origin + "index.html"] = Html(""),
            [Origin + "favicon.ico"] = Icon(32),
        };

        var (icons, _) = await LoadAsync(site, expectedIcons: 1);

        Assert.Equal(Origin + "favicon.ico", Assert.Single(icons).Url);
        Assert.Equal((32, 32), PngSize(icons[0].Png));
    }

    [Theory]
    [InlineData("<link rel=icon href=missing.png>", "missing.png")]
    [InlineData("<link rel=icon href=broken.png>", "broken.png")]
    [InlineData("", "favicon.ico")]
    public async Task A_missing_or_undecodable_icon_gives_no_icon_and_no_console_message(string links, string requested)
    {
        var site = new Site
        {
            [Origin + "index.html"] = Html(links + "<script>console.log('ran')</script>"),
            [Origin + "broken.png"] = new(Encoding.UTF8.GetBytes("not an image"), "image/png"),
        };

        var (icons, console) = await LoadAsync(site, expectedIcons: 0, untilRequested: Origin + requested);

        Assert.Empty(icons);
        Assert.Equal(["ran"], console.Select(m => m.Text));
    }

    [Fact]
    public async Task A_script_that_changes_the_href_of_the_icon_link_sends_the_new_icon()
    {
        var site = new Site
        {
            [Origin + "index.html"] = Html("""
                <link id=icon rel=icon href=first.png>
                <script>setTimeout(() => document.getElementById('icon').href = 'unread.png', 50)</script>
                """),
            [Origin + "first.png"] = Icon(16),
            [Origin + "unread.png"] = Icon(24),
        };

        var (icons, _) = await LoadAsync(site, expectedIcons: 2);

        Assert.Equal([Origin + "first.png", Origin + "unread.png"], icons.Select(i => i.Url));
        Assert.Equal((24, 24), PngSize(icons[1].Png));
    }

    [Fact]
    public async Task A_script_that_adds_an_icon_link_sends_its_icon()
    {
        var site = new Site
        {
            [Origin + "index.html"] = Html("""
                <link rel=icon href=first.png>
                <script>setTimeout(() => {
                  const link = document.createElement('link');
                  link.rel = 'icon'; link.type = 'image/png'; link.href = 'badge.png';
                  document.head.appendChild(link);
                }, 50)</script>
                """),
            [Origin + "first.png"] = Icon(16),
            [Origin + "badge.png"] = Icon(20),
        };

        var (icons, _) = await LoadAsync(site, expectedIcons: 2);

        Assert.Equal(Origin + "badge.png", icons[^1].Url);
    }

    private static string? Choose(string links, string page = Origin + "index.html", float deviceScale = 1, bool svgSupported = true)
    {
        var url = Fakes.Url(page);
        var document = new AngleSharpHtmlParser()
            .ParseDocument(Encoding.UTF8.GetBytes($"<!DOCTYPE html><html><head>{links}</head><body></body></html>"), new HtmlParseOptions(url))
            .Document;
        return Favicons.Choose(document, url, deviceScale, svgSupported)?.Href;
    }

    private static (int Width, int Height) PngSize(byte[] png) =>
        (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));

    private IEngineConnection? _connection;

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }

    private static Resource Html(string head) =>
        new(Encoding.UTF8.GetBytes($"<!DOCTYPE html><html><head>{head}</head><body>page</body></html>"), "text/html; charset=utf-8");

    private static Resource Icon(int size) => new(Encoding.ASCII.GetBytes($"icon:{size}"), "image/png");

    /// <summary>
    /// Navigates to index.html and collects the icons and console messages until the page is complete and
    /// <paramref name="expectedIcons"/> icons arrived (and <paramref name="untilRequested"/> was requested and answered), then
    /// a short while longer for icons that should not come.
    /// </summary>
    private async Task<(List<FaviconChanged> Icons, List<ConsoleMessage> Console)> LoadAsync(Site site, int expectedIcons,
        string? untilRequested = null)
    {
        var services = Fakes.Services() with
        {
            Http = site,
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
            Images = new SizeDecoder(),
        };
        _connection = InProcessEngine.Start(services);
        var page = new PageId(1);
        await _connection.SendAsync(new CreatePage(page, 400, 300, 1), TestContext.Current.CancellationToken);
        await _connection.SendAsync(new Navigate(page, new NavigationId(1), Origin + "index.html"), TestContext.Current.CancellationToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var icons = new List<FaviconChanged>();
        var console = new List<ConsoleMessage>();
        var complete = false;
        DateTime? settleUntil = null;
        try
        {
            await foreach (var message in _connection.ReadMessagesAsync(timeout.Token))
            {
                Assert.False(message is EngineFault, (message as EngineFault)?.Message);
                switch (message)
                {
                    case FrameReady frame:
                        await _connection.SendAsync(new FrameAck(page, frame.FrameId), TestContext.Current.CancellationToken);
                        break;
                    case FaviconChanged icon:
                        icons.Add(icon);
                        break;
                    case ConsoleMessage line:
                        console.Add(line);
                        break;
                    case LoadStateChanged { State: LoadState.Complete }:
                        complete = true;
                        break;
                }

                if (settleUntil is null && complete && icons.Count >= expectedIcons
                    && (untilRequested is null || site.Answered.Contains(untilRequested)))
                {
                    // Long enough for a decode and a message after the last fetch; the frame acks keep messages coming.
                    settleUntil = DateTime.UtcNow + TimeSpan.FromMilliseconds(300);
                    timeout.CancelAfter(TimeSpan.FromMilliseconds(300));
                }
            }
        }
        catch (OperationCanceledException) when (settleUntil is not null && !TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            // Settled.
        }

        Assert.True(settleUntil is not null, $"Timed out with {icons.Count} icons, complete: {complete}.");
        return (icons, console);
    }

    private sealed record Resource(byte[] Body, string ContentType);

    /// <summary>Serves resources by their full URL; anything else is a 404.</summary>
    private sealed class Site : Dictionary<string, Resource>, IHttpTransport
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Requests { get; } = new();

        public System.Collections.Concurrent.ConcurrentBag<string> Answered { get; } = new();

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.Url.Href);
            TryGetValue(request.Url.Href, out var resource);
            var headers = new HeaderList();
            headers.Add("Content-Type", resource?.ContentType ?? "text/plain");
            Answered.Add(request.Url.Href);
            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = resource is null ? 404 : 200,
                StatusText = resource is null ? "Not Found" : "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(resource?.Body ?? []),
            });
        }
    }

    /// <summary>Decodes "icon:N" to an opaque N by N bitmap; anything else is broken.</summary>
    private sealed class SizeDecoder : IImageDecoder
    {
        public ImageInfo? Probe(ReadOnlySpan<byte> data) => null;

        public Bitmap? Decode(ReadOnlySpan<byte> data, string? mimeTypeHint)
        {
            var text = Encoding.ASCII.GetString(data);
            if (!text.StartsWith("icon:", StringComparison.Ordinal) || !int.TryParse(text.AsSpan(5), out var size))
            {
                return null;
            }

            return new Bitmap(size, size, size * 4, Enumerable.Repeat((byte)255, size * size * 4).ToArray());
        }
    }
}
