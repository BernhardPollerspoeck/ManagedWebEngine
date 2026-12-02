using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Demo.Tests;

/// <summary>The page view forwards the keys the engine handles; Tab moves the page's focus, not Avalonia's.</summary>
public sealed class PageViewKeyTests
{
    [Fact]
    public async Task Tab_shift_tab_and_enter_reach_the_engine_and_the_focus_stays_in_the_page()
    {
        var connection = new ScriptedEngineConnection();
        var result = await WindowScreenshotTests.Session.Dispatch(() =>
        {
            var window = new MainWindow(new BrowserViewModel(connection), null) { Width = 800, Height = 600 };
            window.Show();
            window.PageView.Focus();
            Dispatcher.UIThread.RunJobs();

            foreach (var modifiers in new[] { RawInputModifiers.None, RawInputModifiers.Shift })
            {
                window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
                window.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
            }

            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            var focusStayed = window.PageView.IsFocused;
            window.Close();
            return focusStayed;
        }, TestContext.Current.CancellationToken);

        Assert.True(result, "Tab moved Avalonia's focus out of the page view.");
        var keys = connection.Sent.OfType<KeyInput>().Where(k => k.Action == KeyAction.Down).Select(k => (k.Key, k.Modifiers)).ToList();
        Assert.Equal([("Tab", Modifiers.None), ("Tab", Modifiers.Shift), ("Enter", Modifiers.None)], keys);
    }
}
