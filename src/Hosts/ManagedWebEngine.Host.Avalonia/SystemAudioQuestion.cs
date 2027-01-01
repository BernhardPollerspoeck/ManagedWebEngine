using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace ManagedWebEngine.Host.Avalonia;

/// <summary>
/// The window of <see cref="ScreenCaptureDialog.AskSystemAudioAsync"/> (#1516, after the portal's dialog under Wayland):
/// "Systemton teilen?" with the asking site; its dialog result is true for "Ton teilen", false for "Ohne Ton" and Escape,
/// and null when it is closed otherwise.
/// </summary>
internal sealed class SystemAudioQuestion : Window
{
    private readonly TextBlock _question;

    public SystemAudioQuestion(string? requester)
    {
        Title = "Systemton teilen?";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShareButton.Click += (_, _) => Close(true);
        WithoutButton.Click += (_, _) => Close(false);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(false);
            }
        };
        var keys = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        keys.Children.AddRange([ShareButton, WithoutButton]);
        _question = new TextBlock
        {
            Text = requester is null ? "Auch den Systemton teilen?" : $"Auch den Systemton mit {requester} teilen?",
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeight.SemiBold,
        };
        var layout = new StackPanel { Margin = new Thickness(16), MaxWidth = 420 };
        layout.Children.AddRange([
            _question,
            new TextBlock
            {
                Text = "Geteilt wird der Ton, den das System ausgibt, ohne den Ton dieses Browsers.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
            },
            keys,
        ]);
        Content = layout;
    }

    /// <summary>The question, with the asking site.</summary>
    internal string? Question => _question.Text;

    internal Button ShareButton { get; } = new()
    {
        Content = "Ton teilen", MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center, Classes = { "accent" },
    };

    internal Button WithoutButton { get; } = new()
    {
        Content = "Ohne Ton", MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center,
    };
}
