using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace ManagedWebEngine.Host.Demo.Tests;

/// <summary>
/// The demo window with the built-in start page, rendered by Avalonia's headless platform with Skia (no window opens) and
/// saved as a screenshot (screenshots/demo/start-page.png), and with all text selected (screenshots/demo/selection.png).
/// </summary>
public sealed class WindowScreenshotTests
{
    // One headless Avalonia session for the test run, as Avalonia's own test integrations keep it; it is not disposed,
    // because disposing waits for its dispatcher thread and never returns.
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));

    [Fact]
    public async Task Start_page_renders_in_the_demo_window()
    {
        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var model = new BrowserViewModel(connection);
            FrameReady? last = null;
            model.FrameArrived += (frame, _) => last = frame;
            var window = new MainWindow(model, Program.StartPageUrl) { Width = 1024, Height = 768 };
            window.Show();

            var deadline = DateTime.UtcNow.AddSeconds(60);
            // Done when the page is loaded and the last frame fills the page view (the window may still resize at first).
            while ((last is null || model.IsLoading || !FillsView(window, last)) && DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Thread.Sleep(20);
            }

            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Assert.NotNull(last);
            Assert.True(FillsView(window, last), $"The last frame ({last.Width}x{last.Height}) does not fill the page view.");
            Assert.False(model.IsLoading);
            Assert.Equal("Start - ManagedWebEngine Demo", window.Title);

            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var file = Path.Combine(ScreenshotFolder(), "demo", "start-page.png");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            frame.Save(file, new PngBitmapEncoderOptions());
            window.Close();
            return (File: file, Connection: connection);
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
    }

    [Fact]
    public async Task Ctrl_a_highlights_the_start_page_and_ctrl_c_copies_it_to_the_clipboard()
    {
        var result = await Session.Dispatch(() =>
        {
            var connection = DemoEngine.Start();
            var clipboard = new List<string>();
            var model = new BrowserViewModel(connection, text =>
            {
                clipboard.Add(text);
                return Task.CompletedTask;
            });
            FrameReady? last = null;
            model.FrameArrived += (frame, _) => last = frame;
            var window = new MainWindow(model, Program.StartPageUrl) { Width = 1024, Height = 768 };
            window.Show();
            RunUntil(() => last is not null && !model.IsLoading && FillsView(window, last));
            Assert.False(model.IsLoading);

            var before = last!.FrameId;
            _ = connection.SendAsync(new KeyInput(model.Page, KeyAction.Down, "a", "a", Modifiers.Control, false, 0));
            RunUntil(() => last.FrameId > before);
            _ = connection.SendAsync(new KeyInput(model.Page, KeyAction.Down, "c", "c", Modifiers.Control, false, 0));
            RunUntil(() => clipboard.Count > 0);

            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var file = Path.Combine(ScreenshotFolder(), "demo", "selection.png");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            frame.Save(file, new PngBitmapEncoderOptions());
            window.Close();
            return (File: file, Connection: connection, Copied: clipboard.FirstOrDefault());
        }, TestContext.Current.CancellationToken);

        await result.Connection.DisposeAsync();

        Assert.True(new FileInfo(result.File).Length > 0);
        Assert.False(string.IsNullOrWhiteSpace(result.Copied));
        Assert.Contains('\n', result.Copied);
    }

    // Runs the UI thread's jobs and renders until the condition holds, at most 60 s.
    private static void RunUntil(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!done() && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(20);
        }

        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private static bool FillsView(MainWindow window, FrameReady frame) =>
        window.PageView.Bounds is { Width: > 0 } bounds
        && frame.Width == (int)Math.Ceiling(bounds.Width * frame.DeviceScale)
        && frame.Height == (int)Math.Ceiling(bounds.Height * frame.DeviceScale);

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
}

/// <summary>The demo's app on Avalonia's headless platform with real Skia drawing.</summary>
public sealed class HeadlessApp : Application
{
    public override void Initialize() => Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<HeadlessApp>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
