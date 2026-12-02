using System.Diagnostics;
using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// A browsing context (a frame) of a page: one document with its navigation and loader, script runner, style and layout
/// state, scroll position, focus and text selection. The page's top-level context reports its navigation to the host; every
/// &lt;iframe&gt; of a document gets a nested context of its own, in the same process and on the engine thread, whose
/// navigation the host never sees. Every member runs on the engine thread.
/// </summary>
internal sealed class BrowsingContext : IDisposable
{
    /// <summary>How deep iframes nest; an iframe deeper than this stays empty (a page that frames itself ends here).</summary>
    internal const int MaxDepth = 8;

    private const int MaxImportDepth = 5;

    private readonly Page _page;
    private readonly ResourceLoader _loader;
    private readonly IStyleEngine _styleEngine;
    private readonly List<BrowsingContext> _children = [];

    private CancellationTokenSource? _loading;
    private NavigationId _navigation;
    private string? _currentUrl;
    private bool _scriptsReady;
    private ScriptRunner? _scripts;

    public BrowsingContext(Page page, BrowsingContext? parent, Element? container)
    {
        _page = page;
        Parent = parent;
        Container = container;
        Depth = parent is null ? 0 : parent.Depth + 1;
        var services = page.Services;
        _loader = new ResourceLoader(services.Http, services.Cookies, services.HttpCache);
        _styleEngine = services.StyleEngine(services.CssParser);
        Pipeline = new RenderingPipeline(_styleEngine, page.LayoutEngine, services.PaintPhase, services.Paint, page.Images, page.Images);
    }

    /// <summary>The context of the document that holds this context's iframe; null for the top-level context.</summary>
    public BrowsingContext? Parent { get; }

    /// <summary>The &lt;iframe&gt; element of a nested context; null for the top-level context.</summary>
    public Element? Container { get; }

    public int Depth { get; }

    public bool IsTop => Parent is null;

    /// <summary>The nested contexts of the iframes of the current document, in tree order.</summary>
    public IReadOnlyList<BrowsingContext> Children => _children;

    public RenderingPipeline Pipeline { get; }

    public Document? Document { get; private set; }

    public Url? BaseUrl { get; private set; }

    /// <summary>The fragments of the last layout; null until the document is first laid out.</summary>
    public FragmentTree? Fragments { get; set; }

    public Size DocumentSize { get; set; }

    /// <summary>The scroll position of the context's viewport, CSS px.</summary>
    public Point Scroll { get; set; }

    /// <summary>The viewport in CSS px: the page's for the top-level context, the iframe's content box for a nested one.</summary>
    public Size Viewport { get; set; }

    public InputState Input { get; private set; } = new();

    /// <summary>The text selection in the context's document.</summary>
    public TextSelection Selection { get; } = new();

    /// <summary>
    /// True if the rendering update lays the context's document out: the top-level context, or a nested one whose iframe
    /// has a content box (not display: none, not 0×0) in a context that is laid out.
    /// </summary>
    public bool IsLaidOut => Parent is not { } parent || (Viewport is { Width: > 0, Height: > 0 } && parent.IsLaidOut);

    /// <summary>True once the document's loads (style sheets, scripts, images, web fonts) are done.</summary>
    public bool LoadsDone { get; private set; }

    /// <summary>True once the parser-blocking and deferred scripts have run.</summary>
    public bool ScriptsReady => _scriptsReady;

    /// <summary>The context and all its nested contexts are done loading (the top-level Complete waits for this).</summary>
    public bool AllLoaded => LoadsDone && _children.All(child => child.AllLoaded);

    /// <summary>The current URL of the context, null before its first navigation.</summary>
    public string? CurrentUrl => _currentUrl;

