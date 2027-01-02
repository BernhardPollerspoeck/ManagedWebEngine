using System.Diagnostics;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// The cumulative performance counters of a page (<see cref="GetPerformanceMetrics"/>), over its whole lifetime: frames, style,
/// layout, paint, raster, script and task durations, the latest frame's phases, the last and the longest long tasks, the
/// restyled elements and the full style recalculations by cause (#1613). Engine thread only. Counting costs a few additions
/// per phase and style update and a Stopwatch timestamp pair per task; nothing is allocated except for a long task.
/// A task is the page's when it did measured work in it (script, parse, style, layout, paint) or got a host message.
/// </summary>
internal sealed class PagePerformance
{
    /// <summary>How long a task must take to count as a long task (50 ms, as the Long Tasks API).</summary>
    internal static readonly long LongTaskTicks = Stopwatch.Frequency / 20;

    /// <summary>How many long tasks are kept.</summary>
    internal const int MaxLongTasks = 50;

    /// <summary>How many of the longest tasks are kept (#1613), over the page's lifetime.</summary>
    internal const int MaxLongestTasks = 20;

    /// <summary>
    /// The causes of a full style recalculation, one bit each (<see cref="StyleRecalcReasons"/> without None). The DOM's
    /// <see cref="FullStyleCause"/> has the same bits, which a test of the two keeps.
    /// </summary>
    private static readonly int StyleCauses = Enum.GetValues<StyleRecalcReasons>().Length - 1;

    /// <summary>How many kinds of input the latency tells apart (<see cref="InputKind"/>).</summary>
    private static readonly int InputKinds = Enum.GetValues<InputKind>().Length;

    /// <summary>How many latency samples are kept per kind of input and part (engine, host).</summary>
    internal const int LatencySamples = 200;

    /// <summary>How many frames with input wait for the host's <see cref="FramePresented"/> at most (a host that never sends it).</summary>
    private const int MaxUnpresented = 64;

    private readonly Queue<LongTask> _longTasks = new();

    // The longest tasks (#1613): the shortest of them on top, so a longer one replaces it.
    private readonly PriorityQueue<LongTask, (float DurationMs, long Id)> _longestTasks = new();
    private long _restyledElements;
    private readonly long[] _fullStyleRecalcs = new long[StyleCauses];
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
    private long _taskStyleTicks;
    private long _taskLayoutTicks;
    private long _taskRestyled;
    private int _taskFullRecalcs;
    private StyleRecalcReasons _taskFullRecalcReasons;
    private long _taskPaintTicks;
    private long _taskRasterTicks;
    private long _taskParseTicks;
    private string? _taskScriptUrl;

    // The rest of the current task split further (#1648): the box tree (a part of layout), the work counted wherever it runs
    // (text shaping and fonts, image decoding, style sheet parsing), the engine thread's waits, and the part of that work that
    // ran inside a phase that counts its own time (a layout, a style update, a frame), so it is not taken off the rest twice.
    private long _taskBoxTreeTicks;
    private long _taskTextTicks;
    private long _taskImageTicks;
    private long _taskSheetParseTicks;
    private long _taskWaitTicks;
    private long _taskNestedTicks;

    /// <summary>The page got a host message in the current task.</summary>
    public void Touch() => _touched = true;

    /// <summary>Whether the page worked in the current task so far.</summary>
    public bool Touched => _touched;

