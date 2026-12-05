using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ManagedWebEngine.Host.Demo;
using ManagedWebEngine.Host.Wpf.Demo;
using ManagedWebEngine.Host.Wpf.Tests;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Wpf.DevTools.Tests;

/// <summary>
/// The inspector docked in the WPF sample window: F12 against the scripted connection, and with the real engine (the
/// Avalonia demo's composition root) the screenshots of the Avalonia demo's inspector: screenshots/wpf/inspector.png (the
/// start page's heading selected and highlighted), inspector-console.png (an evaluated object, expanded),
/// inspector-network.png (a reload's requests) and inspector-sources.png (a page paused on a breakpoint). The window is
/// never shown: its content is laid out and rendered on its own with RenderTargetBitmap.
/// </summary>
public sealed class SampleWindowInspectorTests
{
    private const int Width = 1024;
    private const int Height = 768;

    [Fact]
    public Task F12_docks_the_inspector_below_the_page_and_closes_it_again() => Sta.Run(async () =>
    {
        var engine = new ScriptedEngineConnection();
        var window = new MainWindow(engine, "https://start.test/");
        var content = Detach(window);
        window.WebView.Core.StartReading();
        Sta.Layout(content, 800, 600);

        Assert.True(window.HandleShortcut(Key.F12, ModifierKeys.None));
        Assert.Equal(Visibility.Visible, window.InspectorDock.Visibility);
        Assert.Same(window.DevTools, window.InspectorDock.Child);
        Assert.True(window.DevTools.IsInspectorOpen);
        Assert.Contains(new SetInspectorEnabled(window.WebView.Page, true), engine.Sent);

        // The page's messages reach the inspector through the web view.
        engine.Deliver(new ConsoleMessage(window.WebView.Page, ConsoleLevel.Log, "from the page", "", 0));
        await Sta.Until(() => window.DevTools.Inspector.Console.Entries.Count == 1);

        Assert.True(window.HandleShortcut(Key.F12, ModifierKeys.None));
        Assert.Equal(Visibility.Collapsed, window.InspectorDock.Visibility);
        Assert.False(window.DevTools.IsInspectorOpen);
        Assert.Equal(new SetInspectorEnabled(window.WebView.Page, false), engine.Sent[^1]);

        window.WebView.Core.StopReading();
        await engine.DisposeAsync();
    });

    [Fact]
    public Task F12_docks_the_inspector_with_the_selected_heading_highlighted_and_its_styles() => WithSample(ManagedWebEngine.Host.Wpf.Demo.Program.StartPageUrl, async (window, content) =>
    {
        var view = window.WebView;
        var devTools = window.DevTools;
        window.ToggleInspector();
        await UntilFrame(window, content);

        var html = await Expand(content, () => devTools.Tree.Items.OfType<TreeViewItem>().FirstOrDefault(i => HeaderText(i).StartsWith("<html", StringComparison.Ordinal)));
        var body = await Expand(content, () => html.Items.OfType<TreeViewItem>().FirstOrDefault(i => HeaderText(i).StartsWith("<body", StringComparison.Ordinal)));
        var main = await Expand(content, () => body.Items.OfType<TreeViewItem>().FirstOrDefault(i => i.Tag is long));
        TreeViewItem? heading = null;
        await Until(content, () => (heading = main.Items.OfType<TreeViewItem>().FirstOrDefault(i => i.Tag is long)) is not null);

        var before = view.Core.Frame!.FrameId;
        heading!.IsSelected = true;
        // The highlighted frame, and the styles pane with both answers (the matched rules, then the box model).
        await Until(content, () => view.Core.Frame!.FrameId > before && FrameFills(view)
            && devTools.StylesPanel.Children.OfType<TextBlock>().Any(t => t.Text == "Box model"));
        Assert.Equal((long)heading.Tag, devTools.SelectedNodeId);
        Save(content, "inspector.png");
    });

    [Fact]
    public Task The_console_tab_evaluates_with_an_object_preview_and_the_network_tab_lists_the_requests_of_a_reload() =>
        WithSample(ManagedWebEngine.Host.Wpf.Demo.Program.StartPageUrl, async (window, content) =>
        {
            var view = window.WebView;
            var devTools = window.DevTools;
            window.ToggleInspector();
            await UntilFrame(window, content);

            // Console: a primitive and an object, expanded into its properties.
            devTools.Tabs.SelectedIndex = 1;
            devTools.ConsoleInput.Text = "document.title";
            devTools.SubmitConsoleInput();
            await Until(content, () => DevToolsViewTests.Logical(devTools.ConsoleLines).OfType<TextBlock>().Any(t => t.Text == "\"Start\""));
            devTools.ConsoleInput.Text = "({ engine: 'ManagedWebEngine', tabs: 3, ready: true })";
            devTools.SubmitConsoleInput();
            TreeViewItem? item = null;
            await Until(content, () => (item = DevToolsViewTests.Logical(devTools.ConsoleLines).OfType<TreeViewItem>().FirstOrDefault(i => i.Header is "Object")) is not null);
            item!.IsExpanded = true;
            await Until(content, () => item.Items.OfType<TreeViewItem>().Any(i => i.Header is string text && text.StartsWith("engine", StringComparison.Ordinal)));
            Save(content, "inspector-console.png");

            // Network: the reload's requests, the document selected with its response.
            devTools.Tabs.SelectedIndex = 2;
            view.Reload();
            await Until(content, () => !view.IsLoading && FrameFills(view) && devTools.Requests.Items.Count > 0);
            devTools.Requests.SelectedIndex = 0;
            await Until(content, () => devTools.RequestDetail.Children.OfType<TextBlock>().Any(t => t.Text == "Response"));
            Save(content, "inspector-network.png");
        });

