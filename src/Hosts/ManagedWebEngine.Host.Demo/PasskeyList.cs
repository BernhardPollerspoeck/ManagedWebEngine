using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ManagedWebEngine.Host.Avalonia;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// The demo's passkey suggestions (#1427): while the page waits for a passkey (a conditional <c>navigator.credentials.get</c>)
/// and its webauthn field has the focus, a simple list of the site's passkeys right under the field. Choosing one signs in
/// with it (Windows may ask for Windows Hello first); Esc, a click outside or a navigation closes the list, the page keeps
/// waiting.
/// </summary>
internal sealed class PasskeyList : Canvas
{
    private readonly WebView _view;
    private readonly StackPanel _items = new();
    private readonly Border _box;

    public PasskeyList(WebView view)
    {
        _view = view;
        IsVisible = false;
        // Clicks outside the list reach the page; the list itself takes its own.
        Background = null;
        _box = new Border
        {
            Child = _items,
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xa0, 0xa0, 0xa0)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4),
            MinWidth = 240,
            BoxShadow = BoxShadows.Parse("0 2 8 0 #40000000"),
        };
        Children.Add(_box);
        view.PasskeysOffered += (_, e) => Show(e);
        view.NavigationStarted += (_, _) => Hide();
        view.AddHandler(PointerPressedEvent, (_, _) => Hide(), RoutingStrategies.Tunnel);
        view.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (IsVisible && e.Key == Key.Escape)
            {
                e.Handled = true;
                Hide();
            }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>The passkeys shown; empty while the list is closed.</summary>
    public IReadOnlyList<WebViewPasskey> Shown { get; private set; } = [];

    /// <summary>Signs in with <paramref name="passkey"/> and closes the list.</summary>
    public Task<bool> ChooseAsync(WebViewPasskey passkey)
    {
        Hide();
        return _view.ChoosePasskeyAsync(passkey);
    }

    private void Show(WebViewPasskeysOfferedEventArgs offer)
    {
        _items.Children.Clear();
        _items.Children.Add(new TextBlock
        {
            Text = "Passkey für " + offer.RpId, Foreground = Brushes.DimGray, FontSize = 12, Margin = new Thickness(6, 2, 6, 4),
        });
        foreach (var passkey in offer.Passkeys)
        {
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = passkey.DisplayName.Length > 0 ? passkey.DisplayName : passkey.UserName, FontWeight = FontWeight.SemiBold });
            if (passkey.DisplayName.Length > 0 && passkey.UserName != passkey.DisplayName)
            {
                label.Children.Add(new TextBlock { Text = passkey.UserName, Foreground = Brushes.DimGray, FontSize = 12 });
            }

            var item = new Button
            {
                Content = label, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(6, 4),
            };
            item.Click += (_, _) => _ = ChooseAsync(passkey);
            _items.Children.Add(item);
        }

        // The field's bounds are in the web view's coordinates: the list opens right under its left edge.
        var bounds = offer.FieldBounds;
        var at = _view.TranslatePoint(new Point(bounds.X, bounds.Y + bounds.Height + 2), this) ?? default;
        SetLeft(_box, at.X);
        SetTop(_box, at.Y);
        _box.MinWidth = Math.Max(240, bounds.Width);
        Shown = offer.Passkeys;
        IsVisible = true;
    }

    private void Hide()
    {
        IsVisible = false;
        Shown = [];
    }
}
