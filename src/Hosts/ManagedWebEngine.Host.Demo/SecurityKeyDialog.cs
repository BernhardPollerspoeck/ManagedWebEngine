using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ManagedWebEngine.Auth;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// The demo's security key dialog of WebAuthn on Linux (#1388): "Sicherheitsschlüssel" with the site, and per prompt the request
/// to insert or touch the key, a PIN box with the tries left, the list of the key's accounts for the site, or the error; OK
/// and Abbrechen (Schließen for an error). Built like <see cref="AuthDialog"/>: a modal box over a dimmed layer. Prompts the
/// authenticator closes (key inserted or touched, timeout) disappear by themselves; prompts that arrive while one is open wait
/// in turn.
/// </summary>
internal sealed class SecurityKeyDialog : Grid
{
    private readonly TextBlock _site = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 380 };
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 380, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBox _pin = new() { PasswordChar = '•', Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _retries = new() { Margin = new Thickness(0, 4, 0, 0), Foreground = Brushes.DimGray };
    private readonly ListBox _accounts = new() { Margin = new Thickness(0, 6, 0, 0), MaxHeight = 200 };
    private readonly Button _ok = new() { Content = "OK", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _cancel = new()
    {
        Content = "Abbrechen", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
    };
    private WebViewAuthenticatorPromptEventArgs? _open;
    private readonly Queue<WebViewAuthenticatorPromptEventArgs> _waiting = new();

    public SecurityKeyDialog()
    {
        IsVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0));
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0),
        };
        buttons.Children.AddRange([_ok, _cancel]);
        var body = new StackPanel();
        body.Children.AddRange([
            new TextBlock { Text = "Sicherheitsschlüssel", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) },
            _site, _text, _pin, _retries, _accounts, buttons,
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
        _ok.Click += (_, _) => Close(confirm: true);
        _cancel.Click += (_, _) => Close(confirm: false);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape || (e.Key == Key.Enter && _ok.IsVisible))
            {
                e.Handled = true;
                Close(confirm: e.Key == Key.Enter);
            }
        };
    }

    /// <summary>The prompt that is shown; null when none is open.</summary>
    public WebViewAuthenticatorPromptEventArgs? Open => _open;

    /// <summary>Shows <paramref name="prompt"/>, or after the open one; it closes when the person answers or the authenticator closes it.</summary>
    public void Show(WebViewAuthenticatorPromptEventArgs prompt)
    {
        prompt.GetDeferral();
        prompt.Closed += (_, _) => OnClosed(prompt);
        if (_open is not null)
        {
            _waiting.Enqueue(prompt);
            return;
        }

        Display(prompt);
    }

    private void Display(WebViewAuthenticatorPromptEventArgs prompt)
    {
        _open = prompt;
        _site.Text = prompt.IsRegistration ? $"Registrierung bei {prompt.RpId}" : $"Anmeldung bei {prompt.RpId}";
        _text.Text = prompt.Kind switch
        {
            AuthenticatorPromptKind.InsertKey => "Bitte Sicherheitsschlüssel einstecken.",
            AuthenticatorPromptKind.TouchKey => "Bitte Schlüssel berühren.",
            AuthenticatorPromptKind.PinNeeded => "PIN des Sicherheitsschlüssels",
            AuthenticatorPromptKind.ChooseAccount => "Konto auswählen:",
            _ => prompt.Message,
        };
        _pin.IsVisible = prompt.Kind == AuthenticatorPromptKind.PinNeeded;
        _pin.Text = string.Empty;
        _retries.IsVisible = prompt.Kind == AuthenticatorPromptKind.PinNeeded && prompt.RetriesLeft >= 0;
        _retries.Text = prompt.RetriesLeft == 1 ? "Noch 1 Versuch" : $"Noch {prompt.RetriesLeft} Versuche";
        _accounts.IsVisible = prompt.Kind == AuthenticatorPromptKind.ChooseAccount;
        _accounts.ItemsSource = prompt.Accounts
            .Select(a => a.DisplayName.Length > 0 && a.DisplayName != a.Name ? $"{a.DisplayName} ({a.Name})" : a.Name).ToList();
        _accounts.SelectedIndex = prompt.Accounts.Count > 0 ? 0 : -1;
        _ok.IsVisible = prompt.Kind is AuthenticatorPromptKind.PinNeeded or AuthenticatorPromptKind.ChooseAccount;
        _cancel.Content = prompt.Kind == AuthenticatorPromptKind.Error ? "Schließen" : "Abbrechen";
        IsVisible = true;
        if (_pin.IsVisible)
        {
            _pin.Focus();
        }
        else
        {
            Focus();
        }
    }

    /// <summary>Types the PIN, as the person would; for the tests.</summary>
    internal void Fill(string pin) => _pin.Text = pin;

    /// <summary>OK (<paramref name="confirm"/>) with the PIN or the chosen account, or Abbrechen (the page's call fails).</summary>
    public void Close(bool confirm)
    {
        if (_open is not { } prompt)
        {
            return;
        }

        if (confirm)
        {
            prompt.Pin = _pin.Text ?? string.Empty;
            prompt.Account = _accounts.SelectedIndex;
        }
        else
        {
            prompt.Cancel = prompt.Kind != AuthenticatorPromptKind.Error;
        }

        prompt.Complete();
        Next();
    }

    // The authenticator closed a prompt: it disappears, shown or waiting.
    private void OnClosed(WebViewAuthenticatorPromptEventArgs prompt)
    {
        if (_open == prompt)
        {
            Next();
        }
        else if (_waiting.Contains(prompt))
        {
            var rest = _waiting.Where(p => p != prompt).ToList();
            _waiting.Clear();
            rest.ForEach(_waiting.Enqueue);
        }
    }

    private void Next()
    {
        _open = null;
        IsVisible = false;
        if (_waiting.TryDequeue(out var next))
        {
            Display(next);
        }
    }
}