    /// <summary>
    /// Scripts are off in an iframe with a sandbox attribute without the allow-scripts token, and in everything nested in it
    /// (HTML, sandboxing flags are inherited).
    /// </summary>
    public bool ScriptsDisabled => Parent?.ScriptsDisabled == true
        || (Container?.GetAttribute("sandbox") is { } sandbox
            && !sandbox.Split((char[])[' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries)
                .Any(token => token.Equals("allow-scripts", StringComparison.OrdinalIgnoreCase)));

    /// <summary>All contexts of this subtree, this one first, in tree order.</summary>
    public IEnumerable<BrowsingContext> Descendants()
    {
        yield return this;
        foreach (var child in _children)
        {
            foreach (var descendant in child.Descendants())
            {
                yield return descendant;
            }
        }
    }

    /// <summary>Scrolls the viewport to <paramref name="position"/> (clamped); true if the scroll position changed.</summary>
    public bool ScrollTo(Point position)
    {
        var clamped = RenderingPipeline.ClampScroll(position, DocumentSize, Viewport);
        if (clamped == Scroll)
        {
            return false;
        }

        Scroll = clamped;
        _page.RequestFrame();
        return true;
    }

    public void Navigate(NavigationId navigation, string url, bool revalidate)
    {
        Stop();
        _loader.Revalidate = revalidate;
        // Every request of this navigation (document, style sheets, images) goes through the page's proxy of now.
        _loader.Proxy = _page.Proxy;
        var loading = new CancellationTokenSource();
        _loading = loading;
        _navigation = navigation;
        _currentUrl = url;
        _ = NavigateAsync(navigation, url, null, loading.Token);
    }

    /// <summary>Loads the document of a nested context's iframe: its srcdoc, else its src, else about:blank.</summary>
    private void NavigateToContainer(Url parentBase)
    {
        if (Container is not { } iframe)
        {
            return;
        }

        if (iframe.GetAttribute("srcdoc") is { } srcdoc)
        {
            Stop();
            var loading = new CancellationTokenSource();
            _loading = loading;
            _currentUrl = "about:srcdoc";
            _ = NavigateAsync(default, "about:srcdoc", (srcdoc, parentBase), loading.Token);
            return;
        }

        var src = iframe.GetAttribute("src")?.Trim();
        var url = !string.IsNullOrEmpty(src) && Url.TryParse(src, parentBase, out var resolved) ? resolved!.Href : "about:blank";
        if (HasAncestorWithUrl(url))
        {
            // HTML, "process the iframe attributes": an iframe whose URL a context around it already shows stays about:blank,
            // so a page that frames itself does not nest down to the depth limit.
            url = "about:blank";
        }

        Navigate(default, url, revalidate: false);
    }

    /// <summary>True if a context around this one shows a document at <paramref name="url"/> (fragments ignored).</summary>
    private bool HasAncestorWithUrl(string url)
    {
        var target = WithoutFragment(url);
        for (var ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor.Document is { } document && WithoutFragment(document.Url.Href) == target)
            {
                return true;
            }
        }

        return false;

        static string WithoutFragment(string href) => href.IndexOf('#') is var hash and >= 0 ? href[..hash] : href;
    }

    /// <summary>The URL of the top-level document: the site for cookies of every request of a nested context.</summary>
    private Url? TopDocumentUrl
    {
        get
        {
            var top = this;
            while (top.Parent is { } parent)
            {
                top = parent;
            }

            return top.Document?.Url;
        }
    }

    /// <summary>
    /// The cookie context of the context's document request: a top-level navigation for the top-level context; for a nested
    /// one a request with the top-level document as the site for cookies (Net contract, CookieContext), so SameSite holds.
    /// </summary>
    private CookieContext DocumentCookies => IsTop ? CookieContext.Navigation : new CookieContext(TopDocumentUrl, false);

    /// <summary>The cookie context of a subresource of <paramref name="document"/>: the site for cookies is the top-level document.</summary>
    private CookieContext SubresourceCookies(Document document) => CookieContext.Subresource(IsTop ? document.Url : TopDocumentUrl ?? document.Url);

    /// <summary>Cancels the running navigation and its outstanding loads, also those of the nested contexts.</summary>
    public void Stop()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
        foreach (var child in _children)
        {
            child.Stop();
        }
    }

    public void Dispose()
    {
        Stop();
        DisposeChildren();
        _scripts?.Dispose();
        _scripts = null;
        if (Container is { } iframe)
        {
            _page.Unregister(iframe, this);
        }

        if (Document is { } document)
        {
            _page.Images.RemoveBaseUrl(document);
        }
    }

