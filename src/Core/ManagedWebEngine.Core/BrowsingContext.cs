using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using ManagedWebEngine.Core.Animations;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;
using ManagedWebEngine.Script;
using ManagedWebEngine.Security;
using ManagedWebEngine.UrlCheck;

namespace ManagedWebEngine.Core;

/// <summary>
/// A browsing context (a frame) of a page: one document with its navigation and loader, script runner, style and layout
/// state, scroll position, focus and text selection. The page's top-level context reports its navigation to the host; every
/// &lt;iframe&gt; of a document gets a nested context of its own, in the same process and on the engine thread, whose
/// navigation the host never sees. Every member runs on the engine thread.
/// </summary>
internal sealed partial class BrowsingContext : IDisposable
{
    /// <summary>How deep iframes nest; an iframe deeper than this stays empty (a page that frames itself ends here).</summary>
    internal const int MaxDepth = 8;

    private const int MaxImportDepth = 5;

    /// <summary>How long a navigation waits for the host's URL check before it loads the document anyway (fail open).</summary>
    internal static readonly TimeSpan UrlCheckTimeout = TimeSpan.FromSeconds(2);

    private readonly Page _page;
    private readonly ResourceLoader _loader;
    private readonly IStyleEngine _styleEngine;
    private readonly List<BrowsingContext> _children = [];

    // The wait of the document's load event for its nested contexts (FramesLoadedAsync), set while it waits.
    private TaskCompletionSource? _framesLoaded;

    /// <summary>The loads of scripts and style sheets a script inserted before the document's load; they delay it (#1432).</summary>
    private readonly List<Task> _insertedLoads = [];

    private CancellationTokenSource? _loading;
    private NavigationId _navigation;
    private string? _currentUrl;

    // The URL and request of the shown document while a navigation runs: a download keeps them (#1272), so a reload reloads it.
    // What the shown document came from, for a navigation that ends as a download and keeps it: its URL and request, or the
    // host's HTML and the document parsed from it (#1458).
    private (string? Url, DocumentRequest? Request, (string Html, Url Base)? Html, Document? HtmlDocument) _shown;
    private bool _scriptsReady;
    private ScriptRunner? _scripts;

    // The cryptographic nonce of the script element that runs: the modules it imports meanwhile inherit it (LoadModule).
    private string _runningScriptNonce = string.Empty;
    private readonly Dictionary<Element, string> _pendingToggles = [];
    private Action? _createScripts;
    private ImportMap _importMap = new();

    /// <summary>The icon last chosen for the shown document (#1298); null before the first choice.</summary>
    private Url? _favicon;
    private ServiceWorkerClient? _serviceWorkerClient;

    // The referrer policy of the shown document (meta name=referrer, else the Referrer-Policy header of its response, else
    // its parent's for about: documents), and the header's policy of the response that is being shown.
    private ReferrerPolicy _referrerPolicy;
    private ReferrerPolicy? _responseReferrerPolicy;

    // The Cross-Origin-Opener-Policy and Cross-Origin-Embedder-Policy of the response being shown next (#1256).
    private CrossOriginOpenerPolicy _responseOpenerPolicy;
    private CrossOriginEmbedderPolicy _responseEmbedderPolicy;

    // The Content-Security-Policy(-Report-Only) header policies of the response being shown next.
    private IReadOnlyList<CspPolicy> _responseCsp = [];

    // The Permissions-Policy header of the response being shown next (#1425).
    private string? _responsePermissionsPolicy;

    // The Permissions Policy of every shown document (#1425).
    private static readonly ConditionalWeakTable<Document, PermissionsPolicy> PermissionsPolicies = new();

    // The declarative refresh of the shown document (#1293): the Refresh header of the response being shown, whether the shared
    // refresh steps ran for the document ("will declaratively refresh"), a refresh declared before the document completely
    // loaded, and the pending timer.
    private string? _responseRefresh;
    private bool _willRefresh;
    private (TimeSpan Delay, Url Target)? _refreshWaiting;
    private CancellationTokenSource? _refresh;

    // The CSP list of every shown document (its policy container): header and meta policies, or the parent's for about:srcdoc
    // and about:blank documents of nested contexts.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Document, CspList> DocumentPolicies = new();

    public BrowsingContext(Page page, BrowsingContext? parent, Element? container)
    {
        _page = page;
        Parent = parent;
        Container = container;
        Depth = parent is null ? 0 : parent.Depth + 1;
        var services = page.Services;
        _loader = new ResourceLoader(services.Http, services.Cookies, services.HttpCache, services.LoadFilesThroughHttp, page.Network,
            page.Hsts, (level, text, url) => page.Publish(new ConsoleMessage(page.Id, level, text, url, 0)));
        // The identity of every request (#1274): a top-level document request by its target's site, all else by the page's mode.
        _loader.UserAgent = (url, destination) => parent is null && destination == RequestDestination.Document
            ? page.IdentityForNavigation(url).UserAgent
            : page.Identity.UserAgent;
        _loader.AcceptLanguage = (url, destination) => parent is null && destination == RequestDestination.Document
            ? page.AcceptLanguageForNavigation(url)
            : page.AcceptLanguage;
        _loader.Blobs = page.BlobUrls;
        // Mail mode (#1457): all remote loads but the top-level document the host navigates to wait for the host's release.
        _loader.Blocks = (url, destination) => !(parent is null && destination == RequestDestination.Document) && page.BlockRemoteLoad(url);
        // cid: parts (#1458) only for the top-level document of the host's HTML; every other document gets none.
        _loader.InlineResources = parent is null ? InlineResourceAsync : null;
        _loader.Auth = page.HttpAuth;
        // #1481: a nested context's initial about:blank document (an iframe without src, or with about:blank) never navigates,
        // so what a script loads into it goes through the proxy of the document around it from the start.
        _loader.Proxy = parent is null ? page.Proxy : parent._loader.Proxy;
        if (parent is null && page.ServiceWorkers is not null)
        {
            _loader.Intercept = InterceptAsync;
        }
        _styleEngine = services.StyleEngine(services.CssParser);
        Pipeline = new RenderingPipeline(_styleEngine, page.LayoutEngine, services.PaintPhase, services.Compositor, page.Images, page.Images,
            UpdateStyleSheets, page.Performance.AddStyleUpdate);
    }

    // The loaded sheets of shadow trees per document: linked sheets by URL, style elements with @import by their text.
    private readonly ConditionalWeakTable<Document, Dictionary<string, ShadowSheetLoad>> _shadowLoadedSheets = [];

    // One load of a shadow tree sheet: its sheets once loaded (null while it loads) and the shadow roots that asked for it
    // meanwhile, whose sheets are collected again when it arrives.
    private sealed class ShadowSheetLoad
    {
        public List<StyleSheet>? Sheets;
        public readonly List<ShadowRoot> Waiting = [];
    }

    /// <summary>The image URLs the document's load asked for (CollectImageUrls), so each loads once.</summary>
    private HashSet<Url> _installedImageUrls = [];

    /// <summary>
    /// Hands the style engine the sheets that changed, before each style update: the document tree's (collected again in
    /// tree order when a style element or a sheet changed through CSSOM, #1452), and those of every shadow tree whose sheets
    /// changed (CSS Scoping 3): its style elements and linked sheets in tree order, then its adopted sheets. A linked sheet
    /// of a shadow tree loads once per document and URL; when it arrives the shadow root's sheets are collected again.
    /// </summary>
    internal void UpdateStyleSheets(Document document)
    {
        if (document.TakeDocumentStyleSheetsDirty() && document == Document)
        {
            _styleEngine.SetStyleSheets(document, CollectDocumentSheets(document));
        }

        if (!document.HasShadowRoots)
        {
            return;
        }

        foreach (var root in document.TakeShadowRootsWithDirtySheets())
        {
            var sheets = new List<StyleSheet>();
            CollectShadowSheets(document, root, root, sheets);
            foreach (var adopted in root.AdoptedStyleSheets)
            {
                if (!adopted.Disabled)
                {
                    sheets.Add(CssomSheet(adopted, BaseUrl ?? document.Url, document.Mode));
                }
            }

            _styleEngine.SetShadowStyleSheets(root, sheets);
        }
    }

    // The parsed sheet of each style element in a shadow tree with the text it was parsed from (#1616).
    private readonly ConditionalWeakTable<Element, ShadowElementSheet> _shadowElementSheets = [];

    private sealed record ShadowElementSheet(string Text, StyleSheet Sheet);

    private void CollectShadowSheets(Document document, ShadowRoot root, Node parent, List<StyleSheet> sheets)
    {
        var baseUrl = BaseUrl ?? document.Url;
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is not Element element)
            {
                continue;
            }

            var start = sheets.Count;
            if (element.IsHtml && element.LocalName == HtmlNames.Style && !IsPrintOnly(element))
            {
                var text = element.TextContent ?? string.Empty;
                // Refused by the CSP: neither its text nor a CSSOM change of it applies.
                var refused = Refused(CspOf(document).CheckInline(CspInline.Style, text, element.Nonce), document);
                // Parsed once per text (#1616): an unchanged style element hands the style engine the same sheet again.
                var parsed = _shadowElementSheets.TryGetValue(element, out var entry) && entry.Text == text ? entry.Sheet : null;
                if (!refused && element.CssSheet is { Version: > 0 } cssom && cssom.SourceText == text)
                {
                    // Changed through CSSOM (#1452): its rules' text, without the imports of the original text.
                    if (!cssom.Disabled)
                    {
                        sheets.Add(CssomSheet(cssom, baseUrl, document.Mode, parsed));
                    }
                }
                else if (!refused)
                {
                    var sheet = parsed ?? ParseSheet(text, baseUrl, document.Mode);
                    _shadowElementSheets.AddOrUpdate(element, new ShadowElementSheet(text, sheet));
                    if (sheet.Rules.OfType<ImportRule>().Any())
                    {
                        // A style element with @import: its imported sheets load first (once per document, base URL and text).
                        sheets.AddRange(ShadowSheets(document, root, "style " + baseUrl.Href + "\n" + text,
                            token => WithImportsAsync(sheet, document, 0, token)));
                    }
                    else
                    {
                        sheets.Add(sheet);
                    }
                }
            }
            else if (element.IsHtml && element.LocalName == HtmlNames.Link && IsStyleSheetLink(element) && !IsPrintOnly(element)
                && element.GetAttribute("href") is { Length: > 0 } href && Url.TryParse(href, baseUrl, out var url))
            {
                sheets.AddRange(ShadowSheets(document, root, "link " + url!.Href, token => LoadSheetAsync(url, document, element, 0, token)));
            }

