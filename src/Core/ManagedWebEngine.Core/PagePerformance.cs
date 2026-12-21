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

    /// <summary>How many kinds of input the latency tells apart (<see cref="InputKind"/>).</summary>
    private static readonly int InputKinds = Enum.GetValues<InputKind>().Length;

    /// <summary>How many latency samples are kept per kind of input and part (engine, host).</summary>
    internal const int LatencySamples = 200;

    /// <summary>How many frames with input wait for the host's <see cref="FramePresented"/> at most (a host that never sends it).</summary>
    private const int MaxUnpresented = 64;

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

    // The input latency (#1460): per kind of input the arrival of the oldest input no frame showed yet (0: none), the frames
    // with input the host has not drawn yet (the last input's sequence, the kinds as bits), and the last samples per kind.
    private readonly long[] _inputSince = new long[InputKinds];
    private readonly Queue<(long Sequence, int Kinds)> _unpresented = new();
    private readonly LatencyWindow[] _engineLatency = [.. Enumerable.Range(0, InputKinds).Select(_ => new LatencyWindow())];
    private readonly LatencyWindow[] _hostLatency = [.. Enumerable.Range(0, InputKinds).Select(_ => new LatencyWindow())];
    private long _inputSequence;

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

    /// <summary>The input with the highest <see cref="KeyInput.Sequence"/> the page processed so far (#1460), 0 before the first.</summary>
    public long InputSequence => _inputSequence;

    /// <summary>
    /// A numbered input of the page reached the engine at <paramref name="receivedTicks"/> (Stopwatch): the oldest one of its kind
    /// since the last frame is the one the next frame's latency counts.
    /// </summary>
    public void Input(InputKind kind, long sequence, long receivedTicks)
    {
        if (sequence <= 0)
        {
            return;
        }

        _inputSequence = Math.Max(_inputSequence, sequence);
        if (_inputSince[(int)kind] == 0)
        {
            _inputSince[(int)kind] = receivedTicks;
        }
    }

    /// <summary>Whether an input waits for the frame that shows it.</summary>
    public bool HasPendingInput => _inputSince.AsSpan().ContainsAnyExcept(0);

    /// <summary>The rendering update found nothing to show: the inputs since the last frame changed nothing and get no sample.</summary>
    public void DropInputs() => Array.Clear(_inputSince);

    /// <summary>
    /// A frame goes out at <paramref name="readyTicks"/>: per kind the engine latency of its oldest new input. Returns when the
    /// oldest of them arrived (0 if the frame shows no new input); the frame then waits for the host's <see cref="Presented"/>.
    /// </summary>
    public long FrameInputs(long readyTicks)
    {
        long oldest = 0;
        var kinds = 0;
        for (var kind = 0; kind < _inputSince.Length; kind++)
        {
            var since = _inputSince[kind];
            if (since == 0)
            {
                continue;
            }

            _engineLatency[kind].Add(Ms(readyTicks - since));
            kinds |= 1 << kind;
            oldest = oldest == 0 ? since : Math.Min(oldest, since);
            _inputSince[kind] = 0;
        }

        if (kinds != 0)
        {
            if (_unpresented.Count == MaxUnpresented)
            {
                _unpresented.Dequeue();
            }

            _unpresented.Enqueue((_inputSequence, kinds));
        }

        return oldest;
    }

    /// <summary>
    /// The host drew a frame that shows the inputs up to <paramref name="inputSequence"/>, <paramref name="hostMs"/> after it got
    /// the first frame with them: the host latency of every kind those frames showed (a frame the host skipped is shown by this one).
    /// </summary>
    public void Presented(long inputSequence, float hostMs)
    {
        var kinds = 0;
        while (_unpresented.TryPeek(out var frame) && frame.Sequence <= inputSequence)
        {
            kinds |= frame.Kinds;
            _unpresented.Dequeue();
        }

        for (var kind = 0; kind < _hostLatency.Length; kind++)
        {
            if ((kinds & (1 << kind)) != 0)
            {
                _hostLatency[kind].Add(hostMs);
            }
        }
    }

    /// <summary>The input latency per kind, of the kinds with samples.</summary>
    public InputLatency[] InputLatencies()
    {
        var latencies = new List<InputLatency>(_engineLatency.Length);
        for (var kind = 0; kind < _engineLatency.Length; kind++)
        {
            if (_engineLatency[kind].Count > 0 || _hostLatency[kind].Count > 0)
            {
                latencies.Add(new InputLatency((InputKind)kind, _engineLatency[kind].Stats(), _hostLatency[kind].Stats()));
            }
        }

        return [.. latencies];
    }

    /// <summary>Microseconds on the Stopwatch clock, the clock of <see cref="FrameReady.InputReceivedUs"/>.</summary>
    internal static long Microseconds(long ticks) => (long)(ticks * 1_000_000d / Stopwatch.Frequency);

    private static long ToTicks(TimeSpan time) => time.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond;

    private static float Ms(long ticks) => (float)(ticks * 1000d / Stopwatch.Frequency);

    // A timestamp in whole milliseconds.
    private static long Whole(long ticks) => (long)(ticks * 1000d / Stopwatch.Frequency);

    /// <summary>The last <see cref="LatencySamples"/> samples of a latency in milliseconds, in a ring.</summary>
    private sealed class LatencyWindow
    {
        private readonly float[] _samples = new float[LatencySamples];
        private int _next;

        public int Count { get; private set; }

        public void Add(float ms)
        {
            _samples[_next] = ms;
            _next = (_next + 1) % _samples.Length;
            Count = Math.Min(Count + 1, _samples.Length);
        }

        /// <summary>Median, 95th percentile (nearest rank) and maximum of the kept samples.</summary>
        public LatencyStats Stats()
        {
            if (Count == 0)
            {
                return default;
            }

            var sorted = _samples.AsSpan(0, Count).ToArray();
            Array.Sort(sorted);
            return new LatencyStats(Count, Rank(sorted, 0.5), Rank(sorted, 0.95), sorted[^1]);
        }

        private static float Rank(float[] sorted, double percentile) => sorted[Math.Max(0, (int)Math.Ceiling(percentile * sorted.Length) - 1)];
    }
}
