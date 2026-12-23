using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ManagedWebEngine.Host.Demo;
using ManagedWebEngine.Host.Wpf.DevTools;

namespace ManagedWebEngine.Host.Wpf.Demo;

/// <summary>
/// One window: back, forward, reload, the address bar and a loading indicator above the web view (the page and its
/// scrollbar). Ctrl+Plus, Ctrl+Minus and Ctrl+0 zoom the page, F5 and Ctrl+R reload, Alt+Left and Alt+Right go back and
/// forward, Ctrl+L selects the address, Ctrl+P prints through the print dialog (#1304). F12 docks the inspector below the page and closes it again, as in the Avalonia demo.
/// </summary>
internal sealed class MainWindow : Window
{
    public const string ProductName = "ManagedWebEngine WPF Sample";

    /// <summary>The zoom steps of Ctrl+Plus and Ctrl+Minus (1 is 100 %), as in the Avalonia demo.</summary>
    internal static readonly double[] ZoomSteps = [0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4, 5];

    private readonly Button _back = new() { Content = "←", Width = 36, ToolTip = "Back (Alt+Left)" };
    private readonly Button _forward = new() { Content = "→", Width = 36, ToolTip = "Forward (Alt+Right)" };
    private readonly Button _reload = new() { Content = "⟳", Width = 36, ToolTip = "Reload (F5)" };
    private readonly TextBox _address = new() { VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 2, 4, 2) };
    private readonly ProgressBar _loading = new() { IsIndeterminate = true, Height = 3, Visibility = Visibility.Collapsed };
    private readonly TextBlock _error = new() { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 8, 4) };
    private readonly Border _errorBar;
    private readonly WebView _view = new();
    private readonly DevToolsView _devTools = new();
    private readonly Border _inspectorDock = new() { Visibility = Visibility.Collapsed };
    private readonly GridSplitter _inspectorSplitter = new()
    {
        Height = 4,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        ResizeDirection = GridResizeDirection.Rows,
        Background = Brushes.Gray,
        Visibility = Visibility.Collapsed,
    };
    private readonly Grid _pageArea = new();

    public MainWindow(IEngineConnection connection, string? startUrl)
    {
        Title = WindowTitleFor(string.Empty);
        Width = 1100;
        Height = 800;

        foreach (var button in new[] { _back, _forward, _reload })
        {
            button.Margin = new Thickness(0, 0, 4, 0);
        }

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
        foreach (var button in new[] { _back, _forward, _reload })
        {
            DockPanel.SetDock(button, Dock.Left);
            toolbar.Children.Add(button);
        }

        toolbar.Children.Add(_address);
        _errorBar = new Border { Background = new SolidColorBrush(Color.FromRgb(0xb9, 0x1c, 0x1c)), Child = _error, Visibility = Visibility.Collapsed };

        _pageArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _pageArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _pageArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
        Grid.SetRow(_inspectorSplitter, 1);
        Grid.SetRow(_inspectorDock, 2);
        _pageArea.Children.Add(_view);
        _pageArea.Children.Add(_inspectorSplitter);
        _pageArea.Children.Add(_inspectorDock);

        var content = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(_loading, Dock.Top);
        DockPanel.SetDock(_errorBar, Dock.Top);
        content.Children.Add(toolbar);
        content.Children.Add(_loading);
        content.Children.Add(_errorBar);
        content.Children.Add(_pageArea);
        Content = content;

        _view.Connection = connection;
        _inspectorDock.Child = _devTools;
        _devTools.Connection = connection;
        _devTools.Page = _view.Page;
        // The web view reads the connection; the inspector gets the page's messages from it.
        _view.EngineMessageReceived += (_, message) => _devTools.HandleMessage(message);
        _view.NavigationCommitted += (_, _) => ShowError(null);
        _view.TitleChanged += (_, _) => Title = WindowTitleFor(_view.Title);
        _view.Core.StateChanged += (_, _) => SyncState();
        _view.Error += (_, e) =>
        {
            DemoLog.Error(e.Message, e.Exception);
            ShowError(e.Exception is null ? e.Message : $"Unexpected error: {e.Exception.Message} (details in {DemoLog.FilePath})");
        };
        // The web view shows the crash page with Reload; the log keeps why.
        _view.Crashed += (_, e) => DemoLog.Error($"The page's renderer is gone ({e.Reason}): {e.Message}");
        _view.ConsoleMessageReceived += (_, e) => DemoLog.Console(new ConsoleMessage(_view.Page, e.Level, e.Text, e.Source, e.Line));
        // The page's window.print() opens the print dialog, as Ctrl+P does (#1304).
        Printer = _view.PrintAsync;
        _view.PrintRequested += (_, _) => _ = PrintAsync();
        if (startUrl is not null && AddressNormalizer.Normalize(startUrl) is { } start)
        {
            _view.Navigate(start);
        }

        SyncState();
    }

    internal WebView WebView => _view;

    internal TextBox Address => _address;

    /// <summary>The dock of the F12 inspector below the page.</summary>
    internal Border InspectorDock => _inspectorDock;

    /// <summary>The F12 inspector in the dock; it gets the page's messages from <see cref="WebView.EngineMessageReceived"/>.</summary>
    internal DevToolsView DevTools => _devTools;

    /// <summary>F12: docks the inspector below the page (a third of the window, resizable) and opens it, or closes it.</summary>
    internal void ToggleInspector()
    {
        var open = !_devTools.IsInspectorOpen;
        _pageArea.RowDefinitions[2].Height = open ? new GridLength(Math.Max(200, ActualHeight / 3)) : new GridLength(0);
        _inspectorDock.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _inspectorSplitter.Visibility = _inspectorDock.Visibility;
        _devTools.IsInspectorOpen = open;
    }

    /// <summary>The window title for a page title.</summary>
    internal static string WindowTitleFor(string pageTitle) =>
        string.IsNullOrWhiteSpace(pageTitle) ? ProductName : $"{pageTitle.Trim()} - {ProductName}";

    /// <summary>The next zoom step above <paramref name="zoom"/>, at most the last one.</summary>
    internal static double ZoomIn(double zoom) => ZoomSteps.FirstOrDefault(step => step > zoom + 0.001, ZoomSteps[^1]);

    /// <summary>The next zoom step below <paramref name="zoom"/>, at least the first one.</summary>
    internal static double ZoomOut(double zoom) => ZoomSteps.LastOrDefault(step => step < zoom - 0.001, ZoomSteps[0]);

    /// <summary>The window's shortcuts; true when the key was one of them.</summary>
    /// <summary>Prints the page through Windows' print dialog (#1304): the web view's PrintAsync; tests put a fake in.</summary>
    internal Func<SystemPrintOptions?, Task<SystemPrintResult>> Printer { get; set; }

    /// <summary>Ctrl+P and window.print() (#1304): the print dialog with the page's title as the job's name; failures show in the red bar.</summary>
    internal async Task PrintAsync()
    {
        try
        {
            if (await Printer(new SystemPrintOptions { Title = _view.Title }) == SystemPrintResult.NotAvailable)
            {
                ShowError("Printing is not available: no printer is installed.");
            }
        }
        catch (InvalidOperationException exception)
        {
            DemoLog.Error($"Printing failed: {exception.Message}", exception);
            ShowError($"Printing failed: {exception.Message}");
        }
    }

    internal bool HandleShortcut(Key key, ModifierKeys modifiers)
    {
        var control = modifiers is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift);
        if (key == Key.F5 || (key == Key.R && modifiers == ModifierKeys.Control))
        {
            _view.Reload();
        }
        else if (key == Key.Left && modifiers == ModifierKeys.Alt)
        {
            _view.GoBack();
        }
        else if (key == Key.Right && modifiers == ModifierKeys.Alt)
        {
            _view.GoForward();
        }
        else if (key == Key.F12 && modifiers == ModifierKeys.None)
        {
            ToggleInspector();
        }
        else if (key == Key.P && modifiers == ModifierKeys.Control)
        {
            _ = PrintAsync();
        }
        else if (key == Key.L && modifiers == ModifierKeys.Control)
        {
            _address.Focus();
            _address.SelectAll();
        }
        else if (control && key is Key.OemPlus or Key.Add)
        {
            _view.ZoomFactor = ZoomIn(_view.ZoomFactor);
        }
        else if (control && key is Key.OemMinus or Key.Subtract)
        {
            _view.ZoomFactor = ZoomOut(_view.ZoomFactor);
        }
        else if (modifiers == ModifierKeys.Control && key is Key.D0 or Key.NumPad0)
        {
            _view.ZoomFactor = 1;
        }
        else
        {
            return false;
        }

        return true;
    }

    /// <summary>The window's shortcuts come before the page: the window sees the keys first (preview), also Alt+arrows.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!e.Handled && HandleShortcut(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
    }

    private void SyncState()
    {
        if (!_address.IsKeyboardFocusWithin)
        {
            _address.Text = _view.Source;
        }

        _loading.Visibility = _view.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        _back.IsEnabled = _view.CanGoBack;
        _forward.IsEnabled = _view.CanGoForward;
    }

    internal void ShowError(string? message)
    {
        _error.Text = message;
        _errorBar.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
