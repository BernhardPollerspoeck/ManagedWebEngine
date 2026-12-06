using System.Diagnostics;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// The cumulative performance counters of a page (<see cref="GetPerformanceMetrics"/>), over its whole lifetime: frames, style,
/// layout, paint, raster, script and task durations, the latest frame's phases and the last long tasks. Engine thread only.
/// Counting costs a few additions per phase and a Stopwatch timestamp pair per task; nothing is allocated except for a long task.
/// A task is the page's when it did measured work in it (script, parse, style, layout, paint) or got a host message.
/// </summary>
internal sealed class PagePerformance
{
    /// <summary>How long a task must take to count as a long task (50 ms, as the Long Tasks API).</summary>
    internal static readonly long LongTaskTicks = Stopwatch.Frequency / 20;

    /// <summary>How many long tasks are kept.</summary>
    internal const int MaxLongTasks = 50;

    private readonly Queue<LongTask> _longTasks = new();
    private long _frames;
    private long _compositedFrames;
    private long _styleRecalcs;
    private long _styleTicks;
    private long _layouts;
    private long _layoutTicks;
    private long _paintTicks;
    private long _rasterTicks;
    private long _scriptTicks;
    private long _taskTicks;
    private long _lastLongTaskId;
    private FramePhaseTimings _lastFrame;

    // The style and layout since the last frame, the current frame's share of them.
    private long _frameStyleTicks;
    private long _frameLayoutTicks;

    // The current task: whether the page worked in it, and its work by kind.
    private bool _touched;
    private long _taskScriptTicks;
    private long _taskStyleLayoutTicks;
    private long _taskPaintTicks;
    private long _taskParseTicks;
    private string? _taskScriptUrl;

    /// <summary>The page got a host message in the current task.</summary>
    public void Touch() => _touched = true;

    /// <summary>Whether the page worked in the current task so far.</summary>
    public bool Touched => _touched;

    public void AddScript(long ticks, string? scriptUrl)
    {
        _touched = true;
        _scriptTicks += ticks;
        _taskScriptTicks += ticks;
        if (scriptUrl is not null)
        {
            _taskScriptUrl = scriptUrl;
        }
    }

    public void AddParse(TimeSpan time)
    {
        _touched = true;
        _taskParseTicks += ToTicks(time);
    }

    /// <summary>A style recalc of its own (not part of a layout pass).</summary>
    public void AddStyle(TimeSpan time)
    {
        var ticks = ToTicks(time);
        _touched = true;
        _styleRecalcs++;
        _styleTicks += ticks;
        _frameStyleTicks += ticks;
        _taskStyleLayoutTicks += ticks;
    }

    /// <summary>A document's style and layout pass; <paramref name="laidOut"/> false when its layout was reused.</summary>
    public void AddLayout(TimeSpan style, TimeSpan layout, bool laidOut)
    {
        if (!laidOut)
        {
            return;
        }

        var styleTicks = ToTicks(style);
        var layoutTicks = ToTicks(layout);
        _touched = true;
        _styleRecalcs++;
        _layouts++;
        _styleTicks += styleTicks;
        _layoutTicks += layoutTicks;
        _frameStyleTicks += styleTicks;
        _frameLayoutTicks += layoutTicks;
        _taskStyleLayoutTicks += styleTicks + layoutTicks;
    }

    /// <summary>A frame went to the host: its paint and raster durations, and whether it was composited without the paint phase.</summary>
    public void AddFrame(TimeSpan paint, TimeSpan raster, bool composited)
    {
        var paintTicks = ToTicks(paint);
        var rasterTicks = ToTicks(raster);
        _touched = true;
        _frames++;
        _compositedFrames += composited ? 1 : 0;
        _paintTicks += paintTicks;
        _rasterTicks += rasterTicks;
        _taskPaintTicks += paintTicks + rasterTicks;
        _lastFrame = new FramePhaseTimings(Ms(_frameStyleTicks), Ms(_frameLayoutTicks), Ms(paintTicks), Ms(rasterTicks));
        _frameStyleTicks = _frameLayoutTicks = 0;
    }

    /// <summary>
    /// The end of an engine-thread task: if the page worked in it, its duration counts (the task's own part from
    /// <paramref name="start"/> to <paramref name="callbackEnd"/> if the page worked there, plus the page's own rendering update),
    /// and a long one is noted.
    /// </summary>
    public void EndTask(long start, long callbackEnd, long renderTicks, bool touchedInCallback)
    {
        if (!_touched)
        {
            return;
        }

        var duration = (touchedInCallback ? callbackEnd - start : 0) + renderTicks;
        _taskTicks += duration;
        if (duration > LongTaskTicks)
        {
            AddLongTask(touchedInCallback ? start : callbackEnd, duration);
        }

        _touched = false;
        _taskScriptTicks = _taskStyleLayoutTicks = _taskPaintTicks = _taskParseTicks = 0;
        _taskScriptUrl = null;
    }

    /// <summary>The counters now.</summary>
    public PerformanceCounters Counters() => new(Whole(Stopwatch.GetTimestamp()), _frames, _compositedFrames, _styleRecalcs, Ms(_styleTicks),
        _layouts, Ms(_layoutTicks), Ms(_paintTicks), Ms(_rasterTicks), Ms(_scriptTicks), Ms(_taskTicks));

    public FramePhaseTimings LastFrame => _lastFrame;

    /// <summary>The kept long tasks, oldest first.</summary>
    public LongTask[] LongTasks() => [.. _longTasks];

    private void AddLongTask(long start, long duration)
    {
        var other = duration - _taskScriptTicks - _taskStyleLayoutTicks - _taskPaintTicks - _taskParseTicks;
        var (kind, most) = (LongTaskKind.Script, _taskScriptTicks);
        if (_taskStyleLayoutTicks > most)
        {
            (kind, most) = (LongTaskKind.StyleLayout, _taskStyleLayoutTicks);
        }

        if (_taskPaintTicks > most)
        {
            (kind, most) = (LongTaskKind.Paint, _taskPaintTicks);
        }

        if (_taskParseTicks > most)
        {
            (kind, most) = (LongTaskKind.Parse, _taskParseTicks);
        }

        if (other > most)
        {
            kind = LongTaskKind.Other;
        }

        if (_longTasks.Count == MaxLongTasks)
        {
            _longTasks.Dequeue();
        }

        _longTasks.Enqueue(new LongTask(++_lastLongTaskId, Whole(start), Ms(duration), kind, _taskScriptUrl ?? ""));
    }

    private static long ToTicks(TimeSpan time) => time.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond;

    private static float Ms(long ticks) => (float)(ticks * 1000d / Stopwatch.Frequency);

    // A timestamp in whole milliseconds.
    private static long Whole(long ticks) => (long)(ticks * 1000d / Stopwatch.Frequency);
}
