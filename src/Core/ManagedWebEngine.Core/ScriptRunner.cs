using System.Diagnostics;
using ManagedWebEngine.Host;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The scripts of one document on the engine thread: its realm, the timers (setTimeout, setInterval) and the microtask
/// queue (queueMicrotask). Every script and every timer callback is followed by a microtask checkpoint; every timer
/// callback runs as its own task of the engine thread, so the rendering update and host messages run in between.
/// </summary>
internal sealed class ScriptRunner : IScriptHost, IDisposable
{
    private readonly IScriptRealm _realm;
    private readonly ScriptLimits _limits;
    private readonly Action<ConsoleLevel, string, string, int> _console;
    private readonly Func<string, string, string?> _resolveModule;
    private readonly Func<string, TimeSpan?, ScriptSource?> _loadModule;
    private readonly Queue<ScriptCallback> _microtasks = new();
    private readonly Dictionary<int, ScriptTimer> _timers = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _callStarted;
    private int _lastTimerId;
    private long _sequence;
    private bool _inCheckpoint;
    private bool _disposed;
    private CancellationTokenSource? _wake;
    private double _wakeAt;

    /// <param name="resolveModule">A module specifier and the referrer's URL to the module's URL (null if it names none).</param>
    /// <param name="loadModule">
    /// The module script at a URL, fetched while the engine thread waits at most the given time (the time left of the running
    /// script's time limit; null for no limit); null if it failed to load or did not arrive in time.
    /// </param>
    public ScriptRunner(IScriptEngine engine, string documentUrl, ScriptLimits limits, Action<ConsoleLevel, string, string, int> console,
        Func<string, string, string?> resolveModule, Func<string, TimeSpan?, ScriptSource?> loadModule)
    {
        _limits = limits;
        _console = console;
        _resolveModule = resolveModule;
        _loadModule = loadModule;
        _realm = engine.CreateRealm(new ScriptRealmOptions(documentUrl, this) { Limits = limits });
    }

    /// <summary>Runs a classic script, reports an error to the console, then performs a microtask checkpoint.</summary>
    public void Run(ScriptSource source)
    {
        if (_disposed)
        {
            return;
        }

        Report(Timed(() => _realm.Evaluate(source)));
        PerformMicrotaskCheckpoint();
    }

    /// <summary>
    /// Runs a module script with its import graph (an <paramref name="inline"/> one under the document's URL), reports an
    /// error to the console, then performs a microtask checkpoint.
    /// </summary>
    public void RunModule(ScriptSource source, bool inline)
    {
        if (_disposed)
        {
            return;
        }

        Report(Timed(() => _realm.EvaluateModule(source, inline)));
        PerformMicrotaskCheckpoint();
    }

    /// <summary>A console line from the engine itself (a script that failed to load or was skipped).</summary>
    public void Log(ConsoleLevel level, string text, string source, int line = 0) => _console(level, text, source, line);

    void IScriptHost.Console(ScriptConsoleLevel level, string text, string url, int line) =>
        _console(level switch
        {
            ScriptConsoleLevel.Info => ConsoleLevel.Info,
            ScriptConsoleLevel.Warn => ConsoleLevel.Warn,
            ScriptConsoleLevel.Error => ConsoleLevel.Error,
            ScriptConsoleLevel.Debug => ConsoleLevel.Debug,
            _ => ConsoleLevel.Log,
        }, text, url, line);

    int IScriptHost.SetTimer(ScriptCallback callback, double delayMilliseconds, bool repeat)
    {
        var id = ++_lastTimerId;
        var delay = double.IsFinite(delayMilliseconds) ? Math.Max(0, delayMilliseconds) : 0;
        _timers[id] = new ScriptTimer(id, callback, delay, repeat) { Due = Now + delay, Sequence = ++_sequence };
        Schedule();
        return id;
    }

    void IScriptHost.ClearTimer(int id) => _timers.Remove(id);

    void IScriptHost.QueueMicrotask(ScriptCallback callback) => _microtasks.Enqueue(callback);

    string? IScriptHost.ResolveModule(string specifier, string referrerUrl) => _resolveModule(specifier, referrerUrl);

    ScriptSource? IScriptHost.LoadModule(string url) => _disposed ? null : _loadModule(url, TimeLeft);

