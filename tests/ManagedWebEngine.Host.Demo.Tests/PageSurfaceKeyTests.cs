using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Demo.Tests;

/// <summary>
/// The page surface forwards the keys the engine handles and typed text; Tab moves the page's focus, not Avalonia's.
/// </summary>
public sealed class PageSurfaceKeyTests
{
    [Fact]
    public async Task Tab_shift_tab_and_enter_reach_the_engine_and_the_focus_stays_in_the_page()
    {
        var connection = new ScriptedEngineConnection();
        var result = await WindowScreenshotTests.Session.Dispatch(() =>
        {
            var window = new MainWindow(connection, null) { Width = 800, Height = 600 };
            window.Show();
            window.WebView.Surface.Focus();
            Dispatcher.UIThread.RunJobs();

            foreach (var modifiers in new[] { RawInputModifiers.None, RawInputModifiers.Shift })
            {
                window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
                window.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
            }

            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            var focusStayed = window.WebView.Surface.IsFocused;
            window.Close();
            return focusStayed;
        }, TestContext.Current.CancellationToken);

        Assert.True(result, "Tab moved Avalonia's focus out of the page surface.");
        var keys = connection.Sent.OfType<KeyInput>().Where(k => k.Action == KeyAction.Down).Select(k => (k.Key, k.Modifiers)).ToList();
        Assert.Equal([("Tab", Modifiers.None), ("Tab", Modifiers.Shift), ("Enter", Modifiers.None)], keys);
    }

    [Fact]
    public async Task Typed_text_and_backspace_reach_the_engine()
    {
        var connection = new ScriptedEngineConnection();
        await WindowScreenshotTests.Session.Dispatch(() =>
        {
            var window = new MainWindow(connection, null) { Width = 800, Height = 600 };
            window.Show();
            window.WebView.Surface.Focus();
            Dispatcher.UIThread.RunJobs();

            window.KeyTextInput("ab");
            window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            window.Close();
            return true;
        }, TestContext.Current.CancellationToken);

        Assert.Equal("ab", string.Concat(connection.Sent.OfType<TextInput>().Select(t => t.Text)));
        Assert.Contains(connection.Sent.OfType<KeyInput>(), k => k is { Key: "Backspace", Action: KeyAction.Down });
    }

    [Fact]
    public async Task Space_and_shift_space_reach_the_engine()
    {
        var connection = new ScriptedEngineConnection();
        await WindowScreenshotTests.Session.Dispatch(() =>
        {
            var window = new MainWindow(connection, null) { Width = 800, Height = 600 };
            window.Show();
            window.WebView.Surface.Focus();
            Dispatcher.UIThread.RunJobs();

            foreach (var modifiers in new[] { RawInputModifiers.None, RawInputModifiers.Shift })
            {
                window.KeyPressQwerty(PhysicalKey.Space, modifiers);
                window.KeyReleaseQwerty(PhysicalKey.Space, modifiers);
            }

            Dispatcher.UIThread.RunJobs();
            window.Close();
            return true;
        }, TestContext.Current.CancellationToken);

        var keys = connection.Sent.OfType<KeyInput>().Where(k => k.Action == KeyAction.Down).Select(k => (k.Key, k.Modifiers)).ToList();
        Assert.Equal([(" ", Modifiers.None), (" ", Modifiers.Shift)], keys);
    }
}
