using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// The demo's plain sample UI of the script dialogs (#1271): a small modal box over the window, titled with the page's origin,
/// with the message, a text box for prompt, and OK and Cancel (Leave and Stay for beforeunload). The dimmed layer under it
/// keeps the window's other controls from being used until the dialog is answered.
/// </summary>
internal sealed class ScriptDialog : Grid
{
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 380 };
    private readonly TextBox _text = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _ok = new() { MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _cancel = new() { MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private WebViewJavaScriptDialogEventArgs? _open;

    public ScriptDialog()
    {
        IsVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0));
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0),
        };
        buttons.Children.AddRange([_ok, _cancel]);
        var body = new StackPanel();
        body.Children.AddRange([_title, _message, _text, buttons]);
        Children.Add(new Border
        {
            Child = body,
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xa0, 0xa0, 0xa0)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(18, 14),
            MinWidth = 320,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 90, 0, 0),
            BoxShadow = BoxShadows.Parse("0 4 16 0 #40000000"),
        });
        _ok.Click += (_, _) => Close(accept: true);
        _cancel.Click += (_, _) => Close(accept: false);
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                e.Handled = true;
                Close(accept: e.Key == Key.Enter);
            }
        };
    }

    /// <summary>The dialog that waits for the person; null when none is open.</summary>
    public WebViewJavaScriptDialogEventArgs? Open => _open;

    /// <summary>Shows the dialog; the page waits until the person answers it.</summary>
    public void Show(WebViewJavaScriptDialogEventArgs dialog)
    {
        // A dialog still open (not possible for one page, which waits) is dismissed first.
        _open?.Dismiss();
        _open = dialog;
        dialog.Handled = true;
        var beforeUnload = dialog.Kind == JavaScriptDialogKind.BeforeUnload;
        // An opaque origin (a file page, a sandboxed frame) is "null": the dialog names "This page" then, as Chrome does.
        var origin = dialog.Origin is "null" or "" ? "This page" : dialog.Origin;
        _title.Text = beforeUnload ? "Leave site?" : $"{origin} says";
        _message.Text = beforeUnload ? "Changes you made may not be saved." : dialog.Message;
        _text.IsVisible = dialog.Kind == JavaScriptDialogKind.Prompt;
        _text.Text = dialog.DefaultText ?? string.Empty;
        _ok.Content = beforeUnload ? "Leave" : "OK";
        _cancel.Content = beforeUnload ? "Stay" : "Cancel";
        _cancel.IsVisible = dialog.Kind != JavaScriptDialogKind.Alert;
        IsVisible = true;
        if (_text.IsVisible)
        {
            _text.Focus();
            _text.SelectAll();
        }
        else
        {
            _ok.Focus();
        }
    }

    /// <summary>OK or Leave (<paramref name="accept"/>), Cancel or Stay; an alert has only OK.</summary>
    public void Close(bool accept)
    {
        if (_open is not { } dialog)
        {
            return;
        }

        _open = null;
        IsVisible = false;
        if (accept)
        {
            dialog.Accept(dialog.Kind == JavaScriptDialogKind.Prompt ? _text.Text ?? string.Empty : null);
        }
        else
        {
            dialog.Dismiss();
        }
    }
}
