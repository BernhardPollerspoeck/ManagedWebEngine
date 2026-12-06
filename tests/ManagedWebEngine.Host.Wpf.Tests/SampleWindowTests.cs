using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ManagedWebEngine.Host.Demo;
using ManagedWebEngine.Host.Wpf.Demo;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Wpf.Tests;

/// <summary>
/// The WPF sample window: its keys against the scripted connection, and its start page rendered by the real engine (the
/// Avalonia demo's composition root) into screenshots/wpf/start-page.png with RenderTargetBitmap. The window is never shown:
/// its content is laid out and rendered on its own.
/// </summary>
public sealed class SampleWindowTests
{
    [Fact]
    public Task The_zoom_back_forward_and_reload_keys_drive_the_web_view() => Sta.Run(async () =>
    {
        var engine = new ScriptedEngineConnection();
        var window = new MainWindow(engine, "https://start.test/");
        var view = window.WebView;
        var content = Detach(window);
        view.Core.StartReading();
        Sta.Layout(content, 800, 600);
        await Sta.Until(() => engine.Sent.OfType<Navigate>().Any());
        view.Navigate("https://next.test/");

        Assert.True(window.HandleShortcut(Key.OemPlus, ModifierKeys.Control));
        Assert.Equal(1.1, view.ZoomFactor, 3);
        Assert.True(window.HandleShortcut(Key.OemMinus, ModifierKeys.Control));
        Assert.True(window.HandleShortcut(Key.OemMinus, ModifierKeys.Control));
        Assert.Equal(0.9, view.ZoomFactor, 3);
        Assert.True(window.HandleShortcut(Key.D0, ModifierKeys.Control));
        Assert.Equal(1, view.ZoomFactor);

        Assert.True(window.HandleShortcut(Key.Left, ModifierKeys.Alt));
        Assert.Equal("https://start.test/", engine.Sent.OfType<Navigate>().Last().Url);
        Assert.Equal("https://start.test/", window.Address.Text);
        Assert.True(window.HandleShortcut(Key.Right, ModifierKeys.Alt));
        Assert.Equal("https://next.test/", engine.Sent.OfType<Navigate>().Last().Url);
        Assert.True(window.HandleShortcut(Key.F5, ModifierKeys.None));
        Assert.IsType<Reload>(engine.Sent[^1]);
        // F12 docks the inspector below the page (#1265; its own tests are in ManagedWebEngine.Host.Wpf.DevTools.Tests).
        Assert.True(window.HandleShortcut(Key.F12, ModifierKeys.None));
        Assert.Equal(Visibility.Visible, window.InspectorDock.Visibility);
        Assert.True(window.HandleShortcut(Key.F12, ModifierKeys.None));
        Assert.Equal(Visibility.Collapsed, window.InspectorDock.Visibility);
        Assert.False(window.HandleShortcut(Key.Q, ModifierKeys.None));
        // Ctrl+P opens the print dialog (#1304), here a fake, with the page's title as the job's name.
        var printed = new List<SystemPrintOptions?>();
        window.Printer = options =>
        {
            printed.Add(options);
            return Task.FromResult(SystemPrintResult.Cancelled);
        };
        Assert.True(window.HandleShortcut(Key.P, ModifierKeys.Control));
        Assert.Equal(view.Title, Assert.Single(printed)!.Title);

        view.Core.StopReading();
        await engine.DisposeAsync();
    });

    [Fact]
    public Task The_start_page_renders_in_the_sample_window() => Sta.Run(async () =>
    {
        var connection = DemoEngine.Start();
        try
        {
            var window = new MainWindow(connection, ManagedWebEngine.Host.Wpf.Demo.Program.StartPageUrl);
            var view = window.WebView;
            var content = Detach(window);
            view.Core.StartReading();
            Sta.Layout(content, 1024, 768);

            // Done when the page is loaded and the last frame fills the page surface (hiding the loading bar makes it taller).
            await Sta.Until(() =>
            {
                Sta.Layout(content, 1024, 768);
                return !view.IsLoading && view.Surface.Bitmap is { } bitmap
                    && bitmap.PixelWidth == (int)Math.Ceiling(view.Surface.ActualWidth * view.Core.Scale)
                    && bitmap.PixelHeight == (int)Math.Ceiling(view.Surface.ActualHeight * view.Core.Scale);
            }, 30);
            Assert.Equal("Start - ManagedWebEngine WPF Sample", window.Title);

            var image = new RenderTargetBitmap(1024, 768, 96, 96, PixelFormats.Pbgra32);
            image.Render(content);
            var file = Path.Combine(ScreenshotFolder(), "wpf", "start-page.png");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = File.Create(file))
            {
                encoder.Save(stream);
            }

            Assert.True(new FileInfo(file).Length > 0);
            view.Core.StopReading();
        }
        finally
        {
            await connection.DisposeAsync();
        }
    });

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
