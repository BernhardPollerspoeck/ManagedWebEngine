using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ManagedWebEngine.Host.ScreenCapture;

namespace ManagedWebEngine.Host.Avalonia;

/// <summary>
/// The own choice of a screen share's source in an X11 session (#1513): the tabs "Ganzer Bildschirm" and "Fenster" with a
/// preview and the title of each source, "Teilen" (once one is selected) and "Abbrechen", and where a page asked for sound
/// the option "Systemton teilen" (#1516, off until the person turns it on). <see cref="SelectAsync"/> asks the portal instead
/// in a Wayland session, and then the question "Systemton teilen?" of its own, since the portal offers no sound; hosts call
/// it with their window.
/// </summary>
public sealed class ScreenCaptureDialog : Window
{
    private readonly TabControl _tabs = new();
    private readonly ListBox _monitors = Sources();
    private readonly ListBox _windows = Sources();
    private readonly Button _share = new()
    {
        Content = "Teilen", MinWidth = 96, IsEnabled = false, HorizontalContentAlignment = HorizontalAlignment.Center, Classes = { "accent" },
    };
    private readonly Button _cancel = new()
    {
        Content = "Abbrechen", MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center,
    };

    private readonly CheckBox _systemAudio = new() { Content = "Systemton teilen", VerticalAlignment = VerticalAlignment.Center };

    private readonly TextBlock _question;

    /// <param name="candidates">The monitors and windows to choose from.</param>
    /// <param name="requester">The site that asks (#1515), named in the question; null when the person asked.</param>
    /// <param name="systemAudio">Whether the option "Systemton teilen" is offered (#1516).</param>
    public ScreenCaptureDialog(IReadOnlyList<ScreenCaptureCandidate> candidates, string? requester = null, bool systemAudio = false)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        Title = "Bildschirm teilen";
        Width = 760;
        Height = 560;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var monitor = 0;
        foreach (var candidate in candidates)
        {
            if (candidate.Kind == ScreenCaptureKind.Monitor)
            {
                monitor++;
                _monitors.Items.Add(Item(candidate, candidate.Title.Length > 0 ? $"Bildschirm {monitor} – {candidate.Title}" : $"Bildschirm {monitor}"));
            }
            else
            {
                _windows.Items.Add(Item(candidate, candidate.Title));
            }
        }

