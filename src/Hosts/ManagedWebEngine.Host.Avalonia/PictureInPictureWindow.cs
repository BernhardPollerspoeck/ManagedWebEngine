using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace ManagedWebEngine.Host.Avalonia;

/// <summary>
/// The Picture-in-Picture window of a web view (#1508): small, always on top and resizable, it shows the running frames of the
/// page's video with play/pause and back to the tab below them. Closing it (its close button) leaves Picture-in-Picture and
/// pauses the video, as in Chrome; the web view closes it when the page leaves Picture-in-Picture.
/// </summary>
public sealed class PictureInPictureWindow : Window
{
    /// <summary>The largest width and height of the video area a page may ask for, in view units (the engine asks for at most 400 wide).</summary>
    internal const int MaxSize = 400;

    private readonly WebViewCore _core;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly Button _playPause = new() { MinWidth = 72 };
    private WriteableBitmap? _bitmap;
    private bool _closedByPage;

    internal PictureInPictureWindow(WebViewCore core)
    {
        _core = core;
        Title = "Picture-in-Picture";
        Topmost = true;
        CanResize = true;
        ShowInTaskbar = false;
        Background = Brushes.Black;
        // The page's size for the video, plus the bar of the controls. The size comes from the renderer, which the host does
        // not trust: it stays within the engine's own limit (400 px wide) and as tall as wide, whatever the message says.
        Width = Math.Clamp(core.PictureInPictureWidth, 160, MaxSize);
        Height = Math.Clamp(core.PictureInPictureHeight, 90, MaxSize) + 40;
        MinWidth = 160;
        MinHeight = 130;

        var back = new Button { Content = "Back to tab" };
        back.Click += (_, _) => _core.ControlPictureInPicture(PictureInPictureAction.BackToTab);
        _playPause.Click += (_, _) => _core.ControlPictureInPicture(_core.PictureInPicturePaused ? PictureInPictureAction.Play : PictureInPictureAction.Pause);
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        bar.Children.AddRange([_playPause, back]);
        // The controls on the light grey of the web view's crash page, below the video's black.
        var controls = new Border { Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5)), Child = bar };
        var root = new DockPanel();
        DockPanel.SetDock(controls, Dock.Bottom);
        root.Children.AddRange([controls, _image]);
        Content = root;

        _image.SizeChanged += (_, e) => _core.ResizePictureInPicture((int)Math.Round(e.NewSize.Width), (int)Math.Round(e.NewSize.Height));
        UpdateState();
    }

    /// <summary>The image of the video's frames, for tests.</summary>
    internal Image Picture => _image;

    /// <summary>Takes the core's play/pause state into the button.</summary>
    internal void UpdateState() => _playPause.Content = _core.PictureInPicturePaused ? "Play" : "Pause";

    /// <summary>Copies the core's latest Picture-in-Picture frame into the window's bitmap.</summary>
    internal void ShowFrame(WebViewFrame frame)
    {
        _bitmap = PageSurface.CopyFrame(frame, _bitmap);
        // A new bitmap, or the same one with new pixels: the image draws it again.
        _image.Source = null;
        _image.Source = _bitmap;
    }

    /// <summary>The page left Picture-in-Picture: the window closes without asking the page again.</summary>
    internal void CloseByPage()
    {
        _closedByPage = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (!_closedByPage)
        {
            _core.ControlPictureInPicture(PictureInPictureAction.Close);
        }

        _bitmap?.Dispose();
        _bitmap = null;
    }
}
