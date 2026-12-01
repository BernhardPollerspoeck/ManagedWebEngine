namespace ManagedWebEngine.Core.Tests;

public sealed class EngineThreadTests
{
    [Fact]
    public async Task Runs_tasks_in_order_on_one_thread_and_calls_the_hook_after_each()
    {
        var log = new List<string>();
        var threads = new HashSet<int>();
        var done = new TaskCompletionSource();
        using var thread = new EngineThread("test", afterTask: () => log.Add("after"), onError: _ => { });

        thread.Post(() => { log.Add("a"); threads.Add(Environment.CurrentManagedThreadId); });
        thread.Post(() => { log.Add("b"); threads.Add(Environment.CurrentManagedThreadId); });
        thread.Post(() => done.SetResult());
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(["a", "after", "b", "after"], log.Take(4));
        Assert.Single(threads);
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, threads);
    }

    [Fact]
    public async Task Await_inside_a_task_returns_to_the_engine_thread()
    {
        var result = new TaskCompletionSource<(int Before, int After)>();
        using var thread = new EngineThread("test", afterTask: null, onError: e => result.TrySetException(e));

        thread.Post(async () =>
        {
            var before = Environment.CurrentManagedThreadId;
            await Task.Delay(10);
            result.SetResult((before, Environment.CurrentManagedThreadId));
        });
        var (beforeId, afterId) = await result.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(beforeId, afterId);
    }

    [Fact]
    public async Task An_exception_in_a_task_is_reported_and_the_loop_continues()
    {
        var errors = new List<string>();
        var done = new TaskCompletionSource();
        using var thread = new EngineThread("test", afterTask: null, onError: e => errors.Add(e.Message));

        thread.Post(() => throw new InvalidOperationException("boom"));
        thread.Post(() => done.SetResult());
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(["boom"], errors);
    }
}
