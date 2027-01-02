namespace ManagedWebEngine.Host;

// The performance and memory figures of a page (F12 Performance and Memory tabs): one snapshot on request. Every count and
// duration is cumulative over the page's lifetime (a navigation does not reset them), so a consumer computes rates from two
// snapshots; the timestamp is monotonic, of the engine's process.

// Host to engine

/// <summary>Asks for a snapshot of the page's performance and memory figures; the answer is <see cref="PerformanceMetricsReported"/> with the same RequestId.</summary>
public sealed record GetPerformanceMetrics(PageId Page, long RequestId) : HostMessage(Page);

// Engine to host

/// <summary>
/// The answer to <see cref="GetPerformanceMetrics"/>: the cumulative counters, the latest frame's phase durations, the latest
/// long tasks (oldest first), the page's content and the engine process's memory.
/// </summary>
public sealed record PerformanceMetricsReported(PageId Page, long RequestId, PerformanceCounters Counters, FramePhaseTimings LastFrame,
    LongTask[] LongTasks, PageContentCounts Content, EngineProcessMemory Process) : EngineMessage(Page)
{
    /// <summary>The input latency per kind of input (#1460), only the kinds with numbered inputs so far, in the order of the kinds.</summary>
    public InputLatency[] InputLatencies { get; init; } = [];

    /// <summary>
    /// The longest tasks of the page's lifetime (#1613), at most the engine's limit of them (20), longest first; unlike
    /// <see cref="LongTasks"/>, which keeps the latest, a long task stays here until longer ones push it out.
    /// </summary>
    public LongTask[] LongestTasks { get; init; } = [];

    /// <summary>The elements the style engine computed again over the page's lifetime (#1613), in every style update.</summary>
    public long RestyledElements { get; init; }

    /// <summary>
    /// The full style recalculations of the page's lifetime (#1613) per reason, only the reasons that occurred, in the order of
    /// the reasons. A recalculation with several reasons counts once for each.
    /// </summary>
    public FullStyleRecalcCount[] FullStyleRecalcs { get; init; } = [];

    public bool Equals(PerformanceMetricsReported? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Counters == other.Counters && LastFrame == other.LastFrame
        && LongTasks.AsSpan().SequenceEqual(other.LongTasks) && Content == other.Content && Process == other.Process
        && InputLatencies.AsSpan().SequenceEqual(other.InputLatencies) && LongestTasks.AsSpan().SequenceEqual(other.LongestTasks)
        && RestyledElements == other.RestyledElements && FullStyleRecalcs.AsSpan().SequenceEqual(other.FullStyleRecalcs);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Counters, LongTasks.Length);
}

/// <summary>
/// The phase timings of the page's current navigation (#1487), sent right before each of its frames by an engine in another
/// process that was asked for them (the renderer program's <c>--timings</c>, as the headless host's <c>--timings</c> passes it):
/// HTML parse, style, layout, paint phase and raster summed over every rendering update since the navigation started, the
/// wall time from its start to the end of the frame, in milliseconds, and the frames composited without the paint phase. In
/// process the host gets them as a callback of the engine (<c>EngineServices.Timings</c>) instead.
/// </summary>
public sealed record NavigationTimingsReported(PageId Page, float ParseMs, float StyleMs, float LayoutMs, float PaintMs, float RasterMs,
    float TotalMs, int CompositedFrames) : EngineMessage(Page);

/// <summary>
/// The cumulative counters of a page. TimestampMs: a monotonic time in milliseconds (the engine process's clock), when the
/// snapshot was taken. Frames: frames delivered to the host; CompositedFrames: those composited from the last display list
/// without the paint phase. Style recalcs and layouts with their durations; paint (display list) and raster durations;
/// ScriptMs: the page's scripts, callbacks (timers, event listeners, animation frames) and microtasks; TaskMs: the engine-thread
/// tasks the page worked in (its scripts, parsing, host messages, its rendering update). Durations in milliseconds.
/// </summary>
public readonly record struct PerformanceCounters(long TimestampMs, long Frames, long CompositedFrames, long StyleRecalcs, float StyleMs,
    long Layouts, float LayoutMs, float PaintMs, float RasterMs, float ScriptMs, float TaskMs);

/// <summary>The phase durations of the page's latest frame in milliseconds (style and layout since the frame before, also forced ones).</summary>
public readonly record struct FramePhaseTimings(float StyleMs, float LayoutMs, float PaintMs, float RasterMs);

