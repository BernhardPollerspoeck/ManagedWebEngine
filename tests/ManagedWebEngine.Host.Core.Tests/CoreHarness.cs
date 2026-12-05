using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// A web view core against the scripted engine connection, without a UI framework: the core's synchronisation context is a
/// queue the test thread runs (<see cref="Pump"/>), as a wrapper's UI thread would.
/// </summary>
internal sealed class CoreHarness : IAsyncDisposable
{
    public static readonly PageId Page = new(1);

    private CoreHarness(QueueContext context, WebViewCore core, ScriptedEngineConnection engine)
    {
        Context = context;
        Core = core;
        Engine = engine;
    }

    public QueueContext Context { get; }

    public WebViewCore Core { get; }

    public ScriptedEngineConnection Engine { get; }

    /// <summary>A core reading the connection with a 400x300 viewport at the given scale, navigated to the start URL first.</summary>
    public static CoreHarness Start(string? startUrl = "https://start.test/", double scale = 1)
    {
        var context = new QueueContext();
        var engine = new ScriptedEngineConnection();
        var core = new WebViewCore(context) { Connection = engine };
        if (startUrl is not null)
        {
            core.Navigate(startUrl);
        }

        core.StartReading();
        core.SetViewport(400, 300, scale);
        return new CoreHarness(context, core, engine);
    }

    public Navigate LastNavigate => Engine.Sent.OfType<Navigate>().Last();

    /// <summary>Runs the queued work of the core until <paramref name="done"/> holds (at most 10 s).</summary>
    public void Pump(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            Context.RunPending();
            if (done())
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the core.");
            Thread.Sleep(2);
        }
    }

    /// <summary>Delivers a message and runs the core until the message's handling is done.</summary>
    public void Deliver(EngineMessage message)
    {
        var handled = false;
        void OnMessage(object? sender, EngineMessage received) => handled |= ReferenceEquals(received, message);
        Core.EngineMessageReceived += OnMessage;
        Engine.Deliver(message);
        Pump(() => handled);
        Context.RunPending();
        Core.EngineMessageReceived -= OnMessage;
    }

    public async ValueTask DisposeAsync()
    {
        Core.StopReading();
        await Engine.DisposeAsync();
    }
}

/// <summary>A synchronisation context whose work runs only when the test thread calls <see cref="RunPending"/>.</summary>
internal sealed class QueueContext : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = [];
    private readonly Lock _lock = new();

    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (_lock)
        {
            _queue.Enqueue((d, state));
        }
    }

    public void RunPending()
    {
        var previous = Current;
        SetSynchronizationContext(this);
        try
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) work;
                lock (_lock)
                {
                    if (!_queue.TryDequeue(out work))
                    {
                        return;
                    }
                }

                work.Callback(work.State);
            }
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }
}
