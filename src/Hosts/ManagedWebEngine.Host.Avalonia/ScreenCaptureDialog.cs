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
/// preview and the title of each source, "Teilen" (once one is selected) and "Abbrechen". <see cref="SelectAsync"/> asks
/// the portal instead in a Wayland session; hosts call it with their window.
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

    private readonly TextBlock _question;

    /// <param name="candidates">The monitors and windows to choose from.</param>
    /// <param name="requester">The site that asks (#1515), named in the question; null when the person asked.</param>
    public ScreenCaptureDialog(IReadOnlyList<ScreenCaptureCandidate> candidates, string? requester = null)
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

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.AddRange([_share, _cancel]);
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
    /// dialog under X11. Dispose the selection's source when the share ends.
    /// </summary>
    public static Task<ScreenCaptureSelection> SelectAsync(Window owner, ScreenCaptureOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        options ??= new ScreenCaptureOptions();
        if (options.OwnerWindow == 0 && owner.TryGetPlatformHandle() is { HandleDescriptor: "XID" } handle)
        {
            options = options with { OwnerWindow = handle.Handle };
        }

        return ScreenCaptureSelector.SelectAsync(options,
            candidates => new ScreenCaptureDialog(candidates, options.Requester).ShowDialog<ScreenCaptureCandidate?>(owner));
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
