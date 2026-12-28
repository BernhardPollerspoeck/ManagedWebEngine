using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// The demo's question when a site wants the camera, the microphone or the screen (#1504): "&lt;Site&gt; möchte Kamera und
/// Mikrofon verwenden" with Erlauben (stored for the site), Nur dieses Mal (not stored) and Blockieren (stored); Escape
/// blocks this time only. Built like <see cref="ClipboardDialog"/>: a modal box over a dimmed layer; the page waits until
/// the person answers. Requests that arrive while one is open wait in turn. Stored decisions answer without it
/// (<see cref="DemoEngine.Permissions"/>). For getUserMedia (#1506) a list per kind lets the person choose the camera and the
/// microphone, the engine's pick first.
/// </summary>
internal sealed class PermissionDialog : Grid
{
    private readonly TextBlock _question = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 420, FontWeight = FontWeight.SemiBold };
    private readonly Button _allow = new() { Content = "Erlauben", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _once = new()
    {
        Content = "Nur dieses Mal", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
    };
    private readonly Button _block = new()
    {
        Content = "Blockieren", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
    };
    private readonly ComboBox _camera = new() { MinWidth = 300, Margin = new Thickness(0, 8, 0, 0), IsVisible = false };
    private readonly ComboBox _microphone = new() { MinWidth = 300, Margin = new Thickness(0, 8, 0, 0), IsVisible = false };
    private readonly Queue<WebViewPermissionEventArgs> _waiting = new();
    private WebViewPermissionEventArgs? _open;

    public PermissionDialog()
    {
        IsVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0));
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0),
        };
        buttons.Children.AddRange([_allow, _once, _block]);
        var body = new StackPanel();
        body.Children.AddRange([
            _question,
            _camera,
            _microphone,
            new TextBlock
            {
                Text = "Erlauben und Blockieren gelten für diese Website auch beim nächsten Besuch.", TextWrapping = TextWrapping.Wrap,
                MaxWidth = 420, Margin = new Thickness(0, 8, 0, 0),
            },
            buttons,
        ]);
        Children.Add(new Border
        {
            Child = body,
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xa0, 0xa0, 0xa0)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(18, 14),
            MinWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 90, 0, 0),
            BoxShadow = BoxShadows.Parse("0 4 16 0 #40000000"),
        });
        _allow.Click += (_, _) => Close(allow: true, remember: true);
        _once.Click += (_, _) => Close(allow: true, remember: false);
        _block.Click += (_, _) => Close(allow: false, remember: true);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(allow: false, remember: false);
            }
        };
    }

    /// <summary>The request that waits for the person; null when none is open.</summary>
    public WebViewPermissionEventArgs? Open => _open;

    /// <summary>The camera and microphone lists (#1506).</summary>
    internal ComboBox CameraList => _camera;

    internal ComboBox MicrophoneList => _microphone;

    /// <summary>The question as shown.</summary>
    internal string Question => _question.Text ?? string.Empty;

    /// <summary>Asks about <paramref name="request"/>, or after the open one; the page waits until the person answers.</summary>
    public void Show(WebViewPermissionEventArgs request)
    {
        request.GetDeferral();
        if (_open is not null)
        {
            _waiting.Enqueue(request);
            return;
        }

        Display(request);
    }

    private void Display(WebViewPermissionEventArgs request)
    {
        _open = request;
        var names = request.Kinds.Select(kind => kind switch
        {
            PermissionKind.Camera => "Kamera",
            PermissionKind.Microphone => "Mikrofon",
            _ => "Bildschirm",
        }).ToList();
        var what = names.Count > 1 ? string.Join(", ", names[..^1]) + " und " + names[^1] : names.FirstOrDefault() ?? "";
        _question.Text = $"{request.Origin} möchte {what} verwenden";
        foreach (var (list, kind) in new[] { (_camera, PermissionKind.Camera), (_microphone, PermissionKind.Microphone) })
        {
            var devices = request.Devices.Where(d => d.Kind == kind).ToList();
            list.ItemsSource = devices.Select(d => d.Name).ToList();
            list.Tag = devices;
            list.SelectedIndex = devices.Count > 0 ? 0 : -1;
            list.IsVisible = devices.Count > 0;
        }

        IsVisible = true;
        _block.Focus();
    }

    /// <summary>Erlauben, Nur dieses Mal (<paramref name="remember"/> false) or Blockieren: the answer to the open request.</summary>
    public void Close(bool allow, bool remember)
    {
        if (_open is not { } request)
        {
            return;
        }

        _open = null;
        IsVisible = false;
        request.Allow = allow;
        request.Remember = remember;
        foreach (var list in new[] { _camera, _microphone })
        {
            if (list.Tag is List<CaptureDeviceChoice> devices && list.SelectedIndex >= 0 && list.SelectedIndex < devices.Count)
            {
                request.ChosenDevices.Add(devices[list.SelectedIndex].Id);
            }
        }

        request.Complete();
        if (_waiting.TryDequeue(out var next))
        {
            Display(next);
        }
    }
}
