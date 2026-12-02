using ManagedWebEngine.Script;

namespace ManagedWebEngine.Conformance.Test262;

/// <summary>
/// The runner's own <see cref="IScriptHost"/> for one test: keeps what the test prints (<c>print</c> and the console) and
/// queues microtasks and timers, which <see cref="Test262Runner"/> runs after the test script until both queues are empty.
/// Timers do not wait for their delay: they run in the order of their delay, then of their creation.
/// </summary>
internal sealed class RunnerHost : IScriptHost
{
    private readonly Queue<ScriptCallback> _microtasks = new();
    private readonly List<(int Id, double Delay, ScriptCallback Callback, bool Repeat)> _timers = [];
    private int _nextTimer;

    public List<string> Printed { get; } = [];

    public void Console(ScriptConsoleLevel level, string text, string url, int line) => Printed.Add(text);

    public int SetTimer(ScriptCallback callback, double delayMilliseconds, bool repeat)
    {
        _nextTimer++;
        _timers.Add((_nextTimer, delayMilliseconds, callback, repeat));
        return _nextTimer;
    }

    public void ClearTimer(int id) => _timers.RemoveAll(timer => timer.Id == id);

    public void QueueMicrotask(ScriptCallback callback) => _microtasks.Enqueue(callback);

    /// <summary>The next callback to run: a microtask first, else the timer with the smallest delay; null when both are empty.</summary>
    public ScriptCallback? Next()
    {
        if (_microtasks.Count > 0)
        {
            return _microtasks.Dequeue();
        }

        if (_timers.Count == 0)
        {
            return null;
        }

        var next = _timers.OrderBy(timer => timer.Delay).ThenBy(timer => timer.Id).First();
        if (!next.Repeat)
        {
            _timers.Remove(next);
        }

        return next.Callback;
    }
}