            ApplyMedia(element, sheets, start, document.Mode);
            CollectShadowSheets(document, root, element, sheets);
        }
    }

    /// <summary>
    /// The sheets of a shadow tree's load under <paramref name="key"/>: its sheets once loaded, else none for now; the load
    /// starts on first use, and every shadow root that asked meanwhile collects its sheets again when it arrives. A canceled
    /// or failed load is forgotten, so the next collection starts it again.
    /// </summary>
    private List<StyleSheet> ShadowSheets(Document document, ShadowRoot root, string key, Func<CancellationToken, Task<List<StyleSheet>>> load)
    {
        var loads = _shadowLoadedSheets.GetOrCreateValue(document);
        if (loads.TryGetValue(key, out var entry))
        {
            if (entry.Sheets is { } sheets)
            {
                return sheets;
            }

            if (!entry.Waiting.Contains(root))
            {
                entry.Waiting.Add(root);
            }

            return [];
        }

        entry = new ShadowSheetLoad();
        entry.Waiting.Add(root);
        loads[key] = entry;
        _ = LoadShadowSheetsAsync(loads, key, entry, load);
        return [];
    }

    private async Task LoadShadowSheetsAsync(Dictionary<string, ShadowSheetLoad> loads, string key, ShadowSheetLoad entry,
        Func<CancellationToken, Task<List<StyleSheet>>> load)
    {
        try
        {
            entry.Sheets = await load(_loading?.Token ?? CancellationToken.None);
        }
        catch (Exception)
        {
            // Canceled (a new navigation) or failed: forgotten, so a later collection loads it again.
            loads.Remove(key);
        }

        foreach (var root in entry.Waiting)
        {
            root.MarkStyleSheetsDirty();
        }

        entry.Waiting.Clear();
    }

    /// <summary>The page the context belongs to.</summary>
    public Page Page => _page;

    /// <summary>The context of the document that holds this context's iframe; null for the top-level context.</summary>
    public BrowsingContext? Parent { get; }

    /// <summary>The &lt;iframe&gt; element of a nested context; null for the top-level context.</summary>
    public Element? Container { get; }

    /// <summary>
    /// The content of this nested context that its parent's last layout holds (its fragments, scroll position, selection and
    /// find highlights, see <see cref="Page.TryGetFrame"/>): a frame that reuses the parent's layout must not show other
    /// content (#1341).
    /// </summary>
    internal FrameContent? ContentInParentLayout { get; set; }

    public int Depth { get; }

    public bool IsTop => Parent is null;

    /// <summary>The Cross-Origin-Embedder-Policy of the shown document (its response's header, an about:srcdoc its parent's).</summary>
    internal CrossOriginEmbedderPolicy EmbedderPolicy => _responseEmbedderPolicy;

    /// <summary>
    /// Whether <paramref name="document"/> is cross-origin isolated, before the secure-context condition its script runner
    /// adds: a top-level document with COOP same-origin and a COEP; a frame of an isolated document with a COEP of its own
    /// (the whole frame tree is one agent cluster), and, as in Chrome, where the frame is of another origin than its
    /// parent, only with the "cross-origin-isolated" permissions policy, whose default allowlist is 'self': the iframe's
    /// allow attribute must name it. Not here: remote frames (site isolation), whose document loads in another renderer.
    /// </summary>
    private bool CrossOriginIsolatedByHeaders(Document document)
    {
        if (IsTop)
        {
            return CrossOriginIsolation.IsIsolated(true, _responseOpenerPolicy, _responseEmbedderPolicy)
                && FeatureEnabled(document, "cross-origin-isolated");
        }

        if (Parent!.Document is not { } parentDocument || !Parent.CrossOriginIsolatedByHeaders(parentDocument)
            || !ScriptRunner.SecureContextOf(parentDocument.Url, Parent, true) || _responseEmbedderPolicy == CrossOriginEmbedderPolicy.UnsafeNone)
        {
            return false;
        }

        return FeatureEnabled(document, "cross-origin-isolated");
    }

    /// <summary>
    /// Whether the policy-controlled <paramref name="feature"/> is enabled in <paramref name="document"/> for its own origin
    /// (Permissions Policy, #1425); a document no context showed (DOMParser, createHTMLDocument) has no policy of its own and
    /// is not restricted here.
    /// </summary>
    internal static bool FeatureEnabled(Document document, string feature) =>
        !PermissionsPolicies.TryGetValue(document, out var policy) || policy.IsEnabled(feature);

    /// <summary>The Permissions Policy of a shown document (#1425); null for a document no context showed.</summary>
    internal static PermissionsPolicy? PermissionsPolicyOf(Document document) =>
        PermissionsPolicies.TryGetValue(document, out var policy) ? policy : null;

    /// <summary>
    /// The Permissions Policy of a document this context shows (#1425): inherited from the remote frame's iframe in another
    /// process (the page's <see cref="Page.FramePolicy"/>) for a top-level document, from the document around the iframe and
    /// the iframe's allow and allowfullscreen attributes for a nested one; declared by its response's Permissions-Policy
    /// header (an about:blank or about:srcdoc document and the engine's own pages declare none).
    /// </summary>
    private void AdoptPermissionsPolicy(Document document, string? header)
    {
        var inherited = IsTop ? _page.FramePolicy
            : Parent!.Document is { } parentDocument && PermissionsPolicyOf(parentDocument) is { } parentPolicy
                ? parentPolicy.ForFrame(ContainerPolicy(parentDocument))
                : null;
        PermissionsPolicies.AddOrUpdate(document, PermissionsPolicy.Create(document.Origin, inherited, header));
    }

    /// <summary>
    /// The container policy of this nested context's iframe (HTML, "process permissions policy attributes"): 'self' is the
    /// origin of the document around it, 'src' the origin its srcdoc (the document around it) or its src URL declares.
    /// </summary>
    private IReadOnlyDictionary<string, PermissionsAllowlist> ContainerPolicy(Document parentDocument)
    {
        var iframe = Container!;
        var src = parentDocument.Origin;
        if (!iframe.HasAttribute("srcdoc") && iframe.GetAttribute("src")?.Trim() is { Length: > 0 } text
            && Url.TryParse(text, Parent!.BaseUrl ?? parentDocument.Url, out var url) && url!.Scheme != "about" && !url.Origin.IsOpaque)
        {
            src = url.Origin;
        }

        return PermissionsPolicy.ParseContainerPolicy(iframe.GetAttribute("allow"), iframe.HasAttribute("allowfullscreen"),
            parentDocument.Origin, src);
    }

    /// <summary>
    /// The Permissions Policy the document of this context's remote frame inherits (#1425), as header text for the process
    /// manager (<see cref="RemoteFrameChanged.FramePolicy"/>); null without a document around the iframe.
    /// </summary>
    internal string? RemoteFramePolicy() =>
        Parent?.Document is { } parentDocument && PermissionsPolicyOf(parentDocument) is { } parentPolicy
            ? PermissionsPolicy.Serialize(parentPolicy.ForFrame(ContainerPolicy(parentDocument)))
            : null;

    /// <summary>The nested contexts of the iframes of the current document, in tree order.</summary>
    public IReadOnlyList<BrowsingContext> Children => _children;

    public RenderingPipeline Pipeline { get; }

    /// <summary>The style engine of the context's documents (the inspector reads the matched rules from it).</summary>
    public IStyleEngine StyleEngine => _styleEngine;

    public Document? Document { get; private set; }

    public Url? BaseUrl { get; private set; }

    /// <summary>The fragments of the last layout; null until the document is first laid out.</summary>
    public FragmentTree? Fragments { get; set; }

    public Size DocumentSize { get; set; }

    /// <summary>The scroll position of the context's viewport, CSS px.</summary>
    public Point Scroll { get; set; }

    /// <summary>
    /// The viewport in CSS px: the page's for the top-level context, the iframe's content box for a nested one. When it or the
    /// device scale changed, the imgs choose their source again (#1290).
    /// </summary>
    public Size Viewport
    {
        get;
        set
        {
            field = value;
            if ((value, _page.DeviceScale) != _imageSelectionEnvironment && _reselectImage is { } reselect && Document is { } document)
            {
                _imageSelectionEnvironment = (value, _page.DeviceScale);
                foreach (var element in Elements(document))
                {
                    if (element.LocalName == HtmlNames.Img && element.IsHtml
                        && (element.HasAttribute(AttributeNames.Srcset) || element.ParentElement?.LocalName == "picture"))
                    {
                        reselect(element);
                    }
                }
            }
        }
    }

    // The viewport and device scale the imgs last chose their sources for, and how an img of the document chooses again.
    private (Size Viewport, float Scale) _imageSelectionEnvironment;
    private Action<Element>? _reselectImage;

    public InputState Input { get; private set; } = new();

    /// <summary>The text selection in the context's document.</summary>
    public TextSelection Selection { get; } = new();

    /// <summary>The highlights of find in page (#1297) in this context's document, per text node; null without matches.</summary>
    public IReadOnlyDictionary<Node, IReadOnlyList<TextHighlight>>? FindHighlights { get; set; }

    /// <summary>The scroll offsets of the document's scroll containers per element (fragments are rebuilt), CSS px.</summary>
    public Dictionary<Node, Point> ElementScroll { get; } = [];

    /// <summary>The scroll containers of the last layout.</summary>
    public IReadOnlyList<ScrollContainer> ScrollContainers { get; set; } = [];

    /// <summary>The scroll container the keyboard scrolls when nothing has the focus: around the element clicked last.</summary>
    public Element? KeyScrollTarget { get; set; }

    /// <summary>The CSS transitions and animations of the document (#1184); null before the first document.</summary>
    public AnimationTimeline? Animations { get; private set; }

    /// <summary>
    /// True if the rendering update lays the context's document out: the top-level context, or a nested one whose iframe
    /// has a content box (not display: none, not 0×0) in a context that is laid out.
    /// </summary>
    public bool IsLaidOut => Parent is not { } parent || (Viewport is { Width: > 0, Height: > 0 } && parent.IsLaidOut);

    /// <summary>True once the document's loads (style sheets, scripts, images, web fonts) are done.</summary>
    public bool LoadsDone { get; private set; }

    /// <summary>True once the parser-blocking and deferred scripts have run.</summary>
    public bool ScriptsReady => _scriptsReady;

    /// <summary>The scripts of the current document; null while it has no realm (no scripts and no event handler attributes).</summary>
    internal ScriptRunner? Scripts => _scripts;

    /// <summary>A frame's <c>window.name</c> (#1270); the top-level context's name lives in the page's window.</summary>
    internal string Name { get; set; } = string.Empty;

    /// <summary>
    /// The scripts of the current document, created now if it has no realm yet (a tool evaluates in a page without
    /// scripts, or the page has init scripts); null without a document, without a script engine or with scripts off (a
    /// sandbox without allow-scripts, or a document parsed with scripting disabled).
    /// </summary>
    internal ScriptRunner? EnsureScripts(bool fromScript = false)
    {
        if (_scripts is null && _createScripts is { } create && _page.Services.Script is not null && !ScriptsDisabled
            && Document?.ScriptingEnabled != false)
        {
            if (fromScript)
            {
                // A running script that reaches this document's realm (#1648): the creation is a part of that script's time.
                create();
                return _scripts;
            }

            // The realm's creation is script work of the task (#1648): the engine builds the document's global and bindings.
            // The scripts it runs (the engine's own set-up jobs, the init scripts) count themselves already.
            var start = Stopwatch.GetTimestamp();
            var scriptBefore = _page.Performance.TaskScriptTicks;
            create();
            var own = Stopwatch.GetTimestamp() - start - (_page.Performance.TaskScriptTicks - scriptBefore);
            _page.Performance.AddScript(Math.Max(0, own), null);
        }

        return _scripts;
    }

    /// <summary>
    /// The realm of the current document: created with the document's import map, its module loading and fetch; the
    /// page's init scripts (<see cref="Page.InitScripts"/>) run in it first.
    /// </summary>
    private void CreateScripts(Document document, Url baseUrl, CancellationToken cancellationToken)
    {
        var importMap = _importMap;
        ScriptRunner? created = null;
        _scripts = created = new ScriptRunner(_page.Services.Script!, document, _page.Services.Html, _page.Services.CssParser,
            _styleEngine,
            _page.Services.ScriptLimits,
            (level, text, source, line) => _page.Publish(new ConsoleMessage(_page.Id, level, text, source, line)),
            (specifier, referrer) => ResolveModule(importMap, specifier, referrer, document, baseUrl),
            (url, timeLeft) => LoadModule(created!, url, timeLeft, document, cancellationToken),
            (request, abort) => FetchForScriptAsync(request, document, abort, cancellationToken),
            href => LoadWorkerScriptAsync(created!, href, document, cancellationToken), this,
            connectWebSocket: (url, protocols, abort) => ConnectWebSocketForScriptAsync(url, protocols, document, abort, cancellationToken),
            fetchStream: (request, stream, abort) => FetchForScriptAsync(request, document, abort, cancellationToken, stream),
            // Only a document created while the page's debugger is on gets a debuggable realm: Jint's debug mode makes scripts
            // slower and allocate more per call (a page can run into the memory limit), so it stays off otherwise.
            debugger: IsTop && _page.Debugging.Enabled ? _page.Debugging : null, wasm: _page.Services.Wasm,
            crossOriginIsolated: CrossOriginIsolatedByHeaders(document));
        if (_page.ServiceWorkers is { } serviceWorkers && _serviceWorkerClient is { } client && client.Url.Equals(document.Url))
        {
            created.InstallServiceWorkerContainer(serviceWorkers, client);
        }
        else if (IsTop && _loader.Proxy is not null && _page.ServiceWorkers is not null && ServiceWorkers.IsSecure(document.Url))
        {
            created.InstallCacheStorage(_page.Services.CacheStore, document.Url);
        }

        if (IsTop)
        {
            _page.Debugging.Attach(created.Debugger);
            foreach (var source in _page.InitScripts)
            {
                created.Run(new ScriptSource(source, string.Empty));
            }
        }
    }

    /// <summary>The context and all its nested contexts are done loading (the top-level Complete waits for this).</summary>
    public bool AllLoaded => LoadsDone && _children.All(child => child.AllLoaded);

    /// <summary>
    /// The id of the remote frame this nested context stands for (site isolation, #1218): its document runs in another
    /// process, the context has no document of its own. Null for a context with its own document.
    /// </summary>
    public int? RemoteFrame { get; private set; }

    /// <summary>The current URL of the context, null before its first navigation.</summary>
    public string? CurrentUrl => _currentUrl;

    /// <summary>
    /// Scripts are off in a page in mail mode (#1457), in an iframe with a sandbox attribute without the allow-scripts token, and
    /// in everything nested in it (HTML, sandboxing flags are inherited).
    /// </summary>
    public bool ScriptsDisabled => _page.MailMode || Parent?.ScriptsDisabled == true
        || (Container?.GetAttribute("sandbox") is { } sandbox
            && !sandbox.Split((char[])[' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries)
                .Any(token => token.Equals("allow-scripts", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// HTML "scripting is enabled" for a document this context is about to parse: the page has a script engine, the context
    /// is not sandboxed without allow-scripts (<see cref="ScriptsDisabled"/>), no enforced sandbox directive of the response's
    /// <paramref name="responseCsp"/> leaves allow-scripts out, and the document around a nested context has scripting (the
    /// sandboxing flags of its CSP carry over to its frames). The parser parses noscript as raw text with it (#1400).
    /// </summary>
    private bool ScriptingEnabledFor(IReadOnlyList<CspPolicy> responseCsp) =>
        _page.Services.Script is not null
        && !ScriptsDisabled
        && Parent?.Document?.ScriptingEnabled != false
        && !responseCsp.Any(policy => !policy.ReportOnly && policy.Directives.TryGetValue("sandbox", out var sandbox)
            && !sandbox.Values.Any(token => token.Equals("allow-scripts", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// The document of an iframe with a sandbox attribute without the allow-same-origin token, and of everything nested in it,
    /// counts as of an opaque origin for script access between documents (#1325: HTML, sandboxed origin browsing context flag):
    /// it reaches no other document, and no other document reaches it, whatever its URL's origin.
    /// </summary>
    public bool SandboxedOrigin => Parent?.SandboxedOrigin == true
        || (Container?.GetAttribute("sandbox") is { } sandbox
            && !sandbox.Split((char[])[' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries)
                .Any(token => token.Equals("allow-same-origin", StringComparison.OrdinalIgnoreCase)));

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

    /// <summary>The method and body of the current document's navigation (null for GET); a reload sends them again.</summary>
    public DocumentRequest? CurrentRequest { get; private set; }

    /// <summary>The host's HTML the top-level context shows or loads (<see cref="LoadHtml"/>, #1458); null for a URL's document.</summary>
    public (string Html, Url Base)? CurrentHtml { get; private set; }

    // The document parsed from the host's HTML (#1458) until the next navigation starts: only its loads may ask the host for cid: parts.
    private Document? _htmlDocument;

    /// <summary>
    /// A cid: part for the top-level context's loader (#1458): asked from the host only while the context loads or shows the
    /// host's HTML, so a page navigated to afterwards (or the one before) gets none.
    /// </summary>
    private Task<LoadedResource?> InlineResourceAsync(Url url, CancellationToken cancellationToken) =>
        _htmlDocument is not null ? _page.RequestInlineResourceAsync(url, cancellationToken) : Task.FromResult<LoadedResource?>(null);

    private (string Url, UrlThreat Threat, Document Document)? _urlWarning;

    /// <summary>The URL and threat of the URL check's warning page while the context shows it; null otherwise.</summary>
    public (string Url, UrlThreat Threat)? UrlWarning =>
        _urlWarning is { } warning && Document == warning.Document ? (warning.Url, warning.Threat) : null;

    /// <summary>Loads the URL of the shown warning page after all, without asking the URL check again, under the same navigation.</summary>
    public void ContinueToUnsafeUrl()
    {
        if (UrlWarning is { } warning)
        {
            // A flagged redirect target is loaded with GET; the method and body belong to the navigation's first URL.
            Navigate(_navigation, warning.Url, revalidate: false, warning.Url == _currentUrl ? CurrentRequest : null, skipUrlCheck: true);
        }
    }

    private (string Url, CertificateError Certificate, bool CanContinue, Document Document)? _certificateWarning;

    /// <summary>
    /// The URL, refused certificate and whether "Continue" is offered of the certificate warning page (#1300) while the context
    /// shows it; null otherwise.
    /// </summary>
    public (string Url, CertificateError Certificate, bool CanContinue)? CertificateWarning =>
        _certificateWarning is { } warning && Document == warning.Document ? (warning.Url, warning.Certificate, warning.CanContinue) : null;

    /// <summary>Loads the URL of the shown certificate warning page again, under the same navigation, once its certificate is allowed.</summary>
    public void ContinueWithCertificateError()
    {
        if (CertificateWarning is { } warning)
        {
            Navigate(_navigation, warning.Url, revalidate: false, warning.Url == _currentUrl ? CurrentRequest : null, skipUrlCheck: true);
        }
    }

    private (string Url, string Site, Document Document)? _maskWarning;

    /// <summary>The URL and site of the mask warning page (#1274) while the context shows it; null otherwise.</summary>
    public (string Url, string Site)? UserAgentMaskWarning =>
        _maskWarning is { } warning && Document == warning.Document ? (warning.Url, warning.Site) : null;

    /// <summary>
    /// Commits the mask warning page for the shown document's URL and site in place (#1274): no navigation, so the host's
    /// history entry stays. Only the top-level frame, and only for an http or https document.
    /// </summary>
    public void ShowUserAgentMaskWarning()
    {
        if (!IsTop || Document is not { } document || Sites.SiteOf(document.Url) is not { } site)
        {
            return;
        }

        Stop();
        var loading = new CancellationTokenSource();
        _loading = loading;
        _ = ShowUserAgentMaskWarningAsync(document.Url, site, loading.Token);
    }

    /// <summary>Loads the URL of the shown mask warning page again (in place, under the same navigation), with the page's identity of now.</summary>
    public void LoadUserAgentMaskWarningUrl()
    {
        if (UserAgentMaskWarning is { } warning)
        {
            Navigate(_navigation, warning.Url, revalidate: false, warning.Url == _currentUrl ? CurrentRequest : null);
        }
    }

    private async Task ShowUserAgentMaskWarningAsync(Url url, string site, CancellationToken cancellationToken)
    {
        try
        {
            // An engine page replaces the document: it is no service worker client (#1199).
            DropServiceWorkerClient();
            var options = _page.Services.UserAgent;
            var ownName = string.IsNullOrWhiteSpace(options.HostProduct) ? "ManagedWebEngine" : options.HostProduct.Trim();
            var bytes = UserAgentMaskWarningPage.Build(System.Globalization.CultureInfo.CurrentUICulture, site, ownName,
                _page.OwnIdentity.UserAgent, _page.MaskedIdentity.UserAgent);
            var (parsed, parseTime) = await Task.Run(() => TimedParse(bytes, new HtmlParseOptions(url) { ScriptingEnabled = ScriptingEnabledFor([]) }), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _page.AddParseTime(parseTime);
            _maskWarning = (url.Href, site, parsed.Document);
            await ShowDocumentAsync(parsed.Document, null, cancellationToken, enginePage: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _page.Publish(new EngineFault(_page.Id, $"The mask warning page for {url.Href} failed: {exception.Message}"));
        }
    }

    public void Navigate(NavigationId navigation, string url, bool revalidate, DocumentRequest? request = null, bool skipUrlCheck = false)
    {
        Stop();
        _shown = (_currentUrl, CurrentRequest, CurrentHtml, _htmlDocument);
        CurrentRequest = request;
        _loader.Revalidate = revalidate;
        // Every request of this navigation (document, style sheets, images) goes through the page's proxy of now.
        _loader.Proxy = _page.Proxy;
        _loader.EmbedderTopLevelSite = _page.EmbedderTopLevelSite;
        var loading = new CancellationTokenSource();
        _loading = loading;
        _navigation = navigation;
        _currentUrl = url;
        CurrentHtml = null;
        _htmlDocument = null;
        _ = NavigateAsync(navigation, url, null, loading.Token, request, skipUrlCheck);
    }

    /// <summary>
    /// Shows the host's <paramref name="html"/> in the top-level context (#1458): the document about:blank with an opaque origin,
    /// its relative URLs resolved against <paramref name="baseUrl"/>, through the srcdoc path of the iframes.
    /// </summary>
    public void LoadHtml(NavigationId navigation, string html, Url baseUrl)
    {
        Stop();
        _shown = (_currentUrl, CurrentRequest, CurrentHtml, _htmlDocument);
        CurrentRequest = null;
        _loader.Revalidate = false;
        _loader.Proxy = _page.Proxy;
        _loader.EmbedderTopLevelSite = _page.EmbedderTopLevelSite;
        var loading = new CancellationTokenSource();
        _loading = loading;
        _navigation = navigation;
        _currentUrl = "about:blank";
        CurrentHtml = (html, baseUrl);
        _htmlDocument = null;
        _ = NavigateAsync(navigation, "about:blank", (html, baseUrl), loading.Token);
    }

    /// <summary>
    /// The initial about:blank document of a nested context, made synchronously when the context is created (#1381; HTML, "create
    /// a new child navigable"): of the origin of the document around it (opaque in a sandbox without allow-same-origin), with its
    /// policies and its base URL, complete at once, its realm made on demand. A script reaches it through the iframe's
    /// contentDocument and contentWindow right after inserting the iframe; the document the iframe then loads replaces it.
    /// </summary>
    private void ShowInitialDocument(Url parentBase)
    {
        Url.TryParse("about:blank", null, out var blank);
        var (parsed, parseTime) = TimedParse([], new HtmlParseOptions(blank!) { TransportEncoding = "utf-8", ScriptingEnabled = ScriptingEnabledFor([]) });
        _page.AddParseTime(parseTime);
        var document = parsed.Document;
        var loading = new CancellationTokenSource();
        _loading = loading;
        _currentUrl = "about:blank";
        _responseReferrerPolicy = null;
        _responseCsp = [];
        _responseRefresh = null;
        _responseOpenerPolicy = CrossOriginOpenerPolicy.UnsafeNone;
        _responseEmbedderPolicy = Parent?.EmbedderPolicy ?? CrossOriginEmbedderPolicy.UnsafeNone;
        _responsePermissionsPolicy = null;
        var baseUrl = AdoptPolicies(document, parentBase, enginePage: false);
        if (SandboxedOrigin)
        {
            document.Origin = Origin.CreateOpaque();
            AdoptPermissionsPolicy(document, null);
        }

        _styleEngine.SetStyleSheets(document, []);
        _ = InstallDocument(document, baseUrl, [], loading.Token);
        document.ReadyState = DocumentReadyState.Complete;
        _scriptsReady = true;
    }

    /// <summary>
    /// An iframe inserted without a URL to load (no src, about:blank, or one refused) keeps its initial document (HTML, "process
    /// the iframe attributes" on the initial insertion): its load is done, and load fires once at the iframe, as a task of its own.
    /// </summary>
    private async Task KeepInitialDocumentAsync(Document document, CancellationToken cancellationToken)
    {
        await Task.Yield();
        if (cancellationToken.IsCancellationRequested || Document != document)
        {
            return;
        }

        LoadsDone = true;
        Parent?.FrameLoaded(this);
        _page.RequestFrame();
    }

    /// <summary>
    /// Loads the document of a nested context's iframe: its srcdoc, else its src, else about:blank. On the iframe's
    /// <paramref name="initialInsertion"/> an about:blank URL keeps the initial document instead (#1381).
    /// </summary>
    private void NavigateToContainer(Url parentBase, bool initialInsertion = false)
    {
        if (Container is not { } iframe)
        {
            return;
        }

        // A script re-pointed the iframe (#1380): a remote frame ends with its renderer; the next document of another site gets
        // a new one, a document of this site loads here again.
        if (RemoteFrame is not null)
        {
            _page.DetachRemoteFrame(this);
            RemoteFrame = null;
        }

        // An object's nested document (#1483) comes from its data attribute; it has no srcdoc.
        var isObject = iframe.LocalName == HtmlNames.Object;
        if (!isObject && iframe.GetAttribute("srcdoc") is { } srcdoc)
        {
            Stop();
            var loading = new CancellationTokenSource();
            _loading = loading;
            _currentUrl = "about:srcdoc";
            // The srcdoc document's own requests (images, style sheets, scripts, fetch) go through the page's proxy too (#1481).
            _loader.Proxy = _page.Proxy;
            _ = NavigateAsync(default, "about:srcdoc", (srcdoc, parentBase), loading.Token);
            return;
        }

        var src = iframe.GetAttribute(isObject ? "data" : "src")?.Trim();
        var url = !string.IsNullOrEmpty(src) && Url.TryParse(src, parentBase, out var resolved) ? resolved!.Href : "about:blank";
        if (Parent?.Document is { } parentDocument && url != "about:blank" && Url.TryParse(url, null, out var frameUrl))
        {
            // CSP frame-src of the document around the iframe: a refused frame stays about:blank.
            var csp = CspOf(parentDocument);
            frameUrl = csp.Upgrade(frameUrl!);
            url = Refused(csp.CheckFetch(CspFetch.Frame, frameUrl, parentDocument.Origin), parentDocument) ? "about:blank" : frameUrl.Href;
        }

        if (url != "about:blank" && Url.TryParse(url, null, out var remoteUrl) && _page.BlockRemoteLoad(remoteUrl!))
        {
            // Mail mode (#1457): a remote iframe stays about:blank until the host allows remote content.
            url = "about:blank";
        }

        if (HasAncestorWithUrl(url))
        {
            // HTML, "process the iframe attributes": an iframe whose URL a context around it already shows stays about:blank,
            // so a page that frames itself does not nest down to the depth limit.
            url = "about:blank";
        }

        if (initialInsertion && url == "about:blank" && Document is { } initial && _loading is { } initialLoading)
        {
            _ = KeepInitialDocumentAsync(initial, initialLoading.Token);
            return;
        }

        // An iframe that mixed content blocks never goes to a process of its own: it navigates here, where the loader blocks
        // it with the document around it as the client (an http iframe of an https page is always cross-site).
        if (IsCrossSite(url) && !IsBlockedMixedContent(url))
        {
            // Site isolation: the document of another site runs in its own process; this context only keeps its place. The
            // document it showed here so far (at first the initial about:blank one, #1381) stays until the remote frame's
            // document loaded (RemoteFrameStateChanged).
            Stop();
            _currentUrl = url;
            LoadsDone = false;
            RemoteFrame = _page.AttachRemoteFrame(this);
            return;
        }

        Navigate(default, url, revalidate: false);
    }

    /// <summary>
    /// True if site isolation is on and <paramref name="url"/> (http or https) is of another site than the nearest document
    /// around this context that has one of its own (an about:srcdoc or about:blank document belongs to the one around it).
    /// </summary>
    private bool IsCrossSite(string url)
    {
        if (!_page.Services.SiteIsolation || !Url.TryParse(url, null, out var target) || target!.Scheme is not ("http" or "https"))
        {
            return false;
        }

        for (var ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor.Document is { } document && document.Url.Scheme != "about")
            {
                return PublicSuffixes.Site(document.Url) != PublicSuffixes.Site(target);
            }
        }

        return false;
    }

    /// <summary>True if <paramref name="url"/> as this iframe's document is mixed content of the document around it, which blocks it.</summary>
    private bool IsBlockedMixedContent(string url) =>
        Parent?.Document?.Origin is { } client && Url.TryParse(url, null, out var target)
        && MixedContent.Check(client, target!, RequestDestination.Document) == MixedContent.Verdict.Blocked;

    /// <summary>The process manager's news about this remote frame: its document loaded, or its process died.</summary>
    public void RemoteFrameStateChanged(RemoteFrameState state)
    {
        if (RemoteFrame is null)
        {
            return;
        }

        if (state == RemoteFrameState.Loaded)
        {
            // The document of the other site is there: the one shown here so far goes away with its scripts and frames, and
            // the iframe's contentDocument is null from now on.
            DisposeChildren();
            _scripts?.Dispose();
            _scripts = null;
            _createScripts = null;
            if (Document is { } shown)
            {
                _page.Images.RemoveBaseUrl(shown);
            }

            Document = null;
            Fragments = null;
            LoadsDone = true;
            Parent?.FrameLoaded(this);
            return;
        }

        // The frame's process is gone: the context shows the crashed frame in the iframe's box, in this process, and the
        // page around it keeps running.
        _page.DetachRemoteFrame(this);
        RemoteFrame = null;
        Stop();
        var loading = new CancellationTokenSource();
        _loading = loading;
        _ = ShowCrashedAsync(_currentUrl ?? "about:blank", loading.Token);
    }

    private async Task ShowCrashedAsync(string urlText, CancellationToken cancellationToken)
    {
        try
        {
            Url.TryParse("about:blank", null, out var blank);
            var bytes = ErrorPage.Build(urlText, "This frame crashed", "The process of this frame ended. The page around it keeps running.");
            var (parsed, parseTime) = await Task.Run(() => TimedParse(bytes, new HtmlParseOptions(blank!) { ScriptingEnabled = ScriptingEnabledFor([]) }), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _page.AddParseTime(parseTime);
            await ShowDocumentAsync(parsed.Document, null, cancellationToken, enginePage: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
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
    /// <summary>The cookie context of <c>document.cookie</c> in <paramref name="document"/> (#1195).</summary>
    internal CookieContext ScriptCookies(Document document) => CookieContext.Script(IsTop ? document.Url : TopDocumentUrl ?? document.Url);

    /// <summary>
    /// Reads a file the user chose for a file input (#1273) through the engine's file access (in a sandboxed renderer the
    /// network process, which the host granted the file): its bytes and last modification in ms since the Unix epoch (now
    /// when unknown); null when it cannot be read. The whole file is read into memory.
    /// </summary>
    internal async Task<(byte[] Body, long LastModified)?> ReadChosenFileAsync(string path)
    {
        if (!Path.IsPathFullyQualified(path) || Document is not { } document || !Url.TryParse(new Uri(path).AbsoluteUri, null, out var url))
        {
            return null;
        }

        try
        {
            var resource = await _loader.LoadAsync(url!, RequestDestination.Other,
                SubresourceCookies(document), CancellationToken.None, type: NetworkResourceType.Other);
            var modified = resource.Headers.Get("Last-Modified") is { } text
                && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var time)
                ? time.ToUnixTimeMilliseconds()
                : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return (resource.Body, modified);
        }
        catch (NetException)
        {
            return null;
        }
    }

    private CookieContext SubresourceCookies(Document document) => CookieContext.Subresource(IsTop ? document.Url : TopDocumentUrl ?? document.Url);

    /// <summary>Cancels the running navigation and its outstanding loads, also those of the nested contexts.</summary>
    public void Stop()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
        // A navigation that starts first, and the unloading of the document, cancel its pending refresh.
        CancelRefresh();
        foreach (var child in _children)
        {
            child.Stop();
        }
    }

    public void Dispose()
    {
        Stop();
        DisposeChildren();
        if (RemoteFrame is not null)
        {
            _page.DetachRemoteFrame(this);
            RemoteFrame = null;
        }

        _scripts?.Dispose();
        _scripts = null;
        DropServiceWorkerClient();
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
        CancellationToken cancellationToken, DocumentRequest? request = null, bool skipUrlCheck = false)
    {
        _urlWarning = null;
        _certificateWarning = null;
        // A Refresh header belongs to the response it came with: a navigation cancelled before its document was shown must not
        // leave it to the next document (for example the URL check's warning page).
        _responseRefresh = null;
        try
        {
            Publish(new NavigationStarted(_page.Id, navigation, urlText));
            Publish(new LoadStateChanged(_page.Id, navigation, LoadState.Loading));

            if (!IsTop)
            {
                // An iframe's document loads as a task of its own (HTML: navigating a navigable queues its tasks), so it never
                // runs inside the parent's load. A small srcdoc, or a data: URL or a response that is there at once, parses fast
                // enough that the awaits below could otherwise go on at once and run the frame's scripts before the parent's
                // own parser-blocking scripts (#1356: a data: frame's message reached the page before its onmessage existed).
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (srcdoc is { } inline)
            {
                // The document of an iframe's srcdoc: about:srcdoc, with the base URL of the iframe's document. At the top level
                // the host's HTML (LoadHtml, #1458): about:blank with an opaque origin (as Chrome's for such content) and the
                // host's base URL; the host's history entry commits as about:blank.
                Url.TryParse(IsTop ? "about:blank" : "about:srcdoc", null, out var srcdocUrl);
                var bytes = Encoding.UTF8.GetBytes(inline.Html);
                var (inlineParsed, inlineTime) = await Task.Run(() => TimedParse(bytes,
                    new HtmlParseOptions(srcdocUrl!) { TransportEncoding = "utf-8", ScriptingEnabled = ScriptingEnabledFor([]) }), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (IsTop)
                {
                    inlineParsed.Document.Origin = Origin.CreateOpaque();
                    Publish(new NavigationCommitted(_page.Id, navigation, srcdocUrl!.Href, 200));
                    _page.TopDocumentCommitted(srcdocUrl);
                    // An opaque document has no service worker; the one before stops being a client.
                    DropServiceWorkerClient();
                    _htmlDocument = inlineParsed.Document;
                }

                _page.AddParseTime(inlineTime);
                _responseReferrerPolicy = null;
                _responseCsp = [];
                _responseRefresh = null;
                // An about:srcdoc document has the embedder policy of the document around it.
                _responseOpenerPolicy = CrossOriginOpenerPolicy.UnsafeNone;
                _responseEmbedderPolicy = Parent?.EmbedderPolicy ?? CrossOriginEmbedderPolicy.UnsafeNone;
                _responsePermissionsPolicy = null;
                await ShowDocumentAsync(inlineParsed.Document, inline.Base, cancellationToken);
                return;
            }

            if (!Url.TryParse(urlText, null, out var url))
            {
                await ShowErrorAsync(navigation, urlText, null, NavigationError.InvalidUrl, "The address is not a valid URL.",
                    cancellationToken);
                return;
            }

            if (!skipUrlCheck && await CheckUrlAsync(url!, cancellationToken) is { } threat)
            {
                await ShowUrlWarningAsync(navigation, urlText, url!, threat, cancellationToken);
                return;
            }

            LoadedResource resource;
            // A navigation in the scope of a service worker registration is handled by its active worker (#1199). The old
            // document stays a client until the new one replaces it, so a waiting worker keeps waiting through a reload.
            // A page with a proxy uses no service workers (#1481): they are shared by the engine's pages and load directly.
            var controller = IsTop && request is null && _loader.Proxy is null ? _page.ServiceWorkers?.ControllerForNavigation(url!) : null;
            try
            {
                // Every redirect target is checked too, before it is requested (skipUrlCheck covers only the first URL).
                // An iframe's document is checked for mixed content against the document around it.
                resource = (controller is null
                               ? null
                               : await controller.FetchAsync(url!, "GET", [], "navigate", "document", null, "include", cancellationToken,
                                   _page.Services.UrlCheck is null ? null : CheckRedirectAsync))
                           ?? await _loader.LoadAsync(url!, RequestDestination.Document, DocumentCookies, cancellationToken, request,
                               beforeRedirect: _page.Services.UrlCheck is null ? null : CheckRedirectAsync, client: Parent?.Document?.Origin,
                               authenticate: _page.AskCredentialsAsync);
            }
            catch (UnsafeRedirectException blocked)
            {
                await ShowUrlWarningAsync(navigation, blocked.Url.Href, blocked.Url, blocked.Threat, cancellationToken);
                return;
            }
            catch (NetException exception) when (exception.Certificate is { } certificate)
            {
                await ShowCertificateWarningAsync(navigation, urlText, url!, certificate, cancellationToken);
                return;
            }
            catch (NetException exception)
            {
                await ShowErrorAsync(navigation, urlText, url, ErrorOf(exception.Kind), exception.Message, cancellationToken);
                return;
            }

            // A file to save, not a document (#1272): the context keeps its document, the host's history stays as it was.
            if (DownloadFileName.IsAttachment(resource.Headers.Get("Content-Disposition")) || IsDownloadType(resource.MimeType))
            {
                StartDownload(resource, null);
                (_currentUrl, CurrentRequest, CurrentHtml, _htmlDocument) = _shown;
                LoadsDone |= !IsTop;
                Parent?.CheckFramesLoaded();
                if (IsTop)
                {
                    _page.TopNavigationKeptDocument();
                }

                Publish(new NavigationFailed(_page.Id, navigation, urlText, NavigationError.Download, "The URL is a download."));
                Publish(new LoadStateChanged(_page.Id, navigation, LoadState.Complete));
                return;
            }

            if (!IsHtml(resource.MimeType))
            {
                await ShowErrorAsync(navigation, urlText, resource.Url, NavigationError.Other,
                    $"The content type \"{resource.MimeType ?? "unknown"}\" cannot be shown.", cancellationToken);
                return;
            }

            // The response's CSP comes first: its sandbox directive decides whether scripting is enabled for the parse.
            var responseCsp = ParseCspHeaders(resource);
            var options = new HtmlParseOptions(resource.Url)
            {
                TransportEncoding = resource.Charset,
                ScriptingEnabled = ScriptingEnabledFor(responseCsp),
            };
            var (parsed, parseTime) = await Task.Run(() => TimedParse(resource.Body, options), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _page.AddParseTime(parseTime);
            if (CurrentRequest is not null && resource.Method == "GET")
            {
                // A POST answered by a redirect to a GET (303): a reload loads that page, it does not post again.
                CurrentRequest = null;
                _currentUrl = resource.Url.Href;
            }

            if (!IsTop && FrameAncestorsRefuse(new CspList(responseCsp), resource.Url))
            {
                await ShowErrorAsync(navigation, urlText, resource.Url, NavigationError.Other,
                    $"{resource.Url.Host} refused to be shown in a frame (Content Security Policy frame-ancestors).", cancellationToken);
                return;
            }

            // HTML, "check a navigation response's adherence to its embedder policy" (as Chrome): under a parent with a COEP
            // the frame's document needs a COEP of its own, and from another origin a CORP that lets the parent embed it.
            if (!IsTop && Parent!.EmbedderPolicy != CrossOriginEmbedderPolicy.UnsafeNone && Parent.Document is { } embedder
                && (CrossOriginIsolation.ParseEmbedderPolicy(resource.Headers.Get("Cross-Origin-Embedder-Policy")) == CrossOriginEmbedderPolicy.UnsafeNone
                    || !CrossOriginIsolation.AllowsResponse(embedder.Origin, resource.Url, resource.Headers.Get("Cross-Origin-Resource-Policy"),
                        Parent.EmbedderPolicy, credentialsIncluded: true)))
            {
                // A frame's failed navigation is not the host's business (Publish); the console says it, as in Chrome.
                var blocked = $"{resource.Url.Href} was blocked in a frame: the page's Cross-Origin-Embedder-Policy needs the frame "
                    + "to send a Cross-Origin-Embedder-Policy, and from another origin a Cross-Origin-Resource-Policy.";
                _page.Publish(new ConsoleMessage(_page.Id, ConsoleLevel.Error, blocked, embedder.Url.Href, 0));
                await ShowErrorAsync(navigation, urlText, resource.Url, NavigationError.Other, blocked, cancellationToken);
                return;
            }

            Publish(new NavigationCommitted(_page.Id, navigation, resource.Url.Href, resource.Status)
            {
                CertificateErrorAllowed = resource.CertificateErrorAllowed,
            });
            if (IsTop)
            {
                _page.TopDocumentCommitted(resource.Url);
            }

            // The navigation may have been redirected (or answered with a response of another URL): the document keeps the
            // worker only if its own URL is still in that worker's registration; else it has no controller.
            AddServiceWorkerClient(resource.Url,
                controller is not null && _page.ServiceWorkers!.Match(resource.Url) == controller.Registration ? controller : null);
            _responseReferrerPolicy = Referrers.ParseHeader(resource.Headers.Get("Referrer-Policy"));
            _responseCsp = responseCsp;
            _responseRefresh = resource.Headers.Get("Refresh");
            _responseOpenerPolicy = CrossOriginIsolation.ParseOpenerPolicy(resource.Headers.Get("Cross-Origin-Opener-Policy"));
            _responseEmbedderPolicy = CrossOriginIsolation.ParseEmbedderPolicy(resource.Headers.Get("Cross-Origin-Embedder-Policy"));
            _responsePermissionsPolicy = resource.Headers.Get("Permissions-Policy");
            // :lang() falls back to the Content-Language header when it names exactly one language (#1234).
            parsed.Document.ContentLanguage = resource.Headers.Get("Content-Language")?.Split(',') is [var language]
                && language.Trim().Length > 0 ? language.Trim() : null;
            await ShowDocumentAsync(parsed.Document, null, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Publish(new NavigationFailed(_page.Id, navigation, urlText, NavigationError.Cancelled, "The navigation was cancelled."));
        }
        catch (Exception exception)
        {
            if (exception is OutOfMemoryException outOfMemory)
            {
                // The renderer ends here (#1466): a navigation out of memory is no failed navigation it could go on from.
                _page.Services.OutOfMemory?.Invoke(outOfMemory);
            }

            // A nested context that broke counts as loaded, so the top-level Complete does not wait for it forever.
            LoadsDone = !IsTop;
            Parent?.CheckFramesLoaded();
            if (IsTop)
            {
                _page.TopNavigationKeptDocument();
            }

            _page.Publish(new EngineFault(_page.Id, $"Navigation to {urlText} failed: {exception.Message}"));
        }
    }

    /// <summary>
    /// Asks the host's URL check about an http or https URL before its document is requested. Null (load it) without a
    /// check, for other schemes, for Safe and Unknown, when the check throws and when it has not answered within
    /// <see cref="UrlCheckTimeout"/> (fail open); otherwise the threat to warn about.
    /// </summary>
    private async Task<UrlThreat?> CheckUrlAsync(Url url, CancellationToken cancellationToken)
    {
        if (_page.Services.UrlCheck is not { } check || url.Scheme is not ("http" or "https"))
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(UrlCheckTimeout);
        try
        {
            // WaitAsync: a check that ignores its token still cannot hold the navigation past the timeout.
            var verdict = await check.CheckAsync(url.Href, timeout.Token).AsTask().WaitAsync(timeout.Token);
            return verdict switch
            {
                UrlVerdict.Malware => UrlThreat.Malware,
                UrlVerdict.Phishing => UrlThreat.Phishing,
                UrlVerdict.UnwantedSoftware => UrlThreat.UnwantedSoftware,
                _ => null,
            };
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Timed out or broken: the page loads (fail open), and the page's console says why.
            var reason = exception is OperationCanceledException
                ? $"did not answer within {UrlCheckTimeout.TotalSeconds:0} s"
                : $"failed ({exception.Message})";
            _page.Publish(new ConsoleMessage(_page.Id, ConsoleLevel.Warn, $"The URL check {reason}; {url.Href} loads unchecked.", url.Href, 0));
            return null;
        }
    }

    /// <summary>The URL check of a redirect target: throws <see cref="UnsafeRedirectException"/> when it is flagged.</summary>
    private async Task CheckRedirectAsync(Url target, CancellationToken cancellationToken)
    {
        if (await CheckUrlAsync(target, cancellationToken) is { } threat)
        {
            throw new UnsafeRedirectException(target, threat);
        }
    }

    /// <summary>A redirect of a document navigation led to a URL the URL check flagged; it was not requested.</summary>
    private sealed class UnsafeRedirectException(Url url, UrlThreat threat) : Exception($"The redirect target {url.Href} was flagged.")
    {
        public Url Url { get; } = url;

        public UrlThreat Threat { get; } = threat;
    }

    /// <summary>Reports the blocked navigation and shows the engine's warning page for the URL check's verdict in place of the document.</summary>
    private async Task ShowUrlWarningAsync(NavigationId navigation, string urlText, Url url, UrlThreat threat, CancellationToken cancellationToken)
    {
        // An engine page replaces the document: it is no service worker client (#1199).
        DropServiceWorkerClient();
        var (title, message) = UrlWarningPage.TextOf(threat);
        Publish(new NavigationFailed(_page.Id, navigation, urlText, NavigationError.UnsafeUrl, message));
        var bytes = UrlWarningPage.Build(url.Href, title, message);
        var (parsed, parseTime) = await Task.Run(() => TimedParse(bytes, new HtmlParseOptions(url) { ScriptingEnabled = ScriptingEnabledFor([]) }), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _page.AddParseTime(parseTime);
        _urlWarning = (url.Href, threat, parsed.Document);
        await ShowDocumentAsync(parsed.Document, null, cancellationToken);
    }

    /// <summary>
    /// Reports the refused certificate and shows the engine's certificate warning page in place of the document (#1300). An HSTS
    /// host, and an engine without certificate exceptions, get no "Continue".
    /// </summary>
    private async Task ShowCertificateWarningAsync(NavigationId navigation, string urlText, Url url, CertificateError certificate,
        CancellationToken cancellationToken)
    {
        DropServiceWorkerClient();
        var canContinue = _page.Services.CertificateExceptions is not null && !_page.Hsts.IsKnownHost(certificate.Host);
        // The warning page's URL, as its continue request names it (#1300).
        Publish(new NavigationFailed(_page.Id, navigation, url.Href, NavigationError.Certificate,
            $"{CertificateWarningPage.Title}: {CertificateWarningPage.ReasonText(certificate.Reason)}"));
        var bytes = CertificateWarningPage.Build(certificate, canContinue);
        var (parsed, parseTime) = await Task.Run(() => TimedParse(bytes, new HtmlParseOptions(url) { ScriptingEnabled = ScriptingEnabledFor([]) }), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _page.AddParseTime(parseTime);
        _certificateWarning = (url.Href, certificate, canContinue, parsed.Document);
        await ShowDocumentAsync(parsed.Document, null, cancellationToken, enginePage: true);
    }

    /// <summary>Parses the document and measures how long it took (runs on the thread pool).</summary>
    private (HtmlParseResult Result, TimeSpan Time) TimedParse(byte[] bytes, HtmlParseOptions options)
    {
        var start = Stopwatch.GetTimestamp();
        var result = _page.Services.Html.ParseDocument(bytes, options);
        // The document keeps the parse's scripting state whatever parser built it: the scripts, layout (noscript) and the
        // serializer follow it.
        result.Document.ScriptingEnabled = options.ScriptingEnabled;
        return (result, Stopwatch.GetElapsedTime(start));
    }

    /// <summary>Reports the failure and shows the engine's own error page in place of the document.</summary>
    private async Task ShowErrorAsync(NavigationId navigation, string urlText, Url? url, NavigationError error, string message,
        CancellationToken cancellationToken)
    {
        // An engine page replaces the document: it is no service worker client (#1199).
        DropServiceWorkerClient();
        Publish(new NavigationFailed(_page.Id, navigation, urlText, error, message));
        Url.TryParse("about:blank", null, out var blank);
        var bytes = ErrorPage.Build(urlText, "This page cannot be shown", message);
        var (parsed, parseTime) = await Task.Run(() => TimedParse(bytes, new HtmlParseOptions(url ?? blank!) { ScriptingEnabled = ScriptingEnabledFor([]) }), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _page.AddParseTime(parseTime);
        await ShowDocumentAsync(parsed.Document, null, cancellationToken, enginePage: true);
    }

    /// <summary>
    /// Hands the document to the context: style sheets first, then the document becomes the context's (so the first
    /// rendering update already has its sheets), then its iframes get their nested contexts, then web fonts and images;
    /// Complete when all are done. Until then the previous document stays. Text is laid out with the fallback fonts until
    /// its web font arrives, then laid out again. <paramref name="fallbackBase"/> is the base URL of a srcdoc document.
    /// </summary>
    /// <remarks>
    /// An <paramref name="enginePage"/> (the error page, the crashed-frame page) is the engine's own: it gets an opaque origin
    /// and neither the referrer policy of an earlier response nor the origin of the document around it.
    /// </remarks>
    private async Task ShowDocumentAsync(Document document, Url? fallbackBase, CancellationToken cancellationToken, bool enginePage = false)
    {
        var baseUrl = AdoptPolicies(document, fallbackBase, enginePage);
        var sheets = await LoadStyleSheetsAsync(document, baseUrl, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _styleEngine.SetStyleSheets(document, sheets);
        document.TakeDocumentStyleSheetsDirty();
        var images = InstallDocument(document, baseUrl, sheets, cancellationToken);

        // Whole-document parsing (Q13): the parser-blocking scripts run now in document order, then the deferred ones;
        // async scripts run as they arrive. Complete waits for the async scripts, the images and the web fonts.
        document.ReadyState = DocumentReadyState.Loading;
        DeclareRefreshesOf(document, enginePage);

        // A style sheet link a script inserts (or re-points) from now on loads too and fires load or error at the link (#1432);
        // its sheet applies in tree order with the others (#1452). The links' hrefs whose sheet is loaded or loading.
        var linkedSheets = Elements(document).Where(element => element.LocalName == HtmlNames.Link)
            .ToDictionary(link => link, link => link.GetAttribute("href"));
        _insertedLoads.Clear();
        Action<Element> styleSheetLinkChanged = link =>
            DelayLoad(document, LoadInsertedStyleSheetAsync(document, link, baseUrl, linkedSheets, cancellationToken));
        document.LinkChanged = styleSheetLinkChanged;
        var asyncScripts = await RunScriptsAsync(document, baseUrl, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _scriptsReady = true;
        var scriptImages = LoadScriptStyleImagesAsync(document, baseUrl, cancellationToken);

        // The media elements of the parsed document start their resource selection, so the listeners its scripts added hear
        // every event; their loads do not delay the load event (#1202).
        _page.Media.Discover(this, document);
        SetReadyState(document, DocumentReadyState.Interactive);
        FireLoadEvent(document, new Event("DOMContentLoaded") { Bubbles = true, IsTrusted = true });
        // HTML: once the parser stopped, the viewport scrolls to the fragment of the document's URL (#1332).
        ScrollToFragment(document);
        _page.RequestFrame();

        // The page's icon (#1298): chosen once the parser-blocking scripts ran, again when a link changes; never delays load.
        // The engine's own pages have none; the URL warning page keeps the flagged URL, which must not be asked for an icon.
        _favicon = null;
        if (IsTop && !enginePage && _urlWarning?.Document != document)
        {
            _ = LoadFaviconAsync(document, baseUrl, cancellationToken);
            document.LinkChanged = link =>
            {
                styleSheetLinkChanged(link);
                _ = LoadFaviconAsync(document, baseUrl, cancellationToken);
            };
        }

        await Task.WhenAll(images, scriptImages, asyncScripts);
        cancellationToken.ThrowIfCancellationRequested();
        await InsertedLoadsAsync(cancellationToken);
        await FramesLoadedAsync(cancellationToken);

        LoadsDone = true;
        SetReadyState(document, DocumentReadyState.Complete);
        if (document.DefaultView is { } window)
        {
            FireLoadEvent(window, new Event("load") { IsTrusted = true });
        }

        // After the frame's own load, load fires at its iframe in the document around it (#1380).
        Parent?.FrameLoaded(this);

        // The document has completely loaded: a declared refresh starts its timer now.
        if (_refreshWaiting is { } waiting && Document == document)
        {
            _refreshWaiting = null;
            ScheduleRefresh(document, waiting.Delay, waiting.Target);
        }

        _page.RequestFrame();
    }

    /// <summary>
    /// The origin, the Content Security Policy and the referrer policy of a document about to be shown; returns its base URL.
    /// </summary>
    private Url AdoptPolicies(Document document, Url? fallbackBase, bool enginePage)
    {
        // HTML: an about:blank or about:srcdoc document of a nested context inherits the origin and the referrer policy of
        // the document around it; a top-level about:blank and every other document get the origin of their URL.
        var parentDocument = document.Url.Scheme == "about" && !enginePage ? Parent?.Document : null;
        if (enginePage)
        {
            document.Origin = Origin.CreateOpaque();
            _responseReferrerPolicy = null;
            _responseOpenerPolicy = CrossOriginOpenerPolicy.UnsafeNone;
            _responseEmbedderPolicy = CrossOriginEmbedderPolicy.UnsafeNone;
        }
        else if (parentDocument is not null)
        {
            document.Origin = parentDocument.Origin;
        }

        // CSP 3: a document's policies come from its response's headers and its <meta> elements; an about:srcdoc or
        // about:blank document of a nested context inherits the policies of the document around it and adds its own meta ones.
        var headerCsp = _responseCsp;
        _responseCsp = [];
        DocumentPolicies.AddOrUpdate(document, enginePage ? CspList.Empty
            : (parentDocument is not null ? CspOf(parentDocument) : new CspList(headerCsp)).With(MetaPolicies(document)));
        var documentCsp = CspOf(document);
        // HTML "nonce hiding": with a policy from a response header, the nonce content attributes are emptied; the elements
        // keep their cryptographic nonce, which the CSP checks read.
        document.HidesNonces = documentCsp.Policies.Any(policy => policy.Source == CspSource.Header);
        if (document.HidesNonces)
        {
            Document.HideNonces(document);
        }

        AdoptPermissionsPolicy(document, enginePage || parentDocument is not null ? null : _responsePermissionsPolicy);
        _responsePermissionsPolicy = null;
        _styleEngine.SetStyleAttributeFilter(document, documentCsp.Policies.Count == 0 ? null : StyleAttributeFilter(document, documentCsp));
        TargetElement.Update(document);

        _referrerPolicy = MetaReferrerPolicy(document) ?? _responseReferrerPolicy
            ?? (parentDocument is not null ? Parent!._referrerPolicy : ReferrerPolicy.StrictOriginWhenCrossOrigin);
        var baseUrl = BaseUrlOf(document, fallbackBase);
        Publish(new TitleChanged(_page.Id, document.Title));
        return baseUrl;
    }

    /// <summary>
    /// Makes <paramref name="document"/>, whose style sheets are set, the context's document: its state, its realm on demand,
    /// its first style update and its nested contexts; returns the loads of its images and web fonts.
    /// </summary>
    private Task InstallDocument(Document document, Url baseUrl, IReadOnlyList<StyleSheet> sheets, CancellationToken cancellationToken)
    {
        if (Document is { } previous)
        {
            _page.Images.RemoveBaseUrl(previous);
        }

        Document = document;
        CancelRefresh();
        _willRefresh = false;
        _refreshWaiting = null;
        _pendingToggles.Clear();
        document.DetailsOpenChanged = DetailsOpenChanged;
        Details.KeepFirstOpenOfEachGroup(document);
        document.DetailsGroupChanged = Details.CloseIfGroupIsOpen;
        var started = IsTop ? _page.NavigationStarted : Stopwatch.GetTimestamp();
        Animations = new AnimationTimeline(_styleEngine, () => Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            _page.Services.AnimationTime?.TotalMilliseconds);
        Animations.FrameRequested = _page.RequestFrame;
        DocumentSize = default;
        BaseUrl = baseUrl;
        Fragments = null;
        Scroll = default;
        ElementScroll.Clear();
        ScrollAnimations.Clear();
        SnapTargets.Clear();
        ScrollContainers = [];
        KeyScrollTarget = null;
        Input = new InputState();
        // The focus hooks of the dialog and popover steps (#1236).
        var input = Input;
        document.FocusedElement = () => input.Focused;
        document.FocusRequested = element => input.Focus(element, visible: false);
        document.IsFocusable = InputState.IsFocusable;
        document.ClickActivation = element => _page.ActivateScriptClick(this, element);
        Selection.Attach(document);
        _selectionChangeQueued = false;
        document.SelectionChanged = SelectionChanged;
        FindHighlights = null;
        LoadsDone = false;
        _scriptsReady = false;
        _scripts?.Dispose();
        _scripts = null;
        _importMap = new ImportMap();
        _createScripts = () => CreateScripts(document, baseUrl, cancellationToken);
        DisposeChildren();
        if (IsTop)
        {
            // The top-level document owns the page's images and web fonts; nested documents add theirs.
            _page.Images.Clear();
            _page.Canvases.Clear();
            _page.Media.Clear();
            _page.Images.BaseUrl = baseUrl;
            _page.Fonts.Clear();
        }
        else
        {
            _page.Images.SetBaseUrl(document, baseUrl);
        }

        _page.DocumentShown(this);
        if (IsTop && _page.InitScripts.Length > 0)
        {
            // The init scripts run before the document's own scripts.
            EnsureScripts();
        }

        // The computed styles name the background images; the first rendering update runs while the images load.
        var styleStart = Stopwatch.GetTimestamp();
        var counted = _page.Performance.CountedWorkTicks;
        UpdateStyleSheets(document);
        _styleEngine.UpdateStyles(document, new StyleEnvironment(Viewport, _page.DeviceScale));
        _page.Performance.AddStyleUpdate(_styleEngine.LastUpdate);
        _page.AddStyleTime(Stopwatch.GetElapsedTime(styleStart));
        // The style sheets parsed in it are style time (#1648).
        _page.Performance.AddNested(_page.Performance.CountedWorkTicks - counted);
        _page.Autofocus(this, document);
        _imageSelectionEnvironment = (Viewport, _page.DeviceScale);
        var imageUrls = CollectImageUrls(document, baseUrl);
        _installedImageUrls = [.. imageUrls.Keys];
        var images = Task.WhenAll(imageUrls.Select(image => LoadImageAsync(document, image.Key, image.Value, cancellationToken))
            .Concat(sheets.SelectMany(sheet => FontFaces(sheet.Rules)).Select(rule => LoadFontAsync(document, rule, cancellationToken)))
            .Concat(Elements(document).Where(element => element.LocalName == HtmlNames.Object).ToList()
                .Select(element => LoadObjectAsync(document, element, baseUrl, cancellationToken))));
        document.ImageSourceChanged = img => _ = LoadChangedImageAsync(document, img, baseUrl, cancellationToken, fireEvents: true);
        _reselectImage = img => _ = LoadChangedImageAsync(document, img, baseUrl, cancellationToken, fireEvents: false);

        // Each iframe gets its nested context, which loads on its own; the top-level Complete waits for all of them. An iframe
        // a script inserts later gets one the same way, a src or srcdoc it changes navigates it, and one it removes ends it (#1380).
        CreateFrames(document, baseUrl);
        document.FrameInserted = node =>
        {
            if (Document == document)
            {
                CreateFrames(node, baseUrl);
            }
        };
        document.FrameRemoved = _ =>
        {
            if (Document == document)
            {
                RemoveFrames();
            }
        };
        document.FrameSourceChanged = iframe =>
        {
            if (Document == document)
            {
                NavigateFrame(iframe, baseUrl);
            }
        };

        // From now on, setting a media element's src runs its load algorithm (HTML §4.8.11.2; #1205: a MediaSource attached
        // through its object URL by a script, during the load or later).
        document.MediaSrcChanged = element => _page.Media.Get(element, this).Load();
        return images;
    }

    /// <summary>
    /// The refresh declarations of a shown document (#1293): its <c>Refresh</c> response header first, then the first valid
    /// <c>&lt;meta http-equiv="refresh"&gt;</c> in the tree. Until a refresh is declared, a meta element a script inserts or
    /// changes later is looked at too.
    /// </summary>
    private void DeclareRefreshesOf(Document document, bool enginePage)
    {
        var header = _responseRefresh;
        _responseRefresh = null;
        if (enginePage)
        {
            return;
        }

        if (header is not null)
        {
            DeclareRefresh(document, header);
        }

        document.MetaRefreshChanged = null;
        if (_willRefresh)
        {
            return;
        }

        foreach (var element in Elements(document))
        {
            DeclareMetaRefresh(document, element);
        }

        if (!_willRefresh)
        {
            document.MetaRefreshChanged = node => DeclareMetaRefreshIn(document, node);
        }
    }

    private void DeclareMetaRefreshIn(Document document, Node node)
    {
        if (node is not Element element)
        {
            return;
        }

        DeclareMetaRefresh(document, element);
        foreach (var descendant in Elements(element))
        {
            DeclareMetaRefresh(document, descendant);
        }
    }

    private void DeclareMetaRefresh(Document document, Element element)
    {
        if (!_willRefresh && element.LocalName == HtmlNames.Meta && element.GetAttribute("http-equiv")?.Trim() is { } equiv
            && equiv.Equals("refresh", StringComparison.OrdinalIgnoreCase) && element.GetAttribute("content") is { } content)
        {
            DeclareRefresh(document, content);
        }
    }

    /// <summary>
    /// HTML "shared declarative refresh steps": only the first valid declaration of a document counts. Invalid content and a
    /// URL the navigation does not fetch (javascript:, mailto:) are ignored. The timer starts when the document has
    /// completely loaded, or now if it has.
    /// </summary>
    private void DeclareRefresh(Document document, string input)
    {
        if (_willRefresh || Document != document || !DeclarativeRefresh.TryParse(input, document.Url, out var delay, out var target)
            || !DeclarativeRefresh.IsFetchScheme(target))
        {
            return;
        }

        _willRefresh = true;
        document.MetaRefreshChanged = null;
        if (LoadsDone)
        {
            ScheduleRefresh(document, delay, target);
        }
        else
        {
            _refreshWaiting = (delay, target);
        }
    }

    private void ScheduleRefresh(Document document, TimeSpan delay, Url target)
    {
        CancelRefresh();
        if (delay == TimeSpan.Zero && IsTop)
        {
            // The host's navigation request, as for location.replace: it goes out before this load's Complete.
            RefreshNow(document, target);
            return;
        }

        var cancellation = new CancellationTokenSource();
        _refresh = cancellation;
        _ = RefreshAfterAsync(document, delay, target, cancellation.Token);
    }

    private async Task RefreshAfterAsync(Document document, TimeSpan delay, Url target, CancellationToken cancellationToken)
    {
        try
        {
            // A refresh without delay of an iframe navigates after the running script (the navigation replaces this realm).
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }
            else
            {
                await Task.Yield();
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!cancellationToken.IsCancellationRequested && Document == document)
        {
            RefreshNow(document, target);
        }
    }

    /// <summary>The refresh navigates with history handling "replace": the top-level context asks the host, an iframe loads itself.</summary>
    private void RefreshNow(Document document, Url target)
    {
        // Mail mode (#1457): the refresh of any frame is the host's.
        if (IsTop || _page.MailMode)
        {
            _page.Publish(new NavigationRequested(_page.Id, target.Href, true));
        }
        else
        {
            Navigate(default, target.Href, revalidate: false);
        }
    }

    private void CancelRefresh()
    {
        _refresh?.Cancel();
        _refresh?.Dispose();
        _refresh = null;
    }

    /// <summary>The bytes of a media resource for the backend: Range requests through this context's loader (#1202).</summary>
    internal MediaByteSource CreateMediaSource(Document document, Element element, Url url, string? type,
        CancellationToken cancellationToken) =>
        new MediaByteSource(_loader, url, SubresourceCookies(document), PolicyFor(document, element), document.Url.Href, type,
            cancellationToken);

    /// <summary>
    /// The open attribute of a details element changed (HTML 4.11.1): opening closes the open details elements of its name
    /// group, the next frame lays out again, and a toggle event is queued; changes before it fires fold into one event
    /// with the first old state.
    /// </summary>
    private void DetailsOpenChanged(Element details, bool open)
    {
        _page.RequestFrame();
        if (_pendingToggles.TryAdd(details, open ? "closed" : "open"))
        {
            QueueToggle(details);
        }

        if (open)
        {
            foreach (var other in Details.OpenOfGroup(details))
            {
                other.RemoveAttribute("open");
            }
        }
    }

    private bool _selectionChangeQueued;

    /// <summary>
    /// The document's selection changed (#1383): the page paints again, and one selectionchange task is queued per burst of
    /// changes (Selection API: "queue a task to fire selectionchange", coalesced while one is pending).
    /// </summary>
    private void SelectionChanged()
    {
        _page.RequestFrame();
        if (_selectionChangeQueued || Document is not { } document)
        {
            return;
        }

        _selectionChangeQueued = true;
        void Fire()
        {
            if (Document != document)
            {
                return;
            }

            _selectionChangeQueued = false;
            document.DispatchEvent(new Event("selectionchange") { IsTrusted = true });
            _scripts?.RunMicrotasks();
        }

        if (SynchronizationContext.Current is { } sync)
        {
            sync.Post(static state => ((Action)state!)(), (Action)Fire);
        }
        else
        {
            Fire();
        }
    }

    /// <summary>
    /// Queues the toggle task of <paramref name="details"/> (its old state is in the pending toggles): it fires toggle with
    /// the old state and the state the element has when the task runs, then runs the microtasks.
    /// </summary>
    private void QueueToggle(Element details)
    {
        void Fire()
        {
            if (!_pendingToggles.Remove(details, out var oldState) || details.OwnerDocument != Document)
            {
                return;
            }

            details.DispatchEvent(new ToggleEvent("toggle")
            {
                IsTrusted = true, OldState = oldState, NewState = details.HasAttribute("open") ? "open" : "closed",
            });
            _scripts?.RunMicrotasks();
        }

        if (SynchronizationContext.Current is { } sync)
        {
            sync.Post(static state => ((Action)state!)(), (Action)Fire);
        }
        else
        {
            Fire();
        }
    }

    /// <summary>A media element task: fires the simple event <paramref name="type"/> at the element, then runs the microtasks.</summary>
    internal void FireMediaEvent(Element element, string type)
    {
        if (element.OwnerDocument != Document)
        {
            return;
        }

        element.DispatchEvent(new Event(type) { IsTrusted = true });
        _scripts?.RunMicrotasks();
    }

    /// <summary>
    /// A Picture-in-Picture event (#1508) at the video or its window; then the microtasks, unless it fires inside a script's
    /// own call (exitPictureInPicture, a new request), where the script's checkpoint runs them.
    /// </summary>
    internal void FirePictureInPictureEvent(EventTarget target, Event @event, bool runMicrotasks)
    {
        target.DispatchEvent(@event);
        if (runMicrotasks)
        {
            _scripts?.RunMicrotasks();
        }
    }

    /// <summary>A media element task (EME, #1206): fires "encrypted" with "cenc" initialization data at the element.</summary>
    internal void FireEncryptedEvent(Element element, byte[] initData)
    {
        if (element.OwnerDocument != Document)
        {
            return;
        }

        element.DispatchEvent(new MediaEncryptedEvent("encrypted") { IsTrusted = true, InitDataType = "cenc", InitData = initData });
        _scripts?.RunMicrotasks();
    }

    /// <summary>Updates the document's readiness and fires readystatechange at it (HTML "update the current document readiness").</summary>
    private void SetReadyState(Document document, DocumentReadyState state)
    {
        document.ReadyState = state;
        FireLoadEvent(document, new Event("readystatechange") { IsTrusted = true });
    }

    /// <summary>
    /// Fires DOMContentLoaded (at the document, after the deferred scripts) or load (at the window, after every load of the
    /// document), then runs the microtasks the listeners queued.
    /// </summary>
    private void FireLoadEvent(EventTarget target, Event @event)
    {
        target.DispatchEvent(@event);
        _scripts?.RunMicrotasks();
    }

    /// <summary>
    /// Creates the nested context of every HTML iframe in <paramref name="root"/> (the parsed document, or a node a script
    /// inserted into it), also in its shadow trees, open or closed (#1401: "connected" is shadow-including), that has none yet,
    /// and loads its document; none beyond <see cref="MaxDepth"/>.
    /// </summary>
    private void CreateFrames(Node root, Url baseUrl)
    {
        if (Depth >= MaxDepth)
        {
            return;
        }

        var elements = root is Element { IsHtml: true } inserted
            ? ShadowIncludingElements(root).Prepend(inserted)
            : ShadowIncludingElements(root);
        foreach (var element in elements.ToList())
        {
            if (element.LocalName != HtmlNames.Iframe || _children.Any(child => child.Container == element))
            {
                continue;
            }

            AddChild(element, baseUrl);
        }
    }

    /// <summary>A nested context for an iframe or an object showing a document, navigated to its container's URL.</summary>
    private void AddChild(Element element, Url baseUrl)
    {
        var child = new BrowsingContext(_page, this, element);
        _children.Add(child);
        _page.Register(element, child);
        child.ShowInitialDocument(baseUrl);
        child.NavigateToContainer(baseUrl, initialInsertion: true);
    }

    /// <summary>
    /// Ends the nested contexts whose iframe left the document (#1380): their loads, scripts and timers stop, a remote frame's
    /// renderer ends, and the document's load and the top-level Complete no longer wait for them.
    /// </summary>
    private void RemoveFrames()
    {
        foreach (var child in _children.Where(child => child.Container is not { IsConnected: true }).ToList())
        {
            _children.Remove(child);
            child.Dispose();
        }

        CheckFramesLoaded();
        _page.RequestFrame();
    }

    /// <summary>A script set, changed or removed the src or srcdoc of an iframe with a nested context: it navigates (#1380).</summary>
    private void NavigateFrame(Element iframe, Url baseUrl)
    {
        if (_children.FirstOrDefault(child => child.Container == iframe) is { } child)
        {
            child.NavigateToContainer(baseUrl);
        }
    }

    /// <summary>
    /// Called by a nested context after its window's load event (or a remote frame's news that its document loaded): load fires at
    /// its iframe in this document (HTML "iframe load event steps"), then this document's own load may be due.
    /// </summary>
    private void FrameLoaded(BrowsingContext child)
    {
        if (_children.Contains(child) && child.Container is { IsConnected: true } iframe && iframe.OwnerDocument == Document)
        {
            FireLoadEvent(iframe, new Event("load") { IsTrusted = true });
        }

        CheckFramesLoaded();
    }

    /// <summary>Lets this document's load event go once every nested context has loaded (HTML: iframes delay the load event).</summary>
    private void CheckFramesLoaded()
    {
        if (_framesLoaded is { } waiting && _children.All(child => child.LoadsDone))
        {
            waiting.TrySetResult();
        }
    }

    /// <summary>Waits until every nested context of the document has loaded, also those that scripts inserted meanwhile.</summary>
    private async Task FramesLoadedAsync(CancellationToken cancellationToken)
    {
        while (!_children.All(child => child.LoadsDone))
        {
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _framesLoaded = waiting;
            try
            {
                await waiting.Task.WaitAsync(cancellationToken);
            }
            finally
            {
                if (_framesLoaded == waiting)
                {
                    _framesLoaded = null;
                }
            }
        }
    }

    // The @font-face rules of a sheet, also those inside cascade layers (an imported sheet with layer() is one) and
    // inside @supports blocks whose condition holds (#1146).
    private static IEnumerable<FontFaceRule> FontFaces(IEnumerable<CssRule> rules) => rules.SelectMany(rule => rule switch
    {
        FontFaceRule face => [face],
        LayerBlockRule layer => FontFaces(layer.Rules),
        SupportsRule { Supported: true } supports => FontFaces(supports.Rules),
        // The media rule around the sheets of a style or link element with a media attribute (ApplyMedia, #1606) and an
        // author's media rule: their faces load whatever the media, as the element's did before.
        MediaRule media => FontFaces(media.Rules),
        _ => Enumerable.Empty<FontFaceRule>(),
    });

    /// <summary>
    /// Collects the document's scripts and import maps, starts fetching the external scripts, runs the parser-blocking
    /// classic scripts in document order and then the deferred ones: classic <c>defer</c> scripts and module scripts without
    /// <c>async</c>, in document order (HTML "prepare the script element"). Returns the task of the async scripts (classic
    /// and module), which run whenever they arrive.
    /// </summary>
    private async Task<Task> RunScriptsAsync(Document document, Url baseUrl, CancellationToken cancellationToken)
    {
        // A document parsed with scripting disabled (a CSP sandbox without allow-scripts) runs none either.
        if (_page.Services.Script is not { } engine || ScriptsDisabled || !document.ScriptingEnabled)
        {
            return Task.CompletedTask;
        }

        // A script element a script inserts from now on runs too (HTML "prepare the script element", #1432).
        document.ScriptInserted = node =>
        {
            if (Document == document && !ScriptsDisabled)
            {
                RunInsertedScripts(node, document, baseUrl, cancellationToken);
            }
        };

        var importMap = _importMap;
        var blocking = new List<(Task<ScriptSource?> Fetch, Element Element)>();
        var deferred = new List<(Task<ScriptSource?> Fetch, Element Element, bool Module, bool Inline)>();
        var asynchronous = new List<Task>();
        ScriptRunner Runner() => EnsureScripts()!;

        foreach (var element in Elements(document))
        {
            // A document without scripts still needs its realm for event handler attributes (onclick="...").
            if (_scripts is null && HasEventHandlerAttribute(element))
            {
                Runner();
            }

            if (element.LocalName != HtmlNames.Script || element.ScriptStarted)
            {
                continue;
            }

            element.ScriptStarted = true;
            var scripts = Runner();
            var kind = ScriptKindOf(element);
            if (kind == ScriptKind.ImportMap)
            {
                var error = element.HasAttribute("src")
                    ? "External import maps are not supported; the import map was skipped."
                    : importMap.Add(element.TextContent ?? string.Empty, baseUrl);
                if (error is not null)
                {
                    scripts.Log(ConsoleLevel.Error, error, document.Url.Href);
                }

                continue;
            }

            // nomodule holds back classic scripts only: a browser that runs modules does not need the fallback.
            if (kind == ScriptKind.Data || (kind == ScriptKind.Classic && element.HasAttribute("nomodule")))
            {
                continue;
            }

            var module = kind == ScriptKind.Module;
            Task<ScriptSource?> fetch;
            var src = element.GetAttribute("src");
            var inline = src is null;
            if (inline)
            {
                var text = element.TextContent ?? string.Empty;
                if (Refused(CspOf(document).CheckInline(CspInline.Script, text, element.Nonce), document))
                {
                    continue;
                }

                fetch = Task.FromResult<ScriptSource?>(new ScriptSource(text, document.Url.Href));
                if (!module)
                {
                    blocking.Add((fetch, element));
                    continue;
                }
            }
            else if (src!.Trim().Length == 0 || !Url.TryParse(src.Trim(), baseUrl, out var url))
            {
                scripts.Log(ConsoleLevel.Error, $"The script source \"{src}\" is not a valid URL.", document.Url.Href);
                continue;
            }
            else
            {
                var csp = CspOf(document);
                url = csp.Upgrade(url!);
                if (Refused(csp.CheckFetch(CspFetch.Script, url, document.Origin, element.Nonce), document))
                {
                    continue;
                }

                fetch = FetchScriptAsync(scripts, url, element, document, module, cancellationToken);
            }

            // Module scripts are deferred unless async; for classic scripts, defer counts only with src.
            if (element.HasAttribute("async"))
            {
                asynchronous.Add(RunWhenFetchedAsync(scripts, fetch, element, module, inline, document, cancellationToken));
            }
            else if (module || element.HasAttribute("defer"))
            {
                deferred.Add((fetch, element, module, inline));
            }
            else
            {
                blocking.Add((fetch, element));
            }
        }

        foreach (var (fetch, element, module, inline) in blocking.Select(script => (script.Fetch, script.Element, false, false)).Concat(deferred))
        {
            var source = await fetch;
            cancellationToken.ThrowIfCancellationRequested();
            if (source is not null && Document == document)
            {
                RunScript(_scripts, source, element, module, inline);
            }
        }

        return Task.WhenAll(asynchronous);
    }

    /// <summary>
    /// Prepares the script elements a script inserted into the document (<paramref name="root"/> and the elements in it) that
    /// have not started yet (HTML "prepare the script element"; #1432). An external classic script is fetched and runs when
    /// it arrives, in no particular order (a script-inserted script is async unless <c>async</c> was set to false, which the
    /// engine does not keep apart), then <c>load</c> fires at the element, or <c>error</c> when it did not load. An inline
    /// one runs as a task of its own right after the inserting script (a browser runs it during the insertion). Import maps
    /// and data blocks never run; an inline script without text starts once it gets its text. Inserted before the document's
    /// load, they delay it.
    /// </summary>
    private void RunInsertedScripts(Node root, Document document, Url baseUrl, CancellationToken cancellationToken)
    {
        var elements = root is Element { IsHtml: true } inserted ? Elements(root).Prepend(inserted) : Elements(root);
        foreach (var element in elements.ToList())
        {
            if (element.LocalName != HtmlNames.Script || element.ScriptStarted)
            {
                continue;
            }

            var src = element.GetAttribute("src");
            if (src is null && string.IsNullOrEmpty(element.TextContent))
            {
                continue;
            }

            element.ScriptStarted = true;
            var kind = ScriptKindOf(element);
            if (kind is ScriptKind.ImportMap or ScriptKind.Data || (kind == ScriptKind.Classic && element.HasAttribute("nomodule")))
            {
                continue;
            }

            var scripts = EnsureScripts();
            if (scripts is null)
            {
                return;
            }

            var module = kind == ScriptKind.Module;
            if (src is null)
            {
                var text = element.TextContent ?? string.Empty;
                if (!Refused(CspOf(document).CheckInline(CspInline.Script, text, element.Nonce), document))
                {
                    DelayLoad(document, RunWhenFetchedAsync(scripts, Task.FromResult<ScriptSource?>(new ScriptSource(text, document.Url.Href)),
                        element, module, inline: true, document, cancellationToken));
                }

                continue;
            }

            if (src.Trim().Length == 0 || !Url.TryParse(src.Trim(), baseUrl, out var url))
            {
                scripts.Log(ConsoleLevel.Error, $"The script source \"{src}\" is not a valid URL.", document.Url.Href);
                DelayLoad(document, FireScriptEventAsync(element, "error", document, cancellationToken));
                continue;
            }

            var csp = CspOf(document);
            url = csp.Upgrade(url!);
            if (Refused(csp.CheckFetch(CspFetch.Script, url, document.Origin, element.Nonce, parserInserted: false), document))
            {
                DelayLoad(document, FireScriptEventAsync(element, "error", document, cancellationToken));
                continue;
            }

            DelayLoad(document, RunInsertedExternalScriptAsync(scripts, FetchScriptAsync(scripts, url, element, document, module, cancellationToken),
                element, module, document, cancellationToken));
        }
    }

    /// <summary>
    /// Keeps the load of a script or style sheet a script inserted while the document has not loaded yet: the document's load
    /// waits for it (HTML "delay the load event"). Later ones run on their own.
    /// </summary>
    private void DelayLoad(Document document, Task load)
    {
        if (document.ReadyState != DocumentReadyState.Complete && !load.IsCompleted)
        {
            _insertedLoads.Add(load);
        }
    }

    /// <summary>Waits for the inserted scripts and style sheets that delay the load, also those they inserted meanwhile.</summary>
    private async Task InsertedLoadsAsync(CancellationToken cancellationToken)
    {
        while (_insertedLoads.Count > 0)
        {
            var pending = _insertedLoads.ToArray();
            _insertedLoads.Clear();
            try
            {
                await Task.WhenAll(pending).WaitAsync(cancellationToken);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // A failed load was reported where it failed (console, error event); it does not hold the document's load.
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private async Task RunInsertedExternalScriptAsync(ScriptRunner scripts, Task<ScriptSource?> fetch, Element element, bool module,
        Document document, CancellationToken cancellationToken)
    {
        await Task.Yield();
        var source = await fetch;
        if (cancellationToken.IsCancellationRequested || Document != document)
        {
            return;
        }

        if (source is not null)
        {
            RunScript(scripts, source, element, module, inline: false);
        }

        FireLoadEvent(element, new Event(source is null ? "error" : "load") { IsTrusted = true });
    }

    /// <summary>An error event at a script element that could not be fetched, as a task of its own.</summary>
    private async Task FireScriptEventAsync(Element element, string type, Document document, CancellationToken cancellationToken)
    {
        await Task.Yield();
        if (!cancellationToken.IsCancellationRequested && Document == document)
        {
            FireLoadEvent(element, new Event(type) { IsTrusted = true });
        }
    }

    private static bool HasEventHandlerAttribute(Element element)
    {
        foreach (var attribute in element.Attributes)
        {
            if (attribute.NamespaceUri is null && attribute.LocalName.StartsWith("on", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Runs a script of the document; a classic script is the document's currentScript while it runs, a module script never
    /// is (HTML "execute the script element"). The modules it imports while it runs inherit its cryptographic nonce (HTML: the
    /// script fetch options of the referencing script).
    /// </summary>
    private void RunScript(ScriptRunner? scripts, ScriptSource source, Element element, bool module, bool inline)
    {
        var previousNonce = _runningScriptNonce;
        _runningScriptNonce = element.Nonce;
        try
        {
            if (module)
            {
                scripts?.RunModule(source, inline);
                return;
            }

            var document = element.OwnerDocument;
            var previous = document?.CurrentScript;
            if (document is not null)
            {
                document.CurrentScript = element;
            }

            try
            {
                scripts?.Run(source);
            }
            finally
            {
                if (document is not null)
                {
                    document.CurrentScript = previous;
                }
            }
        }
        finally
        {
            _runningScriptNonce = previousNonce;
        }
    }

    private async Task RunWhenFetchedAsync(ScriptRunner scripts, Task<ScriptSource?> fetch, Element element, bool module, bool inline,
        Document document, CancellationToken cancellationToken)
    {
        // An inline async module script does not run during the collection: it runs as a task of its own, like a fetch that arrived.
        await Task.Yield();
        var source = await fetch;
        if (source is not null && !cancellationToken.IsCancellationRequested && Document == document)
        {
            RunScript(scripts, source, element, module, inline);
        }
    }

    /// <summary>
    /// A module specifier from a module or script at <paramref name="referrer"/> through the document's import map; the
    /// document's own scripts (its URL) resolve against its base URL.
    /// </summary>
    private static string? ResolveModule(ImportMap importMap, string specifier, string referrer, Document document, Url baseUrl)
    {
        var referrerUrl = referrer == document.Url.Href ? baseUrl : Url.TryParse(referrer, null, out var parsed) ? parsed! : baseUrl;
        return importMap.Resolve(specifier, referrerUrl)?.Href;
    }

    /// <summary>
    /// A module script the realm needs now, while it evaluates a module graph. The fetch runs off the engine thread (the
    /// loader's continuations must not wait for the blocked engine thread), and the engine thread waits for it at most
    /// <paramref name="timeLeft"/>, the time left of the running script's time limit: the engine thread is shared by every
    /// page, so a server that does not answer must not hold it.
    /// </summary>
    private ScriptSource? LoadModule(ScriptRunner scripts, string href, TimeSpan? timeLeft, Document document,
        CancellationToken cancellationToken)
    {
        if (!Url.TryParse(href, null, out var url))
        {
            return null;
        }

        // CSP: an imported module is a script request of the document; it is not parser-inserted ('strict-dynamic' trusts it)
        // and carries the nonce of the script element that imports it (HTML: module scripts inherit the fetch options).
        var csp = CspOf(document);
        url = csp.Upgrade(url!);
        if (Refused(csp.CheckFetch(CspFetch.Script, url, document.Origin, _runningScriptNonce, parserInserted: false), document))
        {
            return null;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var cookies = SubresourceCookies(document);
        // An imported module is a cors request with the credentials of a module script without crossorigin (HTML).
        var policy = PolicyFor(document, null, corsByDefault: true);
        var fetch = Task.Run(() => _loader.LoadAsync(url!, RequestDestination.Other, cookies, limit.Token, policy: policy,
            type: NetworkResourceType.Script, initiator: document.Url.Href), limit.Token);
        bool arrived;
        var waitStart = Stopwatch.GetTimestamp();
        try
        {
            arrived = fetch.Wait(timeLeft ?? Timeout.InfiniteTimeSpan, cancellationToken);
        }
        catch (AggregateException)
        {
            arrived = true;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            // The engine thread's wait for the module, for the page's task split (#1648).
            _page.Performance.AddWait(Stopwatch.GetTimestamp() - waitStart);
        }

        if (!arrived)
        {
            // Also a transport that ignores the token cannot hold the engine thread: the late result is dropped.
            limit.Cancel();
            _ = fetch.ContinueWith(static task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
            scripts.Log(ConsoleLevel.Error, $"Failed to load the module script {href}: no response within the script time limit.", href);
            return null;
        }

        LoadedResource resource;
        try
        {
            resource = fetch.GetAwaiter().GetResult();
        }
        catch (NetException exception)
        {
            scripts.Log(ConsoleLevel.Error, $"Failed to load the module script {href}: {exception.Message}", href);
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        if (RefusedAfterRedirect(CspFetch.Script, url!, resource, document, _runningScriptNonce))
        {
            return null;
        }

        return ScriptFromResource(scripts, url!, resource, null, document, module: true);
    }

    /// <summary>
    /// A worker's script (its main script, a module it imports, importScripts) through the loader on the engine thread, so
    /// the page's proxy, cookies and cache apply; decoded as UTF-8, as HTML decodes worker scripts. Its URL is the requested
    /// one, its base URL the response URL after a redirect. Null (with the reason in the console) if it did not load.
    /// </summary>
    private async Task<ScriptSource?> LoadWorkerScriptAsync(ScriptRunner scripts, string href, Document document,
        CancellationToken cancellationToken)
    {
        if (!Url.TryParse(href, null, out var url))
        {
            return null;
        }

        if (url!.Scheme == "file" && document.Url.Scheme != "file")
        {
            scripts.Log(ConsoleLevel.Error, $"Failed to load the worker script {href}: a page that is not a file: page cannot load file: URLs.", href);
            return null;
        }

        var csp = CspOf(document);
        url = csp.Upgrade(url);
        if (Refused(csp.CheckFetch(CspFetch.Worker, url, document.Origin), document))
        {
            return null;
        }

        LoadedResource resource;
        try
        {
            resource = await _loader.LoadAsync(url, RequestDestination.Other, SubresourceCookies(document), cancellationToken,
                type: NetworkResourceType.Script, client: document.Origin);
        }
        catch (NetException exception)
        {
            scripts.Log(ConsoleLevel.Error, $"Failed to load the worker script {href}: {exception.Message}", href);
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        if (resource.Status is < 200 or >= 300)
        {
            scripts.Log(ConsoleLevel.Error, $"Failed to load the worker script {href}: HTTP status {resource.Status}.", href);
            return null;
        }

        return new ScriptSource(DecodeText(resource.Body, "utf-8"), url.Href, BaseUrl: resource.Url.Equals(url) ? null : resource.Url.Href);
    }

    /// <summary>
    /// A script's request (fetch, XMLHttpRequest) through the loader, so the page's proxy, cookies and cache apply. Credentials
    /// "same-origin" sends and stores cookies only while the request (every hop of its redirect chain so far) stays at the
    /// document's origin. A file: URL is a network error unless the document is a file: document itself, so a web page
    /// cannot read local files. Every request is a cors request from the document's origin (Fetch): a cross-origin response
    /// the server does not allow is a network error, and of an allowed one the script sees only the exposed headers. The
    /// load of the document does not wait for it.
    /// </summary>
    /// <remarks>
    /// With <paramref name="stream"/> (an EventSource, #1247) the body is not collected: <paramref name="stream"/> gets the
    /// final response's status, Content-Type and open body while the server sends it (after redirects, the CORS check and the
    /// CSP check of the final URL), and the returned response has an empty body.
    /// </remarks>
    private async Task<ScriptResponse> FetchForScriptAsync(ScriptRequest request, Document document, CancellationToken abort,
        CancellationToken pageCancellation, Func<int, string?, Stream, CancellationToken, Task>? stream = null)
    {
        if (!Url.TryParse(request.Url, document.Url, out var url))
        {
            throw new NetException(NetErrorKind.Other, $"Invalid URL \"{request.Url}\".");
        }

        if (url!.Scheme == "file" && document.Url.Scheme != "file")
        {
            throw new NetException(NetErrorKind.UnsupportedScheme, "A page that is not a file: page cannot fetch file: URLs.");
        }

        // CSP connect-src: a refused request is a network error, as in browsers.
        var csp = CspOf(document);
        url = csp.Upgrade(url);
        if (Refused(csp.CheckFetch(CspFetch.Connect, url, document.Origin), document))
        {
            throw new NetException(NetErrorKind.Other, "Failed to fetch: refused by the Content Security Policy.");
        }

        var credentials = request.Credentials switch
        {
            ScriptCredentials.Omit => RequestCredentials.Omit,
            ScriptCredentials.Include => RequestCredentials.Include,
            _ => RequestCredentials.SameOrigin,
        };
        var policy = new RequestPolicy(document.Origin, RequestMode.Cors, credentials)
        {
            Referrer = document.Url, ReferrerPolicy = _referrerPolicy,
        };
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(abort, pageCancellation);
        var streamed = false;
        var resource = await _loader.LoadAsync(url, RequestDestination.Other, SubresourceCookies(document), linked.Token,
            new DocumentRequest(request.Method, request.Body, null)
            {
                Headers = request.Headers,
                Streamed = stream is null ? null : async (final, status, responseHeaders, body, cancellation) =>
                {
                    if (!final.Equals(url) && Refused(csp.CheckFetch(CspFetch.Connect, final, document.Origin), document))
                    {
                        throw new NetException(NetErrorKind.Other, "Failed to fetch: refused by the Content Security Policy.");
                    }

                    streamed = true;
                    await stream(status, responseHeaders.Get("Content-Type"), body, cancellation);
                },
            }, policy,
            initiator: document.Url.Href);
        if (RefusedAfterRedirect(CspFetch.Connect, url, resource, document))
        {
            throw new NetException(NetErrorKind.Other, "Failed to fetch: refused by the Content Security Policy.");
        }

        if (stream is not null && !streamed)
        {
            // Not from the network (data:, file:, a service worker's response): the whole body as one stream.
            var type = resource.Headers.Get("Content-Type") ?? resource.MimeType;
            await stream(resource.Status, type, new MemoryStream(resource.Body), linked.Token);
        }

        var headers = resource.Tainting == ResponseTainting.Cors
            ? Cors.ExposedHeaders(resource.Headers, credentials == RequestCredentials.Include).ToList()
            : resource.Headers.All.ToList();
        if (resource.MimeType is { } mimeType && resource.Headers.Get("Content-Type") is null)
        {
            headers.Add(new("Content-Type", resource.Charset is { } charset ? $"{mimeType};charset={charset}" : mimeType));
        }

        return new ScriptResponse(resource.Status, resource.StatusText, resource.Url.Href, !resource.Url.Equals(url), headers, resource.Body);
    }

    /// <summary>
    /// The policy of a subresource request of <paramref name="document"/> (HTML, "CORS settings attribute"): an element without
    /// crossorigin is no-cors with credentials (cors with same-origin credentials where <paramref name="corsByDefault"/>, as
    /// module scripts), crossorigin="use-credentials" is cors with credentials, every other value cors with same-origin
    /// credentials. The element's referrerpolicy attribute wins over the document's referrer policy.
    /// </summary>
    private RequestPolicy PolicyFor(Document document, Element? element, bool corsByDefault = false)
    {
        var crossOrigin = element?.GetAttribute("crossorigin");
        var (mode, credentials) = crossOrigin is null
            ? corsByDefault ? (RequestMode.Cors, RequestCredentials.SameOrigin) : (RequestMode.NoCors, RequestCredentials.Include)
            : crossOrigin.Trim().Equals("use-credentials", StringComparison.OrdinalIgnoreCase)
                ? (RequestMode.Cors, RequestCredentials.Include)
                : (RequestMode.Cors, RequestCredentials.SameOrigin);
        // COEP credentialless (as Chrome): cross-origin no-cors requests go without credentials.
        if (mode == RequestMode.NoCors && _responseEmbedderPolicy == CrossOriginEmbedderPolicy.Credentialless)
        {
            credentials = RequestCredentials.SameOrigin;
        }

        return new RequestPolicy(document.Origin, mode, credentials)
        {
            EmbedderPolicy = _responseEmbedderPolicy,
            Referrer = document.Url,
            ReferrerPolicy = Referrers.ParseToken(element?.GetAttribute("referrerpolicy")) ?? _referrerPolicy,
        };
    }

    /// <summary>The policy of the document's first &lt;meta name=referrer&gt; with a known content; null without one.</summary>
    private static ReferrerPolicy? MetaReferrerPolicy(Document document)
    {
        foreach (var element in Elements(document))
        {
            if (element.LocalName == HtmlNames.Meta
                && string.Equals(element.GetAttribute("name")?.Trim(), "referrer", StringComparison.OrdinalIgnoreCase)
                && Referrers.ParseToken(element.GetAttribute("content")) is { } policy)
            {
                return policy;
            }
        }

        return null;
    }

    /// <summary>
    /// A script's WebSocket connection (contracts.md 9.44): through the proxy of the page's navigation, with the Origin of the
    /// document and the cookies of the URL's http(s) equivalent (as a subresource of the document); the handshake response's
    /// Set-Cookie headers are stored. Without a WebSocket transport the connection fails. No same-origin restriction (the
    /// realm checked the scheme and the fragment).
    /// </summary>
    private async Task<IWebSocketConnection> ConnectWebSocketForScriptAsync(string href, IReadOnlyList<string> protocols, Document document,
        CancellationToken abort, CancellationToken pageCancellation)
    {
        if (_page.Services.WebSockets is not { } transport)
        {
            throw new NetException(NetErrorKind.Other, "WebSockets are not available.");
        }

        if (!Url.TryParse(href, document.Url, out var url) || url!.Scheme is not ("ws" or "wss")
            || !Url.TryParse((url.Scheme == "wss" ? "https" : "http") + href[href.IndexOf(':')..], null, out var httpUrl))
        {
            throw new NetException(NetErrorKind.UnsupportedScheme, $"\"{href}\" is no WebSocket URL.");
        }

        if (_page.BlockRemoteLoad(url))
        {
            throw ResourceLoader.BlockedError(url);
        }

        if (Refused(CspOf(document).CheckFetch(CspFetch.Connect, url, document.Origin), document))
        {
            throw new NetException(NetErrorKind.Other, "Refused to connect: the Content Security Policy does not allow it.");
        }

        var headers = new HeaderList();
        var origin = document.Url;
        headers.Add("Origin", origin.Scheme is "http" or "https"
            ? $"{origin.Scheme}://{origin.Host}{(origin.Port is { } port ? ":" + port : string.Empty)}"
            : "null");
        var cookieContext = SubresourceCookies(document);
        var cookies = _page.Services.Cookies.GetCookies(httpUrl!, cookieContext);
        if (cookies.Count > 0)
        {
            headers.Add("Cookie", string.Join("; ", cookies.Select(c => c.Name.Length == 0 ? c.Value : c.Name + "=" + c.Value)));
        }

        headers.Add("User-Agent", _page.Identity.UserAgent);
        headers.Add("Accept-Language", _page.AcceptLanguage);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(abort, pageCancellation);
        IWebSocketConnection connection;
        try
        {
            connection = await transport.ConnectAsync(
                new WebSocketRequest(url) { Subprotocols = protocols, Headers = headers, Proxy = _loader.Proxy }, linked.Token);
        }
        catch (NetException exception) when (exception.Certificate is { } certificate)
        {
            // A wss: server behind an invalid certificate that is not on the exception list (#1300).
            _page.Publish(new ConsoleMessage(_page.Id, ConsoleLevel.Error,
                $"WebSocket connection to {url.Href} failed: {CertificateWarningPage.ConsoleText(certificate)}", document.Url.Href, 0));
            throw;
        }

        _page.Services.Cookies.SetCookies(httpUrl!, connection.ResponseHeaders, cookieContext);
        return connection;
    }

    /// <summary>
    /// An external script. A classic script is decoded with a byte order mark, else the response's charset, else the
    /// element's charset attribute, else the document's encoding; a module script always as UTF-8. A failed load is reported
    /// to the console and gives null.
    /// </summary>
    private async Task<ScriptSource?> FetchScriptAsync(ScriptRunner scripts, Url url, Element element, Document document, bool module,
        CancellationToken cancellationToken)
    {
        var charsetAttribute = element.GetAttribute("charset");
        LoadedResource resource;
        try
        {
            resource = await _loader.LoadAsync(url, RequestDestination.Other, SubresourceCookies(document), cancellationToken,
                policy: PolicyFor(document, element, corsByDefault: module), type: NetworkResourceType.Script,
                initiator: document.Url.Href);
        }
        catch (NetException exception)
        {
            scripts.Log(ConsoleLevel.Error, $"Failed to load the {(module ? "module " : string.Empty)}script {url.Href}: {exception.Message}", url.Href);
            return null;
        }

        if (RefusedAfterRedirect(CspFetch.Script, url, resource, document, element.Nonce))
        {
            return null;
        }

        return ScriptFromResource(scripts, url, resource, charsetAttribute, document, module);
    }

    private static ScriptSource? ScriptFromResource(ScriptRunner scripts, Url url, LoadedResource resource, string? charsetAttribute,
        Document document, bool module)
    {
        var what = module ? "module script" : "script";
        if (resource.Status is < 200 or >= 300)
        {
            scripts.Log(ConsoleLevel.Error, $"Failed to load the {what} {url.Href}: HTTP status {resource.Status}.", url.Href);
            return null;
        }

        if (module)
        {
            // A module is keyed by the requested URL (HTML module map); its imports resolve against the response URL.
            return new ScriptSource(DecodeText(resource.Body, "utf-8"), url.Href,
                BaseUrl: resource.Url.Equals(url) ? null : resource.Url.Href);
        }

        var charset = resource.Charset ?? (string.IsNullOrWhiteSpace(charsetAttribute) ? document.CharacterSet : charsetAttribute.Trim());
        return new ScriptSource(DecodeText(resource.Body, charset), resource.Url.Href);
    }

    private enum ScriptKind { Classic, Module, ImportMap, Data }

    private static readonly HashSet<string> JavaScriptMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/ecmascript", "application/javascript", "application/x-ecmascript", "application/x-javascript",
        "text/ecmascript", "text/javascript", "text/javascript1.0", "text/javascript1.1", "text/javascript1.2",
        "text/javascript1.3", "text/javascript1.4", "text/javascript1.5", "text/jscript", "text/livescript",
        "text/x-ecmascript", "text/x-javascript",
    };

    /// <summary>The script's type (HTML "prepare the script element"): classic, module, import map, or a data block that never runs.</summary>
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

        return essence.ToLowerInvariant() switch
        {
            "module" => ScriptKind.Module,
            "importmap" => ScriptKind.ImportMap,
            _ => ScriptKind.Data,
        };
    }

    private async Task<IReadOnlyList<StyleSheet>> LoadStyleSheetsAsync(Document document, Url baseUrl, CancellationToken cancellationToken)
    {
        // <style> and <link rel=stylesheet> in document order; linked sheets load in parallel.
        var pending = new List<(Element Element, string? Text, Task<List<StyleSheet>> Load)>();
        foreach (var element in Elements(document))
        {
            if (element.LocalName == HtmlNames.Style && !IsPrintOnly(element))
            {
                var text = element.TextContent ?? string.Empty;
                if (Refused(CspOf(document).CheckInline(CspInline.Style, text, element.Nonce), document))
                {
                    _elementSheets.AddOrUpdate(element, new ElementSheets(text, []));
                    continue;
                }

                // The rules' lines count in the document: the style element's text starts on the line of its start tag.
                var sheet = ParseSheet(text, baseUrl, document.Mode, element.SourceLine);
                pending.Add((element, text, WithImportsAsync(sheet, document, 0, cancellationToken)));
            }
            else if (element.LocalName == HtmlNames.Link && IsStyleSheetLink(element) && !IsPrintOnly(element)
                && element.GetAttribute("href") is { Length: > 0 } href && Url.TryParse(href, baseUrl, out var url))
            {
                pending.Add((element, href, LoadSheetAsync(url!, document, element, 0, cancellationToken)));
            }
        }

        var sheets = new List<StyleSheet>();
        foreach (var (element, text, task) in pending)
        {
            var loaded = await task;
            _elementSheets.AddOrUpdate(element, new ElementSheets(text, loaded));
            var start = sheets.Count;
            sheets.AddRange(loaded);
            ApplyMedia(element, sheets, start, document.Mode);
        }

        return sheets;
    }

    /// <summary>
    /// Loads the sheet of a style sheet link a script inserted or whose <c>href</c> it changed (#1432), then has the
    /// document's sheets collected again in tree order (#1452) and fires
    /// <c>load</c> at the link, or <c>error</c> when its sheet did not load.
    /// </summary>
    private async Task LoadInsertedStyleSheetAsync(Document document, Element link, Url baseUrl,
        Dictionary<Element, string?> linked, CancellationToken cancellationToken)
    {
        if (!link.IsConnected || !IsStyleSheetLink(link) || IsPrintOnly(link) || link.GetAttribute("href") is not { Length: > 0 } href
            || (linked.TryGetValue(link, out var known) && known == href) || !Url.TryParse(href, baseUrl, out var url))
        {
            return;
        }

        linked[link] = href;
        await Task.Yield();
        var loaded = await LoadSheetAsync(url!, document, link, 0, cancellationToken);
        if (cancellationToken.IsCancellationRequested || Document != document || !linked.TryGetValue(link, out var current) || current != href)
        {
            return;
        }

        // The document's sheets are collected again in tree order before the next style update (#1452).
        _elementSheets.AddOrUpdate(link, new ElementSheets(href, loaded));
        document.MarkDocumentStyleSheetsDirty();
        _page.RequestFrame();
        FireLoadEvent(link, new Event(loaded.Count > 0 ? "load" : "error") { IsTrusted = true });
    }

    /// <summary>A linked (<paramref name="link"/>) or imported (null: no-cors) sheet with its imports before it; empty if it cannot be loaded.</summary>
    private async Task<List<StyleSheet>> LoadSheetAsync(Url url, Document document, Element? link, int depth, CancellationToken cancellationToken)
    {
        var requested = url;
        // The link's href as written when the load starts: its sheet belongs to the link only while the link still says so.
        var hrefAtStart = link?.GetAttribute("href");
        var csp = CspOf(document);
        url = csp.Upgrade(url);
        if (Refused(csp.CheckFetch(CspFetch.Style, url, document.Origin, link?.Nonce), document))
        {
            return [];
        }

        LoadedResource resource;
        try
        {
            resource = await _loader.LoadAsync(url, RequestDestination.Style, SubresourceCookies(document), cancellationToken,
                policy: PolicyFor(document, link), initiator: document.Url.Href);
        }
        catch (NetException)
        {
            return [];
        }

        if (resource.Status is < 200 or >= 300 || RefusedAfterRedirect(CspFetch.Style, url, resource, document, link?.Nonce))
        {
            return [];
        }

        var text = DecodeText(resource.Body, resource.Charset);
        if (link is not null && link.GetAttribute("href") == hrefAtStart)
        {
            // The link's CSSOM sheet (#1452), only while the link still names this URL (a later href may have answered first).
            // A response that is opaque to the document (cross-origin without CORS, at any hop of its redirects) gives a
            // sheet that is not origin-clean, its rules stay hidden: the response's tainting decides, not the crossorigin
            // attribute, which a script may change while the request runs. Scripts see the request URL, not where it redirected.
            link.CssSheet = new CssStyleSheet(link, text, requested.Href, originClean: resource.Tainting != ResponseTainting.Opaque,
                baseHref: resource.Url.Href);
        }

        var sheet = ParseSheet(text, resource.Url, document.Mode);
        return await WithImportsAsync(sheet, document, depth, cancellationToken);
    }

    private async Task<List<StyleSheet>> WithImportsAsync(StyleSheet sheet, Document document, int depth, CancellationToken cancellationToken)
    {
        var result = new List<StyleSheet>();
        if (depth < MaxImportDepth)
        {
            var rules = sheet.Rules.OfType<ImportRule>().ToList();
            var imports = rules.Select(rule => LoadSheetAsync(rule.Url, document, null, depth + 1, cancellationToken)).ToList();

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

    private StyleSheet ParseSheet(string text, Url baseUrl, DocumentMode mode, int firstLine = 1)
    {
        // Parsing a style sheet counts as parse of the task (#1648); in a style update (UpdateStyleSheets) it is a part of that.
        var start = Stopwatch.GetTimestamp();
        var sheet = _page.Services.CssParser.ParseStyleSheet(text, new CssParseOptions(baseUrl, CssOrigin.Author) { Mode = mode, FirstLine = firstLine });
        _page.Performance.AddSheetParse(Stopwatch.GetTimestamp() - start);
        return sheet;
    }

    // The loaded sheets of the document's style and link elements (#1452): a style element's by its text, a link's by its
    // href, each with its imported sheets before its own; the document's sheets are collected from them in tree order.
    private readonly ConditionalWeakTable<Element, ElementSheets> _elementSheets = [];

    private sealed record ElementSheets(string? Key, List<StyleSheet> Sheets);

    /// <summary>
    /// The sheets of the document tree in tree order (#1452; #1616: from the style and link elements the document keeps):
    /// each style element's (parsed again when its text changed, a script-inserted one on first sight) and each style sheet
    /// link's once loaded; a sheet changed through CSSOM in place of the element's own sheet (its imports stay), a disabled
    /// sheet left out.
    /// </summary>
    private List<StyleSheet> CollectDocumentSheets(Document document)
    {
        var baseUrl = BaseUrl ?? document.Url;
        var sheets = new List<StyleSheet>();
        // The document keeps its style and link elements as they are inserted and removed (#1616): no walk over the document.
        foreach (var element in document.StyleSheetElements())
        {
            List<StyleSheet> own;
            var cssom = element.CssSheet is { Version: > 0 } changed ? changed : null;
            if (element.LocalName == HtmlNames.Style && !IsPrintOnly(element))
            {
                var text = element.TextContent ?? string.Empty;
                if (cssom?.SourceText != text)
                {
                    // The element's text changed after the CSSOM change: its new text applies, as a new sheet does in Chrome.
                    cssom = null;
                }

                if (!_elementSheets.TryGetValue(element, out var entry) || entry.Key != text)
                {
                    var sheet = Refused(CspOf(document).CheckInline(CspInline.Style, text, element.Nonce), document)
                        ? null
                        : ParseSheet(text, baseUrl, document.Mode, element.SourceLine);
                    entry = new ElementSheets(text, sheet is null ? [] : [sheet]);
                    _elementSheets.AddOrUpdate(element, entry);
                    if (sheet is not null && sheet.Rules.OfType<ImportRule>().Any())
                    {
                        // Its @import targets load now; until they arrive the sheet applies without them.
                        _ = LoadStyleImportsAsync(document, element, text, sheet);
                    }
                }

                own = entry.Sheets;
            }
            else if (element.LocalName == HtmlNames.Link && IsStyleSheetLink(element) && !IsPrintOnly(element)
                && _elementSheets.TryGetValue(element, out var linked) && linked.Key == element.GetAttribute("href"))
            {
                own = linked.Sheets;
            }
            else
            {
                continue;
            }

            var start = sheets.Count;
            if (cssom is not null && own.Count > 0)
            {
                if (!cssom.Disabled)
                {
                    sheets.AddRange(own.Take(own.Count - 1));
                    sheets.Add(CssomSheet(cssom, cssom.BaseHref is { } href && Url.TryParse(href, null, out var url) ? url! : baseUrl, document.Mode,
                        own[^1]));
                }
            }
            else
            {
                sheets.AddRange(own);
            }

            ApplyMedia(element, sheets, start, document.Mode);
        }

        // The adopted sheets (CSSOM adoptedStyleSheets, #1606) follow the sheets of the document tree.
        foreach (var adopted in document.AdoptedStyleSheets)
        {
            if (!adopted.Disabled)
            {
                sheets.Add(CssomSheet(adopted, baseUrl, document.Mode));
            }
        }

        return sheets;
    }

    /// <summary>
    /// Loads the @import targets of a style element a script inserted or changed (#1452), then has the document's sheets
    /// collected again with them before the element's own sheet, unless the element's text changed meanwhile.
    /// </summary>
    private async Task LoadStyleImportsAsync(Document document, Element style, string text, StyleSheet sheet)
    {
        List<StyleSheet> sheets;
        try
        {
            sheets = await WithImportsAsync(sheet, document, 0, _loading?.Token ?? CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            // A new navigation: the document is gone.
            return;
        }

        if (Document != document || !_elementSheets.TryGetValue(style, out var entry) || entry.Key != text)
        {
            return;
        }

        _elementSheets.AddOrUpdate(style, new ElementSheets(text, sheets));
        document.MarkDocumentStyleSheetsDirty();
        _page.RequestFrame();
    }

    /// <summary>
    /// The media attribute of a style or link element (#1606): its sheets from <paramref name="start"/> on apply only while its
    /// media query list matches, as a media rule around their rules; none, empty or <c>all</c> leaves them as they are.
    /// </summary>
    private void ApplyMedia(Element element, List<StyleSheet> sheets, int start, DocumentMode mode)
    {
        if (start == sheets.Count || element.GetAttribute("media")?.Trim() is not { Length: > 0 } media
            || media.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // The same sheet under the same media stays the same instance (#1616): the style engine compares the sheets by
        // reference, and a new wrapper would restyle the whole document.
        var cached = 0;
        for (var i = start; i < sheets.Count; i++)
        {
            if (_mediaSheets.TryGetValue(sheets[i], out var wrapped) && wrapped.Media == media && wrapped.Mode == mode)
            {
                sheets[i] = wrapped.Sheet;
                cached++;
            }
        }

        if (cached == sheets.Count - start)
        {
            return;
        }

        // A media query list that does not parse matches nothing (Media Queries 4, §3.2: not all).
        if ((ParseSheet("@media " + media + " {}", sheets[start].BaseUrl, mode).Rules is [MediaRule { Media: var parsed }]
                ? parsed
                : ParseSheet("@media not all {}", sheets[start].BaseUrl, mode).Rules is [MediaRule { Media: var none }] ? none : null)
            is not { } queries)
        {
            return;
        }

        for (var i = start; i < sheets.Count; i++)
        {
            if (_mediaSheets.TryGetValue(sheets[i], out var wrapped) && wrapped.Sheet == sheets[i])
            {
                // Already the wrapper of the cache (found above).
                continue;
            }

            var sheet = sheets[i] with { Rules = [new MediaRule(queries, sheets[i].Rules)] };
            _mediaSheets.AddOrUpdate(sheets[i], new MediaSheet(media, mode, sheet));
            _mediaSheets.AddOrUpdate(sheet, new MediaSheet(media, mode, sheet));
            sheets[i] = sheet;
        }
    }

    // The sheets of style and link elements with a media attribute wrapped in its media rule (ApplyMedia), by the sheet they
    // wrap and, for themselves, by the wrapper (#1616).
    private readonly ConditionalWeakTable<StyleSheet, MediaSheet> _mediaSheets = [];

    private sealed record MediaSheet(string Media, DocumentMode Mode, StyleSheet Sheet);

    /// <summary>
    /// The parsed sheet of a CSSOM sheet's rules, cached on it per version. One rule inserted or deleted since the cached
    /// version (insertRule, deleteRule) keeps the other parsed rules as they are (#1616), so the style engine sees the one
    /// rule that changed and restyles only the elements it can match. <paramref name="initial"/> is the element's own parsed
    /// sheet (from its text): the first change is compared with it and the sheet's rules before any change.
    /// </summary>
    private StyleSheet CssomSheet(CssStyleSheet cssom, Url baseUrl, DocumentMode mode, StyleSheet? initial = null)
    {
        if (cssom.EngineData is CssomParse cached && cached.Version == cssom.Version)
        {
            return cached.Sheet;
        }

        if (cssom.EngineData is null && initial is not null && !cssom.IsConstructed)
        {
            cssom.EngineData = new CssomParse(0, initial, OneToOne(cssom.InitialRules, initial.Rules) ? [.. cssom.InitialRules] : null);
        }

        var models = cssom.Rules.ToArray();
        // A constructed sheet's media (its options' or MediaList's) applies as a media rule around its rules.
        var media = cssom.IsConstructed ? cssom.ConstructedMedia.Trim() : string.Empty;
        // Only one change since the cached parse: a rule's declarations changed in place as well would be missed otherwise.
        var parsed = cssom.EngineData is CssomParse previous && previous.Version == cssom.Version - 1 && media.Length == 0
            && previous.Sheet.BaseUrl.Equals(baseUrl)
            ? OneRuleChanged(previous, models, baseUrl, mode)
            : null;
        if (parsed is null)
        {
            parsed = ParseSheet(media.Length > 0 ? "@media " + media + " {\n" + cssom.Text + "\n}" : cssom.Text, baseUrl, mode);
            cssom.EngineData = new CssomParse(cssom.Version, parsed, media.Length == 0 && OneToOne(models, parsed.Rules) ? models : null);
        }
        else
        {
            cssom.EngineData = new CssomParse(cssom.Version, parsed, models);
        }

        return parsed;
    }

    // A CSSOM sheet's parsed sheet of one version, with the rules it was parsed from where each of them is the parsed rule at
    // its index (OneToOne), else null: then the next change parses the whole sheet again.
    private sealed record CssomParse(int Version, StyleSheet Sheet, CssRuleModel[]? Models);

    // True if each CSSOM rule is the parsed rule at its index (#1616). The CSSOM keeps rules the style engine's parser drops
    // (unknown at-rules, selectors it cannot map) and the parser flattens nested style rules into several, so equal counts
    // alone do not make the indexes match.
    private static bool OneToOne(IReadOnlyList<CssRuleModel> models, IReadOnlyList<CssRule> rules)
    {
        if (models.Count != rules.Count)
        {
            return false;
        }

        for (var i = 0; i < models.Count; i++)
        {
            if (!SameRule(models[i], rules[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string WithoutWhitespace(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    // The same kind of rule; a style rule with the same selector (whitespace aside) and no nested rules.
    private static bool SameRule(CssRuleModel model, CssRule rule) => (model.Kind, rule) switch
    {
        (CssRuleKind.Style, StyleRule style) => !model.Body.Contains('{') && WithoutWhitespace(model.Prelude) == WithoutWhitespace(style.SelectorText),
        (CssRuleKind.Import, ImportRule) or (CssRuleKind.Media, MediaRule) or (CssRuleKind.FontFace, FontFaceRule)
            or (CssRuleKind.Page, PageRule) or (CssRuleKind.Keyframes, KeyframesRule) or (CssRuleKind.Supports, SupportsRule)
            or (CssRuleKind.LayerBlock, LayerBlockRule) or (CssRuleKind.LayerStatement, LayerStatementRule)
            or (CssRuleKind.Container, ContainerRule) => true,
        _ => false,
    };

    // The parsed sheet after one rule was inserted into or deleted from the rules of the previous parse: the other parsed
    // rules kept, the inserted one parsed alone. Null if more changed, the previous parse has no rules to match (not one to
    // one), or the inserted rule does not parse into exactly one rule of its kind.
    private StyleSheet? OneRuleChanged(CssomParse previous, CssRuleModel[] models, Url baseUrl, DocumentMode mode)
    {
        var rules = previous.Sheet.Rules;
        if (previous.Models is not { } before || Math.Abs(models.Length - before.Length) != 1)
        {
            return null;
        }

        var longer = models.Length > before.Length ? models : before;
        var shorter = models.Length > before.Length ? before : models;
        var index = 0;
        while (index < shorter.Length && shorter[index] == longer[index])
        {
            index++;
        }

        for (var i = index; i < shorter.Length; i++)
        {
            if (shorter[i] != longer[i + 1])
            {
                return null;
            }
        }

        var result = rules.ToList();
        if (longer == before)
        {
            result.RemoveAt(index);
        }
        else
        {
            var inserted = ParseSheet(models[index].CssText, baseUrl, mode);
            if (inserted.Rules.Count != 1 || !SameRule(models[index], inserted.Rules[0]))
            {
                return null;
            }

            result.Insert(index, inserted.Rules[0]);
        }

        return previous.Sheet with { Rules = result };
    }

    /// <summary>
    /// The images the styles name once the parser-blocking scripts ran (#1606): a sheet they adopted or inserted, a style
    /// they set. The document's images were collected before its scripts; those not among them load now and delay the load
    /// event as they do.
    /// </summary>
    private Task LoadScriptStyleImagesAsync(Document document, Url baseUrl, CancellationToken cancellationToken)
    {
        UpdateStyleSheets(document);
        _styleEngine.UpdateStyles(document, new StyleEnvironment(Viewport, _page.DeviceScale));
        // Only the images of styles: the img elements a script added or changed load through ImageSourceChanged.
        return Task.WhenAll(CollectImageUrls(document, baseUrl, stylesOnly: true).Where(image => _installedImageUrls.Add(image.Key))
            .Select(image => LoadImageAsync(document, image.Key, null, cancellationToken)));
    }

    /// <summary>An image of an img element (its crossorigin and referrerpolicy apply) or of a background (null: no-cors).</summary>
    private async Task LoadImageAsync(Document document, Url url, Element? img, CancellationToken cancellationToken)
    {
        // CSP img-src: a refused image stays broken. The page's image cache keeps the image under the URL the document names.
        var csp = CspOf(document);
        var requested = csp.Upgrade(url);
        if (Refused(csp.CheckFetch(CspFetch.Image, requested, document.Origin), document))
        {
            return;
        }

        try
        {
            var resource = await _loader.LoadAsync(requested, RequestDestination.Image, SubresourceCookies(document), cancellationToken,
                policy: PolicyFor(document, img), initiator: document.Url.Href);
            if (resource.Status is < 200 or >= 300 || RefusedAfterRedirect(CspFetch.Image, requested, resource, document))
            {
                return;
            }

            if (await AddImageAsync(document, url, resource, cancellationToken))
            {
                document.MarkLayoutDirty();
            }
        }
        catch (NetException)
        {
            // A broken image stays broken; the load still counts as done.
        }
    }

    /// <summary>
    /// Decodes a loaded image into the page's image cache under <paramref name="url"/>: false when it does not decode or the
    /// load was cancelled or the document replaced meanwhile.
    /// </summary>
    private async Task<bool> AddImageAsync(Document document, Url url, LoadedResource resource, CancellationToken cancellationToken)
    {
        if (ImageCache.IsSvg(resource.Body, resource.MimeType))
        {
            // Parsed now, rasterised at the size it is drawn at (RenderingPipeline); broken without an SVG decoder.
            var vectors = _page.Services.VectorImages;
            var vector = vectors is null ? null
                : await Task.Run(() => vectors.Decode(resource.Body, resource.MimeType), cancellationToken);
            if (vector is null || cancellationToken.IsCancellationRequested || Document != document)
            {
                return false;
            }

            _page.Images.Add(url, vector);
            return true;
        }

        var bitmap = await Task.Run(() => _page.Services.Images.Decode(resource.Body, resource.MimeType), cancellationToken);
        if (bitmap is null || cancellationToken.IsCancellationRequested || Document != document)
        {
            return false;
        }

        _page.Images.Add(url, bitmap, resource.Body, resource.MimeType);
        return true;
    }

    /// <summary>
    /// Loads the resource of an <c>&lt;object data&gt;</c> (HTML §4.8.6, #1483). Its type is the response's Content-Type, else
    /// the type attribute: an image is shown as the object's image (layout finds it under the element, as an img's), an HTML,
    /// XML or text document in a nested context (as an iframe's, navigated to the same URL). Everything else, a failed load,
    /// an error status or an undecodable image leaves the object showing its fallback content, its children. Every object
    /// of the document loads, also one inside another object's fallback that is not shown.
    /// </summary>
    private async Task LoadObjectAsync(Document document, Element element, Url baseUrl, CancellationToken cancellationToken)
    {
        if (element.GetAttribute("data")?.Trim() is not { Length: > 0 } data || !Url.TryParse(data, baseUrl, out var url))
        {
            return;
        }

        var csp = CspOf(document);
        var requested = csp.Upgrade(url!);
        if (Refused(csp.CheckFetch(CspFetch.Object, requested, document.Origin), document))
        {
            return;
        }

        try
        {
            var resource = await _loader.LoadAsync(requested, RequestDestination.Other, SubresourceCookies(document), cancellationToken,
                policy: PolicyFor(document, element), initiator: document.Url.Href);
            if (resource.Status is < 200 or >= 300 || RefusedAfterRedirect(CspFetch.Object, requested, resource, document)
                || cancellationToken.IsCancellationRequested || Document != document)
            {
                return;
            }

            var type = (resource.MimeType ?? element.GetAttribute("type")?.Split(';')[0].Trim() ?? string.Empty).ToLowerInvariant();
            if (type.StartsWith("image/", StringComparison.Ordinal))
            {
                if (!await AddImageAsync(document, url!, resource, cancellationToken))
                {
                    return;
                }

                _page.Images.SetSource(element, new ImageSource(url!, 1));
                document.MarkLayoutDirty();
                return;
            }

            if (type is "text/html" or "application/xhtml+xml" or "text/xml" or "application/xml" or "text/plain"
                && Depth < MaxDepth && !_children.Any(child => child.Container == element))
            {
                AddChild(element, baseUrl);
                document.MarkLayoutDirty();
            }
        }
        catch (NetException)
        {
            // A failed load: the object shows its fallback content.
        }
    }

    /// <summary>
    /// Chooses the document's icon (<see cref="Favicons.Choose"/>) and, when it is another one than the last chosen, fetches it
    /// through the page's loader (its cookies and proxy; CSP img-src applies), decodes it, scales it to at most 64 px and
    /// sends it to the host as PNG (<see cref="FaviconChanged"/>). A failed fetch, an error status or an undecodable icon
    /// gives no icon and no console message; an icon that is no longer the chosen one when it arrives is dropped.
    /// </summary>
    private async Task LoadFaviconAsync(Document document, Url baseUrl, CancellationToken cancellationToken)
    {
        var vectors = _page.Services.VectorImages;
        if (Favicons.Choose(document, baseUrl, _page.DeviceScale, vectors is not null) is not { } url || url.Href == _favicon?.Href)
        {
            return;
        }

        _favicon = url;
        var csp = CspOf(document);
        var requested = csp.Upgrade(url);
        if (Refused(csp.CheckFetch(CspFetch.Image, requested, document.Origin), document))
        {
            return;
        }

        try
        {
            var resource = await _loader.LoadAsync(requested, RequestDestination.Image, SubresourceCookies(document), cancellationToken,
                policy: PolicyFor(document, null), initiator: document.Url.Href);
            if (resource.Status is < 200 or >= 300 || RefusedAfterRedirect(CspFetch.Image, requested, resource, document))
            {
                return;
            }

            var size = Math.Min(Favicons.MaxPixels, (int)MathF.Round(Favicons.TargetCssPx * _page.DeviceScale));
            var png = await Task.Run(() =>
            {
                var bitmap = ImageCache.IsSvg(resource.Body, resource.MimeType)
                    ? vectors?.Decode(resource.Body, resource.MimeType)?.Rasterize(size, size)
                    : _page.Services.Images.Decode(resource.Body, resource.MimeType);
                return bitmap is null || bitmap.Width == 0 || bitmap.Height == 0 ? null : Favicons.ToPng(bitmap);
            }, cancellationToken);
            if (png is not null && !cancellationToken.IsCancellationRequested && Document == document && _favicon?.Href == url.Href)
            {
                Publish(new FaviconChanged(_page.Id, url.Href, png));
            }
        }
        catch (NetException)
        {
            // No icon.
        }
        catch (OperationCanceledException)
        {
            // The document went away.
        }
    }

    /// <summary>
    /// An img whose src, srcset or sizes a script set after the document was parsed (#1245, e.g. a lazy loader), or one of
    /// the source elements of its picture, or whose viewport or device scale changed (#1290): it chooses its source again,
    /// the image loads (once per URL, as the parsed ones) and replaces the shown one only then, so nothing flickers. After a
    /// script's change load or error fires at the element, unless its source changed meanwhile. It does not delay the
    /// document's load event.
    /// </summary>
    private async Task LoadChangedImageAsync(Document document, Element img, Url baseUrl, CancellationToken cancellationToken, bool fireEvents)
    {
        if (ResponsiveImages.Select(img, ImageEnvironmentOf(document), baseUrl) is not { } source)
        {
            _page.Images.SetSource(img, null);
            return;
        }

        if (!fireEvents && _page.Images.CurrentSource(img) == source)
        {
            return;
        }

        // Without a current request the new one becomes current at once (currentSrc names it while it loads); otherwise the
        // shown image stays until the new one has loaded.
        if (_page.Images.CurrentSource(img) is null)
        {
            _page.Images.SetSource(img, source);
        }

        try
        {
            if (_page.Images.TryGetImage(source.Url, out _, out _))
            {
                // Loaded already: the event still comes as a task of its own.
                await Task.Yield();
            }
            else
            {
                await LoadImageAsync(document, source.Url, img, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cancellationToken.IsCancellationRequested || Document != document
            || ResponsiveImages.Select(img, ImageEnvironmentOf(document), baseUrl) != source)
        {
            return;
        }

        _page.Images.SetSource(img, source);
        document.MarkLayoutDirty();
        if (fireEvents)
        {
            img.DispatchEvent(new Event(_page.Images.TryGetImage(source.Url, out _, out _) ? "load" : "error") { IsTrusted = true });
            _scripts?.RunMicrotasks();
        }

        _page.RequestFrame();
    }

    /// <summary>
    /// The environment of the imgs' source selection (#1290): this context's viewport, the device scale (scale times zoom)
    /// and media queries evaluated as matchMedia evaluates them.
    /// </summary>
    private ImageEnvironment ImageEnvironmentOf(Document document)
    {
        var environment = new StyleEnvironment(Viewport, _page.DeviceScale);
        return new ImageEnvironment(Viewport, _page.DeviceScale, query =>
        {
            var sheet = _page.Services.CssParser.ParseStyleSheet("@media " + query + " {}", new CssParseOptions(document.Url, CssOrigin.Author));
            return sheet.Rules is [MediaRule rule] && _styleEngine.MatchesMedia(rule.Media, environment);
        });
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
            else if (source.Url is { } fontUrl && IsSupportedFontFormat(source.Format))
            {
                var csp = CspOf(document);
                var url = csp.Upgrade(fontUrl);
                if (Refused(csp.CheckFetch(CspFetch.Font, url, document.Origin), document))
                {
                    continue;
                }

                try
                {
                    // Fonts are cors requests with same-origin credentials (CSS Fonts, "font fetching requirements"): a
                    // cross-origin font needs Access-Control-Allow-Origin, as in browsers.
                    var resource = await _loader.LoadAsync(url, RequestDestination.Font, SubresourceCookies(document), cancellationToken,
                        policy: PolicyFor(document, null, corsByDefault: true), initiator: document.Url.Href);
                    if (resource.Status is >= 200 and < 300 && !RefusedAfterRedirect(CspFetch.Font, url, resource, document))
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

    /// <summary>TrueType, OpenType, WOFF 1.0 and WOFF2; a source without format() is tried.</summary>
    private static bool IsSupportedFontFormat(string? format) => format is null or "truetype" or "opentype" or "woff" or "woff2";

    /// <summary>
    /// The image URLs of the document, each with the first img element that shows it (null for a background only); with
    /// <paramref name="stylesOnly"/> only those of the computed styles (backgrounds, list markers, masks). Each URL
    /// loads once, with the CORS settings of that first element: the page's image cache holds one image per URL, so an
    /// <c>&lt;img crossorigin&gt;</c> after an <c>&lt;img&gt;</c> without it for the same URL (or the other way round) shares
    /// its load and is not checked on its own. Loading per URL and CORS mode needs an image cache keyed by both.
    /// </summary>
    private Dictionary<Url, Element?> CollectImageUrls(Document document, Url baseUrl, bool stylesOnly = false)
    {
        var urls = new Dictionary<Url, Element?>();
        var environment = ImageEnvironmentOf(document);
        foreach (var element in Elements(document))
        {
            // The img's source from its src, srcset, sizes and picture (#1290); it shows it once it has loaded.
            if (!stylesOnly && element.LocalName == HtmlNames.Img && ResponsiveImages.Select(element, environment, baseUrl) is { } source)
            {
                _page.Images.SetSource(element, source);
                urls.TryAdd(source.Url, element);
            }

            // A video's poster is fetched no-cors with credentials (HTML §4.8.12): the video's crossorigin does not apply.
            if (!stylesOnly && element.LocalName == HtmlNames.Video && ImageCache.ResolveSource(element, baseUrl) is { } poster)
            {
                urls.TryAdd(poster, null);
            }

            if (ElementStyle.Of(element)?.Style is { } style)
            {
                foreach (var layer in style.BackgroundLayers)
                {
                    if (layer.Image is UrlImage { Url: var background })
                    {
                        urls.TryAdd(background, null);
                    }
                }

                // The image of a list item's marker (#1237).
                if (style.Display.ListItem && style.ListStyleImage is UrlImage { Url: var marker })
                {
                    urls.TryAdd(marker, null);
                }

                // The mask layers' url images (#1239).
                foreach (var layer in style.MaskLayers)
                {
                    if (layer.Image is UrlImage { Url: var mask })
                    {
                        urls.TryAdd(mask, null);
                    }
                }
            }
        }

        return urls;
    }

    private Url BaseUrlOf(Document document, Url? fallback)
    {
        foreach (var element in Elements(document))
        {
            if (element.LocalName == HtmlNames.Base && element.GetAttribute("href") is { Length: > 0 } href
                && Url.TryParse(href, document.Url, out var url))
            {
                // CSP base-uri: a refused base element is ignored.
                return Refused(CspOf(document).CheckBaseUri(url!, document.Origin), document) ? fallback ?? document.Url : url!;
            }
        }

        return fallback ?? document.Url;
    }

    /// <summary>
    /// CSP style-src-attr for the style engine: each element's style attribute is checked once per text, so a refusal is
    /// reported once and not on every restyle.
    /// </summary>
    private Func<Element, string, bool> StyleAttributeFilter(Document document, CspList csp)
    {
        var decided = new System.Runtime.CompilerServices.ConditionalWeakTable<Element, Tuple<string, bool>>();
        return (element, text) =>
        {
            if (decided.TryGetValue(element, out var decision) && decision.Item1 == text)
            {
                return decision.Item2;
            }

            var allowed = !Refused(csp.CheckInline(CspInline.StyleAttribute, text), document);
            decided.AddOrUpdate(element, Tuple.Create(text, allowed));
            return allowed;
        };
    }

    /// <summary>The CSP list of a shown document; empty for a document the context has not shown (yet).</summary>
    internal static CspList CspOf(Document document) => DocumentPolicies.TryGetValue(document, out var csp) ? csp : CspList.Empty;

    /// <summary>Writes the violations of a CSP check to the console as errors; true if an enforced policy refused it.</summary>
    internal bool Refused(CspResult result, Document document)
    {
        foreach (var message in result.Messages)
        {
            _page.Publish(new ConsoleMessage(_page.Id, ConsoleLevel.Error, message, document.Url.Href, 0));
        }

        return result.Blocked;
    }

    /// <summary>
    /// A CSP check of a request's final URL after redirects (paths no longer count); false without a redirect.
    /// </summary>
    private bool RefusedAfterRedirect(CspFetch fetch, Url requested, LoadedResource resource, Document document, string? nonce = null) =>
        !resource.Url.Equals(requested)
        && Refused(CspOf(document).CheckFetch(fetch, resource.Url, document.Origin, nonce, parserInserted: false, redirected: true), document);

    /// <summary>The policies of the response's Content-Security-Policy and Content-Security-Policy-Report-Only headers.</summary>
    private IReadOnlyList<CspPolicy> ParseCspHeaders(LoadedResource resource)
    {
        var warnings = new List<string>();
        var policies = new List<CspPolicy>();
        if (resource.Headers.Get("Content-Security-Policy") is { } enforced)
        {
            policies.AddRange(CspPolicy.ParseHeader(enforced, reportOnly: false, warnings));
        }

        if (resource.Headers.Get("Content-Security-Policy-Report-Only") is { } reportOnly)
        {
            policies.AddRange(CspPolicy.ParseHeader(reportOnly, reportOnly: true, warnings));
        }

        foreach (var warning in warnings)
        {
            _page.Publish(new ConsoleMessage(_page.Id, ConsoleLevel.Error, warning, resource.Url.Href, 0));
        }

        return policies;
    }

    /// <summary>
    /// The policies of the document's <c>&lt;meta http-equiv="Content-Security-Policy"&gt;</c> elements in its head (HTML: a
    /// meta element elsewhere is ignored, and so is a report-only one).
    /// </summary>
    private IReadOnlyList<CspPolicy> MetaPolicies(Document document)
    {
        var policies = new List<CspPolicy>();
        foreach (var element in Elements(document))
        {
            if (element.LocalName != HtmlNames.Meta || element.ParentNode is not Element { IsHtml: true, LocalName: "head" }
                || element.GetAttribute("content") is not { } content)
            {
                continue;
            }

            var equiv = element.GetAttribute("http-equiv")?.Trim();
            var warnings = new List<string>();
            if (string.Equals(equiv, "Content-Security-Policy", StringComparison.OrdinalIgnoreCase))
            {
                if (CspPolicy.ParseMeta(content, warnings) is { } policy)
                {
                    policies.Add(policy);
                }
            }
            else if (string.Equals(equiv, "Content-Security-Policy-Report-Only", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"The report-only Content Security Policy '{content}' was delivered via a <meta> element, which is disallowed. "
                    + "The policy has been ignored.");
            }

            foreach (var warning in warnings)
            {
                _page.Publish(new ConsoleMessage(_page.Id, ConsoleLevel.Error, warning, document.Url.Href, 0));
            }
        }

        return policies;
    }

    /// <summary>
    /// CSP frame-ancestors of a nested context's document: every document around it must be allowed to frame it. A refusal goes
    /// to the console.
    /// </summary>
    private bool FrameAncestorsRefuse(CspList csp, Url url)
    {
        var ancestors = new List<Origin>();
        for (var parent = Parent; parent is not null; parent = parent.Parent)
        {
            if (parent.Document is { } document)
            {
                ancestors.Add(document.Origin);
            }
        }

        var result = csp.CheckFrameAncestors(url, ancestors);
        foreach (var message in result.Messages)
        {
            _page.Publish(new ConsoleMessage(_page.Id, ConsoleLevel.Error, message, url.Href, 0));
        }

        return result.Blocked;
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

    /// <summary>
    /// The HTML elements below <paramref name="root"/> in shadow-including tree order: a shadow host's shadow tree (open or
    /// closed) before its children.
    /// </summary>
    private static IEnumerable<Element> ShadowIncludingElements(Node root)
    {
        if (root is Element { ShadowRoot: { } shadow })
        {
            foreach (var element in ShadowIncludingElements(shadow))
            {
                yield return element;
            }
        }

        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                if (element.IsHtml)
                {
                    yield return element;
                }

                foreach (var descendant in ShadowIncludingElements(element))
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

    /// <summary>
    /// A content type a browser neither renders nor shows inline (#1272): not HTML, text, CSS, script, JSON, XML, an image, audio
    /// or video. A navigation to it is a download; the other types the engine cannot show yet keep their error page.
    /// </summary>
    internal static bool IsDownloadType(string? mimeType) =>
        mimeType is not null && !IsHtml(mimeType)
        && mimeType is not ("text/plain" or "text/css" or "text/javascript" or "application/javascript" or "application/json"
            or "text/xml" or "application/xml")
        && !mimeType.StartsWith("image/", StringComparison.Ordinal) && !mimeType.StartsWith("audio/", StringComparison.Ordinal)
        && !mimeType.StartsWith("video/", StringComparison.Ordinal) && !mimeType.EndsWith("+xml", StringComparison.Ordinal)
        && !mimeType.EndsWith("+json", StringComparison.Ordinal);

    /// <summary>Reports a loaded resource as a download of the page (#1272), named by its headers, <paramref name="requested"/> or its URL.</summary>
    private void StartDownload(LoadedResource resource, string? requested)
    {
        var name = DownloadFileName.Choose(resource.Headers.Get("Content-Disposition"), requested, resource.Url);
        _page.Downloads.Start(resource.Url.Href, name, resource.MimeType ?? "application/octet-stream", resource.Body);
    }

    /// <summary>
    /// <c>&lt;a download[=name]&gt;</c> (#1272): the link's URL is fetched and saved, not shown; the document stays. Only
    /// same-origin, data: and blob: URLs; the caller navigates to a cross-origin one instead (as Chrome).
    /// </summary>
    internal static bool DownloadsInPlace(Document document, Url url) =>
        url.Scheme is "data" or "blob" || (!document.Origin.IsOpaque && url.Origin.IsSameOrigin(document.Origin));

    /// <summary>Fetches <paramref name="url"/> for <c>&lt;a download&gt;</c> and reports it as a download; failures go to the console.</summary>
    internal async Task DownloadLinkAsync(Url url, string? requested)
    {
        if (Document is not { } document)
        {
            return;
        }

        try
        {
            var resource = await _loader.LoadAsync(url, RequestDestination.Document, SubresourceCookies(document), CancellationToken.None,
                client: document.Origin);
            StartDownload(resource, requested);
        }
        catch (NetException exception)
        {
            _page.Publish(new ConsoleMessage(_page.Id, ConsoleLevel.Error, $"The download of {url.Href} failed: {exception.Message}",
                document.Url.Href, 0));
        }
    }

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

    /// <summary>
    /// The loaded top-level document replaces the old one as a client of the service workers: it becomes one if it is a
    /// secure context, controlled by the worker that handled its navigation (#1199); then the old document stops being one.
    /// </summary>
    private void AddServiceWorkerClient(Url url, ServiceWorkerVersion? controller)
    {
        var previous = _serviceWorkerClient;
        _serviceWorkerClient = null;
        // A document loaded through a proxy is no client (#1481): no navigator.serviceWorker, no controller, no interception.
        if (IsTop && _loader.Proxy is null && _page.ServiceWorkers is { } workers && ServiceWorkers.IsSecure(url))
        {
            var client = new ServiceWorkerClient(SynchronizationContext.Current!, url, controller)
            {
                Console = (level, text, source, line) => _page.Publish(new ConsoleMessage(_page.Id, level, text, source, line)),
            };
            _serviceWorkerClient = client;
            workers.AddClient(client);
        }

        if (previous is not null)
        {
            _page.ServiceWorkers?.RemoveClient(previous);
        }
    }

    private void DropServiceWorkerClient()
    {
        if (_serviceWorkerClient is { } client)
        {
            _serviceWorkerClient = null;
            _page.ServiceWorkers?.RemoveClient(client);
        }
    }

    /// <summary>A request of the document goes to its controlling service worker first (#1199); null: to the network.</summary>
    private Task<LoadedResource?> InterceptAsync(Url url, RequestDestination destination, DocumentRequest? request,
        RequestPolicy? policy, CancellationToken cancellationToken)
    {
        if (_serviceWorkerClient is not { Controller: { State: not ServiceWorkerState.Redundant } controller } client)
        {
            return Task.FromResult<LoadedResource?>(null);
        }

        // A cross-origin resource of an element (image, style sheet, font: a no-cors request with credentials) stays with the
        // network: the worker's fetch() sends cors requests only, so passing it on (fetch(e.request)) would fail where the
        // page loads it fine without a service worker.
        if (request is null && !url.Origin.IsSameOrigin(client.Url.Origin))
        {
            return Task.FromResult<LoadedResource?>(null);
        }

        var name = destination switch
        {
            RequestDestination.Style => "style",
            RequestDestination.Image => "image",
            RequestDestination.Font => "font",
            _ => string.Empty,
        };
        // The fetch event gets the whole request, so a worker that passes it on (fetch(e.request)) sends what the page sent:
        // the body and its Content-Type (kept apart from the headers in a DocumentRequest) and the credentials mode.
        var headers = request?.Headers.ToList() ?? [];
        if (request?.ContentType is { } contentType && !headers.Any(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
        {
            headers.Add(new("Content-Type", contentType));
        }

        var credentials = policy?.Credentials switch
        {
            RequestCredentials.Omit => "omit",
            RequestCredentials.SameOrigin => "same-origin",
            _ => "include",
        };
        return controller.FetchAsync(url, request?.Method.ToUpperInvariant() ?? "GET", headers, request is null ? "no-cors" : "cors", name,
            request?.Body, credentials, cancellationToken);
    }
}
