using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ManagedWebEngine.Host.Avalonia;
using ManagedWebEngine.Host.Avalonia.DevTools;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// One window: back, forward, reload, the address bar and a loading indicator above the web view (the page and its
/// scrollbar). Ctrl+Plus, Ctrl+Minus and Ctrl+0 zoom the page; F12 docks the inspector below the page and closes it again.
/// A popup of the page (<c>window.open</c>, a <c>target=_blank</c> link, #1270) opens in a new window of its own, sized by the
/// popup's features, and a script's <c>window.close()</c> closes the window.
/// </summary>
internal sealed class MainWindow : Window
{
    public const string ProductName = "ManagedWebEngine Demo";

    /// <summary>The zoom steps of Ctrl+Plus and Ctrl+Minus (1 is 100 %).</summary>
    internal static readonly double[] ZoomSteps = [0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4, 5];

    private readonly Button _back = new() { Content = "←", Width = 36 };
    private readonly Button _forward = new() { Content = "→", Width = 36 };
    private readonly Button _reload = new() { Content = "⟳", Width = 36 };
    private readonly TextBox _address = new() { VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _loading = new() { IsIndeterminate = true, Height = 3, MinHeight = 3, IsVisible = false };
    private readonly TextBlock _error = new() { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4) };
    private readonly Border _errorBar;
    private readonly WebView _view = new();
    private readonly DevToolsView _devTools = new() { IsVisible = false };
    private readonly GridSplitter _devToolsSplitter = new() { ResizeDirection = GridResizeDirection.Rows, Height = 4, IsVisible = false };
    private readonly Grid _pageArea = new() { RowDefinitions = new RowDefinitions("*,Auto,0") };
    private readonly IEngineConnection _connection;

    /// <summary>The toolbar's height above the page, added to a popup's requested height.</summary>
    private const double ToolbarHeight = 48;

    public MainWindow(IEngineConnection connection, string? startUrl)
    {
        Title = WindowTitleFor(string.Empty);
        Width = 1100;
        Height = 800;
        _connection = connection;

        foreach (var button in new[] { _back, _forward, _reload })
        {
            button.Margin = new Thickness(0, 0, 4, 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
        }

        ToolTip.SetTip(_back, "Back (Alt+Left)");
        ToolTip.SetTip(_forward, "Forward (Alt+Right)");
        ToolTip.SetTip(_reload, "Reload (F5)");
        _back.Click += (_, _) => _view.GoBack();
        _forward.Click += (_, _) => _view.GoForward();
        _reload.Click += (_, _) => _view.Reload();
        _address.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (AddressNormalizer.Normalize(_address.Text) is { } url)
                {
                    _view.Navigate(url);
                    _view.Focus();
                }
            }
        };

        var toolbar = new DockPanel { Margin = new Thickness(6), LastChildFill = true };
        DockPanel.SetDock(_back, Dock.Left);
        DockPanel.SetDock(_forward, Dock.Left);
        DockPanel.SetDock(_reload, Dock.Left);
        toolbar.Children.AddRange([_back, _forward, _reload, _address]);

        _errorBar = new Border { Background = new SolidColorBrush(Color.FromRgb(0xb9, 0x1c, 0x1c)), Child = _error, IsVisible = false };

        var content = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(_loading, Dock.Top);
        DockPanel.SetDock(_errorBar, Dock.Top);
        Grid.SetRow(_devToolsSplitter, 1);
        Grid.SetRow(_devTools, 2);
        _devToolsSplitter.Background = Brushes.Gray;
        _pageArea.Children.AddRange([_view, _devToolsSplitter, _devTools]);
        content.Children.AddRange([toolbar, _loading, _errorBar, _pageArea]);
        Content = content;

        _view.Connection = connection;
        _devTools.Connection = connection;
        _devTools.Page = _view.Page;
        // The web view reads the connection; the inspector gets the page's messages from it.
        _view.EngineMessageReceived += (_, message) => _devTools.HandleMessage(message);
        _view.PropertyChanged += OnViewChanged;
        _view.Error += (_, e) =>
        {
            DemoLog.Error(e.Message, e.Exception);
            ShowError(e.Exception is null ? e.Message : $"Unexpected error: {e.Exception.Message} (details in {DemoLog.FilePath})");
        };
        // The web view shows the crash page with Reload; the log keeps why.
        _view.Crashed += (_, e) => DemoLog.Error($"The page's renderer is gone ({e.Reason}): {e.Message}");
        _view.NewWindowRequested += (_, e) => e.NewWindow = OpenPopup(e.Features).WebView.Core;
        _view.WindowCloseRequested += (_, _) => Close();
        _view.ConsoleMessageReceived += (_, e) => DemoLog.Console(new ConsoleMessage(_view.Page, e.Level, e.Text, e.Source, e.Line));
        if (startUrl is not null && AddressNormalizer.Normalize(startUrl) is { } start)
        {
            _view.Navigate(start);
        }

