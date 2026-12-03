using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core.Tests;

/// <summary>The ends of a message channel (#1197): order, waiting until started, and messages that move with the port.</summary>
public sealed class ScriptMessagePortTests
{
    private static StructuredData Message(string text) => new(text, []);

    [Fact]
    public void Messages_wait_until_the_port_is_started_and_arrive_in_order()
    {
        var (sender, receiver) = ScriptMessagePort.CreatePair();
        var thread = new QueueContext();
        var received = new List<object?>();

        sender.PostMessage(Message("a"));
        receiver.Start(thread, data => received.Add(data.Value));
        sender.PostMessage(Message("b"));
        thread.RunAll();

        Assert.Equal(["a", "b"], received);
    }

    [Fact]
    public void Messages_handed_to_the_old_thread_move_with_the_port_when_it_is_paused_and_started_elsewhere()
    {
        var (sender, receiver) = ScriptMessagePort.CreatePair();
        var oldThread = new QueueContext();
        var newThread = new QueueContext();
        var oldReceived = new List<object?>();
        var newReceived = new List<object?>();
        receiver.Start(oldThread, data => oldReceived.Add(data.Value));
        sender.PostMessage(Message("1"));
        sender.PostMessage(Message("2"));

        // Transferred before the old thread ran its delivery tasks.
        receiver.Start(null, null);
        sender.PostMessage(Message("3"));
        receiver.Start(newThread, data => newReceived.Add(data.Value));
        oldThread.RunAll();
        newThread.RunAll();

        Assert.Empty(oldReceived);
        Assert.Equal(["1", "2", "3"], newReceived);
    }

    [Fact]
    public void Closing_one_end_drops_what_is_pending_on_both()
    {
        var (sender, receiver) = ScriptMessagePort.CreatePair();
        var thread = new QueueContext();
        var received = new List<object?>();
        receiver.Start(thread, data => received.Add(data.Value));
        sender.PostMessage(Message("lost"));

        sender.Close();
        sender.PostMessage(Message("after"));
        thread.RunAll();

        Assert.Empty(received);
    }

    /// <summary>A thread's task queue the test runs by hand.</summary>
    private sealed class QueueContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _tasks = new();

        public override void Post(SendOrPostCallback d, object? state) => _tasks.Enqueue((d, state));

        public void RunAll()
        {
            while (_tasks.TryDequeue(out var task))
            {
                task.Callback(task.State);
            }
        }
    }
}