    /// <summary>The time left of the running script's or callback's time limit; null without a time limit.</summary>
    private TimeSpan? TimeLeft => _limits.Timeout is { } timeout
        ? TimeSpan.FromMilliseconds(Math.Max(0, timeout.TotalMilliseconds - (Now - _callStarted)))
        : null;

    /// <summary>A script or callback in the realm, with its start noted for <see cref="TimeLeft"/>.</summary>
    private ScriptResult Timed(Func<ScriptResult> call)
    {
        _callStarted = Now;
        return call();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _wake?.Cancel();
        _wake?.Dispose();
        _wake = null;
        _timers.Clear();
        _microtasks.Clear();
        _realm.Dispose();
    }

    private double Now => _clock.Elapsed.TotalMilliseconds;

    /// <summary>Runs queued microtasks until the queue is empty; a queue that keeps refilling is cut off after the time limit.</summary>
    private void PerformMicrotaskCheckpoint()
    {
        if (_inCheckpoint)
        {
            return;
        }

        _inCheckpoint = true;
        var started = Now;
        try
        {
            while (!_disposed && _microtasks.TryDequeue(out var microtask))
            {
                Report(Timed(() => _realm.Invoke(microtask)));
                if (_limits.Timeout is { } timeout && Now - started > timeout.TotalMilliseconds && _microtasks.Count > 0)
                {
                    _console(ConsoleLevel.Error,
                        $"The microtasks ran longer than the time limit; {_microtasks.Count} queued microtasks were dropped.", string.Empty, 0);
                    _microtasks.Clear();
                }
            }
        }
        finally
        {
            _inCheckpoint = false;
        }
    }

    private void Report(ScriptResult result)
    {
        if (result.Error is { } error)
        {
            var text = error.Kind == ScriptErrorKind.Limit ? error.Message : $"Uncaught {error.Message}";
            _console(ConsoleLevel.Error, text, error.Url, error.Line);
        }
    }

    /// <summary>Makes sure the engine thread wakes up when the earliest timer is due.</summary>
    private void Schedule()
    {
        if (_disposed || NextTimer() is not { } next)
        {
            return;
        }

        if (_wake is not null && _wakeAt <= next.Due)
        {
            return;
        }

        _wake?.Cancel();
        _wake?.Dispose();
        var wake = new CancellationTokenSource();
        _wake = wake;
        _wakeAt = next.Due;
        _ = WakeAsync(next.Due - Now, wake);
    }

    private async Task WakeAsync(double delayMilliseconds, CancellationTokenSource wake)
    {
        try
        {
            // Never inline: the timer callback runs as a task of its own on the engine thread (the awaits return to it).
            if (delayMilliseconds >= 1)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(delayMilliseconds), wake.Token);
            }
            else
            {
                await Task.Yield();
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_wake != wake || _disposed)
        {
            return;
        }

        _wake = null;
        wake.Dispose();
        RunDueTimer();
        Schedule();
    }

    /// <summary>Runs the earliest due timer (ties in the order they were set), then a microtask checkpoint.</summary>
    private void RunDueTimer()
    {
        if (NextTimer() is not { } timer || timer.Due > Now)
        {
            return;
        }

        if (timer.Repeat)
        {
            timer.Due = Now + timer.Delay;
            timer.Sequence = ++_sequence;
        }
        else
        {
            _timers.Remove(timer.Id);
        }

        Report(Timed(() => _realm.Invoke(timer.Callback)));
        PerformMicrotaskCheckpoint();
    }

    private ScriptTimer? NextTimer()
    {
        ScriptTimer? next = null;
        foreach (var timer in _timers.Values)
        {
            if (next is null || timer.Due < next.Due || (timer.Due == next.Due && timer.Sequence < next.Sequence))
            {
                next = timer;
            }
        }

        return next;
    }

    private sealed class ScriptTimer(int id, ScriptCallback callback, double delay, bool repeat)
    {
        public int Id { get; } = id;

        public ScriptCallback Callback { get; } = callback;

        public double Delay { get; } = delay;

        public bool Repeat { get; } = repeat;

        public double Due { get; set; }

        public long Sequence { get; set; }
    }
}
