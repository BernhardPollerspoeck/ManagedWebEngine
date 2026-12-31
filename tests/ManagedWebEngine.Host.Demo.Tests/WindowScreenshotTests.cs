using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host.Avalonia;

namespace ManagedWebEngine.Host.Demo.Tests;

/// <summary>
/// The demo window with the built-in start page, rendered by Avalonia's headless platform with Skia (no window opens) and
/// saved as screenshots (screenshots/demo/start-page.png with the page's icon next to the address bar, and at 150 % zoom start-page-zoom-150.png), and with all text
/// selected (screenshots/demo/selection.png), the inspector's Console, Network, Sources, Performance and Memory tabs (inspector-console.png,
/// inspector-sources.png, inspector-network.png, inspector-performance.png with the long task of a click and its pointer latency, inspector-memory.png), with its renderer killed (screenshots/demo/crashed.png, the crash page), and the WebGPU sample
/// the start page links (screenshots/demo/webgpu-sample.png), on a local web page the split view of "Seite funktioniert
/// nicht?" (split-view.png), the hint after "Geht beides nicht" (identity-hint.png) and the masked tab with the menu of its
/// indicator (masked.png), and a popup a page opened with window.open in a demo window of its own
/// (screenshots/demo/popup.png, #1270), a confirm dialog of a page (screenshots/demo/js-dialog.png), a finished download's line below the page
/// (screenshots/demo/download.png), the context menu of a right click on a link (screenshots/demo/context-menu.png, #1296), the find bar
/// with the page's matches highlighted (screenshots/demo/find-in-page.png, #1297), the login dialog of a page behind HTTP authentication
/// (screenshots/demo/http-auth.png, #1299),
/// and "Nicht sicher" at the address bar after continuing past an invalid certificate (screenshots/demo/not-secure.png, #1300),
/// the Linux check page (screenshots/demo/linux-check.png, #1461), and the fullscreen sample (screenshots/demo/fullscreen-sample.png)
/// with its player in fullscreen in the fullscreen window with the hint (screenshots/demo/fullscreen.png, #1507), and the
/// Picture-in-Picture window with the sample page behind it (screenshots/demo/picture-in-picture.png and
/// picture-in-picture-sample.png, #1508).
/// </summary>
public sealed class WindowScreenshotTests
{
    // One headless Avalonia session for the test run, as Avalonia's own test integrations keep it; it is not disposed,
    // because disposing waits for its dispatcher thread and never returns.
    internal static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));

    [Fact]
    public Task Start_page_renders_in_the_demo_window() => RenderStartPage(1, "start-page.png");

    [Fact]
    public Task Start_page_renders_at_150_percent_zoom() => RenderStartPage(1.5, "start-page-zoom-150.png");

    /// <summary>Opens the start page in the demo window at a zoom (as Ctrl+Plus sets it) and saves screenshots/demo/name.</summary>
    private static async Task RenderStartPage(double zoom, string name)
    {
        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, Program.StartPageUrl) { Width = 1024, Height = 768 };
            var view = window.WebView;
            view.ZoomFactor = zoom;
            window.Show();

            // Done when the page is loaded, its icon arrived (#1298: a data: SVG icon, so a file: page has one too) and the last
            // frame, laid out at the zoom, fills the page surface (the window may still resize at first, and hiding the loading
            // bar at Complete makes the page area taller).
            RunUntil(window, () => IsDone(view, zoom) && view.Favicon is not null);
            var last = view.LastFrame;
            Assert.NotNull(last);
            Assert.True(FillsView(view, last), $"The last frame ({last.Width}x{last.Height}) does not fill the page surface.");
            Assert.Equal((float)zoom, last.DeviceScale);
            Assert.False(view.IsLoading);
            Assert.Equal("Start - ManagedWebEngine Demo", window.Title);
            // The icon next to the address bar and as the window's icon: 32 px at the zoom, at most 64 px.
            var favicon = Assert.IsType<WebViewFavicon>(view.Favicon);
            Assert.StartsWith("data:image/svg+xml,", favicon.Url);
            using (var icon = new global::Avalonia.Media.Imaging.Bitmap(new MemoryStream(favicon.Png)))
            {
                Assert.Equal(Math.Min(64, (int)Math.Round(32 * zoom)), icon.PixelSize.Width);
            }

            Assert.NotNull(window.Icon);

            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var file = Path.Combine(ScreenshotFolder(), "demo", name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            frame.Save(file, new PngBitmapEncoderOptions());
            window.Close();
            return (File: file, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
    }

    [Fact]
    public async Task A_popup_opens_in_a_demo_window_of_its_own_and_closes_itself()
    {
        // The popup page: a data: URL in the opener's script.
        const string popupHtml = "<!DOCTYPE html><title>Sign in</title><body style='font:18px sans-serif;margin:24px'>"
            + "<h1>Signed in</h1><p>This window was opened by window.open with width=520,height=360.</p>"
            + "<script>window.opener.postMessage('signed in', '*');"
            + "addEventListener('message', (e) => { if (e.data === 'close') window.close(); });</script>";
        var openerHtml = "<!DOCTYPE html><title>Opener</title><body style='margin:0;font:20px sans-serif'>"
            + "<button id=b style='width:100%;height:200px'>Sign in with a popup</button><p id=out>Waiting</p><script>"
            + "let popup; document.getElementById('b').onclick = () => { popup = window.open('data:text/html," + Uri.EscapeDataString(popupHtml)
            + "', 'login', 'width=520,height=360'); };"
            + "addEventListener('message', (e) => { document.getElementById('out').textContent = 'Message: ' + e.data; });</script>";
        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, "data:text/html," + Uri.EscapeDataString(openerHtml)) { Width = 1024, Height = 768 };
            var view = window.WebView;
            var console = new List<string>();
            view.ConsoleMessageReceived += (_, e) => console.Add(e.Text);
            window.Show();
            RunUntil(window, () => IsDone(view, 1));

            _ = connection.SendAsync(new PointerInput(view.Page, PointerAction.Down, 40, 40, MouseButton.Left, MouseButtons.Left, Modifiers.None, 0));
            _ = connection.SendAsync(new PointerInput(view.Page, PointerAction.Up, 40, 40, MouseButton.Left, MouseButtons.None, Modifiers.None, 50));
            RunUntil(window, () => window.LastPopup is { IsVisible: true } shown && shown.WebView.Title == "Sign in"
                && LayOut(shown) && IsDone(shown.WebView, 1));
            Assert.True(window.LastPopup is not null, string.Join(" | ", console));
            var popup = window.LastPopup!;
            Assert.NotEqual(view.Page, popup.WebView.Page);
            Assert.Equal(520, popup.Width);
            Assert.Equal("Sign in - ManagedWebEngine Demo", popup.Title);

            var frame = popup.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var file = Path.Combine(ScreenshotFolder(), "demo", "popup.png");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            frame.Save(file, new PngBitmapEncoderOptions());

            // The opener tells the popup to close itself (window.close): the demo closes the popup's window.
            var closed = false;
            popup.Closed += (_, _) => closed = true;
            _ = connection.SendAsync(new EvaluateScript(view.Page, 1, "popup.postMessage('close', '*')", true, false, null));
            RunUntil(window, () => closed);
            Assert.True(closed);
            window.Close();
            return (File: file, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
    }

    private static bool LayOut(global::Avalonia.Controls.Window window)
    {
        window.UpdateLayout();
        return true;
    }

    [Fact]
    public async Task Ctrl_a_highlights_the_start_page_and_ctrl_c_copies_it_to_the_clipboard()
    {
        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, Program.StartPageUrl) { Width = 1024, Height = 768 };
            var view = window.WebView;
            window.Show();
            RunUntil(window, () => IsDone(view, 1));
            Assert.False(view.IsLoading);

            // The web view puts the engine's copied text on the window's clipboard.
            var before = view.LastFrame!.FrameId;
            _ = connection.SendAsync(new KeyInput(view.Page, KeyAction.Down, "a", "a", Modifiers.Control, false, 0));
            RunUntil(window, () => view.LastFrame!.FrameId > before);
            _ = connection.SendAsync(new KeyInput(view.Page, KeyAction.Down, "c", "c", Modifiers.Control, false, 0));
            string? copied = null;
            RunUntil(window, () =>
            {
                var read = window.Clipboard!.TryGetTextAsync();
                Dispatcher.UIThread.RunJobs();
                copied = read.IsCompletedSuccessfully ? read.Result : null;
                return !string.IsNullOrEmpty(copied);
            });

            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var file = Path.Combine(ScreenshotFolder(), "demo", "selection.png");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            frame.Save(file, new PngBitmapEncoderOptions());
            window.Close();
            return (File: file, Connection: connection, Copied: copied);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
        Assert.False(string.IsNullOrWhiteSpace(result.Copied));
        Assert.Contains('\n', result.Copied);
    }

    [Fact]
    public async Task F12_docks_the_inspector_with_the_selected_heading_highlighted_and_its_styles()
    {
        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, Program.StartPageUrl) { Width = 1024, Height = 768 };
            var view = window.WebView;
            var devTools = window.DevTools;
            window.Show();
            RunUntil(window, () => IsDone(view, 1));

            window.ToggleDevTools();
            Assert.True(devTools.IsVisible);
            var html = Expand(window, () => devTools.Tree.Items.OfType<global::Avalonia.Controls.TreeViewItem>()
                .FirstOrDefault(i => i.Header is global::Avalonia.Controls.Border { Child: global::Avalonia.Controls.TextBlock { Inlines.Count: > 0 } }));
            var body = Expand(window, () => html.Items.OfType<global::Avalonia.Controls.TreeViewItem>().Skip(1).FirstOrDefault());
            var main = Expand(window, () => body.Items.OfType<global::Avalonia.Controls.TreeViewItem>().FirstOrDefault(i => i.Tag is long));
            global::Avalonia.Controls.TreeViewItem? heading = null;
            RunUntil(window, () => (heading = main.Items.OfType<global::Avalonia.Controls.TreeViewItem>().FirstOrDefault(i => i.Tag is long)) is not null);
            // The docked inspector makes the page shorter: the frame at the new size first, so the next one is the highlight's.
            RunUntil(window, () => IsDone(view, 1));

            var before = view.LastFrame!.FrameId;
            devTools.Tree.SelectedItem = heading;
            // The highlighted frame, and the styles pane with both answers (the matched rules, then the box model).
            RunUntil(window, () => view.LastFrame!.FrameId > before && IsDone(view, 1) && devTools.StylesPanel.Children.Count > 3
                && devTools.StylesPanel.Children.OfType<global::Avalonia.Controls.TextBlock>().Any(t => t.Text == "Box model"));
            Assert.True(IsDone(view, 1), "The highlighted frame does not fill the page surface.");
            Assert.Contains(devTools.StylesPanel.Children.OfType<global::Avalonia.Controls.TextBlock>(), t => t.Text == "Box model");
            Assert.True(devTools.StylesPanel.Children.Count > 3);
            Assert.Equal((long)heading!.Tag!, devTools.SelectedNodeId);

            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var file = Path.Combine(ScreenshotFolder(), "demo", "inspector.png");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            frame.Save(file, new PngBitmapEncoderOptions());

            window.ToggleDevTools();
            Assert.False(devTools.IsVisible);
            window.Close();
            return (File: file, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
    }

    [Fact]
    public async Task The_elements_tab_shows_a_shadow_host_with_its_shadow_root_opened()
    {
        var page = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "web-components", "shadow-dom.html")).AbsoluteUri;
        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, page) { Width = 1024, Height = 768 };
            var view = window.WebView;
            var devTools = window.DevTools;
            window.Show();
            RunUntil(window, () => IsDone(view, 1));
            window.ToggleDevTools();
            RunUntil(window, () => IsDone(view, 1));

            var html = Expand(window, () => devTools.Tree.Items.OfType<global::Avalonia.Controls.TreeViewItem>()
                .FirstOrDefault(i => HeaderText(i).StartsWith("<html", StringComparison.Ordinal)));
            var body = Expand(window, () => html.Items.OfType<global::Avalonia.Controls.TreeViewItem>()
                .FirstOrDefault(i => HeaderText(i).StartsWith("<body", StringComparison.Ordinal)));
            var card = Expand(window, () => body.Items.OfType<global::Avalonia.Controls.TreeViewItem>()
                .FirstOrDefault(i => HeaderText(i).StartsWith("<demo-card", StringComparison.Ordinal)));
            // The shadow root comes first, before the card's light DOM children (the slotted spans and paragraph).
            var shadowRoot = card.Items.OfType<global::Avalonia.Controls.TreeViewItem>().First();
            Assert.Equal("#shadow-root (open)", HeaderText(shadowRoot));
            Expand(window, () => shadowRoot);
            Assert.Contains(shadowRoot.Items.OfType<global::Avalonia.Controls.TreeViewItem>(), i => HeaderText(i).StartsWith("<slot", StringComparison.Ordinal)
                || HeaderText(i).StartsWith("<h2", StringComparison.Ordinal));
            // The shadow tree's heading selected (highlighted in the page): the tree scrolls the card, its shadow root and the
            // shadow tree's elements into view.
            var before = view.LastFrame!.FrameId;
            var last = shadowRoot.Items.OfType<global::Avalonia.Controls.TreeViewItem>().First(i => HeaderText(i).StartsWith("<h2", StringComparison.Ordinal));
            devTools.Tree.SelectedItem = last;
            RunUntil(window, () => view.LastFrame!.FrameId > before && IsDone(view, 1) && devTools.SelectedNodeId == (long)last.Tag!);
            var file = Save(window, "inspector-shadow-root.png");
            window.Close();
            return (File: file, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
    }

    // The text of a DOM tree item's header: the element's runs (<tag attributes>) or the text of any other node.
    private static string HeaderText(global::Avalonia.Controls.TreeViewItem item) =>
        item.Header is global::Avalonia.Controls.Border { Child: global::Avalonia.Controls.TextBlock text }
            ? text.Inlines is { Count: > 0 } inlines
                ? string.Concat(inlines.OfType<global::Avalonia.Controls.Documents.Run>().Select(r => r.Text))
                : text.Text ?? string.Empty
            : string.Empty;

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ManagedWebEngine.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }

    [Fact]
    public async Task The_console_tab_evaluates_with_an_object_preview_and_the_network_tab_lists_the_requests_of_a_reload()
    {
        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, Program.StartPageUrl) { Width = 1024, Height = 1200 };
            var view = window.WebView;
            var devTools = window.DevTools;
            window.Show();
            RunUntil(window, () => IsDone(view, 1));
            window.ToggleDevTools();
            RunUntil(window, () => IsDone(view, 1));

            devTools.Tabs.SelectedIndex = 1;
            // An uncaught error of a timer: its console line shows the stack below the message (#1449).
            devTools.ConsoleInput.Text = "setTimeout(function fromTimer() { null.answer; })";
            devTools.SubmitConsoleInput();
            RunUntil(window, () => devTools.ConsoleLines.GetLogicalDescendants().OfType<global::Avalonia.Controls.TextBlock>()
                .Any(t => t.Text is { } text && text.StartsWith("Uncaught TypeError", StringComparison.Ordinal) && text.Contains("at fromTimer", StringComparison.Ordinal)));

            // Console: a primitive and an object, expanded into its properties.
            devTools.ConsoleInput.Text = "document.title";
            devTools.SubmitConsoleInput();
            RunUntil(window, () => devTools.ConsoleLines.GetLogicalDescendants().OfType<global::Avalonia.Controls.TextBlock>().Any(t => t.Text == "\"Start\""));
            devTools.ConsoleInput.Text = "({ engine: 'ManagedWebEngine', tabs: 3, ready: true })";
            devTools.SubmitConsoleInput();
            global::Avalonia.Controls.TreeViewItem? item = null;
            RunUntil(window, () => (item = devTools.ConsoleLines.GetLogicalDescendants().OfType<global::Avalonia.Controls.TreeViewItem>()
                .FirstOrDefault(i => i.Header is "Object")) is not null);
            item!.IsExpanded = true;
            RunUntil(window, () => item.Items.OfType<global::Avalonia.Controls.TreeViewItem>().Any(i => i.Header is string text && text.StartsWith("engine", StringComparison.Ordinal)));
            var console = Save(window, "inspector-console.png");

            // Network: the reload's requests, the document selected with its response.
            devTools.Tabs.SelectedIndex = 2;
            view.Reload();
            RunUntil(window, () => IsDone(view, 1) && devTools.Requests.Items.Count > 0);
            devTools.Requests.SelectedIndex = 0;
            RunUntil(window, () => devTools.RequestDetail.Children.OfType<global::Avalonia.Controls.TextBlock>().Any(t => t.Text == "Response"));
            var network = Save(window, "inspector-network.png");
            window.Close();
            return (Files: new[] { console, network }, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.All(result.Files, file => Assert.True(new FileInfo(file).Length > 0));
    }

    [Fact]
    public async Task The_performance_tab_lists_the_long_task_of_a_click_and_the_memory_tab_shows_the_process_and_page_figures()
    {
        // A fixed name: the address bar in the screenshots stays the same from run to run.
        var page = Path.Combine(Path.GetTempPath(), "managedwebengine-long-task.html");
        await File.WriteAllTextAsync(page, """
            <!DOCTYPE html><title>Long task</title>
            <body style="font-family:sans-serif;margin:24px">
            <button id="busy" style="width:200px;height:40px" onclick="var end = performance.now() + 200; while (performance.now() < end) {}">Busy for 200 ms</button>
            </body>
            """, TestContext.Current.CancellationToken);
        try
        {
            var result = await Session.Dispatch(() =>
            {
                var connection = DemoEngine.Start();
                var window = new MainWindow(connection, new Uri(page).AbsoluteUri) { Width = 1024, Height = 768 };
                var view = window.WebView;
                var devTools = window.DevTools;
                var performance = devTools.Inspector.Performance;
                window.Show();
                RunUntil(window, () => IsDone(view, 1) && view.Title == "Long task");
                window.ToggleDevTools();
                devTools.Tabs.SelectedIndex = 4;
                RunUntil(window, () => IsDone(view, 1));

                static bool IsClickLoop(LongTask task) => task.Kind == LongTaskKind.Script && task.DurationMs >= 200;

                // A click on the button: its 200 ms loop is a long task, which the tab's next snapshot brings.
                view.Core.SendPointer(new WebViewPointerInput(PointerAction.Down, 100, 44, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1000));
                view.Core.SendPointer(new WebViewPointerInput(PointerAction.Up, 100, 44, MouseButton.Left, MouseButtons.None, Modifiers.None, 1050));
                // The click is numbered input: the tab shows its pointer latency too (#1460).
                RunUntil(window, () => performance.LongTasks.Any(IsClickLoop) && devTools.LongTasks.Items.Count > 0
                    && performance.InputLatencies.Any(l => l.Kind == InputKind.Pointer && l.Engine.Count > 0));
                Assert.Contains(performance.LongTasks, IsClickLoop);
                var performanceFile = Save(window, "inspector-performance.png");

                devTools.Tabs.SelectedIndex = 5;
                RunUntil(window, () => devTools.MemoryPanel.GetLogicalDescendants().OfType<global::Avalonia.Controls.TextBlock>().Any(t => t.Text == "Process"));
                Assert.False(performance.IsActive);
                var memoryFile = Save(window, "inspector-memory.png");
                window.Close();
                return (Files: new[] { performanceFile, memoryFile }, Connection: connection);
            }, TestContext.Current.CancellationToken);

            await result.Connection.DisposeAsync();

            Assert.All(result.Files, file => Assert.True(new FileInfo(file).Length > 0));
        }
        finally
        {
            File.Delete(page);
        }
    }

    [Fact]
    public async Task The_sources_tab_shows_a_page_paused_on_a_breakpoint_with_its_call_stack_and_scopes()
    {
        var page = Path.Combine(Path.GetTempPath(), $"mwe-debugger-{Guid.NewGuid():N}.html");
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
            var result = await Session.Dispatch(() =>
            {
                var connection = DemoEngine.Start();
                var window = new MainWindow(connection, new Uri(page).AbsoluteUri) { Width = 1024, Height = 768 };
                var view = window.WebView;
                var devTools = window.DevTools;
                window.Show();
                RunUntil(window, () => IsDone(view, 1));
                window.ToggleDevTools();
                devTools.Tabs.SelectedIndex = 3;
                // The page was loaded before the inspector opened: its scripts are debuggable after a reload.
                view.Reload();
                RunUntil(window, () => IsDone(view, 1) && devTools.ScriptList.Items.Count > 0);

                // A breakpoint on "var doubled" (its line in the page, as the source view numbers it): the next tick pauses there.
                var script = (DebuggerScriptParsed)((global::Avalonia.Controls.ListBoxItem)devTools.ScriptList.Items[0]!).Tag!;
                var line = script.LineOffset + 1 + Array.FindIndex(script.Source.Split('\n'), l => l.Contains("var doubled", StringComparison.Ordinal));
                devTools.ToggleBreakpoint(line);
                RunUntil(window, () => devTools.PausedBanner.IsVisible
                    && devTools.Scopes.Items.OfType<global::Avalonia.Controls.TreeViewItem>().FirstOrDefault() is { } local
                    && local.Items.OfType<global::Avalonia.Controls.TreeViewItem>().Any(i => i.Header is string text && text.StartsWith("count", StringComparison.Ordinal)));
                Assert.True(devTools.PausedBanner.IsVisible, $"Not paused; line offset {script.LineOffset}, breakpoint on line {line}.");
                Assert.StartsWith("tick", (string)((global::Avalonia.Controls.ListBoxItem)devTools.CallStack.Items[0]!).Content!, StringComparison.Ordinal);
                var file = Save(window, "inspector-sources.png");

                devTools.ToggleBreakpoint(line);
                devTools.ResumeOrPause();
                RunUntil(window, () => !devTools.PausedBanner.IsVisible);
                window.Close();
                return (File: file, Connection: connection);
            }, TestContext.Current.CancellationToken);

            await result.Connection.DisposeAsync();

            Assert.True(new FileInfo(result.File).Length > 0);
        }
        finally
        {
            File.Delete(page);
        }
    }

    [Fact]
    public async Task The_media_source_sample_of_the_start_page_shows_its_form_video_box_and_log()
    {
        // The start page links the sample, which the demo's build puts next to it (#1205). Its initial state needs neither
        // the network nor a media backend: the fields with the public fragmented MP4 and its type, the buttons, the empty
        // video box and the log. Loading it is covered by the Core and contract tests of the MSE path.
        Assert.Contains("href=\"MediaSourceSample.html\"", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StartPage.html")));
        var sampleUrl = new Uri(Path.Combine(AppContext.BaseDirectory, "MediaSourceSample.html")).AbsoluteUri;

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, sampleUrl) { Width = 1024, Height = 900 };
            var view = window.WebView;
            var lines = new List<string>();
            view.ConsoleMessageReceived += (_, e) => lines.Add(e.Text);
            window.Show();
            RunUntil(window, () => IsDone(view, 1) && lines.Contains("media-source-sample: ready"));
            var file = Save(window, "media-source-sample.png");
            var title = window.Title;
            window.Close();
            return (File: file, Lines: lines, Title: title, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
        Assert.Contains("media-source-sample: ready", result.Lines);
        Assert.Equal("Media Source Extensions sample - ManagedWebEngine Demo", result.Title);
    }

    [Fact]
    public async Task The_picture_in_picture_sample_opens_the_always_on_top_window_with_the_running_video()
    {
        // The start page links the sample (#1508). The test backend stands in for GStreamer: its clip (320 × 180) is a file next
        // to the test, named with the sample's src parameter. P asks for Picture-in-Picture (a key press is a user gesture);
        // the web view opens its window, which shows the video's frames; its close button leaves Picture-in-Picture.
        Assert.Contains("href=\"PictureInPictureSample.html\"", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StartPage.html")));
        var folder = Directory.CreateTempSubdirectory("mwe-pip-").FullName;
        try
        {
            var clip = Path.Combine(folder, "clip.test");
            await File.WriteAllBytesAsync(clip, TestDoubles.TestMediaBackend.CreateResource(320, 180, 30), TestContext.Current.CancellationToken);
            var sampleUrl = new Uri(Path.Combine(AppContext.BaseDirectory, "PictureInPictureSample.html")).AbsoluteUri
                + "?src=" + Uri.EscapeDataString(new Uri(clip).AbsoluteUri);

            var result = await Session.Dispatch(() =>
            {
                var connection = ManagedWebEngine.Core.InProcessEngine.Start(DemoEngine.Services() with { Media = new TestDoubles.TestMediaBackend() });
                var window = new MainWindow(connection, sampleUrl) { Width = 1024, Height = 900 };
                var view = window.WebView;
                var lines = new List<string>();
                view.ConsoleMessageReceived += (_, e) => lines.Add(e.Text);
                window.Show();
                RunUntil(window, () => IsDone(view, 1) && lines.Contains("pip-sample: loaded 320x180"));
                view.Core.SendKey(new WebViewKeyInput(KeyAction.Down, "p", "KeyP", Modifiers.None));
                view.Core.SendKey(new WebViewKeyInput(KeyAction.Up, "p", "KeyP", Modifiers.None));
                RunUntil(window, () => view.PictureInPicture is { } open && open.Picture.Source is not null && open.Picture.Bounds.Width > 0);
                var pip = view.PictureInPicture;
                Assert.NotNull(pip);
                var file = Save(pip, "picture-in-picture.png");
                // The sample page behind it, with its log of the window's size.
                RunUntil(window, () => lines.Contains("pip-sample: window 320x180"));
                var sample = Save(window, "picture-in-picture-sample.png");
                var topmost = pip.Topmost;
                pip.Close();
                RunUntil(window, () => lines.Contains("pip-sample: leavepictureinpicture"));
                var closed = view.PictureInPicture is null && !view.Core.IsPictureInPicture;
                window.Close();
                return (File: file, Sample: sample, Lines: lines, Topmost: topmost, Closed: closed, Connection: connection);
            }, TestContext.Current.CancellationToken);

            await result.Connection.DisposeAsync();
            Assert.True(new FileInfo(result.File).Length > 0);
            Assert.True(new FileInfo(result.Sample).Length > 0);
            Assert.True(result.Topmost);
            Assert.True(result.Closed);
            Assert.Contains("pip-sample: window 320x180", result.Lines);
            Assert.Contains("pip-sample: enterpictureinpicture", result.Lines);
            Assert.Contains("pip-sample: leavepictureinpicture", result.Lines);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task The_encrypted_media_sample_runs_the_clear_key_license_exchange_until_the_key_is_usable()
    {
        // The start page links the sample (#1206). On opening it runs the Clear Key license exchange, which needs no network:
        // requestMediaKeySystemAccess, setMediaKeys, the session's license request and the license with the form's key, until
        // the key is "usable". The capability check needs a media backend that takes MP4 segments: the test backend stands in
        // for GStreamer, which the test machine may lack. Playing the encrypted video is covered by the Core and contract tests.
        Assert.Contains("href=\"EncryptedMediaSample.html\"", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StartPage.html")));
        var sampleUrl = new Uri(Path.Combine(AppContext.BaseDirectory, "EncryptedMediaSample.html")).AbsoluteUri;

        var result = await Session.Dispatch(() =>
        {
            var connection = ManagedWebEngine.Core.InProcessEngine.Start(DemoEngine.Services() with { Media = new TestDoubles.TestMediaBackend() });
            var window = new MainWindow(connection, sampleUrl) { Width = 1024, Height = 1000 };
            var view = window.WebView;
            var lines = new List<string>();
            view.ConsoleMessageReceived += (_, e) => lines.Add(e.Text);
            window.Show();
            RunUntil(window, () => IsDone(view, 1) && lines.Exists(line => line.StartsWith("encrypted-media-sample: ", StringComparison.Ordinal)));
            var file = Save(window, "encrypted-media-sample.png");
            var title = window.Title;
            window.Close();
            return (File: file, Lines: lines, Title: title, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
        Assert.Contains("encrypted-media-sample: keystatuseschange: ad13f9ea2be698b875f504a8e3ccea64 usable", result.Lines);
        Assert.Equal("Encrypted Media Extensions sample - ManagedWebEngine Demo", result.Title);
    }

    [Fact]
    public async Task The_webgpu_sample_of_the_start_page_draws_its_cube_and_shows_the_compute_result()
    {
        // The start page links the sample, which the demo's build puts next to it (#1219).
        Assert.Contains("href=\"WebGpuSample.html\"", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StartPage.html")));
        var sampleUrl = new Uri(Path.Combine(AppContext.BaseDirectory, "WebGpuSample.html")).AbsoluteUri;

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, sampleUrl) { Width = 1024, Height = 900 };
            var view = window.WebView;
            var lines = new List<string>();
            view.ConsoleMessageReceived += (_, e) => lines.Add(e.Text);
            window.Show();

            // With an adapter (a driver of the machine, or the SwiftShader tests/webgpu-probe.sh sets up) the sample logs its
            // compute result, then "drawn" after three frames of the cube; without one it says so and stops.
            RunUntil(window, () => lines.Contains("webgpu-sample: no adapter") || lines.Contains("webgpu-sample: drawn"));
            var drawnFrame = view.LastFrame;
            if (lines.Contains("webgpu-sample: drawn"))
            {
                // A frame after the third one shows the cube.
                RunUntil(window, () => view.LastFrame is { } last && !ReferenceEquals(last, drawnFrame) && !view.IsLoading);
            }

            var file = Save(window, "webgpu-sample.png");
            window.Close();
            return (File: file, Lines: lines, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
        Assert.True(result.Lines.Contains("webgpu-sample: no adapter")
            || (result.Lines.Contains("webgpu-sample: compute 1, 2, 5, 10, 17, 26, 37, 50, 65, 82, 101, 122, 145, 170, 197, 226")
                && result.Lines.Contains("webgpu-sample: drawn")),
            string.Join("\n", result.Lines));
    }

    [Fact]
    public async Task The_webgl2_sample_of_the_start_page_draws_or_says_webgl2_is_not_available()
    {
        // The start page links the sample, which the demo's build puts next to it (#1221).
        Assert.Contains("href=\"WebGl2Sample.html\"", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StartPage.html")));
        var sampleUrl = new Uri(Path.Combine(AppContext.BaseDirectory, "WebGl2Sample.html")).AbsoluteUri;

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, sampleUrl) { Width = 1024, Height = 700 };
            var view = window.WebView;
            var lines = new List<string>();
            view.ConsoleMessageReceived += (_, e) => lines.Add(e.Text);
            window.Show();

            // With GLES 3 (ANGLE, Mesa) the sample draws and logs "drawn"; without it, it says WebGL 2 is not available.
            // The inline script runs while the page parses, so the frame after the load shows its status line.
            RunUntil(window, () => lines.Any(l => l.StartsWith("webgl2-sample:", StringComparison.Ordinal)) && !view.IsLoading
                && view.LastFrame is not null);
            var file = Save(window, "webgl2-sample.png");
            window.Close();
            return (File: file, Lines: lines, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
        Assert.True(result.Lines.Contains("webgl2-sample: drawn") || result.Lines.Contains("webgl2-sample: not available"),
            string.Join("\n", result.Lines));
    }

    [Fact]
    public async Task The_image_cache_sample_of_the_start_page_shows_its_images_one_after_another()
    {
        // The start page links the sample (#1466). Forty images of 1200 x 840 pixels (about 4 MB each once decoded, about 160 MB
        // together, more than the image cache's 128 MiB) are shown one after another, each removed for the next; the last one
        // stays. The Memory tab of F12 shows the decoded images: all forty, their bytes under the limit.
        Assert.Contains("href=\"ImageCacheSample.html\"", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StartPage.html")));
        var sampleUrl = new Uri(Path.Combine(AppContext.BaseDirectory, "ImageCacheSample.html")).AbsoluteUri + "?start&count=40";

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, sampleUrl) { Width = 1024, Height = 900 };
            var view = window.WebView;
            var devTools = window.DevTools;
            var memory = devTools.Inspector.Memory;
            var lines = new List<string>();
            // The frame shown when the last image had loaded: only a later frame shows it.
            long? doneAfter = null;
            view.ConsoleMessageReceived += (_, e) =>
            {
                if (e.Text.StartsWith("image-cache-sample: ", StringComparison.Ordinal))
                {
                    lines.Add(e.Text);
                    if (e.Text == "image-cache-sample: done")
                    {
                        doneAfter = view.LastFrame?.FrameId ?? 0;
                    }
                }
            };
            window.Show();
            RunUntil(window, () => doneAfter is { } after && view.LastFrame!.FrameId > after && IsDone(view, 1));

            // The Memory tab: its next snapshot counts the forty images.
            window.ToggleDevTools();
            devTools.Tabs.SelectedIndex = 5;
            RunUntil(window, () => memory.Content is { DecodedImages: 40 } && IsDone(view, 1));
            var bytes = memory.Content!.Value.DecodedImageBytes;
            var file = Save(window, "image-cache-sample.png");
            window.Close();
            return (Lines: lines, Bytes: bytes, File: file, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();
        // Every image loaded, none failed; the Memory tab counted all forty as decoded.
        Assert.Equal(Enumerable.Range(1, 40).Select(i => $"image-cache-sample: loaded {i}").Append("image-cache-sample: done"), result.Lines);
        Assert.InRange(result.Bytes ?? 0, 1200L * 840 * 4, 128L * 1024 * 1024);
        Assert.True(new FileInfo(result.File).Length > 0);
    }

    [Fact]
    public async Task The_incremental_layout_sample_of_the_start_page_times_its_changes()
    {
        // The start page links the sample (#1479): the page of the DomChange benchmark with a layout root. With ?start=1 it makes
        // one change of each kind (typing, an inserted item, a switched class, a line added to the box of a fixed size) and
        // logs the mean time of their layout; the panel shows the last one.
        Assert.Contains("href=\"IncrementalLayoutSample.html\"", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StartPage.html")));
        var sampleUrl = new Uri(Path.Combine(AppContext.BaseDirectory, "IncrementalLayoutSample.html")).AbsoluteUri + "?start=1";

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, sampleUrl) { Width = 1024, Height = 768 };
            var view = window.WebView;
            var lines = new List<string>();
            long? doneAfter = null;
            view.ConsoleMessageReceived += (_, e) =>
            {
                if (e.Text.StartsWith("incremental-layout-sample: ", StringComparison.Ordinal))
                {
                    lines.Add(e.Text);
                    if (e.Text == "incremental-layout-sample: done")
                    {
                        doneAfter = view.LastFrame?.FrameId ?? 0;
                    }
                }
            };
            window.Show();
            RunUntil(window, () => doneAfter is { } after && view.LastFrame!.FrameId > after && IsDone(view, 1));
            var file = Save(window, "incremental-layout-sample.png");
            window.Close();
            return (Lines: lines, File: file, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();
        Assert.Equal(["type", "insert", "toggle", "grow", "done"],
            result.Lines.Select(line => line["incremental-layout-sample: ".Length..].Split(' ')[0]));
        Assert.True(new FileInfo(result.File).Length > 0);
    }

    [Fact]
    public async Task The_webcodecs_sample_of_the_start_page_lists_the_codecs_and_runs_vp8_both_ways_where_the_system_has_it()
    {
        // The start page links the sample (#1512): a table of what isConfigSupported says for this system's codecs, then VP8
        // both ways between two canvases where GStreamer has it. Without GStreamer every codec says no and the status line
        // says so; with it, 30 chunks come out and 30 frames come back with their timestamps.
        Assert.Contains("href=\"WebCodecsSample.html\"", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StartPage.html")));
        var sampleUrl = new Uri(Path.Combine(AppContext.BaseDirectory, "WebCodecsSample.html")).AbsoluteUri;

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, sampleUrl) { Width = 1024, Height = 768 };
            var view = window.WebView;
            string? status = null;
            long? doneAfter = null;
            view.ConsoleMessageReceived += (_, e) =>
            {
                if (status is null && e.Text.StartsWith("webcodecs-sample: ", StringComparison.Ordinal))
                {
                    status = e.Text["webcodecs-sample: ".Length..];
                    doneAfter = view.LastFrame?.FrameId ?? 0;
                }
            };
            window.Show();
            // The status can come before the first frame: then any frame after it shows it.
            RunUntil(window, () => doneAfter is { } after && view.LastFrame is { } last && last.FrameId > after && IsDone(view, 1));
            var file = Save(window, "webcodecs-sample.png");
            window.Close();
            return (Status: status, File: file, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();
        Assert.Contains(result.Status, new[]
        {
            "VP8 is not supported on this system: no round trip.",
            "30 chunks (first key), 30 decoded frames, timestamps kept",
        });
        Assert.True(new FileInfo(result.File).Length > 0);
    }

    [Fact]
    public async Task The_drag_and_drop_sample_of_the_start_page_lists_a_file_dropped_from_the_computer()
    {
        // The start page links the sample, which the demo's build puts next to it (#1424). A file dropped from the computer onto
        // its upload area goes by its path through the view, the engine reads it, and the page lists its name, type, size and
        // first bytes.
        Assert.Contains("href=\"DragAndDropSample.html\"", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StartPage.html")));
        var sampleUrl = new Uri(Path.Combine(AppContext.BaseDirectory, "DragAndDropSample.html")).AbsoluteUri;
        var folder = Directory.CreateTempSubdirectory("mwe-demo-drop-").FullName;
        var path = Path.Combine(folder, "notes.txt");
        await File.WriteAllTextAsync(path, "Hello, drop!", TestContext.Current.CancellationToken);

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, sampleUrl) { Width = 1024, Height = 700 };
            var view = window.WebView;
            var lines = new List<string>();
            // The frame shown when the page has listed the dropped file: only a later frame shows the list.
            long? listedAfter = null;
            view.ConsoleMessageReceived += (_, e) =>
            {
                lines.Add(e.Text);
                if (e.Text.StartsWith("drag-and-drop-sample: dropped", StringComparison.Ordinal))
                {
                    listedAfter = view.LastFrame?.FrameId ?? 0;
                }
            };
            window.Show();
            RunUntil(window, () => IsDone(view, 1) && lines.Contains("drag-and-drop-sample: ready"));

            // The upload area lies below the headings, about 110 to 180 px from the top of the page.
            var allowed = DragEffects.Copy | DragEffects.Move | DragEffects.Link;
            view.DragFromSystem(ExternalDragAction.Enter, new Point(200, 140), [path], allowed, null);
            view.DragFromSystem(ExternalDragAction.Over, new Point(200, 140), [path], allowed, null);
            view.DragFromSystem(ExternalDragAction.Drop, new Point(200, 140), [path], allowed, null);
            RunUntil(window, () => listedAfter is { } shown && view.LastFrame!.FrameId > shown && IsDone(view, 1));
            var file = Save(window, "drag-and-drop-sample.png");
            // The screenshot shows the result: the file's line (dark text) under the upload area, whose border is grey again,
            // not the blue of the dragover highlight. Window pixels: the page starts below the 46 px tool bar.
            using var shot = new Bitmap(file);
            var listed = Pixels(shot, new PixelRect(16, 226, 440, 14)).Any(pixel => pixel.R < 90 && pixel.G < 90 && pixel.B < 90);
            var highlighted = Pixels(shot, new PixelRect(16, 150, 3, 80)).Any(pixel => pixel.B > pixel.R + 60);
            window.Close();
            return (Lines: lines, Listed: listed, Highlighted: highlighted, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();
        Directory.Delete(folder, recursive: true);

        Assert.Contains("drag-and-drop-sample: dropped 1", result.Lines);
        Assert.True(result.Listed, "The screenshot shows no line of the dropped file under the upload area.");
        Assert.False(result.Highlighted, "The screenshot shows the upload area still highlighted by the dragover.");
    }

    [Fact]
    public async Task The_linux_check_page_the_start_page_links_shows_the_session_and_logs_that_it_is_ready()
    {
        // The start page links the check page, which the demo's build puts next to it (#1461). The session comes in the address,
        // here a fixed one: the real one is read from the environment of the machine (DemoLog.WithSession, tested in DemoLogSessionTests).
        Assert.Contains("href=\"LinuxCheck.html\"", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StartPage.html")));
        var pageUrl = new Uri(Path.Combine(AppContext.BaseDirectory, "LinuxCheck.html")).AbsoluteUri
            + "?session=Wayland%20(%C3%BCber%20XWayland)&xdg=wayland&wayland=wayland-0&display=%3A0&scaling=1.25";

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, pageUrl) { Width = 1024, Height = 900 };
            var view = window.WebView;
            var lines = new List<string>();
            view.ConsoleMessageReceived += (_, e) => lines.Add(e.Text);
            window.Show();
            RunUntil(window, () => IsDone(view, 1) && lines.Contains("linux-check: ready"));
            Save(window, "linux-check.png");
            window.Close();
            return (Lines: lines, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.Contains(result.Lines, line => line.StartsWith("linux-check: session Wayland (über XWayland), scaling 1.25, devicePixelRatio ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_fullscreen_sample_puts_its_player_and_the_window_into_fullscreen_with_the_hint_and_esc_leaves_it()
    {
        // The start page links the sample (#1507): a player of its own whose button calls requestFullscreen(). A click on it
        // (user activation) puts the player into fullscreen; the window goes fullscreen without its toolbar and the view without its
        // scrollbar, and shows the hint
        // "Esc zum Beenden" (here longer than the test runs, so the screenshot shows it). Esc gives the window and the page back.
        Assert.Contains("href=\"FullscreenSample.html\"", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StartPage.html")));
        var sampleUrl = new Uri(Path.Combine(AppContext.BaseDirectory, "FullscreenSample.html")).AbsoluteUri;

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, sampleUrl) { Width = 1024, Height = 768, FullscreenHintDuration = TimeSpan.FromHours(1) };
            var view = window.WebView;
            var lines = new List<string>();
            view.ConsoleMessageReceived += (_, e) => lines.Add(e.Text);
            window.Show();
            RunUntil(window, () => IsDone(view, 1));
            var sample = Save(window, "fullscreen-sample.png");

            _ = connection.SendAsync(new EvaluateScript(view.Page, 1, """
                document.addEventListener('fullscreenchange', () => console.log('fullscreen ' + (document.fullscreenElement ? document.fullscreenElement.id : 'none')));
                const r = document.getElementById('fullscreen').getBoundingClientRect();
                console.log('button ' + Math.round(r.left + r.width / 2) + ' ' + Math.round(r.top + r.height / 2));
                """, true, false, null));
            RunUntil(window, () => lines.Any(line => line.StartsWith("button ", StringComparison.Ordinal)));
            var at = lines.First(line => line.StartsWith("button ", StringComparison.Ordinal)).Split(' ');
            var (x, y) = (float.Parse(at[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(at[2], System.Globalization.CultureInfo.InvariantCulture));
            _ = connection.SendAsync(new PointerInput(view.Page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, 0));
            _ = connection.SendAsync(new PointerInput(view.Page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, Modifiers.None, 50));
            RunUntil(window, () => lines.Contains("fullscreen player") && window.WindowState == global::Avalonia.Controls.WindowState.FullScreen && LayOut(window) && IsDone(view, 1));
            var entered = (State: window.WindowState, Hint: window.FullscreenHint.IsVisible, view.Core.IsFullscreen, Scrollbar: view.ScrollBar.IsVisible);
            var fullscreen = Save(window, "fullscreen.png");

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            RunUntil(window, () => lines.Contains("fullscreen none") && window.WindowState != global::Avalonia.Controls.WindowState.FullScreen);
            var left = (State: window.WindowState, Hint: window.FullscreenHint.IsVisible, view.Core.IsFullscreen, Scrollbar: view.ScrollBar.IsVisible);
            window.Close();
            return (Entered: entered, Left: left, Files: new[] { sample, fullscreen }, Lines: lines, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();
        Assert.Equal((global::Avalonia.Controls.WindowState.FullScreen, true, true, false), result.Entered);
        Assert.Equal((global::Avalonia.Controls.WindowState.Normal, false, false, true), result.Left);
        Assert.Equal(["fullscreen player", "fullscreen none"], result.Lines.Where(line => line.StartsWith("fullscreen ", StringComparison.Ordinal)));
        Assert.All(result.Files, file => Assert.True(new FileInfo(file).Length > 0));
    }

    [Fact]
    public async Task A_confirm_of_the_page_shows_the_demos_dialog_and_its_answer_goes_back_to_the_script_and_print_opens_the_print_preview()
    {
        // The page draws first and asks once it is loaded, so the screenshot shows the page under the dialog (#1271). The test
        // starts the question after the view saw the load complete: a timer of the page could ask before the engine reports
        // Complete, and the open confirm would hold that back until the test's wait ran out.
        // A fixed name: the address bar in the screenshot stays the same from run to run.
        var page = Path.Combine(Path.GetTempPath(), "managedwebengine-js-dialog.html");
        File.WriteAllText(page, """
            <!DOCTYPE html><title>Drafts</title>
            <body style="font-family:sans-serif;margin:24px"><h1>Drafts</h1><p>One draft, last saved 5 minutes ago.</p>
            <script>
              function ask() {
                console.log('confirm ' + confirm('Delete the draft "Holiday plans"?'));
                print();
              }
            </script></body>
            """);
        var pdfFolder = Directory.CreateTempSubdirectory("mwe-demo-print-").FullName;
        try
        {
            var result = await Session.Dispatch(() =>
            {
                var connection = DemoEngine.Start();
                var window = new MainWindow(connection, new Uri(page).AbsoluteUri) { Width = 900, Height = 600 };
                var view = window.WebView;
                var lines = new List<string>();
                view.ConsoleMessageReceived += (_, e) => lines.Add(e.Text);
                // Printing to PDF (#1301): every route asks for a file; each print goes into a file of its own.
                var pdfs = new List<string>();
                // The print preview (#1485): Ctrl+P, "Drucken…" and window.print() open it; its system print dialog is a fake that
                // prints, and the check for it says yes.
                var printed = new List<string>();
                var headers = new List<bool>();
                var previews = new List<PrintPreviewDialog>();
                view.PrintPreviewOpening = preview =>
                {
                    previews.Add(preview);
                    preview.SystemPrintAvailable = () => Task.FromResult(true);
                    preview.Printer = options =>
                    {
                        printed.Add(options!.Title);
                        headers.Add(options.HeadersAndFooters);
                        return Task.FromResult(SystemPrintResult.Printed);
                    };
                };
                window.ChoosePdfPath = name =>
                {
                    var path = Path.Combine(pdfFolder, $"{pdfs.Count + 1}-{name}");
                    pdfs.Add(path);
                    return Task.FromResult<string?>(path);
                };
                window.Show();

                WaitFor(window, () => IsDone(view, 1), "the loaded page");
                _ = connection.SendAsync(new EvaluateScript(view.Page, 1, "setTimeout(ask)", true, false, null));
                WaitFor(window, () => window.ScriptDialog.Open is not null && view.LastFrame is not null, "the confirm dialog");
                var dialog = window.ScriptDialog.Open;
                Assert.NotNull(dialog);
                Assert.Equal(JavaScriptDialogKind.Confirm, dialog.Kind);
                Assert.Equal("Delete the draft \"Holiday plans\"?", dialog.Message);
                // A file page has an opaque origin: the dialog says "This page says", as Chrome does.
                Assert.Equal("null", dialog.Origin);
                var file = Save(window, "js-dialog.png");

                window.ScriptDialog.Close(accept: true);

                // window.print() after the confirm opens the print preview (#1485); "Drucken" there prints through the system dialog.
                // The preview is waited for first: the confirm's console line may come only once the page's script goes on.
                WaitFor(window, () => previews.Count == 1 && previews[0].IsVisible && previews[0].IsPrinterAvailable && !previews[0].IsBusy,
                    "the preview of window.print()");
                previews[0].PrintButton.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent));
                WaitFor(window, () => printed.Count == 1 && !previews[0].IsVisible, "the first print and the preview closed");
                WaitFor(window, () => lines.Contains("confirm true"), "the confirm's answer in the console");
                // Ctrl+P and the menu entry "Drucken…" open the preview too; its "Kopf- und Fußzeilen" asks for headers and footers.
                window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
                WaitFor(window, () => previews.Count == 2 && previews[1].IsVisible && previews[1].IsPrinterAvailable && !previews[1].IsBusy,
                    "the preview of Ctrl+P");
                previews[1].Close();
                window.PrintMenuItem.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.MenuItem.ClickEvent));
                WaitFor(window, () => previews.Count == 3 && previews[2].IsVisible && previews[2].IsPrinterAvailable && !previews[2].IsBusy,
                    "the preview of the menu entry");
                previews[2].HeadersBox.IsChecked = true;
                WaitFor(window, () => !previews[2].IsBusy, "the preview with headers and footers");
                previews[2].PrintButton.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent));
                WaitFor(window, () => printed.Count == 2 && !previews[2].IsVisible, "the second print and the preview closed");
                // "Kopf- und Fußzeilen" of the menu (#1455): checked, "Als PDF drucken…" asks for a file and prints with them.
                window.HeadersAndFootersMenuItem.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.MenuItem.ClickEvent));
                window.PrintToPdfMenuItem.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.MenuItem.ClickEvent));
                WaitFor(window, () => pdfs.Count == 1 && File.Exists(pdfs[0]) && window.Notice is { } shown && shown.Contains(Path.GetFileName(pdfs[0]), StringComparison.Ordinal),
                    "the PDF of \"Als PDF drucken…\" and its notice");
                var notice = window.Notice;
                // "Cache leeren" (#1431) clears the engine's HTTP cache; the page stays as it is.
                window.ClearCacheMenuItem.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.MenuItem.ClickEvent));
                // The window's menu "⋮" with both print entries, "Kopf- und Fußzeilen" checked and "Cache leeren".
                window.MenuButton.Flyout!.ShowAt(window.MenuButton);
                WaitFor(window, () => window.MenuButton.Flyout.IsOpen, "the open menu");
                var menu = Save(window, "print-menu.png");
                window.MenuButton.Flyout.Hide();
                window.Close();
                var headersChecked = window.HeadersAndFootersMenuItem.IsChecked;
                return (File: file, Menu: menu, Lines: lines, Pdfs: pdfs, Printed: printed, Headers: headers, HeadersChecked: headersChecked, Notice: notice,
                    Connection: connection);
            }, TestContext.Current.CancellationToken);

            await result.Connection.DisposeAsync();

            Assert.True(new FileInfo(result.File).Length > 0);
            Assert.True(new FileInfo(result.Menu).Length > 0);
            Assert.Contains("confirm true", result.Lines);
            Assert.Equal(["Drafts", "Drafts"], result.Printed);
            Assert.Equal([false, true], result.Headers);
            Assert.True(result.HeadersChecked);
            Assert.Equal(["1-Drafts.pdf"], result.Pdfs.Select(Path.GetFileName));
            Assert.All(result.Pdfs, pdf => Assert.Equal("%PDF-"u8.ToArray(), File.ReadAllBytes(pdf)[..5]));
            Assert.Equal("Als PDF gespeichert: 1-Drafts.pdf (1 Seite)", result.Notice);
        }
        finally
        {
            File.Delete(page);
            Directory.Delete(pdfFolder, recursive: true);
        }
    }

    [Fact]
    public async Task The_print_preview_shows_the_pages_in_view_its_options_change_them_and_its_pdf_has_the_same_pages()
    {
        // Six pages, each section on a page of its own (break-before: page). A fixed name: the title stays the same.
        var page = Path.Combine(Path.GetTempPath(), "managedwebengine-print-preview.html");
        File.WriteAllText(page, """
            <!DOCTYPE html><title>Report</title>
            <style>
              body { font-family: sans-serif; margin: 0 }
              section { break-before: page; } section:first-child { break-before: auto; }
              h1 { font-size: 40px; color: #1a5fb4 } p { font-size: 18px; line-height: 1.5 }
              .band { height: 120px; background: #e8f0fb }
            </style>
            <section><h1>Page 1</h1><div class="band"></div><p>The print preview renders only the pages in view. <a href="https://report.test/page-1">Page 1 link</a></p></section>
            <section><h1>Page 2</h1><div class="band"></div><p>Second page. <a href="https://report.test/page-2">Page 2 link</a></p></section>
            <section><h1>Page 3</h1><div class="band"></div><p>Third page. <a href="https://report.test/page-3">Page 3 link</a></p></section>
            <section><h1>Page 4</h1><div class="band"></div><p>Fourth page. <a href="https://report.test/page-4">Page 4 link</a></p></section>
            <section><h1>Page 5</h1><div class="band"></div><p>Fifth page. <a href="https://report.test/page-5">Page 5 link</a></p></section>
            <section><h1>Page 6</h1><div class="band"></div><p>Sixth page. <a href="https://report.test/page-6">Page 6 link</a></p></section>
            """);
        var pdfFolder = Directory.CreateTempSubdirectory("mwe-demo-preview-").FullName;
        try
        {
            var result = await Session.Dispatch(() =>
            {
                var connection = DemoEngine.Start();
                var window = new MainWindow(connection, new Uri(page).AbsoluteUri) { Width = 900, Height = 600 };
                var view = window.WebView;
                PrintPreviewDialog? opened = null;
                string? pdf = null;
                // No system print dialog here: "Drucker" is greyed out, "Als PDF speichern" asks for a file in the test's folder.
                view.PrintPreviewOpening = dialog =>
                {
                    opened = dialog;
                    dialog.SystemPrintAvailable = () => Task.FromResult(false);
                    dialog.ChoosePdfPath = name => Task.FromResult<string?>(pdf = Path.Combine(pdfFolder, name));
                };
                window.Show();
                RunUntil(window, () => IsDone(view, 1));

                window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
                RunUntil(window, () => opened is { IsVisible: true, IsBusy: false, PrinterHint: not null } shown && shown.RenderedPages.Count > 0);
                var preview = opened!;
                Assert.False(preview.IsPrinterAvailable);
                Assert.True(preview.IsPdf);
                Assert.Equal(6, preview.TotalPages);
                Assert.Equal([1, 2, 3, 4, 5, 6], preview.PageNumbers);
                // Only the pages in view have images.
                var firstRendered = preview.RenderedPages;
                Assert.Contains(1, firstRendered);
                Assert.True(firstRendered.Count < 6, $"Rendered: {string.Join(",", firstRendered)}");
                Assert.Equal("Seite 1 von 6", preview.PageLabel);
                var screenshot = Save(preview, "print-preview.png");

                // The navigation goes to page 5 and renders it.
                preview.GoToPage(4);
                RunUntil(preview, () => !preview.IsBusy && preview.PageImage(5) is not null);
                Assert.Equal("Seite 5 von 6", preview.PageLabel);

                // Landscape, pages 2-4 and backgrounds: three landscape pages.
                preview.OrientationBox.SelectedIndex = 1;
                preview.PagesBox.Text = "2-4";
                preview.BackgroundsBox.IsChecked = true;
                RunUntil(preview, () => !preview.IsBusy && preview.PageNumbers.Count == 3 && preview.PageImage(2) is not null);
                Assert.Equal([2, 3, 4], preview.PageNumbers);
                Assert.Equal(PdfOrientation.Landscape, preview.Options.Orientation);
                var shown = preview.PageImage(2)!;
                Assert.True(shown.WidthMm > shown.HeightMm, $"{shown.WidthMm} x {shown.HeightMm} mm");
                // Every shown page in view once, then its image is pixel for pixel the page of the raster print (the print path of the
                // system dialog) with the same options at the same resolution. With the PDF's page count, sizes and pages below, this
                // stands for "the PDF has the preview's page images": the repository has no PDF rasterizer, and the owner accepted this
                // proof instead of adding one (#1485, 2026-12-26).
                foreach (var index in new[] { 1, 2 })
                {
                    preview.GoToPage(index);
                    RunUntil(preview, () => !preview.IsBusy && preview.PageImage(preview.PageNumbers[index]) is not null);
                }

                var raster = new Dictionary<int, byte[]>();
                var rastering = view.Core.PrintToRasterAsync(preview.Options, 0.6f, band =>
                {
                    if (band.Top == 0)
                    {
                        raster[band.PageNumber] = new byte[band.Width * band.Height * 4];
                    }

                    band.Pixels.CopyTo(raster[band.PageNumber], band.Top * band.Width * 4);
                });
                RunUntil(preview, () => rastering.IsCompleted);
                Assert.Equal(3, rastering.Result);
                Assert.Equal([2, 3, 4], raster.Keys.Order());
                foreach (var number in preview.PageNumbers)
                {
                    Assert.True(raster[number].AsSpan().SequenceEqual(preview.PagePixels(number)), $"Page {number} differs from the raster print.");
                }

                // "Speichern" writes the PDF of these options and closes the preview.
                preview.PrintButton.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent));
                RunUntil(window, () => !preview.IsVisible);
                window.Close();
                return (Screenshot: screenshot, Pdf: pdf, Saved: preview.SavedPageCount, Shown: preview.PageNumbers.Count, Width: shown.WidthMm,
                    Height: shown.HeightMm, Connection: connection);
            }, TestContext.Current.CancellationToken);

            await result.Connection.DisposeAsync();

            Assert.True(new FileInfo(result.Screenshot).Length > 0);
            Assert.Equal("Report.pdf", Path.GetFileName(result.Pdf));
            // The PDF has the preview's pages: as many, and of the preview's size (millimetres to points).
            Assert.Equal(result.Shown, result.Saved);
            var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(result.Pdf!));
            Assert.Contains($"/Count {result.Shown}", text, StringComparison.Ordinal);
            var boxes = System.Text.RegularExpressions.Regex.Matches(text, @"/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)\s*\]");
            Assert.Equal(result.Shown, boxes.Count);
            Assert.All(boxes, box =>
            {
                Assert.Equal(result.Width * 72 / 25.4, double.Parse(box.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 1.0);
                Assert.Equal(result.Height * 72 / 25.4, double.Parse(box.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), 1.0);
            });
            // And they are the preview's pages, 2 to 4 in order: each page's link is in the PDF.
            Assert.Equal(["https://report.test/page-2", "https://report.test/page-3", "https://report.test/page-4"],
                System.Text.RegularExpressions.Regex.Matches(text, @"https://report\.test/page-\d").Select(match => match.Value));
        }
        finally
        {
            File.Delete(page);
            Directory.Delete(pdfFolder, recursive: true);
        }
    }

    [Fact]
    public async Task Ctrl_f_opens_the_find_bar_typing_counts_the_matches_enter_moves_on_and_esc_clears()
    {
        // A fixed name: the address bar in the screenshot stays the same from run to run.
        var page = Path.Combine(Path.GetTempPath(), "managedwebengine-find.html");
        File.WriteAllText(page, """
            <!DOCTYPE html><title>Find in page</title>
            <body style="font-family:sans-serif;margin:24px"><h1>Find in page</h1>
            <p>The engine renders this page.</p>
            <p>Find in page searches the text the engine laid out, across <b>inline</b> elements.</p>
            <p>An ENGINE in capitals counts too.</p></body>
            """);
        try
        {
            var result = await Session.Dispatch(() =>
            {
                var connection = DemoEngine.Start();
                var window = new MainWindow(connection, new Uri(page).AbsoluteUri) { Width = 900, Height = 500 };
                var view = window.WebView;
                window.Show();
                RunUntil(window, () => IsDone(view, 1));
                Assert.False(window.FindBarOpen);

                window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
                window.KeyReleaseQwerty(PhysicalKey.F, RawInputModifiers.Control);
                RunUntil(window, () => window.FindBarOpen);
                window.KeyTextInput("engine");
                RunUntil(window, () => window.FindCount == "1 von 3");
                var counted = window.FindCount;

                var before = view.LastFrame!.FrameId;
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                RunUntil(window, () => window.FindCount == "2 von 3" && view.LastFrame!.FrameId > before);
                var next = window.FindCount;
                var file = Save(window, "find-in-page.png");

                before = view.LastFrame!.FrameId;
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                RunUntil(window, () => !window.FindBarOpen && view.LastFrame!.FrameId > before);
                var closed = (window.FindBarOpen, window.FindCount);
                window.Close();
                return (File: file, Counted: counted, Next: next, Closed: closed, Connection: connection);
            }, TestContext.Current.CancellationToken);

            await result.Connection.DisposeAsync();

            Assert.True(new FileInfo(result.File).Length > 0);
            Assert.Equal("1 von 3", result.Counted);
            Assert.Equal("2 von 3", result.Next);
            Assert.Equal((false, ""), result.Closed);
        }
        finally
        {
            File.Delete(page);
        }
    }

    [Fact]
    public async Task A_page_behind_http_authentication_shows_the_login_dialog_and_loads_with_its_credentials()
    {
        // #1299: a local page that asks for Basic credentials of the realm "Router-Verwaltung".
        await using var server = LocalHttpServer.Respond(request =>
            request.Header("Authorization") == "Basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("admin:geheim"))
                ? LocalHttpServer.Response("HTTP/1.1 200 OK", "<!DOCTYPE html><title>Router</title><h1>Willkommen</h1>",
                    ("Content-Type", "text/html; charset=utf-8"))
                : LocalHttpServer.Response("HTTP/1.1 401 Unauthorized", "<!DOCTYPE html><title>401</title><h1>401 Unauthorized</h1>",
                    ("Content-Type", "text/html; charset=utf-8"), ("WWW-Authenticate", "Basic realm=\"Router-Verwaltung\"")));

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, server.Url("/")) { Width = 900, Height = 600 };
            var view = window.WebView;
            window.Show();

            // The navigation waits for the answer, so no document has committed yet: only the dialog is waited for.
            RunUntil(window, () => window.AuthDialog.Open is not null);
            var request = window.AuthDialog.Open;
            Assert.NotNull(request);
            Assert.Equal("Router-Verwaltung", request.Realm);
            Assert.Equal("Basic", request.Scheme);
            Assert.True(request.IsSecure);
            var file = Save(window, "http-auth.png");

            window.AuthDialog.Fill("admin", "geheim");
            window.AuthDialog.Close(login: true);
            RunUntil(window, () => view.Title == "Router" && !view.IsLoading);
            var title = view.Title;
            window.Close();
            return (File: file, Title: title, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
        // The credentials of the dialog loaded the page behind the login.
        Assert.Equal("Router", result.Title);
    }

    [Fact]
    public async Task A_page_that_reads_the_clipboard_asks_the_person_first()
    {
        // #1423: navigator.clipboard.readText of a page; the window asks "<Site> möchte die Zwischenablage lesen" every time.
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK",
            "<!DOCTYPE html><title>Notizen</title><h1>Notizen</h1><p>Einfügen aus der Zwischenablage</p>",
            ("Content-Type", "text/html; charset=utf-8")));

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, server.Url("/")) { Width = 900, Height = 600 };
            var view = window.WebView;
            window.Show();
            RunUntil(window, () => view.Title == "Notizen" && !view.IsLoading);

            // The request the engine sends for the page's readText.
            var origin = server.Url(string.Empty);
            _ = view.Core.HandleAsync(new ClipboardReadRequested(view.Page, 1, origin));
            RunUntil(window, () => window.ClipboardDialog.Open is not null);
            var question = window.ClipboardDialog.Question;
            var file = Save(window, "clipboard-read.png");
            window.ClipboardDialog.Close(allow: false);
            var open = window.ClipboardDialog.Open;
            window.Close();
            return (File: file, Question: question, Origin: origin, Open: open, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
        Assert.Equal($"{result.Origin} möchte die Zwischenablage lesen", result.Question);
        Assert.Null(result.Open);
    }

    [Fact]
    public async Task A_site_that_wants_camera_and_microphone_asks_the_person_and_remembers_the_decision()
    {
        // #1504: the window asks "<Site> möchte Kamera und Mikrofon verwenden" (Erlauben, Nur dieses Mal, Blockieren); Erlauben
        // is stored for the site (its next request is answered without the question, see the web view core's tests).
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK",
            "<!DOCTYPE html><title>Besprechung</title><h1>Besprechung</h1><p>Kamera und Mikrofon für das Gespräch</p>",
            ("Content-Type", "text/html; charset=utf-8")));
        var folder = Directory.CreateTempSubdirectory("mwe-permissions-").FullName;
        try
        {
            var result = await Session.Dispatch(() =>
            {
                var connection = DemoEngine.Start();
                var window = new MainWindow(connection, server.Url("/")) { Width = 900, Height = 600 };
                var view = window.WebView;
                // The test's own store, not the person's app-data folder.
                using var store = new SitePermissionStore(folder);
                view.Core.PermissionStore = store;
                window.Show();
                RunUntil(window, () => view.Title == "Besprechung" && !view.IsLoading);

                // The request the engine sends when the page wants camera and microphone.
                var origin = server.Url(string.Empty).TrimEnd('/');
                // getUserMedia's request lists the devices (#1506): a list per kind, the engine's pick first.
                _ = view.Core.HandleAsync(new PermissionRequested(view.Page, 1, origin, [PermissionKind.Camera, PermissionKind.Microphone], Devices:
                [
                    new CaptureDeviceChoice(PermissionKind.Camera, "cam-1", "Integrierte Kamera"),
                    new CaptureDeviceChoice(PermissionKind.Camera, "cam-2", "USB-Webcam"),
                    new CaptureDeviceChoice(PermissionKind.Microphone, "mic-1", "Mikrofon (USB-Webcam)"),
                ]));
                RunUntil(window, () => window.PermissionDialog.Open is not null);
                var question = window.PermissionDialog.Question;
                var lists = (window.PermissionDialog.CameraList.IsVisible, window.PermissionDialog.MicrophoneList.IsVisible);
                var file = Save(window, "site-permission.png");
                window.PermissionDialog.Close(allow: true, remember: true);
                var open = window.PermissionDialog.Open;
                var stored = store.List();

                // The page records (#1506): the toolbar shows it with the menu "Beenden" while a track runs, and hides it after the last.
                // It shares the screen too (#1515): "Bildschirm wird geteilt" beside it, with its own menu "Beenden"; with the system's
                // sound (#1516) "Bildschirm und Ton werden geteilt".
                _ = view.Core.HandleAsync(new MediaCaptureStateChanged(view.Page, origin, Camera: true, Microphone: true, Screen: true, ScreenAudio: true));
                RunUntil(window, () => window.CaptureIndicator.IsVisible && window.ScreenShareIndicator.IsVisible);
                var indicator = (window.CaptureIndicator.Content as string) + "|" + window.ScreenShareIndicator.Content;
                window.CaptureIndicator.Flyout!.ShowAt(window.CaptureIndicator);
                RunUntil(window, () => window.CaptureIndicator.Flyout.IsOpen);
                var indicatorFile = Save(window, "capture-indicator.png");
                window.CaptureIndicator.Flyout.Hide();
                _ = view.Core.HandleAsync(new MediaCaptureStateChanged(view.Page, string.Empty, Camera: false, Microphone: false));
                RunUntil(window, () => !window.CaptureIndicator.IsVisible && !window.ScreenShareIndicator.IsVisible);
                window.Close();
                return (File: file, Question: question, Origin: origin, Open: open, Stored: stored, Connection: connection, Lists: lists,
                    Indicator: indicator, IndicatorFile: indicatorFile);
            }, TestContext.Current.CancellationToken);

            await result.Connection.DisposeAsync();

            Assert.True(new FileInfo(result.File).Length > 0);
            Assert.Equal($"{result.Origin} möchte Kamera und Mikrofon verwenden", result.Question);
            Assert.Equal((true, true), result.Lists);
            Assert.Equal("Kamera und Mikrofon aktiv|Bildschirm und Ton werden geteilt", result.Indicator);
            Assert.True(new FileInfo(result.IndicatorFile).Length > 0);
            Assert.Null(result.Open);
            Assert.Equal(
                [new SitePermission(result.Origin, PermissionKind.Camera, PermissionState.Granted),
                    new SitePermission(result.Origin, PermissionKind.Microphone, PermissionState.Granted)],
                result.Stored);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_security_key_prompt_shows_the_pin_dialog_with_the_tries_left_and_answers_with_the_pin()
    {
        // #1388: the libfido2 authenticator asks for the key's PIN through the web view's prompt event.
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK",
            "<!DOCTYPE html><title>Passkey</title><h1>Mit Passkey anmelden</h1>", ("Content-Type", "text/html; charset=utf-8")));

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, server.Url("/")) { Width = 900, Height = 600 };
            var view = window.WebView;
            window.Show();
            RunUntil(window, () => view.Title == "Passkey" && !view.IsLoading);

            var answer = view.Core.PromptAsync(new ManagedWebEngine.Auth.AuthenticatorPrompt(
                ManagedWebEngine.Auth.AuthenticatorPromptKind.PinNeeded, "webauthn.io", 7), CancellationToken.None);
            RunUntil(window, () => window.SecurityKeyDialog.Open is not null);
            Assert.Equal(7, window.SecurityKeyDialog.Open!.RetriesLeft);
            var file = Save(window, "security-key-pin.png");

            window.SecurityKeyDialog.Fill("123456");
            window.SecurityKeyDialog.Close(confirm: true);
            RunUntil(window, () => answer.IsCompleted);
            var visible = window.SecurityKeyDialog.IsVisible;
            window.Close();
            return (File: file, Answer: answer.Result, Visible: visible, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
        Assert.Equal(new ManagedWebEngine.Auth.AuthenticatorPromptAnswer(false, "123456"), result.Answer);
        Assert.False(result.Visible);
    }

    [Fact]
    public async Task A_waiting_conditional_passkey_request_shows_the_passkey_list_under_the_focused_field_and_signs_in_with_the_choice()
    {
        // #1427: the page waits for a passkey (mediation 'conditional'); the person clicks its webauthn field, so the demo lists
        // the site's passkeys under it. The software authenticator stands in for the platform's; localhost is a secure context.
        const string page = """
            <!DOCTYPE html><title>Anmelden</title><body style="font:16px sans-serif"><h1>Mit Passkey anmelden</h1>
            <input id="user" autocomplete="username webauthn" placeholder="E-Mail oder Passkey" style="position:absolute;left:40px;top:120px;width:260px;height:28px">
            <script>
            navigator.credentials.get({ mediation: 'conditional', publicKey: { challenge: new Uint8Array([1, 2, 3]) } })
              .then((c) => console.log('angemeldet ' + c.id), (e) => console.log('abgelehnt ' + e.name));
            </script>
            """;
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", page, ("Content-Type", "text/html; charset=utf-8")));
        var authenticator = new ManagedWebEngine.TestDoubles.SoftwareAuthenticator { ListsCredentials = true };
        await authenticator.MakeCredentialAsync(new ManagedWebEngine.Auth.MakeCredentialRequest(new ManagedWebEngine.Auth.RelyingParty("localhost", "Demo"),
            new ManagedWebEngine.Auth.UserEntity([1, 2], "anna@example.com", "Anna Muster"), new byte[32], [-7], [],
            new ManagedWebEngine.Auth.AuthenticatorSelection(ManagedWebEngine.Auth.ResidentKeyRequirement.Required,
                ManagedWebEngine.Auth.UserVerificationRequirement.Preferred, null),
            ManagedWebEngine.Auth.AttestationPreference.None, TimeSpan.FromMinutes(1)), TestContext.Current.CancellationToken);

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var url = server.Url("/").Replace("127.0.0.1", "localhost", StringComparison.Ordinal);
            var window = new MainWindow(connection, url) { Width = 900, Height = 600 };
            var view = window.WebView;
            view.Core.Authenticator = authenticator;
            var logged = new List<string>();
            view.ConsoleMessageReceived += (_, e) => logged.Add(e.Text);
            var offers = 0;
            view.PasskeysOffered += (_, _) => offers++;
            window.Show();
            RunUntil(window, () => view.Title == "Anmelden" && !view.IsLoading);
            view.Core.SendPointer(new WebViewPointerInput(PointerAction.Down, 60, 134, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1000));
            view.Core.SendPointer(new WebViewPointerInput(PointerAction.Up, 60, 134, MouseButton.Left, MouseButtons.None, Modifiers.None, 1050));
            RunUntil(window, () => window.Passkeys.Shown.Count == 1);
            var file = Save(window, "passkey-list.png");
            // A second press into the focused field offers the passkeys again.
            view.Core.SendPointer(new WebViewPointerInput(PointerAction.Down, 70, 134, MouseButton.Left, MouseButtons.Left, Modifiers.None, 2000));
            view.Core.SendPointer(new WebViewPointerInput(PointerAction.Up, 70, 134, MouseButton.Left, MouseButtons.None, Modifiers.None, 2050));
            RunUntil(window, () => offers == 2);
            var offered = offers;
            var shown = window.Passkeys.Shown[0];
            var chosen = window.Passkeys.ChooseAsync(shown);
            var visible = window.Passkeys.IsVisible;
            RunUntil(window, () => logged.Count > 0);
            var signedIn = string.Join(" | ", logged);
            window.Close();
            return (File: file, Shown: (shown.UserName, shown.DisplayName), Visible: visible, Chosen: chosen, SignedIn: signedIn, Offered: offered, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
        Assert.Equal(("anna@example.com", "Anna Muster"), result.Shown);
        Assert.False(result.Visible);
        Assert.Equal(2, result.Offered);
        Assert.True(await result.Chosen);
        // The page's promise resolved with the chosen passkey (its ID as base64url).
        Assert.Equal("angemeldet " + Convert.ToBase64String(authenticator.Credentials[0].Id).TrimEnd('=').Replace('+', '-').Replace('/', '_'),
            result.SignedIn);
    }

    [Fact]
    public async Task A_submitted_login_is_offered_for_the_session_and_fills_the_form_after_a_reload()
    {
        // #1392: the demo's test of the password manager hooks. The page goes to #gefuellt once its password field was filled.
        const string page = """
            <!DOCTYPE html><title>Anmelden</title><body style="font:16px sans-serif">
            <form method="post" action="/"><p><input id="user" name="user" autofocus></p>
            <p><input id="pass" name="pass" type="password"></p><button>Anmelden</button></form>
            <script>setInterval(() => { if (document.getElementById('pass').matches(':autofill') && location.hash != '#gefuellt') location.hash = 'gefuellt'; }, 50);</script>
            """;
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", page, ("Content-Type", "text/html; charset=utf-8")));
        SessionLogins.Clear();
        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, server.Url("/")) { Width = 900, Height = 500 };
            var view = window.WebView;
            window.Show();
            RunUntil(window, () => IsDone(view, 1) && view.Title == "Anmelden");
            view.Focus();
            window.KeyTextInput("alice");
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            window.KeyTextInput("geheim-123");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            RunUntil(window, () => window.LoginBarText is not null && IsDone(view, 1));
            var bar = window.LoginBarText;
            var file = Save(window, "password-bar.png");

            window.AnswerLoginBar(remember: true);
            view.Reload();
            RunUntil(window, () => view.Source?.EndsWith("#gefuellt", StringComparison.Ordinal) == true && IsDone(view, 1));
            var fragment = view.Source?[view.Source.IndexOf('#')..];
            // The manual check of the ticket: after "Merken" and a reload the form shows the username and the password dots.
            var filled = Save(window, "password-filled.png");
            window.Close();
            return (File: file, Filled: filled, Bar: bar, Fragment: fragment, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();
        SessionLogins.Clear();

        Assert.True(new FileInfo(result.File).Length > 0);
        Assert.StartsWith("Passwort für 127.0.0.1 für diese Sitzung merken?", result.Bar, StringComparison.Ordinal);
        Assert.Equal("#gefuellt", result.Fragment);
        Assert.True(new FileInfo(result.Filled).Length > 0);
        // The demo log has no password.
        Assert.DoesNotContain("geheim-123", File.Exists(DemoLog.FilePath) ? await File.ReadAllTextAsync(DemoLog.FilePath, TestContext.Current.CancellationToken) : string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_download_is_saved_where_the_person_chose_and_shows_its_line_below_the_page()
    {
        // A fixed name in a folder of its own: the screenshot's line stays the same from run to run.
        var folder = Directory.CreateTempSubdirectory("mwe-demo-download-").FullName;
        var path = Path.Combine(folder, "export.zip");
        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, Program.StartPageUrl) { Width = 1024, Height = 768 };
            var view = window.WebView;
            string? offered = null;
            window.ChooseDownloadPath = download =>
            {
                offered = download.SuggestedFileName;
                return Task.FromResult<string?>(path);
            };
            window.Show();
            RunUntil(window, () => IsDone(view, 1));

            // A data: URL of a type the engine does not show: a download, the start page stays.
            view.Navigate("data:application/zip;base64," + Convert.ToBase64String(new byte[3000]));
            RunUntil(window, () => window.DownloadLine.Contains("done", StringComparison.Ordinal) && !view.IsLoading);
            Assert.Equal("download", offered);
            Assert.Equal("Start - ManagedWebEngine Demo", window.Title);
            Assert.False(view.CanGoBack);

            var file = Save(window, "download.png");
            var line = window.DownloadLine;
            window.Close();
            return (File: file, Line: line, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.Equal("export.zip – done, 2.9 KB", result.Line);
        Assert.Equal(3000, new FileInfo(path).Length);
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task A_right_click_on_a_link_opens_the_demos_context_menu_whose_entries_inspect_and_open_a_new_window()
    {
        // A fixed name: the address bar in the screenshot stays the same from run to run.
        var page = Path.Combine(Path.GetTempPath(), "managedwebengine-context-menu.html");
        var target = Path.Combine(Path.GetTempPath(), "managedwebengine-context-menu-target.html");
        var targetUrl = new Uri(target).AbsoluteUri;
        File.WriteAllText(target, "<!DOCTYPE html><title>Documentation</title><h1>Documentation</h1>");
        File.WriteAllText(page, $$"""
            <!DOCTYPE html><title>Links</title>
            <body style="font-family:sans-serif;margin:24px"><h1>Links</h1>
            <p><a id="docs" href="{{targetUrl}}" style="display:inline-block;width:200px;height:40px">The documentation</a></p></body>
            """);
        try
        {
            var result = await Session.Dispatch(() =>
            {
                var connection = DemoEngine.Start();
                var window = new MainWindow(connection, new Uri(page).AbsoluteUri) { Width = 900, Height = 600 };
                var view = window.WebView;
                WebViewContextMenuRequestedEventArgs? request = null;
                view.ContextMenuRequested += (_, e) => request = e;
                window.Show();
                RunUntil(window, () => !view.IsLoading && view.LastFrame is not null && view.Title == "Links");

                // The link sits below the heading: 24 px margin, the h1 and the paragraph's margin.
                view.Core.SendPointer(new WebViewPointerInput(PointerAction.Down, 60, 110, MouseButton.Right, MouseButtons.Right, Modifiers.None, 1000));
                view.Core.SendPointer(new WebViewPointerInput(PointerAction.Up, 60, 110, MouseButton.Right, MouseButtons.None, Modifiers.None, 1050));
                RunUntil(window, () => window.PageMenu?.IsOpen == true);
                Assert.Equal(targetUrl, request!.LinkUrl);
                var headers = window.PageMenu!.Items.OfType<global::Avalonia.Controls.MenuItem>().Select(item => (string)item.Header!).ToList();
                var file = Save(window, "context-menu.png");

                // "Untersuchen": the inspector opens with the link selected.
                var inspect = window.PageMenu.Items.OfType<global::Avalonia.Controls.MenuItem>().Single(item => (string)item.Header! == "Untersuchen");
                inspect.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.MenuItem.ClickEvent));
                RunUntil(window, () => window.DevTools.SelectedNodeId == request.SelectedNodeId);
                var inspectorOpen = window.DevTools.IsInspectorOpen;

                // "Link in neuem Fenster öffnen": a window with a page of its own; the first window keeps its page.
                var open = window.PageMenu.Items.OfType<global::Avalonia.Controls.MenuItem>()
                    .Single(item => (string)item.Header! == "Link in neuem Fenster öffnen");
                open.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.MenuItem.ClickEvent));
                var linkWindow = window.LastLinkWindow;
                Assert.NotNull(linkWindow);
                RunUntil(linkWindow, () => linkWindow.WebView.Title == "Documentation" && !linkWindow.WebView.IsLoading);
                RunUntil(window, () => IsDone(view, 1));
                var pages = (First: view.Page, Second: linkWindow.WebView.Page);
                var firstTitle = view.Title;
                linkWindow.Close();
                window.Close();
                return (File: file, Headers: headers, InspectorOpen: inspectorOpen, Pages: pages, FirstTitle: firstTitle, Connection: connection);
            }, TestContext.Current.CancellationToken);

            await result.Connection.DisposeAsync();

            Assert.True(new FileInfo(result.File).Length > 0);
            Assert.Equal(["Link in neuem Fenster öffnen", "Link-Adresse kopieren", "Untersuchen"], result.Headers);
            Assert.True(result.InspectorOpen);
            Assert.NotEqual(result.Pages.First, result.Pages.Second);
            Assert.Equal("Links", result.FirstTitle);
        }
        finally
        {
            File.Delete(page);
            File.Delete(target);
        }
    }

    /// <summary>The pixels of <paramref name="area"/> of a saved screenshot (BGRA).</summary>
    private static List<(byte R, byte G, byte B)> Pixels(Bitmap bitmap, PixelRect area)
    {
        var stride = area.Width * 4;
        var bytes = new byte[stride * area.Height];
        var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(bytes.Length);
        try
        {
            bitmap.CopyPixels(area, buffer, bytes.Length, stride);
            System.Runtime.InteropServices.Marshal.Copy(buffer, bytes, 0, bytes.Length);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
        }

        return [.. Enumerable.Range(0, area.Width * area.Height).Select(i => (bytes[i * 4 + 2], bytes[i * 4 + 1], bytes[i * 4]))];
    }

    private static string Save(global::Avalonia.Controls.Window window, string name)
    {
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var file = Path.Combine(ScreenshotFolder(), "demo", name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        frame.Save(file, new PngBitmapEncoderOptions());
        return file;
    }

    [Fact]
    public async Task A_killed_renderer_shows_the_crash_page_and_reload_brings_the_page_back()
    {
        var result = await Session.Dispatch(() =>
        {
            // Out of process: the start page in its own renderer process, which the test kills.
            var connection = DemoEngine.StartOutOfProcess();
            var window = new MainWindow(connection, Program.StartPageUrl) { Width = 1024, Height = 768 };
            var view = window.WebView;
            window.Show();
            RunUntil(window, () => IsDone(view, 1) && connection.GetProcessId(view.Page) is not null);
            Assert.False(view.IsLoading);
            var renderer = connection.GetProcessId(view.Page);
            Assert.NotNull(renderer);

            using (var process = System.Diagnostics.Process.GetProcessById(renderer.Value))
            {
                process.Kill();
            }

            RunUntil(window, () => view.IsCrashed);
            Assert.True(view.IsCrashed);
            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var file = Path.Combine(ScreenshotFolder(), "demo", "crashed.png");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            frame.Save(file, new PngBitmapEncoderOptions());

            // Reload starts a new renderer for the page and loads the start page again.
            var before = view.LastFrame!.FrameId;
            view.Reload();
            RunUntil(window, () => view.LastFrame!.FrameId != before && !view.IsLoading);
            Assert.False(view.IsCrashed);
            Assert.NotEqual(renderer, connection.GetProcessId(view.Page));
            Assert.Equal("Start - ManagedWebEngine Demo", window.Title);
            window.Close();
            return (File: file, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
    }

    // A page that shows the identity it was sent, so each screenshot shows which side runs as what.
    private const string IdentityPage = """
        <!doctype html><html><head><meta charset="utf-8"><title>Probe</title></head>
        <body style="font-family: sans-serif; margin: 24px">
        <h1>Probe</h1><p>Diese Seite zeigt die Kennung, die der Browser sendet:</p>
        <p id="ua" style="font-family: monospace; background: #f1f5f9; padding: 8px"></p>
        <script>document.getElementById('ua').textContent = navigator.userAgent;</script>
        </body></html>
        """;

    [Fact]
    public async Task A_page_whose_invalid_certificate_was_accepted_shows_nicht_sicher_next_to_the_address_bar()
    {
        await using var server = await LocalTlsServer.StartAsync(LocalTlsServer.SelfSigned());
        server.Pages["/index.html"] = ("<!DOCTYPE html><html><head><title>Router</title></head><body><h1>Router</h1>"
            + "<p>The admin page of a router with a self-signed certificate.</p></body></html>", null);
        var url = server.Url("/index.html");
        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, url) { Width = 1024, Height = 768 };
            var view = window.WebView;
            window.Show();
            RunUntil(window, () => view.Title == "Your connection is not private" && IsDone(view, 1));
            Assert.False(window.NotSecureIndicator.IsVisible);

            // "Continue to localhost (unsafe)" on the warning page: the view lets the person go on, the page loads not secure.
            _ = view.Core.HandleAsync(new CertificateErrorContinueRequested(view.Page, url, "localhost", CertificateErrorKind.Untrusted,
                server.Certificate.Issuer, server.Certificate.Subject, new DateTimeOffset(server.Certificate.NotBefore).ToUnixTimeMilliseconds(),
                new DateTimeOffset(server.Certificate.NotAfter).ToUnixTimeMilliseconds(), server.Fingerprint));
            RunUntil(window, () => view.Title == "Router" && view.IsCertificateErrorAllowed && IsDone(view, 1));
            Assert.True(window.NotSecureIndicator.IsVisible);
            var file = Save(window, "not-secure.png");
            window.Close();
            return (File: file, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
    }

    [Fact]
    public async Task A_page_that_does_not_work_is_tested_as_firefox_in_the_split_view_and_after_confirming_the_tab_is_masked()
    {
        await using var server = LocalHttpServer.Respond(_ =>
            LocalHttpServer.Response("HTTP/1.1 200 OK", IdentityPage, ("Content-Type", "text/html; charset=utf-8")));
        bool Firefox(ReceivedRequest request) => request.Header("User-Agent")?.Contains("Firefox", StringComparison.Ordinal) == true;
        // The page loads; its icon requests (#1298, /favicon.ico) are not part of this test.
        int Requests()
        {
            lock (server.Received)
            {
                return server.Received.Count(r => r.Target != "/favicon.ico");
            }
        }

        bool LastWasFirefox()
        {
            lock (server.Received)
            {
                return Firefox(server.Received.Last(r => r.Target != "/favicon.ico"));
            }
        }

        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var window = new MainWindow(connection, server.Url("/")) { Width = 1024, Height = 768 };
            var view = window.WebView;
            // An own list, so the test leaves the process's list to the other tests.
            view.UserAgentMasks = new UserAgentMaskList();
            window.Show();
            RunUntil(window, () => IsDone(view, 1));
            Assert.Equal(1, Requests());
            Assert.False(LastWasFirefox());

            // "Seite funktioniert nicht?": the test load is the first request as Firefox; both pages run in the one engine.
            window.OpenSplitView();
            var test = window.TestView;
            Assert.NotNull(test);
            Assert.True(test.UserAgentMaskTest);
            RunUntil(window, () => IsDone(view, 1) && IsDone(test, 1));
            Assert.Equal(2, Requests());
            Assert.True(LastWasFirefox());
            var files = new List<string> { Save(window, "split-view.png") };

            // "Geht beides nicht": the split view closes and the hint says the cause is in the engine; no warning page.
            window.NeitherWorks();
            RunUntil(window, () => window.Notice is not null);
            Assert.Null(window.TestView);
            Assert.Null(test.Parent);
            Assert.Equal("Probe - ManagedWebEngine Demo", window.Title);
            files.Add(Save(window, "identity-hint.png"));

            // "Rechts funktioniert": the engine's warning page in the tab, in place of the page.
            window.OpenSplitView();
            RunUntil(window, () => IsDone(window.TestView!, 1));
            window.RightWorks();
            RunUntil(window, () => view.Title != "Probe" && !view.IsLoading);
            Assert.NotEqual("Probe", view.Title);
            Assert.False(view.IsUserAgentMasked);

            // "Als Firefox fortfahren" on the warning page: the view adds the site to the list, the page loads masked.
            var requests = Requests();
            _ = view.Core.HandleAsync(new UserAgentMaskRequested(view.Page, "127.0.0.1", "own", "firefox"));
            RunUntil(window, () => view.IsUserAgentMasked && view.Title == "Probe" && IsDone(view, 1));
            Assert.Equal("127.0.0.1", view.MaskedSite);
            Assert.Equal(["127.0.0.1"], view.UserAgentMasks.Sites);
            Assert.True(Requests() > requests);
            Assert.True(LastWasFirefox());
            Assert.True(window.MaskIndicator.IsVisible);
            window.MaskIndicator.Flyout!.ShowAt(window.MaskIndicator);
            RunUntil(window, () => window.MaskIndicator.Flyout.IsOpen);
            files.Add(Save(window, "masked.png"));
            window.MaskIndicator.Flyout.Hide();

            // "Maskierung beenden": off the list, reloaded with the own identity.
            requests = Requests();
            view.EndUserAgentMask("127.0.0.1");
            RunUntil(window, () => !view.IsUserAgentMasked && Requests() > requests && IsDone(view, 1));
            Assert.False(view.IsUserAgentMasked);
            Assert.False(window.MaskIndicator.IsVisible);
            Assert.Empty(view.UserAgentMasks.Sites);
            Assert.False(LastWasFirefox());
            window.Close();
            return (Files: files, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.All(result.Files, file => Assert.True(new FileInfo(file).Length > 0));
    }

    // Waits for the tree item, expands it and waits until its children (not the placeholder) are there.
    private static global::Avalonia.Controls.TreeViewItem Expand(global::Avalonia.Controls.Window window, Func<global::Avalonia.Controls.TreeViewItem?> find)
    {
        global::Avalonia.Controls.TreeViewItem? item = null;
        RunUntil(window, () => (item = find()) is not null);
        Assert.NotNull(item);
        item.IsExpanded = true;
        RunUntil(window, () => item.Items.OfType<global::Avalonia.Controls.TreeViewItem>().Any(i => i.Tag is long));
        return item;
    }

    // Runs the UI thread's jobs and renders until the condition holds, at most 60 s. The condition is checked only on a
    // settled window: its pending layout pass runs first, so a size change that a handled message caused (the loading bar
    // hidden at Complete, the inspector docked) is in the bounds before the condition reads them. Nothing runs between the
    // last check and the return, so the state the condition saw is the state the caller asserts and captures.
    /// <summary>Runs the window until <paramref name="done"/> holds and fails with <paramref name="what"/> when it does not within RunUntil's time.</summary>
    private static void WaitFor(global::Avalonia.Controls.Window window, Func<bool> done, string what)
    {
        RunUntil(window, done);
        Assert.True(done(), $"Waited in vain for {what}.");
    }

    private static void RunUntil(global::Avalonia.Controls.Window window, Func<bool> done)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            if (done() || DateTime.UtcNow >= deadline)
            {
                break;
            }

            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(20);
        }

        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private static bool IsDone(WebView view, double zoom) =>
        view.LastFrame is { } last && !view.IsLoading && last.DeviceScale == (float)zoom && FillsView(view, last);

    // The headless window's render scaling is 1: the frame has the surface's size in device pixels whatever the zoom.
    private static bool FillsView(WebView view, FrameReady frame) =>
        view.Surface.Bounds is { Width: > 0 } bounds
        && frame.Width == (int)Math.Ceiling(bounds.Width)
        && frame.Height == (int)Math.Ceiling(bounds.Height);

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
}

/// <summary>The demo's app on Avalonia's headless platform with real Skia drawing.</summary>
public sealed class HeadlessApp : Application
{
    public override void Initialize() => Styles.Add(new global::Avalonia.Themes.Fluent.FluentTheme());

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<HeadlessApp>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
