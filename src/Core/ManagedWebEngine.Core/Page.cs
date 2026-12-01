using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Net;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// One page on the engine thread: navigation (load, parse, style sheets, images), the load state, and the rendering
/// update with frame delivery (design sections 4.8 and 5). Every member runs on the engine thread.
/// </summary>
internal sealed class Page : IDisposable
{
    private const int MaxImportDepth = 5;

    /// <summary>CSS px per wheel line and per arrow key press.</summary>
    internal const float LineScrollStep = 40;

    /// <summary>Share of the viewport height that a page step (PageUp/PageDown, wheel page) scrolls.</summary>
    internal const float PageScrollShare = 0.875f;

    private readonly PageId _id;
    private readonly EngineServices _services;
    private readonly InProcessConnection _connection;
    private readonly ResourceLoader _loader;
    private readonly ImageCache _images;
    private readonly IStyleEngine _styleEngine;
    private readonly RenderingPipeline _pipeline;

    private CancellationTokenSource? _loading;
    private NavigationId _navigation;
    private string? _currentUrl;
    private Document? _document;
    private bool _needsFrame;
    private bool _loadsDone;
    private bool _interactiveSent;
    private bool _completeSent;
    private bool _scriptsReady;
    private ScriptRunner? _scripts;

    private IRenderSurface? _surface;
    private long _frameId;
    private FrameBufferHandle? _unackedFrame;
    private Size _documentSize;
    private Url? _baseUrl;
    private FragmentTree? _fragments;
    private Point _scroll;
    private Point _publishedScroll;
    private CursorKind _cursor;
    private string? _pressedLink;

    public Page(PageId id, int width, int height, float deviceScale, EngineServices services, InProcessConnection connection)
    {
        _id = id;
        _services = services;
        _connection = connection;
        Width = width;
        Height = height;
        DeviceScale = deviceScale;
        _loader = new ResourceLoader(services.Http);
        _images = new ImageCache(services.Fonts);
        _styleEngine = services.StyleEngine(services.CssParser);
        var layout = services.Layout(new LayoutServices(services.Fonts, services.Shaper, services.LineBreaker, _images,
            services.FormattingContexts));
        _pipeline = new RenderingPipeline(_styleEngine, layout, services.PaintPhase, services.Paint, _images);
    }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public float DeviceScale { get; private set; }

    private StyleEnvironment StyleEnvironment =>
        new(new Size(Width / DeviceScale, Height / DeviceScale), DeviceScale);

    public void Resize(int width, int height, float deviceScale)
    {
        Width = width;
        Height = height;
        DeviceScale = deviceScale;
        _needsFrame = true;
    }

    /// <summary>Scrolls the viewport to <paramref name="position"/> in CSS px; the rendering update clamps it.</summary>
    public void ScrollTo(Point position)
    {
        var clamped = RenderingPipeline.ClampScroll(position, _documentSize, Viewport);
        if (clamped != _scroll)
        {
            _scroll = clamped;
            _needsFrame = true;
        }
    }

    /// <summary>Wheel deltas follow the DOM: positive DeltaY scrolls down; Pixel deltas are in device px.</summary>
    public void Wheel(WheelInput wheel)
    {
        var factor = wheel.Mode switch
        {
            WheelDeltaMode.Line => LineScrollStep,
            WheelDeltaMode.Page => Viewport.Height * PageScrollShare,
            _ => 1 / DeviceScale,
        };
        ScrollTo(new Point(_scroll.X + wheel.DeltaX * factor, _scroll.Y + wheel.DeltaY * factor));
    }

    /// <summary>Scrolls the viewport with the arrow, page, Home and End keys (DOM key names).</summary>
    public void Key(KeyInput key)
    {
        if (key.Action != KeyAction.Down || key.Modifiers is not (Modifiers.None or Modifiers.Shift))
        {
            return;
        }

        var page = Viewport.Height * PageScrollShare;
        Point? target = key.Key switch
        {
            "ArrowDown" => new Point(_scroll.X, _scroll.Y + LineScrollStep),
            "ArrowUp" => new Point(_scroll.X, _scroll.Y - LineScrollStep),
            "ArrowRight" => new Point(_scroll.X + LineScrollStep, _scroll.Y),
            "ArrowLeft" => new Point(_scroll.X - LineScrollStep, _scroll.Y),
            "PageDown" => new Point(_scroll.X, _scroll.Y + page),
            "PageUp" => new Point(_scroll.X, _scroll.Y - page),
            "Home" => new Point(_scroll.X, 0),
            "End" => new Point(_scroll.X, _documentSize.Height),
            _ => null,
        };
        if (target is { } position)
        {
            ScrollTo(position);
        }
    }

