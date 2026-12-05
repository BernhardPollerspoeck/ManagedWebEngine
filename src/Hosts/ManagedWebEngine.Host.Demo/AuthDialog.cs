using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// The demo's login dialog of HTTP authentication (#1299): "Anmeldung erforderlich", naming the site and the server's realm,
/// with a warning when the connection is not secure, a user name and a password box, and Anmelden and Abbrechen. Built like
/// <see cref="ScriptDialog"/>: a modal box over a dimmed layer; the navigation waits until the person answers. Requests that
/// arrive while one is open (the page and a frame, or two frames) wait in turn and are shown one after the other.
/// </summary>
internal sealed class AuthDialog : Grid
{
    private readonly TextBlock _site = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 380 };
    private readonly TextBlock _realm = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 380, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _insecure = new()
    {
        Text = "Die Verbindung zu dieser Website ist nicht sicher: Benutzername und Passwort werden lesbar übertragen.",
        TextWrapping = TextWrapping.Wrap, MaxWidth = 380, Foreground = new SolidColorBrush(Color.FromRgb(0xb3, 0x26, 0x1e)),
        Margin = new Thickness(0, 8, 0, 0),
    };
    private readonly TextBox _user = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBox _password = new() { PasswordChar = '•', Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button _login = new() { Content = "Anmelden", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _cancel = new()
    {
        Content = "Abbrechen", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
    };
    private WebViewAuthenticationEventArgs? _open;
    private readonly Queue<WebViewAuthenticationEventArgs> _waiting = new();

    public AuthDialog()
    {
        IsVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0));
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0),
        };
        buttons.Children.AddRange([_login, _cancel]);
        var body = new StackPanel();
        body.Children.AddRange([
            new TextBlock { Text = "Anmeldung erforderlich", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) },
            _site, _realm, _insecure,
            new TextBlock { Text = "Benutzername", Margin = new Thickness(0, 12, 0, 0) }, _user,
            new TextBlock { Text = "Passwort", Margin = new Thickness(0, 8, 0, 0) }, _password,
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
        _login.Click += (_, _) => Close(login: true);
        _cancel.Click += (_, _) => Close(login: false);
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                e.Handled = true;
                Close(login: e.Key == Key.Enter);
            }
        };
    }

    /// <summary>The request that waits for the person; null when none is open.</summary>
    public WebViewAuthenticationEventArgs? Open => _open;

    /// <summary>Shows the dialog for <paramref name="request"/>, or after the open one; the navigation waits until the person answers.</summary>
    public void Show(WebViewAuthenticationEventArgs request)
    {
        request.GetDeferral();
        if (_open is not null)
        {
            _waiting.Enqueue(request);
            return;
        }

        Display(request);
    }

    private void Display(WebViewAuthenticationEventArgs request)
    {
        _open = request;
        _site.Text = $"{request.Origin} verlangt einen Benutzernamen und ein Passwort.";
        _realm.Text = request.Realm.Length == 0 ? string.Empty : $"Bereich: „{request.Realm}“";
        _realm.IsVisible = request.Realm.Length > 0;
        _insecure.IsVisible = !request.IsSecure;
        _user.Text = string.Empty;
        _password.Text = string.Empty;
        IsVisible = true;
        _user.Focus();
    }

    /// <summary>Fills the boxes, as the person would type; for the tests.</summary>
    internal void Fill(string user, string password)
    {
        _user.Text = user;
        _password.Text = password;
    }

    /// <summary>Anmelden (<paramref name="login"/>) with what the person typed, or Abbrechen (the server's 401 page is shown).</summary>
    public void Close(bool login)
    {
        if (_open is not { } request)
        {
            return;
        }

        _open = null;
        IsVisible = false;
        if (login)
        {
            request.UserName = _user.Text ?? string.Empty;
            request.Password = _password.Text ?? string.Empty;
        }
        else
        {
            request.Cancel = true;
        }

        request.Complete();
        if (_waiting.TryDequeue(out var next))
        {
            Display(next);
        }
    }
}
