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
    public bool Equals(PerformanceMetricsReported? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Counters == other.Counters && LastFrame == other.LastFrame
        && LongTasks.AsSpan().SequenceEqual(other.LongTasks) && Content == other.Content && Process == other.Process;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Counters, LongTasks.Length);
}

/// <summary>
/// The cumulative counters of a page. TimestampMs: a monotonic time in milliseconds (the engine process's clock), when the
/// snapshot was taken. Frames: frames delivered to the host; CompositedFrames: those composited from the last display list
/// without the paint phase. Style recalcs and layouts with their durations; paint (display list) and raster durations;
/// ScriptMs: the page's scripts, callbacks (timers, event listeners, animation frames) and microtasks; TaskMs: the engine-thread
/// tasks the page worked in (its scripts, parsing, host messages, its rendering update). Durations in milliseconds.
/// </summary>
public readonly record struct PerformanceCounters(double TimestampMs, long Frames, long CompositedFrames, long StyleRecalcs, double StyleMs,
    long Layouts, double LayoutMs, double PaintMs, double RasterMs, double ScriptMs, double TaskMs);

/// <summary>The phase durations of the page's latest frame in milliseconds (style and layout since the frame before, also forced ones).</summary>
public readonly record struct FramePhaseTimings(double StyleMs, double LayoutMs, double PaintMs, double RasterMs);

/// <summary>
/// A task of the page that took longer than 50 ms: Id increases per page, StartMs on the clock of
/// <see cref="PerformanceCounters.TimestampMs"/>, the kind of work that took most of it and the URL of the script that ran in it
/// (empty if none or unknown).
/// </summary>
public readonly record struct LongTask(long Id, double StartMs, double DurationMs, LongTaskKind Kind, string Source);

/// <summary>What took most of a long task.</summary>
public enum LongTaskKind : byte { Script, StyleLayout, Paint, Parse, Other }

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
    int Gen0Collections, int Gen1Collections, int Gen2Collections, double GcPauseTimePercent);
