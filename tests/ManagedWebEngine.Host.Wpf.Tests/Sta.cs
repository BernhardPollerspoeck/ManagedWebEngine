using System.Windows;
using System.Windows.Threading;

namespace ManagedWebEngine.Host.Wpf.Tests;

/// <summary>
/// Runs a WPF test on a thread of its own in the single-threaded apartment, with its dispatcher as the synchronisation
/// context (so the web view's core raises its events there), and pumps the dispatcher until the test's task ends. No window
/// opens: the tests lay their elements out themselves.
/// </summary>
internal static class Sta
{
    public static Task Run(Func<Task> test)
    {
        var result = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            Task task;
            try
            {
                task = test();
            }
            catch (Exception exception)
            {
                task = Task.FromException(exception);
            }

            var frame = new DispatcherFrame();
            _ = task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();
            if (task.Exception is { } error)
            {
                result.SetException(error.InnerExceptions.Count == 1 ? error.InnerExceptions[0] : error);
            }
            else
            {
                result.SetResult();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return result.Task;
    }

    /// <summary>Waits on the dispatcher until <paramref name="done"/> holds (at most <paramref name="seconds"/> s).</summary>
    public static async Task Until(Func<bool> done, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The expected state did not come.");
            }

            await Task.Delay(10);
        }
    }

    /// <summary>Lays an element out as the root of its own layout, at a size in DIPs.</summary>
    public static void Layout(UIElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }
}
