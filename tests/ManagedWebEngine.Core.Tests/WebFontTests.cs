using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Core.Tests;

/// <summary>@font-face loading: text is laid out with the fallback first and again with the web font once it arrives.</summary>
public sealed class WebFontTests
{
    private static readonly Url FontUrl = Fakes.Url("https://example.test/fonts/web.ttf");

    [Fact]
    public async Task Text_is_laid_out_with_the_fallback_first_and_with_the_web_font_in_a_new_frame_after_it_arrives()
    {
        var log = new List<string>();
        var server = new FontServer(new byte[] { 0, 1, 0, 0 });
        await using var connection = Start(server, log, new FontFaceSource(FontUrl, null, "truetype"));
        var page = new PageId(1);

        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), "data:text/html,text"), TestContext.Current.CancellationToken);
        var first = await ReadUntilAsync<FrameReady>(connection, page);
        await server.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal("layout with Fallback", log.Last());
        Assert.Equal(FontUrl, server.RequestedUrl);
        Assert.Equal(RequestDestination.Font, server.Destination);

        server.Release();
        await connection.SendAsync(new FrameAck(page, first.FrameId), TestContext.Current.CancellationToken);
        await ReadUntilAsync<LoadStateChanged>(connection, page, m => m.State == LoadState.Complete);
        await ReadUntilAsync<FrameReady>(connection, page);

        Assert.Equal("layout with Web", log.Last());
    }

    [Fact]
    public async Task A_font_is_a_cors_request_and_a_cross_origin_font_without_allow_origin_does_not_load()
    {
        var log = new List<string>();
        var server = new FontServer(new byte[] { 0, 1, 0, 0 }, allowCors: false);
        server.Release();
        await using var connection = Start(server, log, new FontFaceSource(FontUrl, null, "truetype"));
        var page = new PageId(1);

        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), "data:text/html,text"), TestContext.Current.CancellationToken);
        await ReadUntilAsync<LoadStateChanged>(connection, page, m => m.State == LoadState.Complete);

        Assert.Equal((RequestMode.Cors, "null"), (server.Mode, server.Origin));
        Assert.DoesNotContain("layout with Web", log);
    }

    [Fact]
    public async Task A_broken_font_file_is_ignored_the_next_source_is_tried_and_without_one_the_fallback_stays()
    {
        var log = new List<string>();
        var server = new FontServer(new byte[] { 9, 9, 9, 9 });
        server.Release();
        var woff2 = new FontFaceSource(Fakes.Url("https://example.test/fonts/web.woff2"), null, "woff2");
        await using var connection = Start(server, log, woff2, new FontFaceSource(FontUrl, null, null));
        var page = new PageId(1);

        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), "data:text/html,text"), TestContext.Current.CancellationToken);
        await ReadUntilAsync<LoadStateChanged>(connection, page, m => m.State == LoadState.Complete);
        await ReadUntilAsync<FrameReady>(connection, page);

        // Both sources are fetched and both are broken: the fallback stays.
        Assert.Equal(FontUrl, server.RequestedUrl);
        Assert.Equal("layout with Fallback", log.Last());
    }

    [Fact]
    public async Task A_woff2_source_listed_before_a_woff_source_is_used()
    {
        var log = new List<string>();
        var server = new FontServer(new byte[] { 0, 1, 0, 0 });
        var woff2 = Fakes.Url("https://example.test/fonts/web.woff2");
        var woff = Fakes.Url("https://example.test/fonts/web.woff");
        await using var connection = Start(server, log, new FontFaceSource(woff2, null, "woff2"), new FontFaceSource(woff, null, "woff"));
        var page = new PageId(1);

        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), "data:text/html,text"), TestContext.Current.CancellationToken);
        var first = await ReadUntilAsync<FrameReady>(connection, page);
        await server.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        server.Release();
        await connection.SendAsync(new FrameAck(page, first.FrameId), TestContext.Current.CancellationToken);
        await ReadUntilAsync<LoadStateChanged>(connection, page, m => m.State == LoadState.Complete);
        await ReadUntilAsync<FrameReady>(connection, page);

        // The WOFF2 source loads, so the WOFF source after it is never fetched.
        Assert.Equal(woff2, server.RequestedUrl);
        Assert.Equal("layout with Web", log.Last());
    }

    private static IEngineConnection Start(FontServer server, List<string> log, params FontFaceSource[] sources)
    {
        IFontSystem? shaperFonts = null;
        var services = Fakes.Services() with
        {
            Http = server,
            Html = new StyleParser(),
            CssParser = new FontFaceCssParser(new FontFaceRule("Web", sources)),
            Fonts = new FakeFonts(),
            Shaper = fonts =>
            {
                shaperFonts = fonts;
                return new NoShaper();
            },
            Layout = layoutServices => new FontLayout(layoutServices, log, () => shaperFonts),
        };
        return InProcessEngine.Start(services);
    }

    /// <summary>Logs the face a text in font-family "Web, sans-serif" gets; checks the shaper shares the page fonts.</summary>
    private sealed class FontLayout(LayoutServices services, List<string> log, Func<IFontSystem?> shaperFonts) : ILayoutEngine
    {
        public FragmentTree Layout(Document document, in LayoutEnvironment environment)
        {
            Assert.Same(services.Fonts, shaperFonts());
            var face = services.Fonts.Match(new FontQuery(["Web", "sans-serif"], 400, FontSlant.Upright));
            log.Add($"layout with {face.FamilyName}");
            return new Fakes.LayoutEngine([]).Layout(document, environment);
        }

        public Node? HitTest(FragmentTree fragments, Point pointCssPx) => null;

        public TextPosition? HitTestText(FragmentTree fragments, Point pointCssPx) => null;

        public IReadOnlyList<Rect> GetSelectionRects(FragmentTree fragments, TextRange range) => [];
    }

    /// <summary>One fallback face; page fonts accept data that starts with 0x00010000 and match it by family.</summary>
    private sealed class FakeFonts : IFontSystem
    {
        private readonly List<FontFace> _faces = [];

        public FakeFonts() => Fallback = Add("Fallback", ReadOnlyMemory<byte>.Empty);

        public FontFace Fallback { get; }

        public FontFace Match(in FontQuery query) => Fallback;

        public FontFace? MatchForCodePoint(int codePoint, in FontQuery query, string? language) => Fallback;

        public FontFace Load(ReadOnlyMemory<byte> fontData, int collectionIndex = 0) => throw new NotSupportedException();

        public FontFace Get(FontFaceId id) => _faces[id.Value - 1];

        public IPageFontSystem CreatePageFonts() => new PageFonts(this);

        public FontFace Add(string family, ReadOnlyMemory<byte> data)
        {
            var face = new FontFace(new FontFaceId(_faces.Count + 1), family, 400, FontSlant.Upright, data, 0, 1000, new FontMetrics(800, 200, 0, 500, 700, -100, 50));
            _faces.Add(face);
            return face;
        }

        private sealed class PageFonts(FakeFonts fonts) : IPageFontSystem
        {
            private readonly List<FontFace> _web = [];

            public FontFace Match(in FontQuery query)
            {
                foreach (var family in query.Families)
                {
                    if (_web.Find(face => face.FamilyName == family) is { } web)
                    {
                        return web;
                    }
                }

                return fonts.Fallback;
            }

            public FontFace? MatchForCodePoint(int codePoint, in FontQuery query, string? language) => Match(query);

            public FontFace Load(ReadOnlyMemory<byte> fontData, int collectionIndex = 0) => throw new NotSupportedException();

            public FontFace Get(FontFaceId id) => fonts.Get(id);

            public IPageFontSystem CreatePageFonts() => fonts.CreatePageFonts();

            public FontFace AddWebFont(ReadOnlyMemory<byte> fontData, WebFontDescriptor descriptor)
            {
                if (!fontData.Span.StartsWith(new byte[] { 0, 1, 0, 0 }))
                {
                    throw new FontLoadException("Not a font.");
                }

                var face = fonts.Add(descriptor.Family, fontData);
                _web.Add(face);
                Generation++;
                return face;
            }

            public int Generation { get; private set; }

            public void Clear()
            {
                _web.Clear();
                Generation++;
            }

            public void Dispose() => Clear();
        }
    }

    private sealed class NoShaper : ITextShaper
    {
        public ShapedText Shape(ReadOnlySpan<char> text, in ShapeOptions options) => new([], 0);
    }

    /// <summary>Parses anything into a document with one &lt;style&gt; element.</summary>
    private sealed class StyleParser : IHtmlParser
    {
        public HtmlParseResult ParseDocument(ReadOnlySpan<byte> bytes, in HtmlParseOptions options)
        {
            var document = new Document(options.DocumentUrl);
            var html = document.AppendChild(document.CreateElement("html"));
            var head = html.AppendChild(document.CreateElement("head"));
            var style = document.CreateElement("style");
            style.AppendChild(document.CreateTextNode("@font-face { }"));
            head.AppendChild(style);
            html.AppendChild(document.CreateElement("body"));
            return new HtmlParseResult(document, "UTF-8", EncodingConfidence.Irrelevant);
        }

        public IReadOnlyList<Node> ParseFragment(string markup, Element context, in HtmlParseOptions options) => throw new NotSupportedException();
    }

    private sealed class FontFaceCssParser(FontFaceRule rule) : ICssParser
    {
        public StyleSheet ParseStyleSheet(string text, in CssParseOptions options) => new([rule], options.BaseUrl, options.Origin);

        public DeclarationBlock ParseDeclarations(string text, in CssParseOptions options) => new([]);

        public SelectorList? ParseSelector(string text) => null;
    }

    /// <summary>Serves the font bytes for every request, only after <see cref="Release"/>.</summary>
    /// <summary>A font host on another origin; it allows CORS (Access-Control-Allow-Origin: *) unless <paramref name="allowCors"/> is false.</summary>
    private sealed class FontServer(byte[] font, bool allowCors = true) : IHttpTransport
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Url? RequestedUrl { get; private set; }

        public RequestDestination Destination { get; private set; }

        public string? Origin { get; private set; }

        public RequestMode Mode { get; private set; }

        public void Release() => _release.SetResult();

        public async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            RequestedUrl = request.Url;
            Destination = request.Destination;
            Origin = request.Origin;
            Mode = request.Mode;
            Requested.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            var headers = new HeaderList();
            headers.Add("Content-Type", "font/ttf");
            if (allowCors)
            {
                headers.Add("Access-Control-Allow-Origin", "*");
            }

            return new HttpResponse
            {
                Url = request.Url,
                Status = 200,
                StatusText = "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(font),
            };
        }
    }

    private static async Task<T> ReadUntilAsync<T>(IEngineConnection connection, PageId page, Func<T, bool>? filter = null)
        where T : EngineMessage
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            if (message is T match && (filter is null || filter(match)))
            {
                return match;
            }

            Assert.IsNotType<EngineFault>(message);
            if (message is FrameReady frame)
            {
                await connection.SendAsync(new FrameAck(page, frame.FrameId), TestContext.Current.CancellationToken);
            }
        }

        throw new InvalidOperationException("The connection ended.");
    }
}