/// <summary>
/// A task of the page that took longer than 50 ms: Id increases per page, StartMs on the clock of
/// <see cref="PerformanceCounters.TimestampMs"/>, the kind of work that took most of it and the URL of the script that ran in it
/// (empty if none or unknown). Where its time went (#1613): script, style and layout apart, in milliseconds, the elements the
/// style engine computed again in it, and its full style recalculations with their reasons.
/// </summary>
public readonly record struct LongTask(long Id, long StartMs, float DurationMs, LongTaskKind Kind, string Source)
{
    /// <summary>The page's scripts, callbacks and microtasks in the task, and creating a document's realm (#1648), in milliseconds.</summary>
    public float ScriptMs { get; init; }

    /// <summary>The style updates in the task (forced ones included), in milliseconds.</summary>
    public float StyleMs { get; init; }

    /// <summary>The layouts in the task (forced ones included), in milliseconds.</summary>
    public float LayoutMs { get; init; }

    /// <summary>How many elements the style updates of the task computed again (an element styled twice counts twice).</summary>
    public long RestyledElements { get; init; }

    /// <summary>How many of the task's style updates were full recalculations (the whole document styled again).</summary>
    public int FullStyleRecalcs { get; init; }

    /// <summary>The reasons of the task's full style recalculations, all of them together; None without one.</summary>
    public StyleRecalcReasons FullStyleRecalcReasons { get; init; }

    /// <summary>
    /// Parsing the task's documents (HTML) and style sheets, in milliseconds (#1648); a sheet parsed in a style update is a part
    /// of <see cref="StyleMs"/> too.
    /// </summary>
    public float ParseMs { get; init; }

    /// <summary>The paint phase (display lists) of the task's frames, in milliseconds (#1648).</summary>
    public float PaintMs { get; init; }

    /// <summary>The raster of the task's frames (display list to pixels), in milliseconds (#1648).</summary>
    public float RasterMs { get; init; }

    /// <summary>Building the box tree, a part of <see cref="LayoutMs"/>, in milliseconds (#1648).</summary>
    public float BoxTreeMs { get; init; }

    /// <summary>
    /// Text shaping and fonts (matching, fallback, loading web fonts), in milliseconds (#1648), wherever they ran: in layout
    /// and the box tree (then a part of <see cref="LayoutMs"/>), in paint or on their own. A canvas's text is script time.
    /// </summary>
    public float TextMs { get; init; }

    /// <summary>
    /// Decoding images and rasterising SVG images on the engine thread, in milliseconds (#1648), in paint and raster or on their
    /// own; an image a canvas draws is script time.
    /// </summary>
    public float ImageDecodeMs { get; init; }

    /// <summary>
    /// How long the engine thread waited in the task for a module script a script imports (#1648), a part of
    /// <see cref="ScriptMs"/>, in milliseconds.
    /// </summary>
    public float WaitMs { get; init; }

    /// <summary>
    /// What no counter holds (#1648): the task's duration without script, style, layout, parse, paint, raster and the text,
    /// image and style sheet work outside them, in milliseconds; at least 0.
    /// </summary>
    public float OtherMs { get; init; }
}

/// <summary>What took most of a long task.</summary>
public enum LongTaskKind : byte { Script, StyleLayout, Paint, Parse, Other }

/// <summary>
/// Why the style engine styled the whole document again (#1613): the document's first style; its style sheets changed (a sheet
/// inserted, removed or changed through CSSOM); the viewport, device pixel ratio or media type changed; nodes were inserted or
/// removed directly under the document, its root element or the body; an attribute of the document's root element or the
/// body changed that its subtree depends on; something else marked the whole document (an element state, a custom element
/// state, a shadow root, the top layer, the style attribute policy).
/// </summary>
[Flags]
public enum StyleRecalcReasons : byte
{
    None = 0,
    Initial = 1,
    StyleSheets = 2,
    Viewport = 4,
    Insertion = 8,
    Attribute = 16,
    Other = 32,
}

/// <summary>How often the page's style was recalculated in full for one reason (#1613).</summary>
public readonly record struct FullStyleRecalcCount(StyleRecalcReasons Reason, long Count);

/// <summary>
/// What the page holds: its documents (top-level and frames in this process), DOM nodes (shadow trees included), event
/// listeners (on nodes and windows), dedicated workers, decoded images and canvas surfaces with their pixel bytes. A figure
/// the engine cannot have cheaply is null.
/// </summary>
public readonly record struct PageContentCounts(int Documents, int DomNodes, int EventListeners, int Workers, int DecodedImages,
    long? DecodedImageBytes, int Canvases, long? CanvasBytes);

/// <summary>
/// The memory of the engine's process (the host's in process, the renderer's out of process) in bytes: working set, private
/// bytes, the managed heap's size, all bytes allocated so far, the garbage collections of generations 0, 1 and 2 and the share of
/// the process's time spent paused by garbage collections, in percent (GCMemoryInfo.PauseTimePercentage).
/// </summary>
public readonly record struct EngineProcessMemory(long WorkingSetBytes, long PrivateBytes, long ManagedHeapBytes, long TotalAllocatedBytes,
    int Gen0Collections, int Gen1Collections, int Gen2Collections, float GcPauseTimePercent);

/// <summary>
/// The latency from an input to the frame that shows it (#1460), of the last <see cref="LatencyStats"/> window of one kind of
/// input: Engine from the input's arrival at the engine to its frame's <see cref="FrameReady"/>, Host from that frame's arrival
/// at the host to its drawing (<see cref="FramePresented"/>). An input that changes nothing on screen has no frame and no
/// sample; of several inputs shown by the same frame the oldest counts.
/// </summary>
public readonly record struct InputLatency(InputKind Kind, LatencyStats Engine, LatencyStats Host);

/// <summary>The kinds of input of <see cref="InputLatency"/>: keys and committed text, the mouse wheel, pointer moves and buttons.</summary>
public enum InputKind : byte { Key, Wheel, Pointer }

/// <summary>Samples of a latency in milliseconds: how many (of the last ones kept), median, 95th percentile and maximum.</summary>
public readonly record struct LatencyStats(int Count, float P50Ms, float P95Ms, float MaxMs);
