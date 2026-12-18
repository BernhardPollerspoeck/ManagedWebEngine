using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// The demo's question before a page reads the clipboard (#1423, <c>navigator.clipboard.readText</c> and <c>read</c>): "&lt;Site&gt;
/// möchte die Zwischenablage lesen" with Zulassen and Blockieren, asked every time (nothing is remembered). Built like
/// <see cref="AuthDialog"/>: a modal box over a dimmed layer; the page's promise waits until the person answers. Requests that
/// arrive while one is open wait in turn.
/// </summary>
internal sealed class ClipboardDialog : Grid
{
    private readonly TextBlock _question = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 380, FontWeight = FontWeight.SemiBold };
    private readonly Button _allow = new() { Content = "Zulassen", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _block = new()
    {
        Content = "Blockieren", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
    };
    private readonly Queue<WebViewClipboardReadEventArgs> _waiting = new();
    private WebViewClipboardReadEventArgs? _open;

    public ClipboardDialog()
    {
        IsVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0));
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0),
        };
        buttons.Children.AddRange([_allow, _block]);
        var body = new StackPanel();
        body.Children.AddRange([
            _question,
            new TextBlock
            {
                Text = "Die Seite sieht dann Text, Formatierung und Bilder, die Sie kopiert haben.", TextWrapping = TextWrapping.Wrap,
                MaxWidth = 380, Margin = new Thickness(0, 8, 0, 0),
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
        _allow.Click += (_, _) => Close(allow: true);
        _block.Click += (_, _) => Close(allow: false);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(allow: false);
            }
        };
    }

    /// <summary>The request that waits for the person; null when none is open.</summary>
    public WebViewClipboardReadEventArgs? Open => _open;

    /// <summary>The question as shown.</summary>
    internal string Question => _question.Text ?? string.Empty;

    /// <summary>Asks about <paramref name="request"/>, or after the open one; the page waits until the person answers.</summary>
    public void Show(WebViewClipboardReadEventArgs request)
    {
        request.GetDeferral();
        if (_open is not null)
        {
            _waiting.Enqueue(request);
            return;
        }

        Display(request);
    }

    private void Display(WebViewClipboardReadEventArgs request)
    {
        _open = request;
        _question.Text = $"{request.Origin} möchte die Zwischenablage lesen";
        IsVisible = true;
        _block.Focus();
    }

    /// <summary>Zulassen (<paramref name="allow"/>) or Blockieren (the page's promise rejects NotAllowedError).</summary>
    public void Close(bool allow)
    {
        if (_open is not { } request)
        {
            return;
        }

        _open = null;
        IsVisible = false;
        request.Allow = allow;
        request.Complete();
        if (_waiting.TryDequeue(out var next))
        {
            Display(next);
        }
    }
}