        UpdateButtons();
    }

    internal WebView WebView => _view;

    /// <summary>The window of the page's last popup; null before the first.</summary>
    internal MainWindow? LastPopup { get; private set; }

    /// <summary>
    /// A new demo window for a popup of the page: as large as the features ask (the page area; the toolbar comes on top) and
    /// where they ask. It is shown after the web view core took it over, so it never reads the connection itself.
    /// </summary>
    private MainWindow OpenPopup(WindowFeatures features)
    {
        var popup = new MainWindow(_connection, null);
        if (features.Width is { } width)
        {
            popup.Width = width;
        }

        if (features.Height is { } height)
        {
            popup.Height = height + ToolbarHeight;
        }

        if (features.Left is not null || features.Top is not null)
        {
            popup.WindowStartupLocation = WindowStartupLocation.Manual;
            popup.Position = new PixelPoint(features.Left ?? 0, features.Top ?? 0);
        }

        // Closing the popup's window closes its page; the opener's handle reports closed.
        popup.Closed += (_, _) => popup._view.Core.ClosePage();
        LastPopup = popup;
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            popup._devTools.Page = popup._view.Page;
            popup.Show();
        });
        return popup;
    }

    internal DevToolsView DevTools => _devTools;

    /// <summary>F12: docks the inspector below the page (a third of the window, resizable) or closes it.</summary>
    internal void ToggleDevTools()
    {
        var open = !_devTools.IsInspectorOpen;
        _pageArea.RowDefinitions[2].Height = open ? new GridLength(Math.Max(200, Bounds.Height / 3)) : new GridLength(0);
        _devTools.IsVisible = open;
        _devToolsSplitter.IsVisible = open;
        _devTools.IsInspectorOpen = open;
    }

    /// <summary>The window title for a page title.</summary>
    internal static string WindowTitleFor(string pageTitle) =>
        string.IsNullOrWhiteSpace(pageTitle) ? ProductName : $"{pageTitle.Trim()} - {ProductName}";

    /// <summary>The next zoom step above <paramref name="zoom"/>, at most the last one.</summary>
    internal static double ZoomIn(double zoom) => ZoomSteps.FirstOrDefault(step => step > zoom + 0.001, ZoomSteps[^1]);

    /// <summary>The next zoom step below <paramref name="zoom"/>, at least the first one.</summary>
    internal static double ZoomOut(double zoom) => ZoomSteps.LastOrDefault(step => step < zoom - 0.001, ZoomSteps[0]);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
        {
            return;
        }

        var control = e.KeyModifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift);
        if (e.Key == Key.F5 || (e.Key == Key.R && e.KeyModifiers == KeyModifiers.Control))
        {
            _view.Reload();
        }
        else if (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt)
        {
            _view.GoBack();
        }
        else if (e.Key == Key.Right && e.KeyModifiers == KeyModifiers.Alt)
        {
            _view.GoForward();
        }
        else if (e.Key == Key.F12 && e.KeyModifiers == KeyModifiers.None)
        {
            ToggleDevTools();
        }
        else if (e.Key == Key.L && e.KeyModifiers == KeyModifiers.Control)
        {
            _address.Focus();
            _address.SelectAll();
        }
        else if (control && e.Key is Key.OemPlus or Key.Add)
        {
            _view.ZoomFactor = ZoomIn(_view.ZoomFactor);
        }
        else if (control && e.Key is Key.OemMinus or Key.Subtract)
        {
            _view.ZoomFactor = ZoomOut(_view.ZoomFactor);
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.D0 or Key.NumPad0)
        {
            _view.ZoomFactor = 1;
        }
        else
        {
            return;
        }

        e.Handled = true;
    }

    private void OnViewChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WebView.SourceProperty)
        {
            _address.Text = _view.Source;
            ShowError(null);
        }
        else if (e.Property == WebView.TitleProperty)
        {
            Title = WindowTitleFor(_view.Title);
        }
        else if (e.Property == WebView.IsLoadingProperty)
        {
            _loading.IsVisible = _view.IsLoading;
        }
        else if (e.Property == WebView.CanGoBackProperty || e.Property == WebView.CanGoForwardProperty)
        {
            UpdateButtons();
        }
    }

    /// <summary>Shows an error from the start (the renderer did not start) until the next navigation.</summary>
    internal void ShowStartError(string message) => ShowError(message);

    private void ShowError(string? message)
    {
        _error.Text = message;
        _errorBar.IsVisible = message is not null;
    }

    private void UpdateButtons()
    {
        _back.IsEnabled = _view.CanGoBack;
        _forward.IsEnabled = _view.CanGoForward;
    }
}