    private void DisposeChildren()
    {
        foreach (var child in _children)
        {
            child.Dispose();
        }

        _children.Clear();
    }

    private void Publish(EngineMessage message)
    {
        // Only the top-level context's navigation is the host's business.
        if (IsTop)
        {
            _page.Publish(message);
        }
    }

    private async Task NavigateAsync(NavigationId navigation, string urlText, (string Html, Url Base)? srcdoc,
        CancellationToken cancellationToken)
    {
        try
        {
            Publish(new NavigationStarted(_page.Id, navigation, urlText));
            Publish(new LoadStateChanged(_page.Id, navigation, LoadState.Loading));

            if (srcdoc is { } inline)
            {
                // The document of an iframe's srcdoc: about:srcdoc, with the base URL of the iframe's document.
                Url.TryParse("about:srcdoc", null, out var srcdocUrl);
                var bytes = Encoding.UTF8.GetBytes(inline.Html);
                var (inlineParsed, inlineTime) = await Task.Run(() => TimedParse(bytes,
                    new HtmlParseOptions(srcdocUrl!) { TransportEncoding = "utf-8" }), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                _page.AddParseTime(inlineTime);
                await ShowDocumentAsync(inlineParsed.Document, inline.Base, cancellationToken);
                return;
            }

            if (!Url.TryParse(urlText, null, out var url))
            {
                await ShowErrorAsync(navigation, urlText, null, NavigationError.InvalidUrl, "The address is not a valid URL.",
                    cancellationToken);
                return;
            }

            LoadedResource resource;
            try
            {
                resource = await _loader.LoadAsync(url!, RequestDestination.Document, DocumentCookies, cancellationToken);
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
            var (parsed, parseTime) = await Task.Run(() => TimedParse(resource.Body, options), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _page.AddParseTime(parseTime);
            Publish(new NavigationCommitted(_page.Id, navigation, resource.Url.Href, resource.Status));
            await ShowDocumentAsync(parsed.Document, null, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Publish(new NavigationFailed(_page.Id, navigation, urlText, NavigationError.Cancelled, "The navigation was cancelled."));
        }
        catch (Exception exception)
        {
            // A nested context that broke counts as loaded, so the top-level Complete does not wait for it forever.
            LoadsDone = !IsTop;
            _page.Publish(new EngineFault(_page.Id, $"Navigation to {urlText} failed: {exception.Message}"));
        }
    }

    /// <summary>Parses the document and measures how long it took (runs on the thread pool).</summary>
    private (HtmlParseResult Result, TimeSpan Time) TimedParse(byte[] bytes, HtmlParseOptions options)
    {
        var start = Stopwatch.GetTimestamp();
        var result = _page.Services.Html.ParseDocument(bytes, options);
        return (result, Stopwatch.GetElapsedTime(start));
    }

    /// <summary>Reports the failure and shows the engine's own error page in place of the document.</summary>
    private async Task ShowErrorAsync(NavigationId navigation, string urlText, Url? url, NavigationError error, string message,
        CancellationToken cancellationToken)
    {
        Publish(new NavigationFailed(_page.Id, navigation, urlText, error, message));
        Url.TryParse("about:blank", null, out var blank);
        var bytes = ErrorPage.Build(urlText, "This page cannot be shown", message);
        var (parsed, parseTime) = await Task.Run(() => TimedParse(bytes, new HtmlParseOptions(url ?? blank!)), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _page.AddParseTime(parseTime);
        await ShowDocumentAsync(parsed.Document, null, cancellationToken);
    }

    /// <summary>
    /// Hands the document to the context: style sheets first, then the document becomes the context's (so the first
    /// rendering update already has its sheets), then its iframes get their nested contexts, then web fonts and images;
    /// Complete when all are done. Until then the previous document stays. Text is laid out with the fallback fonts until
    /// its web font arrives, then laid out again. <paramref name="fallbackBase"/> is the base URL of a srcdoc document.
    /// </summary>
    private async Task ShowDocumentAsync(Document document, Url? fallbackBase, CancellationToken cancellationToken)
    {
        var baseUrl = BaseUrlOf(document, fallbackBase);
        Publish(new TitleChanged(_page.Id, document.Title));

        var sheets = await LoadStyleSheetsAsync(document, baseUrl, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _styleEngine.SetStyleSheets(document, sheets);

        if (Document is { } previous)
        {
            _page.Images.RemoveBaseUrl(previous);
        }

        Document = document;
        DocumentSize = default;
        BaseUrl = baseUrl;
        Fragments = null;
        Scroll = default;
        Input = new InputState();
        Selection.Clear();
        LoadsDone = false;
        _scriptsReady = false;
        _scripts?.Dispose();
        _scripts = null;
        DisposeChildren();
        if (IsTop)
        {
            // The top-level document owns the page's images and web fonts; nested documents add theirs.
            _page.Images.Clear();
            _page.Images.BaseUrl = baseUrl;
            _page.Fonts.Clear();
        }
        else
        {
            _page.Images.SetBaseUrl(document, baseUrl);
        }

        _page.DocumentShown(this);

        // The computed styles name the background images; the first rendering update runs while the images load.
        var styleStart = Stopwatch.GetTimestamp();
        _styleEngine.UpdateStyles(document, new StyleEnvironment(Viewport, _page.DeviceScale));
        _page.AddStyleTime(Stopwatch.GetElapsedTime(styleStart));
        var imageUrls = CollectImageUrls(document, baseUrl);
        var images = Task.WhenAll(imageUrls.Select(url => LoadImageAsync(document, url, cancellationToken))
            .Concat(sheets.SelectMany(sheet => FontFaces(sheet.Rules)).Select(rule => LoadFontAsync(document, rule, cancellationToken))));

        // Each iframe gets its nested context, which loads on its own; the top-level Complete waits for all of them.
        CreateChildren(document, baseUrl);

        // Whole-document parsing (Q13): the parser-blocking scripts run now in document order, then the deferred ones;
        // async scripts run as they arrive. Complete waits for the async scripts, the images and the web fonts.
        var asyncScripts = await RunScriptsAsync(document, baseUrl, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _scriptsReady = true;
        _page.RequestFrame();

        await Task.WhenAll(images, asyncScripts);
        cancellationToken.ThrowIfCancellationRequested();

        LoadsDone = true;
        _page.RequestFrame();
    }

    private void CreateChildren(Document document, Url baseUrl)
    {
        if (Depth >= MaxDepth)
        {
            return;
        }

        foreach (var element in Elements(document))
        {
            if (element.LocalName != HtmlNames.Iframe)
            {
                continue;
            }

            var child = new BrowsingContext(_page, this, element);
            _children.Add(child);
            _page.Register(element, child);
            child.NavigateToContainer(baseUrl);
        }
    }

    // The @font-face rules of a sheet, also those inside cascade layers (an imported sheet with layer() is one) and
    // inside @supports blocks whose condition holds (#1146).
    private static IEnumerable<FontFaceRule> FontFaces(IEnumerable<CssRule> rules) => rules.SelectMany(rule => rule switch
    {
        FontFaceRule face => [face],
        LayerBlockRule layer => FontFaces(layer.Rules),
        SupportsRule { Supported: true } supports => FontFaces(supports.Rules),
        _ => Enumerable.Empty<FontFaceRule>(),
    });

    /// <summary>
    /// Collects the document's scripts, starts fetching the external ones, runs the classic scripts in document order and
    /// then the deferred ones. Returns the task of the async scripts, which run whenever they arrive.
    /// </summary>
    private async Task<Task> RunScriptsAsync(Document document, Url baseUrl, CancellationToken cancellationToken)
    {
        if (_page.Services.Script is not { } engine || ScriptsDisabled)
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

            var scripts = _scripts ??= new ScriptRunner(engine, document.Url.Href, _page.Services.ScriptLimits,
                (level, text, source, line) => _page.Publish(new ConsoleMessage(_page.Id, level, text, source, line)));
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

            var fetch = FetchScriptAsync(scripts, url!, element.GetAttribute("charset"), document, cancellationToken);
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
            if (source is not null && Document == document)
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
        if (source is not null && !cancellationToken.IsCancellationRequested && Document == document)
        {
            scripts.Run(source);
        }
    }

    /// <summary>
    /// An external classic script, decoded with a byte order mark, else the response's charset, else the element's
    /// charset attribute, else the document's encoding. A failed load is reported to the console and gives null.
    /// </summary>
    private async Task<ScriptSource?> FetchScriptAsync(ScriptRunner scripts, Url url, string? charsetAttribute, Document document,
        CancellationToken cancellationToken)
    {
        LoadedResource resource;
        try
        {
            resource = await _loader.LoadAsync(url, RequestDestination.Other, SubresourceCookies(document), cancellationToken);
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

        var charset = resource.Charset ?? (string.IsNullOrWhiteSpace(charsetAttribute) ? document.CharacterSet : charsetAttribute.Trim());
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
                pending.Add(WithImportsAsync(sheet, document, 0, cancellationToken));
            }
            else if (element.LocalName == HtmlNames.Link && IsStyleSheetLink(element) && !IsPrintOnly(element)
                && element.GetAttribute("href") is { Length: > 0 } href && Url.TryParse(href, baseUrl, out var url))
            {
                pending.Add(LoadSheetAsync(url!, document, 0, cancellationToken));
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
    private async Task<List<StyleSheet>> LoadSheetAsync(Url url, Document document, int depth, CancellationToken cancellationToken)
    {
        LoadedResource resource;
        try
        {
            resource = await _loader.LoadAsync(url, RequestDestination.Style, SubresourceCookies(document), cancellationToken);
        }
        catch (NetException)
        {
            return [];
        }

        if (resource.Status is < 200 or >= 300)
        {
            return [];
        }

        var sheet = ParseSheet(DecodeText(resource.Body, resource.Charset), resource.Url, document.Mode);
        return await WithImportsAsync(sheet, document, depth, cancellationToken);
    }

    private async Task<List<StyleSheet>> WithImportsAsync(StyleSheet sheet, Document document, int depth, CancellationToken cancellationToken)
    {
        var result = new List<StyleSheet>();
        if (depth < MaxImportDepth)
        {
            var rules = sheet.Rules.OfType<ImportRule>().ToList();
            var imports = rules.Select(rule => LoadSheetAsync(rule.Url, document, depth + 1, cancellationToken)).ToList();

            // The @layer statements before the imports declare the layer order first (`@layer theme, base; @import ...
            // layer(base)`), so they go ahead of the imported sheets; the sheet keeps them too, declaring a layer twice is harmless.
            var leadingStatements = sheet.Rules.TakeWhile(rule => rule is LayerStatementRule or ImportRule).OfType<LayerStatementRule>().ToList<CssRule>();
            if (rules.Exists(rule => rule.Layered) && leadingStatements.Count > 0)
            {
                result.Add(sheet with { Rules = leadingStatements });
            }

            for (var i = 0; i < imports.Count; i++)
            {
                var rule = rules[i];
                var sheets = await imports[i];
                if (!rule.Layered || sheets.Count == 0)
                {
                    result.AddRange(sheets);
                    continue;
                }

                // @import ... layer(name): the target and its own imports all belong to one cascade layer (one shared layer
                // for the anonymous `layer` too), so they become one sheet with one layer block. The style engine reads only
                // the rules and the origin of a sheet; URLs in the rules are already resolved.
                result.Add(sheets[0] with { Rules = [new LayerBlockRule(rule.LayerName, sheets.SelectMany(s => s.Rules).ToList())] });
            }
        }

        result.Add(sheet);
        return result;
    }

    private StyleSheet ParseSheet(string text, Url baseUrl, DocumentMode mode) =>
        _page.Services.CssParser.ParseStyleSheet(text, new CssParseOptions(baseUrl, CssOrigin.Author) { Mode = mode });

    private async Task LoadImageAsync(Document document, Url url, CancellationToken cancellationToken)
    {
        try
        {
            var resource = await _loader.LoadAsync(url, RequestDestination.Image, SubresourceCookies(document), cancellationToken);
            if (resource.Status is < 200 or >= 300)
            {
                return;
            }

            if (ImageCache.IsSvg(resource.Body, resource.MimeType))
            {
                // Parsed now, rasterised at the size it is drawn at (RenderingPipeline); broken without an SVG decoder.
                var vectors = _page.Services.VectorImages;
                var vector = vectors is null ? null
                    : await Task.Run(() => vectors.Decode(resource.Body, resource.MimeType), cancellationToken);
                if (vector is null || cancellationToken.IsCancellationRequested || Document != document)
                {
                    return;
                }

                _page.Images.Add(url, vector);
                document.MarkLayoutDirty();
                return;
            }

            var bitmap = await Task.Run(() => _page.Services.Images.Decode(resource.Body, resource.MimeType), cancellationToken);
            if (bitmap is null || cancellationToken.IsCancellationRequested || Document != document)
            {
                return;
            }

            _page.Images.Add(url, bitmap);
            document.MarkLayoutDirty();
        }
        catch (NetException)
        {
            // A broken image stays broken; the load still counts as done.
        }
    }

    /// <summary>
    /// Loads the first source of an @font-face rule that gives a usable font (url() in a supported format, fetched through
    /// the Net contract, or local() of an installed font) and adds it to the page's fonts. A broken file falls through to
    /// the next source; with none the text keeps its fallback font.
    /// </summary>
    private async Task LoadFontAsync(Document document, FontFaceRule rule, CancellationToken cancellationToken)
    {
        var descriptor = new WebFontDescriptor(rule.Family)
        {
            MinWeight = rule.MinWeight,
            MaxWeight = rule.MaxWeight,
            Slant = rule.Style switch { FontStyle.Italic => FontSlant.Italic, FontStyle.Oblique => FontSlant.Oblique, _ => FontSlant.Upright },
            MinStretch = rule.MinStretch,
            MaxStretch = rule.MaxStretch,
            UnicodeRanges = rule.UnicodeRanges.Select(range => new CodePointRange(range.First, range.Last)).ToList(),
        };
        foreach (var source in rule.Sources)
        {
            ReadOnlyMemory<byte>? data = null;
            if (source.LocalName is { } local)
            {
                var installed = _page.Services.Fonts.Match(new FontQuery([local], descriptor.MinWeight, descriptor.Slant));
                if (string.Equals(installed.FamilyName, local, StringComparison.OrdinalIgnoreCase))
                {
                    data = installed.Data;
                }
            }
            else if (source.Url is { } url && IsSupportedFontFormat(source.Format))
            {
                try
                {
                    var resource = await _loader.LoadAsync(url, RequestDestination.Font, SubresourceCookies(document), cancellationToken);
                    if (resource.Status is >= 200 and < 300)
                    {
                        data = resource.Body;
                    }
                }
                catch (NetException)
                {
                    // An unreachable source falls through to the next one.
                }
            }

            if (cancellationToken.IsCancellationRequested || Document != document)
            {
                return;
            }

            if (data is not { } bytes)
            {
                continue;
            }

            try
            {
                _page.Fonts.AddWebFont(bytes, descriptor);
                document.MarkLayoutDirty();
                return;
            }
            catch (FontLoadException)
            {
                // A broken font file: try the next source.
            }
        }
    }

    /// <summary>TrueType, OpenType and WOFF 1.0; a source without format() is tried. WOFF2 is not supported yet.</summary>
    private static bool IsSupportedFontFormat(string? format) => format is null or "truetype" or "opentype" or "woff";

    private static List<Url> CollectImageUrls(Document document, Url baseUrl)
    {
        var urls = new List<Url>();
        foreach (var element in Elements(document))
        {
            if (element.LocalName == HtmlNames.Img && ImageCache.ResolveSource(element, baseUrl) is { } source)
            {
                urls.Add(source);
            }

            if (ElementStyle.Of(element)?.Style is { } style)
            {
                foreach (var layer in style.BackgroundLayers)
                {
                    if (layer.Image is UrlImage { Url: var background })
                    {
                        urls.Add(background);
                    }
                }
            }
        }

        return urls.Distinct().ToList();
    }

    private static Url BaseUrlOf(Document document, Url? fallback)
    {
        foreach (var element in Elements(document))
        {
            if (element.LocalName == HtmlNames.Base && element.GetAttribute("href") is { Length: > 0 } href
                && Url.TryParse(href, document.Url, out var url))
            {
                return url!;
            }
        }

        return fallback ?? document.Url;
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
