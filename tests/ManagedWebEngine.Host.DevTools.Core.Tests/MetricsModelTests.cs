using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.DevTools.Tests;

/// <summary>
/// The Performance and Memory tabs' models (#1326) on a manual clock: they poll only while active and open, one request at a
/// time, compute rates from two snapshots, keep long tasks once and capped, and clear.
/// </summary>
public sealed class MetricsModelTests : IAsyncDisposable
{
    private static readonly PageId Page = new(1);

    private readonly ScriptedEngineConnection _engine = new();
    private readonly ManualTime _time = new();
    private readonly DevToolsInspector _inspector;

    public MetricsModelTests()
    {
        // The ticks run on the test's thread: without a synchronization context the model polls on the timer's call.
        SynchronizationContext.SetSynchronizationContext(null);
        _inspector = new DevToolsInspector(message => _ = _engine.SendAsync(message).AsTask(), _time) { Page = Page };
    }

    private List<GetPerformanceMetrics> Requests => [.. _engine.Sent.OfType<GetPerformanceMetrics>()];

    public ValueTask DisposeAsync() => _engine.DisposeAsync();

    [Fact]
    public void A_tab_polls_once_a_second_only_while_active_and_open_with_one_request_outstanding()
    {
        _inspector.Performance.IsActive = true;
        _time.Advance(TimeSpan.FromSeconds(3));
        Assert.Empty(Requests);

        _inspector.IsOpen = true;
        var first = Assert.Single(Requests);

        // No answer yet: the next ticks do not ask again.
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Single(Requests);

        _inspector.HandleMessage(Metrics(first.RequestId, 1000, frames: 0));
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, Requests.Count);
        _inspector.HandleMessage(Metrics(Requests[^1].RequestId, 2000, frames: 60));

        _inspector.Performance.IsActive = false;
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(2, Requests.Count);