    /// <summary>The script time of the current task so far (#1648), so work that runs scripts can count only its own part.</summary>
    public long TaskScriptTicks => _taskScriptTicks;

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
        _taskStyleTicks += ticks;
    }

    /// <summary>
    /// A style update of the style engine (#1613), in a layout pass or of its own: the elements it computed again and the causes
    /// if it styled the whole document again (the cause bits of the DOM's and the contract's enums are the same).
    /// </summary>
    public void AddStyleUpdate(StyleUpdateStats stats)
    {
        _restyledElements += stats.RestyledElements;
        _taskRestyled += stats.RestyledElements;
        if (stats.FullRecalc == FullStyleCause.None)
        {
            return;
        }

        _touched = true;
        var reasons = (StyleRecalcReasons)stats.FullRecalc;
        _taskFullRecalcs++;
        _taskFullRecalcReasons |= reasons;
        for (var cause = 0; cause < StyleCauses; cause++)
        {
            if (((int)reasons & (1 << cause)) != 0)
            {
                _fullStyleRecalcs[cause]++;
            }
        }
    }

    /// <summary>
    /// Text shaping or font work (#1648): matching, fallback, loading a web font, shaping a run. Engine thread; inside a phase
    /// that counts its own time it is a part of it (<see cref="AddNested"/>).
    /// </summary>
    public void AddText(long ticks) => _taskTextTicks += ticks;

    /// <summary>Decoding an image or rasterising an SVG image on the engine thread (#1648); in a phase as <see cref="AddText"/>.</summary>
    public void AddImageDecode(long ticks) => _taskImageTicks += ticks;

    /// <summary>Parsing a style sheet (#1648), page work of the task; in a style update as <see cref="AddText"/>.</summary>
    public void AddSheetParse(long ticks)
    {
        _touched = true;
        _taskSheetParseTicks += ticks;
    }

    /// <summary>The engine thread waited in the task for a module script (#1648), inside the script that imports it.</summary>
    public void AddWait(long ticks) => _taskWaitTicks += ticks;

    /// <summary>
    /// The work of the current task so far that counts wherever it runs (#1648): text and fonts, image decoding, style sheet
    /// parsing. A phase that counts its own time notes it before and after and passes the difference to <see cref="AddNested"/>.
    /// </summary>
    public long CountedWorkTicks => _taskTextTicks + _taskImageTicks + _taskSheetParseTicks;

    /// <summary>
    /// Counted work (<see cref="CountedWorkTicks"/>) that ran inside a phase with a time of its own (a layout, a style update, a
    /// frame, getComputedStyle's style update): it stays in its class, but the rest does not lose it twice (#1648).
    /// </summary>
    public void AddNested(long ticks) => _taskNestedTicks += ticks;

    /// <summary>
    /// A document's style and layout pass; <paramref name="laidOut"/> false when its layout was reused. <paramref name="boxTree"/>
    /// is the layout's box tree part (#1648).
    /// </summary>
    public void AddLayout(TimeSpan style, TimeSpan layout, bool laidOut, TimeSpan boxTree = default)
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
        _taskStyleTicks += styleTicks;
        _taskLayoutTicks += layoutTicks;
        _taskBoxTreeTicks += ToTicks(boxTree);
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
        _taskPaintTicks += paintTicks;
        _taskRasterTicks += rasterTicks;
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
        _taskScriptTicks = _taskStyleTicks = _taskLayoutTicks = _taskPaintTicks = _taskRasterTicks = _taskParseTicks = 0;
        _taskBoxTreeTicks = _taskTextTicks = _taskImageTicks = _taskSheetParseTicks = _taskWaitTicks = _taskNestedTicks = 0;
        _taskRestyled = 0;
        _taskFullRecalcs = 0;
        _taskFullRecalcReasons = StyleRecalcReasons.None;
        _taskScriptUrl = null;
    }

    /// <summary>The counters now.</summary>
    public PerformanceCounters Counters() => new(Whole(Stopwatch.GetTimestamp()), _frames, _compositedFrames, _styleRecalcs, Ms(_styleTicks),
        _layouts, Ms(_layoutTicks), Ms(_paintTicks), Ms(_rasterTicks), Ms(_scriptTicks), Ms(_taskTicks));

    public FramePhaseTimings LastFrame => _lastFrame;

    /// <summary>The kept long tasks, oldest first.</summary>
    public LongTask[] LongTasks() => [.. _longTasks];

    /// <summary>The longest tasks of the page's lifetime (#1613), longest first (of equally long ones the older first).</summary>
    public LongTask[] LongestTasks() =>
        [.. _longestTasks.UnorderedItems.Select(item => item.Element).OrderByDescending(task => task.DurationMs).ThenBy(task => task.Id)];

    /// <summary>The elements the style engine computed again over the page's lifetime (#1613).</summary>
    public long RestyledElements => _restyledElements;

    /// <summary>The full style recalculations per cause (#1613), only the causes that occurred, in the order of the causes.</summary>
    public FullStyleRecalcCount[] FullStyleRecalcs()
    {
        var counts = new List<FullStyleRecalcCount>();
        for (var cause = 0; cause < StyleCauses; cause++)
        {
            if (_fullStyleRecalcs[cause] > 0)
            {
                counts.Add(new FullStyleRecalcCount((StyleRecalcReasons)(1 << cause), _fullStyleRecalcs[cause]));
            }
        }

        return [.. counts];
    }

    private void AddLongTask(long start, long duration)
    {
        var styleLayoutTicks = _taskStyleTicks + _taskLayoutTicks;
        var paintTicks = _taskPaintTicks + _taskRasterTicks;
        // The counted work outside the phases has a class of its own (#1648); what no counter holds is the rest.
        var ownCountedWork = Math.Max(0, CountedWorkTicks - _taskNestedTicks);
        var other = duration - _taskScriptTicks - styleLayoutTicks - paintTicks - _taskParseTicks;
        var rest = Math.Max(0, other - ownCountedWork);
        var (kind, most) = (LongTaskKind.Script, _taskScriptTicks);
        if (styleLayoutTicks > most)
        {
            (kind, most) = (LongTaskKind.StyleLayout, styleLayoutTicks);
        }

        if (paintTicks > most)
        {
            (kind, most) = (LongTaskKind.Paint, paintTicks);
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

        var task = new LongTask(++_lastLongTaskId, Whole(start), Ms(duration), kind, _taskScriptUrl ?? "")
        {
            ScriptMs = Ms(_taskScriptTicks),
            StyleMs = Ms(_taskStyleTicks),
            LayoutMs = Ms(_taskLayoutTicks),
            RestyledElements = _taskRestyled,
            FullStyleRecalcs = _taskFullRecalcs,
            FullStyleRecalcReasons = _taskFullRecalcReasons,
            ParseMs = Ms(_taskParseTicks + _taskSheetParseTicks),
            PaintMs = Ms(_taskPaintTicks),
            RasterMs = Ms(_taskRasterTicks),
            BoxTreeMs = Ms(_taskBoxTreeTicks),
            TextMs = Ms(_taskTextTicks),
            ImageDecodeMs = Ms(_taskImageTicks),
            WaitMs = Ms(_taskWaitTicks),
            OtherMs = Ms(rest),
        };
        _longTasks.Enqueue(task);

        // The shortest kept one on top; of equally long ones the newer goes first, so the older stays.
        var priority = (task.DurationMs, -task.Id);
        if (_longestTasks.Count < MaxLongestTasks)
        {
            _longestTasks.Enqueue(task, priority);
        }
        else if (_longestTasks.TryPeek(out _, out var shortest) && priority.CompareTo(shortest) > 0)
        {
            _longestTasks.DequeueEnqueue(task, priority);
        }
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
