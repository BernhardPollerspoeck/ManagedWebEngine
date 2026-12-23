using System.Diagnostics;
using System.Globalization;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Benchmarks.Speedometer;

/// <summary>
/// The step log of a workload in ManagedWebEngine (#1476): a tab-separated file, one line per event, written as it
/// happens (so a killed run keeps it). Columns: the seconds since the engine started, the event and the Speedometer step
/// the page was in (its latest mark), then for "metrics" the page's cumulative counters (script, style, layout, paint,
/// raster and task ms, style recalcs, layouts, frames), the garbage collections and the managed heap; the detail column
/// names a new long task, a finished step part, a console error (a script stopped by a limit among them) or the result.
/// </summary>
internal sealed class StepLog : IAsyncDisposable
{
    internal const string Header =
        "seconds\tevent\tstep\tscriptMs\tstyleMs\tlayoutMs\tpaintMs\trasterMs\ttaskMs\tstyleRecalcs\tlayouts\tframes\tgen0\tgen1\tgen2\tgcPausePercent\theapMB\tdetail";

    private readonly StreamWriter _writer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly HashSet<string> _measures = [];
    private string _step = "";
    private long _lastLongTask = -1;

    public StepLog(string file, Script.ScriptLimits? limits)
    {
        _writer = new StreamWriter(file) { AutoFlush = true };
        _writer.WriteLine(Header);
        var timeout = (limits ?? Script.ScriptLimits.Default).Timeout;
        Event("start", "script time limit: " + (timeout is { } t ? t.TotalSeconds.ToString(CultureInfo.InvariantCulture) + " s" : "off"));
    }

    /// <summary>A line of an event without counters.</summary>
    public void Event(string name, string detail) =>
        _writer.WriteLine($"{Seconds()}\t{name}\t{_step}{new string('\t', 15)}{Clean(detail)}");

    public void Console(string text, string source, int line) => Event("console", $"{text} ({source}:{line})");

    /// <summary>The step marks and finished step parts of <see cref="Workloads.StepsScript"/>: a line per new step part.</summary>
    public void Steps(string stepsJson)
    {
        _step = Workloads.LastStepMark(stepsJson) ?? _step;
        foreach (var (name, ms) in Workloads.ParseStepMeasures(stepsJson))
        {
            if (_measures.Add(name))
            {
                Event("step", $"{name} {ms.ToString("0.0", CultureInfo.InvariantCulture)} ms");
            }
        }
    }

    /// <summary>A line of the page's counters, and one per long task that is new since the snapshot before.</summary>
    public void Metrics(PerformanceMetricsReported metrics)
    {
        var c = metrics.Counters;
        var m = metrics.Process;
        _writer.WriteLine(string.Join('\t',
            Seconds(), "metrics", _step, F(c.ScriptMs), F(c.StyleMs), F(c.LayoutMs), F(c.PaintMs), F(c.RasterMs), F(c.TaskMs),
            c.StyleRecalcs, c.Layouts, c.Frames, m.Gen0Collections, m.Gen1Collections, m.Gen2Collections, F(m.GcPauseTimePercent),
            (m.ManagedHeapBytes / (1024.0 * 1024)).ToString("0", CultureInfo.InvariantCulture), ""));
        foreach (var task in metrics.LongTasks.Where(task => task.Id > _lastLongTask))
        {
            Event("longtask", $"{F(task.DurationMs)} ms {task.Kind} at {task.StartMs} ms {task.Source}");
            _lastLongTask = task.Id;
        }
    }

    public ValueTask DisposeAsync() => _writer.DisposeAsync();

    private string Seconds() => _clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);

    private static string F(float value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    private static string Clean(string text) => text.ReplaceLineEndings(" ").Replace('\t', ' ');
}
