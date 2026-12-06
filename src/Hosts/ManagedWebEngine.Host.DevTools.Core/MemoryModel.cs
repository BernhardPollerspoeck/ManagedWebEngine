namespace ManagedWebEngine.Host.DevTools;

/// <summary>
/// The Memory tab: the engine process's memory and what the page holds, of the latest snapshot, as raw values
/// (<see cref="Process"/>, <see cref="Content"/>) and as ready-to-show rows (<see cref="ProcessFigures"/>,
/// <see cref="PageFigures"/>). Polls while <see cref="MetricsModel.IsActive"/> and the inspector is open.
/// </summary>
public sealed class MemoryModel : MetricsModel
{
    private EngineProcessMemory? _process;
    private PageContentCounts? _content;
    private IReadOnlyList<MemoryFigure> _processFigures = [];
    private IReadOnlyList<MemoryFigure> _pageFigures = [];

    internal MemoryModel(DevToolsInspector inspector, TimeProvider time) : base(inspector, time)
    {
    }

    /// <summary>The engine process's memory of the latest snapshot; null before the first.</summary>
    public EngineProcessMemory? Process
    {
        get => _process;
        private set => Set(ref _process, value);
    }

    /// <summary>What the page holds, of the latest snapshot; null before the first.</summary>
    public PageContentCounts? Content
    {
        get => _content;
        private set => Set(ref _content, value);
    }

    /// <summary>The process figures as name and text: working set, private bytes, managed heap, allocated, GC counts and pause.</summary>
    public IReadOnlyList<MemoryFigure> ProcessFigures
    {
        get => _processFigures;
        private set => Set(ref _processFigures, value);
    }

    /// <summary>The page figures as name and text: documents, DOM nodes, event listeners, workers, images and canvases.</summary>
    public IReadOnlyList<MemoryFigure> PageFigures
    {
        get => _pageFigures;
        private set => Set(ref _pageFigures, value);
    }

    private protected override void Apply(PerformanceMetricsReported metrics)
    {
        var process = metrics.Process;
        var content = metrics.Content;
        Process = process;
        Content = content;
        ProcessFigures =
        [
            new("Working set", DevToolsText.Bytes(process.WorkingSetBytes)),
            new("Private bytes", DevToolsText.Bytes(process.PrivateBytes)),
            new("Managed heap", DevToolsText.Bytes(process.ManagedHeapBytes)),
            new("Allocated in total", DevToolsText.Bytes(process.TotalAllocatedBytes)),
            new("Garbage collections (gen 0 / 1 / 2)", DevToolsText.Count(process.Gen0Collections) + " / "
                + DevToolsText.Count(process.Gen1Collections) + " / " + DevToolsText.Count(process.Gen2Collections)),
            new("GC pause time", DevToolsText.Percent(process.GcPauseTimePercent)),
        ];
        PageFigures =
        [
            new("Documents", DevToolsText.Count(content.Documents)),
            new("DOM nodes", DevToolsText.Count(content.DomNodes)),
            new("Event listeners", DevToolsText.Count(content.EventListeners)),
            new("Workers", DevToolsText.Count(content.Workers)),
            new("Decoded images", DevToolsText.Count(content.DecodedImages) + " (" + DevToolsText.Bytes(content.DecodedImageBytes) + ")"),
            new("Canvas surfaces", DevToolsText.Count(content.Canvases) + " (" + DevToolsText.Bytes(content.CanvasBytes) + ")"),
        ];
    }
}

/// <summary>A row of the Memory tab: the figure's name and its value as text.</summary>
public sealed record MemoryFigure(string Name, string Value);
