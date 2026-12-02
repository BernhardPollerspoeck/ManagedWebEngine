using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ManagedWebEngine.Host.Avalonia;

namespace ManagedWebEngine.Host.Demo.Tests;

/// <summary>
/// The demo window with the built-in start page, rendered by Avalonia's headless platform with Skia (no window opens) and
/// saved as screenshots (screenshots/demo/start-page.png, and at 150 % zoom start-page-zoom-150.png).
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

            var deadline = DateTime.UtcNow.AddSeconds(60);
            // Done when the page is loaded and the last frame, laid out at the zoom, fills the page surface (the window may
            // still resize at first).
            while (!IsDone(view, zoom) && DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Thread.Sleep(20);
            }

            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var last = view.LastFrame;
            Assert.NotNull(last);
            Assert.True(FillsView(view, last), $"The last frame ({last.Width}x{last.Height}) does not fill the page surface.");
            Assert.Equal((float)zoom, last.DeviceScale);
            Assert.False(view.IsLoading);
            Assert.Equal("Start - ManagedWebEngine Demo", window.Title);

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
