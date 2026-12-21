using System.Collections.ObjectModel;

namespace ManagedWebEngine.Host.DevTools;

/// <summary>
/// The Performance tab's live figures: frames per second and the milliseconds per second of script, style, layout, paint and
/// raster, computed from the latest two snapshots; the latest frame's phase durations; the input latency per kind of input; and the page's long tasks, newest first
/// (at most <see cref="MaxLongTasks"/>, each once). Polls while <see cref="MetricsModel.IsActive"/> and the inspector is open.
/// </summary>
public sealed class PerformanceModel : MetricsModel
{
    /// <summary>How many long tasks the tab keeps.</summary>
    public const int MaxLongTasks = 100;

    private PerformanceCounters? _previous;
    private long _lastLongTaskId;
    private double _framesPerSecond;
    private double _scriptMsPerSecond;
    private double _styleMsPerSecond;
    private double _layoutMsPerSecond;
    private double _paintMsPerSecond;
    private double _rasterMsPerSecond;
    private FramePhaseTimings _lastFrame;
    private InputLatency[] _inputLatencies = [];

    internal PerformanceModel(DevToolsInspector inspector, TimeProvider time) : base(inspector, time)
    {
    }

    public double FramesPerSecond
    {
        get => _framesPerSecond;
        private set => Set(ref _framesPerSecond, value);
    }

    public double ScriptMsPerSecond
    {
        get => _scriptMsPerSecond;
        private set => Set(ref _scriptMsPerSecond, value);
    }

    public double StyleMsPerSecond
    {
        get => _styleMsPerSecond;
        private set => Set(ref _styleMsPerSecond, value);
    }

    public double LayoutMsPerSecond
    {
        get => _layoutMsPerSecond;
        private set => Set(ref _layoutMsPerSecond, value);
    }

    public double PaintMsPerSecond
    {
        get => _paintMsPerSecond;
        private set => Set(ref _paintMsPerSecond, value);
    }

    public double RasterMsPerSecond
    {
        get => _rasterMsPerSecond;
        private set => Set(ref _rasterMsPerSecond, value);
    }

    /// <summary>
    /// The input latency per kind of input (#1460): p50, p95 and maximum of the engine part (input to frame) and the host part
    /// (frame to drawn); empty until the page got numbered input.
    /// </summary>
    public IReadOnlyList<InputLatency> InputLatencies => _inputLatencies;

    /// <summary>The phase durations of the page's latest frame.</summary>
    public FramePhaseTimings LastFrame
    {
        get => _lastFrame;
        private set => Set(ref _lastFrame, value);
    }

    /// <summary>
    /// The latest snapshot's time on the engine's clock (<see cref="PerformanceCounters.TimestampMs"/>), the clock of the long
    /// tasks' <see cref="LongTask.StartMs"/>; 0 before the first snapshot. Set before the snapshot's long tasks are added.
    /// </summary>
    public long TimestampMs { get; private set; }

    /// <summary>The long tasks, newest first.</summary>
    public ObservableCollection<LongTask> LongTasks { get; } = [];

    /// <summary>Empties the long task list; tasks already seen do not come back.</summary>
    public void Clear() => LongTasks.Clear();

    private protected override void Apply(PerformanceMetricsReported metrics)
    {
        var counters = metrics.Counters;
        if (_previous is { } previous && counters.Frames < previous.Frames)
        {
            // A new engine process (the renderer was restarted): its counters and task ids start again.
            _previous = null;
            _lastLongTaskId = 0;
        }

        if (_previous is { } before && counters.TimestampMs > before.TimestampMs)
        {
            var perSecond = 1000d / (counters.TimestampMs - before.TimestampMs);
            FramesPerSecond = (counters.Frames - before.Frames) * perSecond;
            ScriptMsPerSecond = (counters.ScriptMs - before.ScriptMs) * perSecond;
            StyleMsPerSecond = (counters.StyleMs - before.StyleMs) * perSecond;
            LayoutMsPerSecond = (counters.LayoutMs - before.LayoutMs) * perSecond;
            PaintMsPerSecond = (counters.PaintMs - before.PaintMs) * perSecond;
            RasterMsPerSecond = (counters.RasterMs - before.RasterMs) * perSecond;
        }

        _previous = counters;
        TimestampMs = counters.TimestampMs;
        LastFrame = metrics.LastFrame;
        if (!metrics.InputLatencies.AsSpan().SequenceEqual(_inputLatencies))
        {
            Set(ref _inputLatencies, metrics.InputLatencies, nameof(InputLatencies));
        }
        foreach (var task in metrics.LongTasks)
        {
            if (task.Id <= _lastLongTaskId)
            {
                continue;
            }

            _lastLongTaskId = task.Id;
            LongTasks.Insert(0, task);
        }

        while (LongTasks.Count > MaxLongTasks)
        {
            LongTasks.RemoveAt(LongTasks.Count - 1);
        }
    }
}
