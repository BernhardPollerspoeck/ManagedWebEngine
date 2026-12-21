using System.Diagnostics;
using System.Threading.Channels;

namespace ManagedWebEngine.Core;

/// <summary>
/// The event loop skeleton: one dedicated thread with a task queue and a SynchronizationContext that posts
/// continuations back to it, so <c>await</c> inside Core returns to the engine thread. After each task the
/// <c>afterTask</c> hook runs (the rendering update check), with the task's start (<see cref="Stopwatch.GetTimestamp"/>) for
/// the pages' task timing.
/// </summary>
internal sealed class EngineThread : IDisposable
{
    private readonly Channel<(SendOrPostCallback Callback, object? State)> _queue =
        Channel.CreateUnbounded<(SendOrPostCallback, object?)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Action<long>? _afterTask;
    private readonly Action<Exception> _onError;
    private readonly Thread _thread;

    /// <summary>
    /// The stack of the engine and worker threads (#1450): scripts recurse on it (Jint about 1 KB a simple call), so a page
    /// reaches a call depth of about 15,000, as in Chrome, before its catchable RangeError; the default thread stack
    /// (1.5 MB on Linux, 1 MB on Windows) allowed about a thousand.
    /// </summary>
    internal const int StackSize = 16 * 1024 * 1024;

    public EngineThread(string name, Action<long>? afterTask, Action<Exception> onError)
    {
        _afterTask = afterTask;
        _onError = onError;
        _thread = new Thread(Run, StackSize) { IsBackground = true, Name = name };
        _thread.Start();
    }

    public bool IsCurrent => Thread.CurrentThread == _thread;

    public void Post(Action action) => Post(static state => ((Action)state!)(), action);

    public void Post(SendOrPostCallback callback, object? state) => _queue.Writer.TryWrite((callback, state));

    /// <summary>Stops accepting work; the thread ends after the queued tasks.</summary>
    public void Dispose() => _queue.Writer.TryComplete();

    /// <summary>Waits until the thread ended (after <see cref="Dispose"/>).</summary>
    public bool Join(TimeSpan timeout) => _thread.Join(timeout);

    private void Run()
    {
        SynchronizationContext.SetSynchronizationContext(new EngineSynchronizationContext(this));
        var reader = _queue.Reader;
        while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
        {
            while (reader.TryRead(out var item))
            {
                try
                {
                    var start = _afterTask is null ? 0 : Stopwatch.GetTimestamp();
                    item.Callback(item.State);
                    _afterTask?.Invoke(start);
                }
                catch (Exception exception)
                {
                    _onError(exception);
                }
            }
        }
    }

    private sealed class EngineSynchronizationContext(EngineThread owner) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => owner.Post(d, state);

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (owner.IsCurrent)
            {
                d(state);
                return;
            }

            using var done = new ManualResetEventSlim();
            Exception? error = null;
            owner.Post(_ =>
            {
                try
                {
                    d(state);
                }
                catch (Exception exception)
                {
                    error = exception;
                }
                finally
                {
                    done.Set();
                }
            }, null);
            done.Wait();
            if (error is not null)
            {
                throw new AggregateException(error);
            }
        }

        public override SynchronizationContext CreateCopy() => this;
    }
}
