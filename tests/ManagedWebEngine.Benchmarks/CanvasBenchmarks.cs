using System.Globalization;
using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// 2D canvas draw calls from script (#1495): the same workloads on Jint's and the own engine's canvas bindings, each realm
/// over a document of its own with a 64 by 64 canvas on the Skia surface, through the script contract as in
/// <see cref="DomBenchmarks"/>. The canvas is small, so the bindings' cost (argument conversion, the state object, the path
/// arrays) weighs more than Skia's rasterising.
/// </summary>
[MemoryDiagnoser]
public class CanvasBenchmarks
{
    private const string Context = "var ctx = document.body.firstChild.getContext('2d');\n";

    private static readonly Dictionary<string, string> Workloads = new(StringComparer.Ordinal)
    {
        // 100 rectangles in two colours.
        ["fillRect"] = Context + """
            keep(function () { for (var i = 0; i < 100; i++) { ctx.fillStyle = i % 2 ? '#ff0000' : '#0000ff'; ctx.fillRect(i % 50, i % 40, 10, 10); } });
            """,
        // A path of 20 segments, stroked, 10 times.
        ["path stroke"] = Context + """
            keep(function () {
              for (var n = 0; n < 10; n++) {
                ctx.beginPath(); ctx.moveTo(0, 0);
                for (var i = 1; i <= 20; i++) { ctx.lineTo(i * 3, (i % 2) * 30 + n); }
                ctx.stroke();
              }
            });
            """,
        // The state stack with transforms around a fill, 50 times.
        ["save transform restore"] = Context + """
            keep(function () { for (var i = 0; i < 50; i++) { ctx.save(); ctx.translate(i, i); ctx.rotate(0.1); ctx.globalAlpha = 0.5; ctx.fillRect(0, 0, 8, 8); ctx.restore(); } });
            """,
        // Pixels out and back in, 20 times.
        ["image data"] = Context + """
            keep(function () { for (var i = 0; i < 20; i++) { var d = ctx.getImageData(0, 0, 16, 16); d.data[0] = i; ctx.putImageData(d, 16, 16); } });
            """,
    };

    private IScriptRealm _jint = null!;
    private IScriptRealm _own = null!;
    private ScriptCallback _jintWorkload = null!;
    private ScriptCallback _ownWorkload = null!;