        _tabs.Items.Add(new TabItem { Header = "Ganzer Bildschirm", Content = Page(_monitors, "Kein Bildschirm gefunden.") });
        _tabs.Items.Add(new TabItem { Header = "Fenster", Content = Page(_windows, "Kein Fenster gefunden.") });
        _tabs.SelectionChanged += (_, _) => Update();
        _monitors.SelectionChanged += (_, _) => Update();
        _windows.SelectionChanged += (_, _) => Update();
        _monitors.DoubleTapped += (_, _) => Share();
        _windows.DoubleTapped += (_, _) => Share();
        _share.Click += (_, _) => Share();
        _cancel.Click += (_, _) => Close(null);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(null);
            }
        };

        var buttons = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var keys = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        keys.Children.AddRange([_share, _cancel]);
        DockPanel.SetDock(keys, Dock.Right);
        _systemAudio.IsVisible = systemAudio;
        ToolTip.SetTip(_systemAudio, "Der Ton, den das System ausgibt, ohne den Ton dieses Browsers.");
        buttons.Children.AddRange([keys, _systemAudio]);
        _question = new TextBlock
        {
            Text = requester is null ? "Wählen Sie, was Sie teilen möchten." : $"Wählen Sie, was Sie mit {requester} teilen möchten.",
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        };
        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(_question, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.AddRange([_question, buttons, _tabs]);
        Content = layout;
    }

    /// <summary>The tabs: 0 "Ganzer Bildschirm", 1 "Fenster".</summary>
    internal TabControl Tabs => _tabs;

    /// <summary>The question above the tabs, with the asking site when a page asked (#1515).</summary>
    internal string? Question => _question.Text;

    /// <summary>The sources of the tab "Ganzer Bildschirm" and "Fenster", in order.</summary>
    internal IReadOnlyList<ScreenCaptureCandidate> MonitorSources => [.. _monitors.Items.Cast<Control>().Select(item => (ScreenCaptureCandidate)item.Tag!)];

    internal IReadOnlyList<ScreenCaptureCandidate> WindowSources => [.. _windows.Items.Cast<Control>().Select(item => (ScreenCaptureCandidate)item.Tag!)];

    internal Button ShareButton => _share;

    /// <summary>The option "Systemton teilen" (#1516), shown only where it is offered.</summary>
    internal CheckBox SystemAudioOption => _systemAudio;

    /// <summary>Whether the person turned "Systemton teilen" on (#1516); false where it is not offered.</summary>
    public bool ShareSystemAudio => _systemAudio.IsVisible && _systemAudio.IsChecked == true;

    internal Button CancelButton => _cancel;

    /// <summary>Selects <paramref name="candidate"/> in its tab and shows that tab.</summary>
    internal void Select(ScreenCaptureCandidate candidate)
    {
        var list = candidate.Kind == ScreenCaptureKind.Monitor ? _monitors : _windows;
        _tabs.SelectedIndex = candidate.Kind == ScreenCaptureKind.Monitor ? 0 : 1;
        list.SelectedItem = list.Items.Cast<Control>().First(item => ReferenceEquals(item.Tag, candidate));
    }

    /// <summary>
    /// Lets the person choose a screen share's source for <paramref name="owner"/>: the portal's dialog under Wayland, this
    /// dialog under X11. With <see cref="ScreenCaptureOptions.SystemAudio"/> the system's sound is offered (#1516): the option
    /// "Systemton teilen" of this dialog, or under Wayland the question <see cref="AskSystemAudioAsync"/> after the portal's
    /// choice; the answer is the selection's <see cref="ScreenCaptureSelection.SystemAudio"/>. Dispose the selection's source
    /// when the share ends.
    /// </summary>
    public static async Task<ScreenCaptureSelection> SelectAsync(Window owner, ScreenCaptureOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        options ??= new ScreenCaptureOptions();
        if (options.OwnerWindow == 0 && owner.TryGetPlatformHandle() is { HandleDescriptor: "XID" } handle)
        {
            options = options with { OwnerWindow = handle.Handle };
        }

        ScreenCaptureDialog? dialog = null;
        var selection = await ScreenCaptureSelector.SelectAsync(options, candidates =>
        {
            dialog = new ScreenCaptureDialog(candidates, options.Requester, options.SystemAudio);
            return dialog.ShowDialog<ScreenCaptureCandidate?>(owner);
        });
        if (!options.SystemAudio || selection.Status != ScreenCaptureStatus.Selected)
        {
            return selection;
        }

        // The own dialog's option under X11; the portal's dialog (Wayland) has none, so the host asks right after it.
        return selection with { SystemAudio = dialog?.ShareSystemAudio ?? await AskSystemAudioAsync(owner, options.Requester) };
    }

    /// <summary>
    /// The host's question after the portal's dialog (#1516, Wayland): "Systemton teilen?" with "Ton teilen" and "Ohne Ton"
    /// (also Escape and closing the window); true when the person allowed the system's sound.
    /// </summary>
    public static async Task<bool> AskSystemAudioAsync(Window owner, string? requester)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var question = SystemAudioQuestion(requester);
        return await question.ShowDialog<bool?>(owner) == true;
    }

    /// <summary>The window of <see cref="AskSystemAudioAsync"/>: answers true for "Ton teilen", false for "Ohne Ton".</summary>
    internal static Window SystemAudioQuestion(string? requester)
    {
        var window = new Window
        {
            Title = "Systemton teilen?",
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var share = new Button { Content = "Ton teilen", MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center, Classes = { "accent" } };
        var without = new Button { Content = "Ohne Ton", MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
        share.Click += (_, _) => window.Close(true);
        without.Click += (_, _) => window.Close(false);
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                window.Close(false);
            }
        };
        var keys = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        keys.Children.AddRange([share, without]);
        var layout = new StackPanel { Margin = new Thickness(16), MaxWidth = 420 };
        layout.Children.AddRange([
            new TextBlock
            {
                Text = requester is null ? "Auch den Systemton teilen?" : $"Auch den Systemton mit {requester} teilen?",
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeight.SemiBold,
            },
            new TextBlock
            {
                Text = "Geteilt wird der Ton, den das System ausgibt, ohne den Ton dieses Browsers.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
            },
            keys,
        ]);
        window.Content = layout;
        return window;
    }

    private ScreenCaptureCandidate? Selected =>
        ((_tabs.SelectedIndex == 1 ? _windows : _monitors).SelectedItem as Control)?.Tag as ScreenCaptureCandidate;

    private void Update() => _share.IsEnabled = Selected is not null;

    private void Share()
    {
        if (Selected is { } candidate)
        {
            Close(candidate);
        }
    }

    private static ListBox Sources() => new()
    {
        ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel()),
        Background = Brushes.Transparent,
        [ScrollViewer.HorizontalScrollBarVisibilityProperty] = ScrollBarVisibility.Disabled,
    };

    private static Control Page(ListBox list, string empty) => list.Items.Count > 0
        ? list
        : new TextBlock { Text = empty, Margin = new Thickness(8), Foreground = Brushes.Gray };

    private static Control Item(ScreenCaptureCandidate candidate, string title)
    {
        Control preview = candidate.Thumbnail is { } thumbnail ? new Image { Source = Bitmap(thumbnail), Stretch = Stretch.Uniform }
            : new Border { Background = new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)) };
        var body = new StackPanel { Width = 200 };
        body.Children.AddRange([
            new Border { Width = 200, Height = 112, Child = preview, Background = new SolidColorBrush(Color.FromRgb(0xe8, 0xe8, 0xe8)) },
            new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0), MaxWidth = 200 },
        ]);
        ToolTip.SetTip(body, title);
        return new Border { Child = body, Padding = new Thickness(4), Tag = candidate };
    }

    private static WriteableBitmap Bitmap(ScreenCaptureThumbnail thumbnail)
    {
        var bitmap = new WriteableBitmap(new PixelSize(thumbnail.Width, thumbnail.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var pixels = bitmap.Lock();
        for (var y = 0; y < thumbnail.Height; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(thumbnail.Bgra, y * thumbnail.Width * 4, pixels.Address + y * pixels.RowBytes, thumbnail.Width * 4);
        }

        return bitmap;
    }
}
