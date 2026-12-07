using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The scroll measurement of #1341 on the headless host's engine (1280 × 900): one step scrolls the page by 100 px and waits
/// for two animation frames (two frames), as the CDP script did; "raf only" waits for the two frames without scrolling.
/// Frames without a dirty document reuse the last layout, so a step costs paint and raster, not layout.
/// </summary>
public class ScrollFrameBenchmarks
{
    private const int Width = 1280;
    private const int Height = 900;
    private static readonly PageId Id = new(1);

    private static readonly string Paragraphs = string.Concat(Enumerable.Range(0, 400).Select(i => $"<p>Paragraph {i} of the bare page.</p>"));

    private static readonly Dictionary<string, (string Html, bool Scrolls)> Cases = new()
    {
        ["bare 400 p"] = ($"<!DOCTYPE html><body>{Paragraphs}</body>", true),
        ["sticky + backdrop-filter"] = ($"""
            <!DOCTYPE html><style>header{"{"}position:sticky;top:0;height:60px;background:rgba(255,255,255,.6);backdrop-filter:blur(8px){"}"}</style>
            <body><header>Header</header>{Paragraphs}</body>
            """, true),
        ["raf only"] = ($"<!DOCTYPE html><body>{Paragraphs}</body>", false),
    };

    private IEngineConnection _connection = null!;
    private IAsyncEnumerator<EngineMessage> _messages = null!;
    private long _request;
    private float _scroll;
    private PerformanceCounters _loaded;

    public static IEnumerable<string> CaseNames => Cases.Keys;

    [ParamsSource(nameof(CaseNames))]
    public string Case { get; set; } = "";

    [GlobalSetup]
    public void Setup() => SetupAsync().GetAwaiter().GetResult();

    private async Task SetupAsync()
    {
        _connection = HeadlessEngine.Start();
        _messages = _connection.ReadMessagesAsync().GetAsyncEnumerator();
        await _connection.SendAsync(new CreatePage(Id, Width, Height, 1));
        await _connection.SendAsync(new Navigate(Id, new NavigationId(1), "data:text/html," + Uri.EscapeDataString(Cases[Case].Html)));
        while (await NextAsync() is not LoadStateChanged { State: LoadState.Complete })
        {
        }

        _loaded = await CountersAsync();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        PrintFrameCosts().GetAwaiter().GetResult();
        _messages.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _connection.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    /// <summary>scrollTo(+100 px) (back to the top near the end), then two requestAnimationFrame.</summary>
    [Benchmark]
    public async Task Step()
    {
        var request = ++_request;
        var scroll = string.Empty;
        if (Cases[Case].Scrolls)
        {
            _scroll = _scroll > 8000 ? 0 : _scroll + 100;
            scroll = $"scrollTo(0, {_scroll});";
        }

        await _connection.SendAsync(new EvaluateScript(Id, request,
            scroll + "new Promise(done => requestAnimationFrame(() => requestAnimationFrame(() => done(1))))", true, true, null));
        while (await NextAsync() is not ScriptEvaluated { RequestId: var answered } || answered != request)
        {
        }
    }

    // Paint and raster time per frame of the steps (the load's frames left out), from the page's performance counters (#1343).
    private async Task PrintFrameCosts()
    {
        var now = await CountersAsync();
        var frames = now.Frames - _loaded.Frames;
        var composited = now.CompositedFrames - _loaded.CompositedFrames;
        var paint = now.PaintMs - _loaded.PaintMs;
        var raster = now.RasterMs - _loaded.RasterMs;
        Console.WriteLine($"// Frame costs [{Case}]: {frames} frames, {composited} composited, " +
            $"paint {paint / Math.Max(1, frames):F2} ms/frame ({paint / Math.Max(1, frames - composited):F2} per painted frame), " +
            $"raster {raster / Math.Max(1, frames):F2} ms/frame");
    }

    private async Task<PerformanceCounters> CountersAsync()
    {
        var request = ++_request;
        await _connection.SendAsync(new GetPerformanceMetrics(Id, request));
        PerformanceMetricsReported? metrics = null;
        while (metrics is null)
        {
            metrics = await NextAsync() is PerformanceMetricsReported reported && reported.RequestId == request ? reported : null;
        }

        return metrics.Counters;
    }

    // The next message of the page; every frame is acknowledged at once, as a host that shows it.
    private async Task<EngineMessage> NextAsync()
    {
        if (!await _messages.MoveNextAsync())
        {
            throw new InvalidOperationException("The engine ended.");
        }

        if (_messages.Current is FrameReady frame)
        {
            await _connection.SendAsync(new FrameAck(Id, frame.FrameId));
        }

        return _messages.Current;
    }
}