    [Params("fillRect", "path stroke", "save transform restore", "image data")]
    public string Workload { get; set; } = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        (_jint, _jintWorkload) = Prepare(new JintScriptEngine());
        (_own, _ownWorkload) = Prepare(new ILScriptEngine());
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _jint.Dispose();
        _own.Dispose();
    }

    [Benchmark(Baseline = true, Description = "Jint")]
    public ScriptResult Jint() => _jint.Invoke(_jintWorkload);

    [Benchmark(Description = "Own engine (Script.IL)")]
    public ScriptResult Own() => _own.Invoke(_ownWorkload);

    private (IScriptRealm Realm, ScriptCallback Workload) Prepare(IScriptEngine engine)
    {
        var url = Url.TryParse("https://bench.test/", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        var document = new Document(url);
        var html = document.AppendChild(document.CreateElement("html"));
        html.AppendChild(document.CreateElement("head"));
        var body = html.AppendChild(document.CreateElement("body"));
        var canvas = document.CreateElement("canvas");
        body.AppendChild(canvas);
        var realm = engine.CreateRealm(new ScriptRealmOptions(url.Href, new CanvasHost(canvas))
        {
            Document = document,
            Limits = new ScriptLimits { Timeout = null, MaxRecursionDepth = 1000 },
        });
        ScriptCallback? workload = null;
        realm.DefineGlobal("keep", new ScriptFunction(arguments =>
        {
            workload = arguments[0] as ScriptCallback;
            return null;
        }));
        var result = realm.Evaluate(new ScriptSource(Workloads[Workload], "canvas-benchmark.js"));
        if (result.Error is not null || workload is null)
        {
            throw new InvalidOperationException($"The workload {Workload} does not run: {result.Error?.Message}");
        }

        if (realm.Invoke(workload).Error is { } first)
        {
            throw new InvalidOperationException($"The workload {Workload} fails: {first.Message}");
        }

        return (realm, workload);
    }

    /// <summary>The host of the benchmark's realms: one canvas with a Skia surface, #rrggbb colours; nothing else is used.</summary>
    private sealed class CanvasHost(Element canvas) : IScriptHost
    {
        private static readonly HarfBuzzFontSystem Fonts = new(useSystemFonts: false);
        private readonly ICanvas2DSurface _surface = new SkiaCanvas2DBackend().CreateSurface(64, 64, Fonts, new HarfBuzzTextShaper(Fonts));

        public ICanvas2DSurface? GetCanvas2D(Element element) => element == canvas ? _surface : null;

        public Color? ParseCanvasColor(string text) =>
            text.Length == 7 && text[0] == '#' && uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)
                ? new Color((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255)
                : null;

        public void Console(ScriptConsoleLevel level, string text, string url, int line)
        {
        }

        public int SetTimer(ScriptCallback callback, double delayMilliseconds, bool repeat) => 1;

        public void ClearTimer(int id)
        {
        }

        public void QueueMicrotask(ScriptCallback callback)
        {
        }

        public string DocumentUrl => "https://bench.test/";
        public int HistoryLength => 1;
        public string? HistoryState => null;
        public ScriptNavigator Navigator { get; } = new("ManagedWebEngine/0.1 (Linux; x86_64)", "5.0 (Linux)", "Linux x86_64", null, ["en-US", "en"]);
        public void ScrollElement(Element element, double left, double top, ScriptScrollBehavior behavior, bool relative) => throw new NotSupportedException("Not in the canvas benchmark.");
        // Text with the direction "inherit" looks for the canvas's closest [dir] ancestor; the benchmark's document has none.
        public bool MatchesSelector(Element element, string selectors) => false;
        public Element? QuerySelector(Node root, string selectors) => throw new NotSupportedException("Not in the canvas benchmark.");
        public IReadOnlyList<Element> QuerySelectorAll(Node root, string selectors) => throw new NotSupportedException("Not in the canvas benchmark.");
        public DocumentFragment ParseFragment(string markup, Element context, bool allowDeclarativeShadowRoots) => throw new NotSupportedException("Not in the canvas benchmark.");
        public Document ParseHtmlUnsafe(string html) => throw new NotSupportedException("Not in the canvas benchmark.");
        public string SerializeNode(Node node, bool includeNode) => throw new NotSupportedException("Not in the canvas benchmark.");
        public string GetHtml(Node node, bool serializableShadowRoots, IReadOnlyCollection<ShadowRoot> shadowRoots) => throw new NotSupportedException("Not in the canvas benchmark.");
        public IReadOnlyList<StyleDeclaration> ParseStyleDeclarations(string text) => throw new NotSupportedException("Not in the canvas benchmark.");
        public string? ResolveModule(string specifier, string referrerUrl) => throw new NotSupportedException("Not in the canvas benchmark.");
        public ScriptSource? LoadModule(string url) => throw new NotSupportedException("Not in the canvas benchmark.");
        public IReadOnlyDictionary<string, string> GetComputedStyle(Element element, string? pseudoElement) => throw new NotSupportedException("Not in the canvas benchmark.");
        public ElementLayout? GetElementLayout(Element element) => throw new NotSupportedException("Not in the canvas benchmark.");
        public void ScrollIntoView(Element element, bool alignToTop, ScriptScrollBehavior behavior) => throw new NotSupportedException("Not in the canvas benchmark.");
        public ScriptViewport GetViewport() => throw new NotSupportedException("Not in the canvas benchmark.");
        public void ScrollViewport(double x, double y, ScriptScrollBehavior behavior, bool relative) => throw new NotSupportedException("Not in the canvas benchmark.");
        public int RequestAnimationFrame(ScriptCallback callback) => throw new NotSupportedException("Not in the canvas benchmark.");
        public void CancelAnimationFrame(int id) => throw new NotSupportedException("Not in the canvas benchmark.");
        public bool MatchMedia(string query) => throw new NotSupportedException("Not in the canvas benchmark.");
        public void Reload() => throw new NotSupportedException("Not in the canvas benchmark.");
        public void Navigate(string url, bool replace) => throw new NotSupportedException("Not in the canvas benchmark.");
        public void PushHistory(string url, string? state, bool replace) => throw new NotSupportedException("Not in the canvas benchmark.");
        public void TraverseHistory(int delta) => throw new NotSupportedException("Not in the canvas benchmark.");
        public Task<ScriptResponse> Fetch(ScriptRequest request, ScriptCallback completion, CancellationToken abort) => throw new NotSupportedException("Not in the canvas benchmark.");
        public IScriptWebSocket OpenWebSocket(string url, IReadOnlyList<string> protocols, ScriptCallback onEvent) => throw new NotSupportedException("Not in the canvas benchmark.");
    }
}