        _inspector.Memory.IsActive = true;
        Assert.Equal(3, Requests.Count);
        _inspector.IsOpen = false;
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(3, Requests.Count);
    }

    [Fact]
    public void A_crash_gives_the_outstanding_request_up_and_the_restarted_renderer_starts_the_rates_again()
    {
        _inspector.IsOpen = true;
        _inspector.Performance.IsActive = true;
        _inspector.HandleMessage(Metrics(Requests[^1].RequestId, 5000, frames: 300, tasks: [Task(1), Task(2)]));
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, Requests.Count);

        // The renderer dies with the request: no answer will come for it.
        _inspector.HandleMessage(new PageCrashed(Page, PageCrashReason.Exited, "The renderer died."));
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(3, Requests.Count);

        // While it is down the manager answers with a fault without a request id; the next tick asks again.
        _inspector.HandleMessage(new EngineFault(Page, "The page crashed."));
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(4, Requests.Count);

        // After the reload the new renderer's counters and task ids start from the beginning.
        _inspector.HandleMessage(Metrics(Requests[^1].RequestId, 9000, frames: 5, tasks: [Task(1)]));
        _time.Advance(TimeSpan.FromSeconds(1));
        _inspector.HandleMessage(Metrics(Requests[^1].RequestId, 10000, frames: 35, tasks: [Task(1), Task(2)]));
        Assert.Equal(30, _inspector.Performance.FramesPerSecond, 3);
        Assert.Equal([2L, 1L, 2L, 1L], _inspector.Performance.LongTasks.Select(t => t.Id));
    }

    [Fact]
    public void Performance_computes_rates_from_two_snapshots_and_keeps_long_tasks_once_newest_first()
    {
        _inspector.IsOpen = true;
        _inspector.Performance.IsActive = true;
        _inspector.HandleMessage(Metrics(Requests[^1].RequestId, 1000, frames: 10, scriptMs: 100, tasks: [Task(1), Task(2)]));
        Assert.Equal(0, _inspector.Performance.FramesPerSecond);
        Assert.Equal([2L, 1L], _inspector.Performance.LongTasks.Select(t => t.Id));

        _time.Advance(TimeSpan.FromSeconds(1));
        _inspector.HandleMessage(Metrics(Requests[^1].RequestId, 1500, frames: 40, scriptMs: 150, tasks: [Task(1), Task(2), Task(3)]));

        var model = _inspector.Performance;
        Assert.Equal(60, model.FramesPerSecond, 3);
        Assert.Equal(100, model.ScriptMsPerSecond, 3);
        Assert.Equal(20, model.LayoutMsPerSecond, 3);
        Assert.Equal(new FramePhaseTimings(1, 2, 3, 4), model.LastFrame);
        Assert.Equal(1500, model.TimestampMs);
        Assert.Equal([3L, 2L, 1L], model.LongTasks.Select(t => t.Id));

        // An answer to another request changes nothing.
        _inspector.HandleMessage(Metrics(999, 9000, frames: 0, tasks: [Task(4)]));
        Assert.Equal(3, model.LongTasks.Count);

        model.Clear();
        Assert.Empty(model.LongTasks);
        _time.Advance(TimeSpan.FromSeconds(1));
        _inspector.HandleMessage(Metrics(Requests[^1].RequestId, 2500, frames: 100, tasks: [.. Enumerable.Range(3, 120).Select(id => Task(id))]));
        Assert.Equal(PerformanceModel.MaxLongTasks, model.LongTasks.Count);
        Assert.Equal(122, model.LongTasks[0].Id);
        Assert.Equal(23, model.LongTasks[^1].Id);
    }

    [Fact]
    public void Memory_shows_the_latest_snapshot_as_texts_and_raw_values()
    {
        _inspector.IsOpen = true;
        _inspector.Memory.IsActive = true;
        _inspector.HandleMessage(Metrics(Requests[^1].RequestId, 1000, frames: 1));

        var model = _inspector.Memory;
        Assert.Equal(1_500_000_000, model.Process!.Value.WorkingSetBytes);
        Assert.Equal(12345, model.Content!.Value.DomNodes);
        Assert.Equal(
            [("Working set", "1.5 GB"), ("Private bytes", "200 MB"), ("Managed heap", "40.5 MB"), ("Allocated in total", "2 GB"),
             ("Garbage collections (gen 0 / 1 / 2)", "1,200 / 30 / 2"), ("GC pause time", "0.4 %")],
            model.ProcessFigures.Select(f => (f.Name, f.Value)));
        Assert.Equal(
            [("Documents", "2"), ("DOM nodes", "12,345"), ("Event listeners", "70"), ("Workers", "1"), ("Decoded images", "3 (1.2 MB)"),
             ("Canvas surfaces", "1 (–)")],
            model.PageFigures.Select(f => (f.Name, f.Value)));
    }

    private static LongTask Task(long id) => new(id, id * 100, 60, LongTaskKind.Script, "app.js");

    private static PerformanceMetricsReported Metrics(long request, long timestampMs, long frames, float scriptMs = 0, LongTask[]? tasks = null) =>
        new(Page, request, new PerformanceCounters(timestampMs, frames, 0, frames, frames / 10f, frames, frames / 3f, 0, 0, scriptMs, scriptMs),
            new FramePhaseTimings(1, 2, 3, 4), tasks ?? [],
            new PageContentCounts(2, 12345, 70, 1, 3, 1_200_000, 1, null),
            new EngineProcessMemory(1_500_000_000, 200_000_000, 40_500_000, 2_000_000_000, 1200, 30, 2, 0.4f));

    /// <summary>A clock the test moves: its timers fire on <see cref="Advance"/>, on the test's thread.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state, _now + dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        /// <summary>Moves the clock second by second (finer than any timer here), firing the timers that are due.</summary>
        public void Advance(TimeSpan time)
        {
            var end = _now + time;
            while (_now < end)
            {
                _now += TimeSpan.FromMilliseconds(Math.Min(1000, (end - _now).TotalMilliseconds));
                foreach (var timer in _timers.ToList())
                {
                    timer.FireIfDue(_now);
                }
            }
        }

        private sealed class ManualTimer(ManualTime owner, TimerCallback callback, object? state, DateTimeOffset due, TimeSpan period) : ITimer
        {
            private DateTimeOffset _due = due;

            public void FireIfDue(DateTimeOffset now)
            {
                while (_due <= now)
                {
                    _due += period;
                    callback(state);
                }
            }

            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

            public void Dispose() => owner._timers.Remove(this);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