    /// <summary>
    /// Hover sets the cursor (a hand over links); a left click on a link (press and release on the same link) reports
    /// <see cref="LinkClicked"/> and leaves the navigation to the host.
    /// </summary>
    public void Pointer(PointerInput pointer)
    {
        var link = pointer.Action == PointerAction.Leave ? null : LinkAt(pointer.X, pointer.Y);
        var cursor = link is null ? CursorKind.Default : CursorKind.Pointer;
        if (cursor != _cursor)
        {
            _cursor = cursor;
            Publish(new CursorChanged(_id, cursor));
        }

        switch (pointer.Action)
        {
            case PointerAction.Down when pointer.Button == MouseButton.Left:
                _pressedLink = link;
                break;

            case PointerAction.Up when pointer.Button == MouseButton.Left:
                if (link is not null && link == _pressedLink)
                {
                    Publish(new LinkClicked(_id, link));
                }

                _pressedLink = null;
                break;

            case PointerAction.Leave:
                _pressedLink = null;
                break;
        }
    }

    /// <summary>
    /// The URL of the link that contains <paramref name="node"/>: the href of its nearest <c>&lt;a href&gt;</c> (or
    /// <c>&lt;area href&gt;</c>) ancestor, resolved against <paramref name="baseUrl"/>. Null if there is none or the href
    /// is not a valid URL.
    /// </summary>
    internal static string? ResolveLink(Node? node, Url baseUrl)
    {
        for (var current = node; current is not null; current = current.ParentNode)
        {
            if (current is Element { IsHtml: true } element && element.LocalName is HtmlNames.A or HtmlNames.Area
                && element.GetAttribute(AttributeNames.Href) is { } href)
            {
                return Url.TryParse(href.Trim(), baseUrl, out var url) ? url!.Href : null;
            }
        }

        return null;
    }

    private Size Viewport => new(Width / DeviceScale, Height / DeviceScale);

    private string? LinkAt(float deviceX, float deviceY)
    {
        if (_fragments is not { } fragments || _baseUrl is not { } baseUrl)
        {
            return null;
        }

        var point = new Point(deviceX / DeviceScale + _scroll.X, deviceY / DeviceScale + _scroll.Y);
        return ResolveLink(_pipeline.HitTest(fragments, point), baseUrl);
    }

    public void Navigate(NavigationId navigation, string url)
    {
        Stop();
        var loading = new CancellationTokenSource();
        _loading = loading;
        _navigation = navigation;
        _currentUrl = url;
        _ = NavigateAsync(navigation, url, loading.Token);
    }

    public void Reload(NavigationId navigation)
    {
        if (_currentUrl is { } url)
        {
            Navigate(navigation, url);
        }
    }