    [Fact]
    public async Task The_sources_tab_shows_a_page_paused_on_a_breakpoint_with_its_call_stack_and_scopes()
    {
        var page = Path.Combine(Path.GetTempPath(), $"mwe-wpf-debugger-{Guid.NewGuid():N}.html");
        await File.WriteAllTextAsync(page, """
            <!doctype html>
            <title>Debugger</title>
            <h1>Ticking</h1>
            <script>
            function tick(count) {
              var doubled = count * 2;
              document.querySelector('h1').textContent = 'Tick ' + doubled;
            }
            setInterval(() => tick(21), 100);
            </script>
            """, TestContext.Current.CancellationToken);
        try
        {
            await WithSample(new Uri(page).AbsoluteUri, async (window, content) =>
            {
                var view = window.WebView;
                var devTools = window.DevTools;
                window.ToggleInspector();
                devTools.Tabs.SelectedIndex = 3;
                // The page was loaded before the inspector opened: its scripts are debuggable after a reload.
                view.Reload();
                await Until(content, () => !view.IsLoading && FrameFills(view) && devTools.ScriptList.Items.Count > 0);

                // A breakpoint on "var doubled" (its line in the page, as the source view numbers it): the next tick pauses there.
                var script = (DebuggerScriptParsed)((ListBoxItem)devTools.ScriptList.Items[0]).Tag;
                var line = script.LineOffset + 1 + Array.FindIndex(script.Source.Split('\n'), l => l.Contains("var doubled", StringComparison.Ordinal));
                devTools.ToggleBreakpoint(line);
                await Until(content, () => devTools.PausedBanner.Visibility == Visibility.Visible
                    && devTools.Scopes.Items.OfType<TreeViewItem>().FirstOrDefault() is { } local
                    && local.Items.OfType<TreeViewItem>().Any(i => i.Header is string text && text.StartsWith("count", StringComparison.Ordinal)));
                Assert.StartsWith("tick", (string)((ListBoxItem)devTools.CallStack.Items[0]).Content, StringComparison.Ordinal);
                Save(content, "inspector-sources.png");

                devTools.ToggleBreakpoint(line);
                devTools.ResumeOrPause();
                await Until(content, () => devTools.PausedBanner.Visibility != Visibility.Visible);
            });
        }
        finally
        {
            File.Delete(page);
        }
    }

    /// <summary>The sample window on the real engine with a page loaded; the test runs on its laid-out content.</summary>
    private static Task WithSample(string url, Func<MainWindow, UIElement, Task> test) => Sta.Run(async () =>
    {
        var connection = DemoEngine.Start();
        try
        {
            var window = new MainWindow(connection, url);
            var content = Detach(window);
            window.WebView.Core.StartReading();
            await UntilFrame(window, content);
            await test(window, content);
            window.WebView.Core.StopReading();
        }
        finally
        {
            await connection.DisposeAsync();
        }
    });

    /// <summary>Waits until the page is loaded and its last frame fills the page surface (the dock makes it shorter).</summary>
    private static Task UntilFrame(MainWindow window, UIElement content) => Until(content, () => !window.WebView.IsLoading && FrameFills(window.WebView));

    private static bool FrameFills(WebView view) =>
        view.Surface.Bitmap is { } bitmap
        && bitmap.PixelWidth == (int)Math.Ceiling(view.Surface.ActualWidth * view.Core.Scale)
        && bitmap.PixelHeight == (int)Math.Ceiling(view.Surface.ActualHeight * view.Core.Scale);

    /// <summary>Lays the content out on every check, so items added since show and the page surface follows the dock.</summary>
    private static Task Until(UIElement content, Func<bool> done) => Sta.Until(() =>
    {
        Sta.Layout(content, Width, Height);
        return done();
    }, 30);

    /// <summary>Expands the tree item <paramref name="find"/> finds, once there, and waits for its children.</summary>
    private static async Task<TreeViewItem> Expand(UIElement content, Func<TreeViewItem?> find)
    {
        TreeViewItem? item = null;
        await Until(content, () => (item = find()) is not null);
        item!.IsExpanded = true;
        await Until(content, () => item.Items.OfType<TreeViewItem>().Any(i => i.Tag is long));
        return item;
    }

    private static string HeaderText(TreeViewItem item) =>
        item.Header is Border { Child: TextBlock text } ? DevToolsViewTests.TextOf(text) : string.Empty;

    /// <summary>Renders the content into screenshots/wpf/<paramref name="name"/>.</summary>
    private static void Save(UIElement content, string name)
    {
        Sta.Layout(content, Width, Height);
        var image = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(content);
        var file = Path.Combine(ScreenshotFolder(), "wpf", name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(file))
        {
            encoder.Save(stream);
        }

        Assert.True(new FileInfo(file).Length > 0);
    }

    /// <summary>Takes the window's content out of the (never shown) window, so it can be laid out and rendered on its own.</summary>
    private static UIElement Detach(Window window)
    {
        var content = (UIElement)window.Content;
        window.Content = null;
        return content;
    }

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
}