    /// <summary>Cancels the running navigation and its outstanding loads.</summary>
    public void Stop()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
    }

    public void Acknowledge(long frameId)
    {
        if (frameId == _frameId && _unackedFrame is { } buffer)
        {
            _connection.FrameBuffers.Release(buffer);
            _unackedFrame = null;
        }
    }

    /// <summary>
    /// The rendering update, run after every task of the engine thread: renders and delivers a frame if the page changed and
    /// the host acknowledged the previous frame. Load state Complete goes out right before the frame that shows it.
    /// </summary>
    public void RenderIfNeeded()
    {
        if (_document is not { } document || _unackedFrame is not null || Width <= 0 || Height <= 0)
        {
            return;
        }

        if (!_needsFrame && !RenderingPipeline.NeedsUpdate(document))
        {
            return;
        }

        _needsFrame = false;
        if (_loadsDone && _interactiveSent && !_completeSent)
        {
            _completeSent = true;
            Publish(new LoadStateChanged(_id, _navigation, LoadState.Complete));
        }

        var size = new PixelSize(Width, Height);
        if (_surface is null || _surface.Size != size)
        {
            _surface?.Dispose();
            _surface = _services.Paint.CreateSurface(size);
        }

        var stride = Width * 4;
        var handle = _connection.FrameBuffers.Allocate(stride, Height);
        var rendered = _pipeline.Update(document, _surface, DeviceScale, _connection.FrameBuffers.GetBuffer(handle), stride, _scroll);
        _fragments = rendered.Fragments;
        _scroll = rendered.Scroll;
        var documentSize = rendered.Fragments.DocumentSize;
        if (documentSize != _documentSize)
        {
            _documentSize = documentSize;
            Publish(new DocumentSizeChanged(_id, documentSize.Width, documentSize.Height));
        }

        if (_scroll != _publishedScroll)
        {
            _publishedScroll = _scroll;
            Publish(new ScrollPositionChanged(_id, _scroll.X, _scroll.Y));
        }

        _frameId++;
        _unackedFrame = handle;
        Publish(new FrameReady(_id, _frameId, Width, Height, DeviceScale, handle));

        // Interactive follows the script phases: the parser-blocking and the deferred scripts have run.
        if (!_interactiveSent && _scriptsReady)
        {
            _interactiveSent = true;
            Publish(new LoadStateChanged(_id, _navigation, LoadState.Interactive));
            // Complete, if already reached, goes out with the next frame.
            _needsFrame |= _loadsDone;
        }
    }

    public void Dispose()
    {
        Stop();
        _scripts?.Dispose();
        _scripts = null;
        _surface?.Dispose();
        _surface = null;
        if (_unackedFrame is { } buffer)
        {
            _connection.FrameBuffers.Release(buffer);
            _unackedFrame = null;
        }
    }

    private void Publish(EngineMessage message) => _connection.Publish(message);

    private async Task NavigateAsync(NavigationId navigation, string urlText, CancellationToken cancellationToken)
    {
        try
        {
            Publish(new NavigationStarted(_id, navigation, urlText));
            Publish(new LoadStateChanged(_id, navigation, LoadState.Loading));

            if (!Url.TryParse(urlText, null, out var url))
            {
                await ShowErrorAsync(navigation, urlText, null, NavigationError.InvalidUrl, "The address is not a valid URL.",
                    cancellationToken);
                return;
            }

            LoadedResource resource;
            try
            {
                resource = await _loader.LoadAsync(url!, RequestDestination.Document, cancellationToken);
            }
            catch (NetException exception)
            {
                await ShowErrorAsync(navigation, urlText, url, ErrorOf(exception.Kind), exception.Message, cancellationToken);
                return;
            }

            if (!IsHtml(resource.MimeType))
            {
                await ShowErrorAsync(navigation, urlText, resource.Url, NavigationError.Other,
                    $"The content type \"{resource.MimeType ?? "unknown"}\" cannot be shown.", cancellationToken);
                return;
            }

            var options = new HtmlParseOptions(resource.Url) { TransportEncoding = resource.Charset };
            var parsed = await Task.Run(() => _services.Html.ParseDocument(resource.Body, options), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Publish(new NavigationCommitted(_id, navigation, resource.Url.Href, resource.Status));
            await ShowDocumentAsync(parsed.Document, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Publish(new NavigationFailed(_id, navigation, urlText, NavigationError.Cancelled, "The navigation was cancelled."));
        }
        catch (Exception exception)
        {
            Publish(new EngineFault(_id, $"Navigation to {urlText} failed: {exception.Message}"));
        }
    }

    /// <summary>Reports the failure and shows the engine's own error page in place of the document.</summary>
    private async Task ShowErrorAsync(NavigationId navigation, string urlText, Url? url, NavigationError error, string message,
        CancellationToken cancellationToken)
    {
        Publish(new NavigationFailed(_id, navigation, urlText, error, message));
        Url.TryParse("about:blank", null, out var blank);
        var bytes = ErrorPage.Build(urlText, "This page cannot be shown", message);
        var parsed = await Task.Run(() => _services.Html.ParseDocument(bytes, new HtmlParseOptions(url ?? blank!)), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await ShowDocumentAsync(parsed.Document, cancellationToken);
    }

    /// <summary>
    /// Hands the document to the page: style sheets first, then the document becomes the page's (so the first rendering
    /// update already has its sheets), then images; Complete when all are done. Until then the previous document stays.
    /// </summary>
    private async Task ShowDocumentAsync(Document document, CancellationToken cancellationToken)
    {
        var baseUrl = BaseUrlOf(document);
        Publish(new TitleChanged(_id, document.Title));

        var sheets = await LoadStyleSheetsAsync(document, baseUrl, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _styleEngine.SetStyleSheets(document, sheets);

        _document = document;
        _documentSize = default;
        _baseUrl = baseUrl;
        _fragments = null;
        _scroll = default;
        _pressedLink = null;
        _loadsDone = false;
        _scriptsReady = false;
        _scripts?.Dispose();
        _scripts = null;
        _interactiveSent = false;
        _completeSent = false;
        _images.Clear();
        _images.BaseUrl = baseUrl;
        _needsFrame = true;

        // The computed styles name the background images; the first rendering update runs while the images load.
        _styleEngine.UpdateStyles(document, StyleEnvironment);
        var imageUrls = CollectImageUrls(document, baseUrl);
        var images = Task.WhenAll(imageUrls.Select(url => LoadImageAsync(document, url, cancellationToken)));

        // Whole-document parsing (Q13): the parser-blocking scripts run now in document order, then the deferred ones;
        // async scripts run as they arrive. Complete waits for the async scripts and the images.
        var asyncScripts = await RunScriptsAsync(document, baseUrl, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _scriptsReady = true;
        _needsFrame = true;

        await Task.WhenAll(images, asyncScripts);
        cancellationToken.ThrowIfCancellationRequested();

        _loadsDone = true;
        _needsFrame = true;
    }

    /// <summary>
    /// Collects the document's scripts, starts fetching the external ones, runs the classic scripts in document order and
    /// then the deferred ones. Returns the task of the async scripts, which run whenever they arrive.
    /// </summary>
    private async Task<Task> RunScriptsAsync(Document document, Url baseUrl, CancellationToken cancellationToken)
    {
        if (_services.Script is not { } engine)
        {
            return Task.CompletedTask;
        }

        var blocking = new List<Task<ScriptSource?>>();
        var deferred = new List<Task<ScriptSource?>>();
        var asynchronous = new List<Task>();
        foreach (var element in Elements(document))
        {
            if (element.LocalName != HtmlNames.Script)
            {
                continue;
            }

            var scripts = _scripts ??= new ScriptRunner(engine, document.Url.Href, _services.ScriptLimits,
                (level, text, source, line) => Publish(new ConsoleMessage(_id, level, text, source, line)));
            var kind = ScriptKindOf(element);
            if (kind == ScriptKind.Module)
            {
                scripts.Log(ConsoleLevel.Warn, "Module scripts are not supported yet; the script was skipped.",
                    element.GetAttribute("src") ?? document.Url.Href);
                continue;
            }

            if (kind != ScriptKind.Classic || element.HasAttribute("nomodule"))
            {
                continue;
            }

            if (element.GetAttribute("src") is not { } src)
            {
                var text = element.TextContent ?? string.Empty;
                blocking.Add(Task.FromResult<ScriptSource?>(new ScriptSource(text, document.Url.Href)));
                continue;
            }

            if (src.Trim().Length == 0 || !Url.TryParse(src.Trim(), baseUrl, out var url))
            {
                scripts.Log(ConsoleLevel.Error, $"The script source \"{src}\" is not a valid URL.", document.Url.Href);
                continue;
            }

            var fetch = FetchScriptAsync(scripts, url!, element.GetAttribute("charset"), document.CharacterSet, cancellationToken);
            if (element.HasAttribute("async"))
            {
                asynchronous.Add(RunWhenFetchedAsync(scripts, fetch, document, cancellationToken));
            }
            else if (element.HasAttribute("defer"))
            {
                deferred.Add(fetch);
            }
            else
            {
                blocking.Add(fetch);
            }
        }

        foreach (var fetch in blocking.Concat(deferred))
        {
            var source = await fetch;
            cancellationToken.ThrowIfCancellationRequested();
            if (source is not null && _document == document)
            {
                _scripts?.Run(source);
            }
        }

        return Task.WhenAll(asynchronous);
    }

    private async Task RunWhenFetchedAsync(ScriptRunner scripts, Task<ScriptSource?> fetch, Document document,
        CancellationToken cancellationToken)
    {
        var source = await fetch;
        if (source is not null && !cancellationToken.IsCancellationRequested && _document == document)
        {
            scripts.Run(source);
        }
    }

    /// <summary>
    /// An external classic script, decoded with a byte order mark, else the response's charset, else the element's
    /// charset attribute, else the document's encoding. A failed load is reported to the console and gives null.
    /// </summary>
    private async Task<ScriptSource?> FetchScriptAsync(ScriptRunner scripts, Url url, string? charsetAttribute, string documentCharset,
        CancellationToken cancellationToken)
    {
        LoadedResource resource;
        try
        {
            resource = await _loader.LoadAsync(url, RequestDestination.Other, cancellationToken);
        }
        catch (NetException exception)
        {
            scripts.Log(ConsoleLevel.Error, $"Failed to load the script {url.Href}: {exception.Message}", url.Href);
            return null;
        }

        if (resource.Status is < 200 or >= 300)
        {
            scripts.Log(ConsoleLevel.Error, $"Failed to load the script {url.Href}: HTTP status {resource.Status}.", url.Href);
            return null;
        }

        var charset = resource.Charset ?? (string.IsNullOrWhiteSpace(charsetAttribute) ? documentCharset : charsetAttribute.Trim());
        return new ScriptSource(DecodeText(resource.Body, charset), resource.Url.Href);
    }

    private enum ScriptKind { Classic, Module, Data }

    private static readonly HashSet<string> JavaScriptMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/ecmascript", "application/javascript", "application/x-ecmascript", "application/x-javascript",
        "text/ecmascript", "text/javascript", "text/javascript1.0", "text/javascript1.1", "text/javascript1.2",
        "text/javascript1.3", "text/javascript1.4", "text/javascript1.5", "text/jscript", "text/livescript",
        "text/x-ecmascript", "text/x-javascript",
    };

    /// <summary>The script's type (HTML "prepare the script element"): classic, module, or a data block that never runs.</summary>
    private static ScriptKind ScriptKindOf(Element script)
    {
        var type = script.GetAttribute("type");
        var language = script.GetAttribute("language");
        if (type is null ? string.IsNullOrEmpty(language) : type.Length == 0)
        {
            return ScriptKind.Classic;
        }

        var essence = (type ?? "text/" + language).Trim(' ', '\t', '\n', '\f', '\r');
        if (JavaScriptMimeTypes.Contains(essence))
        {
            return ScriptKind.Classic;
        }

        return essence.Equals("module", StringComparison.OrdinalIgnoreCase) ? ScriptKind.Module : ScriptKind.Data;
    }

    private async Task<IReadOnlyList<StyleSheet>> LoadStyleSheetsAsync(Document document, Url baseUrl, CancellationToken cancellationToken)
    {
        // <style> and <link rel=stylesheet> in document order; linked sheets load in parallel.
        var pending = new List<Task<List<StyleSheet>>>();
        foreach (var element in Elements(document))
        {
            if (element.LocalName == HtmlNames.Style && !IsPrintOnly(element))
            {
                var sheet = ParseSheet(element.TextContent ?? string.Empty, baseUrl, document.Mode);
                pending.Add(WithImportsAsync(sheet, document.Mode, 0, cancellationToken));
            }
            else if (element.LocalName == HtmlNames.Link && IsStyleSheetLink(element) && !IsPrintOnly(element)
                && element.GetAttribute("href") is { Length: > 0 } href && Url.TryParse(href, baseUrl, out var url))
            {
                pending.Add(LoadSheetAsync(url!, document.Mode, 0, cancellationToken));
            }
        }

        var sheets = new List<StyleSheet>();
        foreach (var task in pending)
        {
            sheets.AddRange(await task);
        }

        return sheets;
    }

    /// <summary>A linked or imported sheet with its imports before it; empty if it cannot be loaded.</summary>
    private async Task<List<StyleSheet>> LoadSheetAsync(Url url, DocumentMode mode, int depth, CancellationToken cancellationToken)
    {
        LoadedResource resource;
        try
        {
            resource = await _loader.LoadAsync(url, RequestDestination.Style, cancellationToken);
        }
        catch (NetException)
        {
            return [];
        }

        if (resource.Status is < 200 or >= 300)
        {
            return [];
        }

        var sheet = ParseSheet(DecodeText(resource.Body, resource.Charset), resource.Url, mode);
        return await WithImportsAsync(sheet, mode, depth, cancellationToken);
    }

    private async Task<List<StyleSheet>> WithImportsAsync(StyleSheet sheet, DocumentMode mode, int depth, CancellationToken cancellationToken)
    {
        var result = new List<StyleSheet>();
        if (depth < MaxImportDepth)
        {
            var imports = sheet.Rules.OfType<ImportRule>().Select(rule => LoadSheetAsync(rule.Url, mode, depth + 1, cancellationToken)).ToList();
            foreach (var import in imports)
            {
                result.AddRange(await import);
            }
        }

        result.Add(sheet);
        return result;
    }

    private StyleSheet ParseSheet(string text, Url baseUrl, DocumentMode mode) =>
        _services.CssParser.ParseStyleSheet(text, new CssParseOptions(baseUrl, CssOrigin.Author) { Mode = mode });

    private async Task LoadImageAsync(Document document, Url url, CancellationToken cancellationToken)
    {
        try
        {
            var resource = await _loader.LoadAsync(url, RequestDestination.Image, cancellationToken);
            if (resource.Status is < 200 or >= 300)
            {
                return;
            }

            var bitmap = await Task.Run(() => _services.Images.Decode(resource.Body, resource.MimeType), cancellationToken);
            if (bitmap is null || cancellationToken.IsCancellationRequested || _document != document)
            {
                return;
            }

            _images.Add(url, bitmap);
            document.MarkLayoutDirty();
        }
        catch (NetException)
        {
            // A broken image stays broken; the load still counts as done.
        }
    }

    private static List<Url> CollectImageUrls(Document document, Url baseUrl)
    {
        var urls = new List<Url>();
        foreach (var element in Elements(document))
        {
            if (element.LocalName == HtmlNames.Img && ImageCache.ResolveSource(element, baseUrl) is { } source)
            {
                urls.Add(source);
            }

            if (ElementStyle.Of(element)?.Style.BackgroundImage is { } background)
            {
                urls.Add(background);
            }
        }

        return urls.Distinct().ToList();
    }

    private static Url BaseUrlOf(Document document)
    {
        foreach (var element in Elements(document))
        {
            if (element.LocalName == HtmlNames.Base && element.GetAttribute("href") is { Length: > 0 } href
                && Url.TryParse(href, document.Url, out var url))
            {
                return url!;
            }
        }

        return document.Url;
    }

    /// <summary>The HTML elements of the document in tree order.</summary>
    private static IEnumerable<Element> Elements(Node root)
    {
        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                if (element.IsHtml)
                {
                    yield return element;
                }

                foreach (var descendant in Elements(element))
                {
                    yield return descendant;
                }
            }
        }
    }

    private static bool IsStyleSheetLink(Element link) =>
        link.GetAttribute("rel") is { } rel
        && rel.Split((char[])[' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries)
            .Any(token => token.Equals("stylesheet", StringComparison.OrdinalIgnoreCase));

    private static bool IsPrintOnly(Element element) =>
        element.GetAttribute("media") is { } media && media.Trim().Equals("print", StringComparison.OrdinalIgnoreCase);

    private static bool IsHtml(string? mimeType) => mimeType is null or "text/html" or "application/xhtml+xml";

    private static string DecodeText(byte[] bytes, string? charset)
    {
        var encoding = Encoding.UTF8;
        if (charset is not null)
        {
            try
            {
                encoding = Encoding.GetEncoding(charset);
            }
            catch (ArgumentException)
            {
            }
        }

        using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static NavigationError ErrorOf(NetErrorKind kind) => kind switch
    {
        NetErrorKind.NameResolution => NavigationError.NameResolution,
        NetErrorKind.ConnectionRefused or NetErrorKind.ConnectionReset => NavigationError.ConnectionFailed,
        NetErrorKind.Timeout => NavigationError.Timeout,
        NetErrorKind.Tls => NavigationError.Tls,
        NetErrorKind.UnsupportedScheme => NavigationError.UnsupportedScheme,
        _ => NavigationError.Other,
    };
}
