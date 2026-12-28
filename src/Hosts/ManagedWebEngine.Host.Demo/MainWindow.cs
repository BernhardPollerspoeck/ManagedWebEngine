using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ManagedWebEngine.Host.Avalonia;
using ManagedWebEngine.Host.Avalonia.DevTools;
using ManagedWebEngine.Host.ScreenCapture;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// One window: back, forward, reload, the address bar and a loading indicator above the web view (the page and its
/// scrollbar). Ctrl+Plus, Ctrl+Minus and Ctrl+0 zoom the page; F12 docks the inspector below the page and closes it again.
/// "Seite funktioniert nicht?" next to the address bar opens the split view (#1275): the page as it is on the left, a test
/// load with the Firefox identity on the right; "Maskiert als Firefox" shows while the page is masked and ends it.
/// A popup of the page (<c>window.open</c>, a <c>target=_blank</c> link, #1270) opens in a new window of its own, sized by the
/// popup's features, and a script's <c>window.close()</c> closes the window.
/// A download asks where to save it (the Downloads folder first) and shows a line with its progress and Cancel below the page.
/// Ctrl+F opens the find bar below the address bar (#1297): the count of the matches ("3 von 12"), up and down (or Enter and
/// Shift+Enter) move between them, Esc closes the bar and the highlights.
/// </summary>
internal sealed class MainWindow : Window
{
    public const string ProductName = "ManagedWebEngine Demo";

    /// <summary>The zoom steps of Ctrl+Plus and Ctrl+Minus (1 is 100 %).</summary>
    internal static readonly double[] ZoomSteps = [0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4, 5];

    private readonly Button _back = new() { Content = "←", Width = 36 };
    // The hint while the page is in fullscreen (#1507), for a few seconds at the top of the window.
    private readonly Border _fullscreenHint = new()
    {
        IsVisible = false, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 24, 0, 0), Padding = new Thickness(16, 8), CornerRadius = new CornerRadius(6),
        Background = new SolidColorBrush(Color.FromArgb(0xd0, 0x20, 0x20, 0x20)),
        Child = new TextBlock { Text = "Esc zum Beenden", Foreground = Brushes.White, FontSize = 16 },
    };
    private readonly Button _forward = new() { Content = "→", Width = 36 };
    private readonly Button _reload = new() { Content = "⟳", Width = 36 };
    private readonly TextBox _address = new() { VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Image _favicon = new() { Width = 16, Height = 16, Margin = new Thickness(8, 0, 6, 0), IsVisible = false };
    private readonly ProgressBar _loading = new() { IsIndeterminate = true, Height = 3, MinHeight = 3, IsVisible = false };
    private readonly TextBlock _error = new() { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4) };
    private readonly Border _errorBar;
    private readonly WebView _view = new();
    private readonly DevToolsView _devTools = new() { IsVisible = false };
    private readonly GridSplitter _devToolsSplitter = new() { ResizeDirection = GridResizeDirection.Rows, Height = 4, IsVisible = false };
    private readonly Grid _pageArea = new() { RowDefinitions = new RowDefinitions("*,Auto,0") };
    private readonly PageConnections _pages;
    private readonly Button _notWorking = new() { Content = "Seite funktioniert nicht?", Margin = new Thickness(4, 0, 0, 0) };
    // The page's security state (#1300): shown next to the address bar while the page's invalid certificate was accepted.
    private readonly TextBlock _notSecure = new()
    {
        Text = "Nicht sicher", Foreground = Brushes.Firebrick, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(6, 0), IsVisible = false,
    };
    private readonly Button _masked = new() { Content = "Maskiert als Firefox", Margin = new Thickness(4, 0, 0, 0), IsVisible = false };
    // The page records (#1506): shown while a camera or microphone track runs, with the menu "Beenden".
    private readonly Button _capturing = new() { Margin = new Thickness(4, 0, 0, 0), IsVisible = false, Foreground = Brushes.White,
        Background = new SolidColorBrush(Color.FromRgb(0xc6, 0x28, 0x28)) };
    // The page shares the screen (#1515): shown while a getDisplayMedia track runs, with the menu "Beenden".
    private readonly Button _sharing = new() { Content = "Bildschirm wird geteilt", Margin = new Thickness(4, 0, 0, 0), IsVisible = false,
        Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromRgb(0x15, 0x65, 0xc0)) };
    private bool _headersAndFooters;
    /// <summary>The menu entry "Drucken…" of the window's menu "⋮": the print preview (#1485), also Ctrl+P.</summary>
    internal MenuItem PrintMenuItem { get; } = new() { Header = "Drucken…", InputGesture = new KeyGesture(Key.P, KeyModifiers.Control) };

    /// <summary>The menu entry "Als PDF drucken…" of the window's menu "⋮" (#1301).</summary>
    internal MenuItem PrintToPdfMenuItem { get; } = new() { Header = "Als PDF drucken…" };

    /// <summary>
    /// The check entry "Kopf- und Fußzeilen" of the window's menu "⋮" (#1455): off by default, as in Chrome; when checked,
    /// printing and printing to PDF add the date, the title, the URL and the page numbers in the page margins.
    /// </summary>
    internal MenuItem HeadersAndFootersMenuItem { get; } = new() { Header = "Kopf- und Fußzeilen", ToggleType = MenuItemToggleType.CheckBox };

    /// <summary>
    /// The menu entry "Bildschirm teilen…" of the window's menu "⋮" (#1513): the choice of a screen share's source (the
    /// portal's dialog under Wayland, the own dialog under X11); the notice bar names the chosen source.
    /// </summary>
    internal MenuItem ShareScreenMenuItem { get; } = new() { Header = "Bildschirm teilen…" };

    /// <summary>Chooses the source of "Bildschirm teilen…": the web view package's dialog. Tests replace it.</summary>
    internal Func<Task<ScreenCaptureSelection>> ScreenCaptureChooser { get; set; }

    // The chosen source of "Bildschirm teilen…": kept (the portal's session open) until the next choice or the window closes.
    private ScreenCaptureSource? _screenCapture;
    private bool _closed;

    /// <summary>The menu entry "Cache leeren" of the window's menu "⋮": clears the engine's whole HTTP cache (#1431).</summary>
    internal MenuItem ClearCacheMenuItem { get; } = new() { Header = "Cache leeren" };

    private readonly Button _menu = new() { Content = "⋮", Width = 36, Margin = new Thickness(4, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Grid _split = new() { ColumnDefinitions = new ColumnDefinitions("*,0,0"), RowDefinitions = new RowDefinitions("Auto,*") };
    private readonly TextBlock _ownCaption = new() { Text = "Eigene Kennung", FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 4), IsVisible = false };
    private readonly TextBlock _testCaption = new() { Text = "Als Firefox (Test)", FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 4), IsVisible = false };
    private readonly Border _testHost = new();
    private readonly Border _splitBar;
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4) };
    private readonly Border _noticeBar;
    // The test of the password manager hooks (#1392): offers to remember a submitted login for this session.
    private readonly TextBlock _loginText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 4) };
    private readonly Button _loginRemember = new() { Content = "Merken", Margin = new Thickness(4) };
    private readonly Button _loginDismiss = new() { Content = "Nein", Margin = new Thickness(4) };
    private readonly DockPanel _loginBar = new() { IsVisible = false, Background = new SolidColorBrush(Color.FromRgb(0xdb, 0xea, 0xfe)) };
    private WebViewLoginSubmittedEventArgs? _pendingLogin;
    private WebView? _testView;
    private readonly ScriptDialog _scriptDialog = new();
    private readonly AuthDialog _authDialog = new();
    private readonly ClipboardDialog _clipboardDialog = new();
    private readonly PermissionDialog _permissionDialog = new();
    private readonly SecurityKeyDialog _securityKeyDialog = new();
    private readonly PasskeyList _passkeys;

    /// <summary>The toolbar's height above the page, added to a popup's requested height.</summary>
    private const double ToolbarHeight = 48;
    private readonly TextBlock _downloadText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
    private readonly ProgressBar _downloadProgress = new() { Width = 160, Height = 6, MinHeight = 6, Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _downloadCancel = new() { Content = "Cancel", Margin = new Thickness(4, 0) };
    private readonly Button _downloadClose = new() { Content = "✕", Margin = new Thickness(4, 0) };
    private readonly DockPanel _downloadBar = new() { IsVisible = false, Margin = new Thickness(4) };
    private readonly TextBox _findText = new() { Width = 260, PlaceholderText = "Auf der Seite suchen", VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _findCount = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), MinWidth = 70 };
    private readonly Button _findPrevious = new() { Content = "▲", Width = 36 };
    private readonly Button _findNext = new() { Content = "▼", Width = 36 };
    private readonly Button _findClose = new() { Content = "✕", Width = 36, Margin = new Thickness(4, 0, 0, 0) };
    private readonly DockPanel _findBar = new() { IsVisible = false, Margin = new Thickness(6, 0, 6, 6), LastChildFill = false };
    private WebViewDownload? _download;

    public MainWindow(IEngineConnection connection, string? startUrl)
        : this(new PageConnections(connection), startUrl)
    {
    }

    /// <summary>A window on the pages of an engine; a popup's window shares its opener's (#1270).</summary>
    /// <param name="page">The page of the window's web view: a page of its own for a window of "Link in neuem Fenster öffnen";
    /// null for the first window (and a popup, whose page the opener's core assigns).</param>
    private MainWindow(PageConnections pages, string? startUrl, PageId? page = null)
    {
        Title = WindowTitleFor(string.Empty);
        ChooseDownloadPath = AskForDownloadPathAsync;
        ChoosePdfPath = AskForPdfPathAsync;
        Width = 1100;
        Height = 800;
        var connection = pages.Engine;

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
        ToolTip.SetTip(_notWorking, "Vergleicht die Seite mit einer Testladung als Firefox (nur für Webadressen)");
        _notWorking.Click += (_, _) => OpenSplitView();
        var endMask = new MenuItem { Header = "Maskierung beenden" };
        endMask.Click += (_, _) =>
        {
            if (_view.MaskedSite is { } site)
            {
                _view.EndUserAgentMask(site);
            }
        };
        _masked.Flyout = new MenuFlyout { Items = { endMask } };
        var endCapture = new MenuItem { Header = "Beenden" };
        endCapture.Click += (_, _) => _view.Core.StopMediaCapture();
        _capturing.Flyout = new MenuFlyout { Items = { endCapture } };
        var endSharing = new MenuItem { Header = "Beenden" };
        endSharing.Click += (_, _) => _view.Core.StopScreenSharing();
        _sharing.Flyout = new MenuFlyout { Items = { endSharing } };
        // getDisplayMedia (#1515): the page's request opens the same choice, every time.
        DisplayCaptureChooser = showCursor => ScreenCaptureDialog.SelectAsync(this, new ScreenCaptureOptions { ShowCursor = showCursor });
        // The window's menu: the print preview (#1485; also Ctrl+P and the page's window.print()) and printing to PDF directly (#1301).
        PrintMenuItem.Click += (_, _) => _ = PrintAsync();
        PrintToPdfMenuItem.Click += (_, _) => _ = PrintToPdfAsync();
        // The window keeps the state itself, whether or not the menu toggles the check on its own.
        HeadersAndFootersMenuItem.Click += (_, _) => HeadersAndFootersMenuItem.IsChecked = _headersAndFooters = !_headersAndFooters;
        // The HTTP cache on disk (#1431): emptied for every page of the engine.
        ClearCacheMenuItem.Click += (_, _) => _view.ClearHttpCache();
        // Screen sharing (#1513): only the choice of the source so far; recording its frames comes later.
        ScreenCaptureChooser = () => ScreenCaptureDialog.SelectAsync(this);
        ShareScreenMenuItem.Click += (_, _) => _ = ShareScreenAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            _ = EndScreenCaptureAsync();
        };
        _menu.Flyout = new MenuFlyout
        {
            Items = { PrintMenuItem, PrintToPdfMenuItem, HeadersAndFootersMenuItem, new Separator(), ShareScreenMenuItem, new Separator(), ClearCacheMenuItem },
        };
        ToolTip.SetTip(_menu, "Menü");
        _address.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (AddressNormalizer.Normalize(_address.Text) is { } url)
                {
                    _view.Navigate(DemoLog.WithSession(url, SessionScaling));
                    _view.Focus();
                }
            }
        };

        var toolbar = new DockPanel { Margin = new Thickness(6), LastChildFill = true };
        DockPanel.SetDock(_back, Dock.Left);
        DockPanel.SetDock(_forward, Dock.Left);
        DockPanel.SetDock(_reload, Dock.Left);
        DockPanel.SetDock(_favicon, Dock.Left);
        DockPanel.SetDock(_menu, Dock.Right);
        DockPanel.SetDock(_notWorking, Dock.Right);
        DockPanel.SetDock(_masked, Dock.Right);
        DockPanel.SetDock(_capturing, Dock.Right);
        DockPanel.SetDock(_sharing, Dock.Right);
        DockPanel.SetDock(_notSecure, Dock.Left);
        toolbar.Children.AddRange([_back, _forward, _reload, _favicon, _notSecure, _menu, _notWorking, _masked, _capturing, _sharing, _address]);

        _errorBar = new Border { Background = new SolidColorBrush(Color.FromRgb(0xb9, 0x1c, 0x1c)), Child = _error, IsVisible = false };
        _noticeBar = new Border { Background = new SolidColorBrush(Color.FromRgb(0xfe, 0xf3, 0xc7)), Child = _notice, IsVisible = false };
        _splitBar = CreateSplitBar();

        // The split view: the tab's page on the left, the test side on the right while it is open.
        var separator = new Border { Background = Brushes.Gray };
        Grid.SetRow(_view, 1);
        Grid.SetColumn(separator, 1);
        Grid.SetRowSpan(separator, 2);
        Grid.SetColumn(_testCaption, 2);
        Grid.SetColumn(_testHost, 2);
        Grid.SetRow(_testHost, 1);
        _split.Children.AddRange([_ownCaption, _view, separator, _testCaption, _testHost]);

        var content = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(_loading, Dock.Top);
        DockPanel.SetDock(_errorBar, Dock.Top);
        DockPanel.SetDock(_noticeBar, Dock.Top);
        DockPanel.SetDock(_splitBar, Dock.Top);
        Grid.SetRow(_devToolsSplitter, 1);
        Grid.SetRow(_devTools, 2);
        _devToolsSplitter.Background = Brushes.Gray;
        _pageArea.Children.AddRange([_split, _devToolsSplitter, _devTools]);
        DockPanel.SetDock(_downloadClose, Dock.Right);
        DockPanel.SetDock(_downloadCancel, Dock.Right);
        DockPanel.SetDock(_downloadProgress, Dock.Right);
        _downloadBar.Children.AddRange([_downloadClose, _downloadCancel, _downloadProgress, _downloadText]);
        _downloadCancel.Click += (_, _) => _download?.Cancel();
        _downloadClose.Click += (_, _) => _downloadBar.IsVisible = _download?.State is WebViewDownloadState.InProgress;
        DockPanel.SetDock(_downloadBar, Dock.Bottom);
        // The find bar below the address bar (#1297): Ctrl+F opens it, Enter and Shift+Enter move between the matches, Esc closes it.
        foreach (var part in new Control[] { _findText, _findCount, _findPrevious, _findNext, _findClose })
        {
            DockPanel.SetDock(part, Dock.Left);
        }

        _findBar.Children.AddRange([_findText, _findCount, _findPrevious, _findNext, _findClose]);
        _findText.TextChanged += (_, _) => _view.Find(_findText.Text ?? string.Empty);
        _findText.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _view.FindNext(forward: !e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseFindBar();
            }
        };
        _findPrevious.Click += (_, _) => _view.FindNext(forward: false);
        _findNext.Click += (_, _) => _view.FindNext(forward: true);
        _findClose.Click += (_, _) => CloseFindBar();
        _view.FindResultChanged += (_, e) => _findCount.Text = string.IsNullOrEmpty(_findText.Text) ? string.Empty
            : $"{e.ActiveMatchOrdinal} von {e.Matches}";
        // Ctrl+F before the page takes the key: the page surface passes every key to the page.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                OpenFindBar();
            }
        }, RoutingStrategies.Tunnel);
        DockPanel.SetDock(_findBar, Dock.Top);
        DockPanel.SetDock(_loginBar, Dock.Top);
        DockPanel.SetDock(_loginDismiss, Dock.Right);
        DockPanel.SetDock(_loginRemember, Dock.Right);
        _loginBar.Children.AddRange([_loginDismiss, _loginRemember, _loginText]);
        _loginRemember.Click += (_, _) => RememberLogin(true);
        _loginDismiss.Click += (_, _) => RememberLogin(false);
        content.Children.AddRange([toolbar, _findBar, _loading, _errorBar, _noticeBar, _loginBar, _splitBar, _downloadBar, _pageArea]);
        // The script dialogs (#1271) lie over the whole window, so nothing else can be used while the page waits.
        var layers = new Grid();
        // The passkey list (#1427) lies under the field of the page, over the page but below the dialogs.
        _passkeys = new PasskeyList(_view);
        layers.Children.AddRange([content, _passkeys, _scriptDialog, _authDialog, _clipboardDialog, _permissionDialog, _securityKeyDialog, _fullscreenHint]);
        Content = layers;

        // The page's fullscreen (#1507): the window goes fullscreen without its toolbar, and a short hint names Esc. Esc, or the
        // window leaving fullscreen by other means, gives the page and the window their old state back.
        var restoreState = WindowState.Normal;
        void LeaveFullscreen()
        {
            _fullscreenHint.IsVisible = false;
            toolbar.IsVisible = true;

            if (WindowState == WindowState.FullScreen)
            {
                WindowState = restoreState;
            }
        }

        var hintTimer = new DispatcherTimer();
        hintTimer.Tick += (_, _) =>
        {
            hintTimer.Stop();
            _fullscreenHint.IsVisible = false;
        };
        _view.Core.FullscreenRequested += (_, e) =>
        {
            if (!e.Fullscreen)
            {
                LeaveFullscreen();
                return;
            }

            restoreState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState;
            toolbar.IsVisible = false;
            WindowState = WindowState.FullScreen;
            _fullscreenHint.IsVisible = true;
            hintTimer.Stop();
            hintTimer.Interval = FullscreenHintDuration;
            hintTimer.Start();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && _view.Core.IsFullscreen)
            {
                e.Handled = true;
                _view.Core.ExitFullscreen();
                LeaveFullscreen();
            }
        }, RoutingStrategies.Tunnel);
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState != WindowState.FullScreen && _view.Core.IsFullscreen)
            {
                _view.Core.ExitFullscreen();
                LeaveFullscreen();
            }
        };

        // The tab and the split view's test side are pages of one engine, so they share its cookies.
        _pages = pages;
        if (page is { } own)
        {
            _view.Page = own;
        }

        _view.Connection = _pages.ForPage(_view.Page);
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
        _view.FilePickerRequested += (_, e) => _ = PickFilesAsync(e);
        _view.Crashed += (_, e) => DemoLog.Error($"The page's renderer is gone ({e.Reason}): {e.Message}");
        _view.NewWindowRequested += (_, e) => e.NewWindow = OpenPopup(e.Features).WebView.Core;
        _view.WindowCloseRequested += (_, _) => Close();
        _view.JavaScriptDialogRequested += (_, e) => _scriptDialog.Show(e);
        _view.AuthenticationRequested += (_, e) => _authDialog.Show(e);
        // navigator.clipboard.read (#1423): the person is asked every time.
        _view.Core.ClipboardReadRequested += (_, e) => _clipboardDialog.Show(e);
        // Camera, microphone and screen (#1504): the stored decisions answer without asking, the rest asks the person.
        _view.Core.PermissionStore = DemoEngine.Permissions;
        _view.Core.PermissionRequested += (_, e) => _permissionDialog.Show(e);
        _view.Core.MediaCaptureChanged += (_, _) => ShowCapture();
        _view.Core.DisplayCaptureRequested += (_, e) => _ = ChooseDisplayCaptureAsync(e);
        _view.AuthenticatorPromptRequested += (_, e) => _securityKeyDialog.Show(e);
        // The check page learns the desktop session from its address (#1461).
        _view.LinkClicked += (_, e) =>
        {
            var url = DemoLog.WithSession(e.Url, SessionScaling);
            if (url != e.Url)
            {
                e.Handled = true;
                _view.Navigate(url);
            }
        };
        _view.ConsoleMessageReceived += (_, e) => DemoLog.Console(new ConsoleMessage(_view.Page, e.Level, e.Text, e.Source, e.Line));
        _view.DownloadRequested += (_, e) => _ = SaveDownloadAsync(e.Download);
        _view.PrintRequested += (_, _) => _ = PrintAsync();
        _view.ContextMenuRequested += (_, e) => ShowPageMenu(e);
        _view.LoginSubmitted += (_, e) => OfferLogin(e);
        _view.LoginFormsFound += (_, e) => FillRememberedLogin(e);
        _view.DownloadProgressChanged += (_, e) => ShowDownload(e.Download);
        _view.DownloadCompleted += (_, e) => ShowDownload(e.Download);
        if (startUrl is not null && AddressNormalizer.Normalize(startUrl) is { } start)
        {
            _view.Navigate(DemoLog.WithSession(start, SessionScaling));
        }

        _notWorking.IsEnabled = HasSite(_view.Source);
        UpdateButtons();
    }

    internal WebView WebView => _view;

    /// <summary>The window's render scaling for the check page's address; null while the window is not shown yet and does not know it.</summary>
    private double? SessionScaling => IsVisible ? RenderScaling : null;

    /// <summary>The hint "Esc zum Beenden" while the page is in fullscreen (#1507).</summary>
    internal Border FullscreenHint => _fullscreenHint;

    /// <summary>How long the fullscreen hint shows; a test sets it longer than it runs, so its screenshot shows the hint.</summary>
    internal TimeSpan FullscreenHintDuration { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>The window of the page's last popup; null before the first.</summary>
    internal MainWindow? LastPopup { get; private set; }

    /// <summary>
    /// A new demo window for a popup of the page: as large as the features ask (the page area; the toolbar comes on top) and
    /// where they ask. It is shown after the web view core took it over, so it never reads the connection itself.
    /// </summary>
    private MainWindow OpenPopup(WindowFeatures features)
    {
        var popup = new MainWindow(_pages, null);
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

    /// <summary>
    /// Asks where to save a download: the save dialog of the window's storage provider, starting in the Downloads folder with
    /// the page's file name; null cancels it. Tests replace it.
    /// </summary>
    internal Func<WebViewDownload, Task<string?>> ChooseDownloadPath { get; set; }

    /// <summary>The download line's text, e.g. "report.pdf – 12 KB of 200 KB".</summary>
    internal string DownloadLine => _downloadText.Text ?? string.Empty;

    /// <summary>The bar that offers to remember a submitted login for the session (#1392), while it shows; else null.</summary>
    internal string? LoginBarText => _loginBar.IsVisible ? _loginText.Text : null;

    /// <summary>"Merken" (true) or "Nein" (false) of the login bar (#1392).</summary>
    internal void AnswerLoginBar(bool remember) => RememberLogin(remember);

    /// <summary>
    /// Asks where to save the page as PDF (#1301): the save dialog of the window's storage provider, with the page's title as
    /// file name; null cancels it. Tests replace it.
    /// </summary>
    internal Func<string, Task<string?>> ChoosePdfPath { get; set; }

    private async Task<string?> AskForPdfPathAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Als PDF drucken",
            SuggestedFileName = suggestedName,
            DefaultExtension = "pdf",
            FileTypeChoices = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }],
            SuggestedStartLocation = await StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents),
        });
        return file?.TryGetLocalPath();
    }

    /// <summary>The window's menu "⋮" (#1301, #1304).</summary>
    internal Button MenuButton => _menu;

    /// <summary>
    /// Ctrl+P, the menu entry "Drucken…" and window.print() (#1485): the web view's print preview, with the system print dialog
    /// ("Drucker") and "Als PDF speichern" as destinations. One at a time: a window.print() while it is open does nothing.
    /// </summary>
    internal Task PrintAsync() =>
        // An open preview is one of the window's owned windows until it closes (Closed removes it at once).
        OwnedWindows.OfType<PrintPreviewDialog>().Any() ? Task.CompletedTask : _view.ShowPrintPreviewAsync();

    /// <summary>
    /// "Bildschirm teilen…" (#1513): ends the previous share, lets the person choose a source and names it in the notice bar
    /// and the log; a cancelled choice says nothing, no way to share says so. The menu entry is off while a choice is open
    /// (the portal's dialog need not be modal), and a source chosen after the window closed is ended at once.
    /// </summary>
    internal async Task ShareScreenAsync()
    {
        if (!ShareScreenMenuItem.IsEnabled)
        {
            return;
        }

        ShareScreenMenuItem.IsEnabled = false;
        await EndScreenCaptureAsync();
        ScreenCaptureSelection selection;
        try
        {
            selection = await ScreenCaptureChooser();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            DemoLog.Error($"Screen sharing failed: {exception.Message}", exception);
            ShowNotice($"Bildschirm teilen fehlgeschlagen: {exception.Message}");
            return;
        }
        finally
        {
            ShareScreenMenuItem.IsEnabled = true;
        }

        if (_closed)
        {
            if (selection.Source is { } late)
            {
                await late.DisposeAsync();
            }

            return;
        }

        var notice = Describe(selection);
        DemoLog.Info($"Screen sharing: {selection.Status} {notice}");
        _screenCapture = selection.Source;
        ShowNotice(notice);
    }

    /// <summary>Chooses the screen or window of a page's getDisplayMedia (#1515) with the cursor shown or not. Tests replace it.</summary>
    internal Func<bool, Task<ScreenCaptureSelection>> DisplayCaptureChooser { get; set; }

    /// <summary>
    /// A page's getDisplayMedia (#1515): the person chooses a screen or a window (the portal under Wayland, the own dialog under
    /// X11), every time; the choice goes to the page and stays open until its sharing ended (the web view disposes it). A
    /// cancelled choice gives the page nothing; no way to share says so in the notice bar.
    /// </summary>
    internal async Task ChooseDisplayCaptureAsync(WebViewDisplayCaptureEventArgs request)
    {
        request.GetDeferral();
        ScreenCaptureSelection selection;
        try
        {
            selection = await DisplayCaptureChooser(request.Cursor != "never");
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            DemoLog.Error($"Screen sharing failed: {exception.Message}", exception);
            ShowNotice($"Bildschirm teilen fehlgeschlagen: {exception.Message}");
            request.Complete();
            return;
        }

        if (selection.Source is { } source && !_closed)
        {
            request.Source = ToDisplayCaptureSource(source);
            request.KeepAlive = source;
            DemoLog.Info($"Screen sharing for {request.Origin}: {Describe(selection)}");
        }
        else if (selection.Source is { } late)
        {
            await late.DisposeAsync();
        }
        else if (selection.Status == ScreenCaptureStatus.NotAvailable)
        {
            ShowNotice(Describe(selection));
        }

        request.Complete();
    }

    /// <summary>The engine's description of a chosen source (#1515): a PipeWire remote, or an X11 window or the whole screen.</summary>
    internal static DisplayCaptureSource ToDisplayCaptureSource(ScreenCaptureSource source)
    {
        var surface = source.Kind == ScreenCaptureKind.Window ? DisplaySurface.Window : DisplaySurface.Monitor;
        var label = source switch
        {
            X11CaptureSource { Title.Length: > 0 } x11 => x11.Title,
            _ => surface == DisplaySurface.Window ? "Fenster" : "Bildschirm",
        };
        return source switch
        {
            PipeWireCaptureSource pipeWire => new DisplayCaptureSource(DisplayCaptureSourceKind.PipeWire, surface, label,
                Descriptor: pipeWire.RemoteDescriptor, NodeId: pipeWire.NodeId, Width: source.Width, Height: source.Height),
            // A monitor of X11 is shared as the whole screen (window 0).
            X11CaptureSource x11 => new DisplayCaptureSource(DisplayCaptureSourceKind.X11, surface, label,
                Window: surface == DisplaySurface.Window ? (long)x11.Window : 0, Width: source.Width, Height: source.Height),
            _ => throw new ArgumentException($"Unknown source {source.GetType().Name}.", nameof(source)),
        };
    }

    /// <summary>The notice of a choice: the source with its size, or that sharing is not possible here; null when cancelled.</summary>
    internal static string? Describe(ScreenCaptureSelection selection)
    {
        var size = selection.Source is { Width: > 0, Height: > 0 } sized ? $", {sized.Width} × {sized.Height}" : string.Empty;
        var kind = selection.Source?.Kind == ScreenCaptureKind.Window ? "Fenster" : "Bildschirm";
        return selection.Source switch
        {
            PipeWireCaptureSource pipeWire => $"Freigabe gewählt: {kind}{size} (PipeWire-Knoten {pipeWire.NodeId})",
            X11CaptureSource x11 => $"Freigabe gewählt: {kind} „{x11.Title}“{size} (X11)",
            _ => selection.Status == ScreenCaptureStatus.NotAvailable
                ? "Bildschirm teilen ist hier nicht möglich: kein Bildschirmfreigabe-Portal und keine X11-Sitzung."
                : null,
        };
    }

    private async Task EndScreenCaptureAsync()
    {
        if (_screenCapture is { } source)
        {
            _screenCapture = null;
            await source.DisposeAsync();
        }
    }

    /// <summary>The menu entry "Als PDF drucken…" (#1301): asks for a file and prints the page into it as PDF (A4), without the preview.</summary>
    internal async Task PrintToPdfAsync()
    {
        var title = string.Concat(_view.Title.Split(Path.GetInvalidFileNameChars())).Trim();
        string? path;
        try
        {
            path = await ChoosePdfPath((title.Length > 0 ? title : "Seite") + ".pdf");
        }
        catch (Exception exception)
        {
            DemoLog.Error($"The save dialog failed: {exception.Message}", exception);
            return;
        }

        if (path is null)
        {
            return;
        }

        try
        {
            int pages;
            await using (var file = File.Create(path))
            {
                pages = await _view.PrintToPdfAsync(file, new PdfPrintOptions { HeadersAndFooters = _headersAndFooters });
            }

            ShowNotice($"Als PDF gespeichert: {Path.GetFileName(path)} ({pages} {(pages == 1 ? "Seite" : "Seiten")})");
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            DemoLog.Error($"Printing to PDF failed: {exception.Message}", exception);
            ShowNotice($"Drucken fehlgeschlagen: {exception.Message}");
        }
    }

    private async Task<string?> AskForDownloadPathAsync(WebViewDownload download)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save download",
            SuggestedFileName = download.SuggestedFileName,
            SuggestedStartLocation = await StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Downloads),
        });
        return file?.TryGetLocalPath();
    }

    private async Task SaveDownloadAsync(WebViewDownload download)
    {
        string? path;
        try
        {
            path = await ChooseDownloadPath(download);
        }
        catch (Exception exception)
        {
            DemoLog.Error($"The save dialog failed: {exception.Message}", exception);
            path = null;
        }

        if (path is null)
        {
            download.Cancel();
            return;
        }

        _download?.Cancel();
        _download = download;
        try
        {
            download.Accept(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            download.Cancel();
            ShowError($"{download.SuggestedFileName} cannot be saved: {exception.Message}");
            return;
        }

        ShowDownload(download);
    }

    private void ShowDownload(WebViewDownload download)
    {
        if (download != _download)
        {
            return;
        }

        _downloadBar.IsVisible = true;
        var name = System.IO.Path.GetFileName(download.Path) ?? download.SuggestedFileName;
        _downloadText.Text = download.State switch
        {
            WebViewDownloadState.Completed => $"{name} – done, {Size(download.ReceivedBytes)}",
            WebViewDownloadState.Cancelled => $"{name} – cancelled",
            WebViewDownloadState.Failed => $"{name} – failed: {download.Reason}",
            _ when download.TotalBytes is { } total => $"{name} – {Size(download.ReceivedBytes)} of {Size(total)}",
            _ => $"{name} – {Size(download.ReceivedBytes)}",
        };
        _downloadProgress.Value = download.State == WebViewDownloadState.Completed ? 1
            : download.TotalBytes is { } size and > 0 ? (double)download.ReceivedBytes / size : 0;
        _downloadProgress.IsIndeterminate = download.State == WebViewDownloadState.InProgress && download.TotalBytes is null;
        _downloadCancel.IsVisible = download.State is WebViewDownloadState.InProgress;
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };

    internal DevToolsView DevTools => _devTools;

    /// <summary>The split view's test side (the page loaded as Firefox), while the split view is open.</summary>
    internal WebView? TestView => _testView;

    /// <summary>"Maskiert als Firefox" next to the address bar, with its menu "Maskierung beenden".</summary>
    internal Button MaskIndicator => _masked;

    /// <summary>The indicator of a running camera or microphone (#1506).</summary>
    internal Button CaptureIndicator => _capturing;

    /// <summary>"Bildschirm wird geteilt" with the menu "Beenden" (#1515).</summary>
    internal Button ScreenShareIndicator => _sharing;

    // "Kamera aktiv", "Mikrofon aktiv" or both while the page records, with the site in the tooltip.
    private void ShowCapture()
    {
        var core = _view.Core;
        _capturing.IsVisible = core.IsCameraActive || core.IsMicrophoneActive;
        var what = (core.IsCameraActive, core.IsMicrophoneActive) switch
        {
            (true, true) => "Kamera und Mikrofon",
            (true, false) => "Kamera",
            _ => "Mikrofon",
        };
        _capturing.Content = what + " aktiv";
        _sharing.IsVisible = core.IsScreenShared;
        ToolTip.SetTip(_sharing, core.IsScreenShared && core.MediaCaptureOrigin is { } sharer ? $"{sharer} teilt den Bildschirm" : null);
        ToolTip.SetTip(_capturing, core.MediaCaptureOrigin is { } origin ? $"{origin} verwendet {what}" : null);
    }

    internal TextBlock NotSecureIndicator => _notSecure;

    /// <summary>The hint below the toolbar (after "Geht beides nicht"), or null while it is hidden.</summary>
    internal string? Notice => _noticeBar.IsVisible ? _notice.Text : null;

    /// <summary>The source chosen with "Bildschirm teilen…" that is still shared; null for none.</summary>
    internal ScreenCaptureSource? ScreenCapture => _screenCapture;

    /// <summary>"Seite funktioniert nicht?": the current page on the left, a test load of its URL as Firefox on the right.</summary>
    internal void OpenSplitView()
    {
        if (_testView is not null || _view.Source is not { } url || !HasSite(url))
        {
            return;
        }

        ShowNotice(null);
        var page = _pages.NewPage();
        _testView = new WebView { Page = page, Connection = _pages.ForPage(page), UserAgentMaskTest = true };
        _testView.Error += (_, e) => DemoLog.Error($"The test side: {e.Message}", e.Exception);
        _testView.Navigate(url);
        _testHost.Child = _testView;
        SetSplitVisible(true);
    }

    /// <summary>
    /// Only a web address has a site the engine can mask (an http or https URL); a file or the start page has none, so the
    /// button stays off there.
    /// </summary>
    internal static bool HasSite(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>"Rechts funktioniert": closes the split view; the tab shows the engine's warning page for the site.</summary>
    internal void RightWorks()
    {
        CloseSplitView();
        _view.ShowUserAgentMaskWarning();
    }

    /// <summary>"Geht beides nicht": the browser's identity is not the cause, so no warning page; a hint instead.</summary>
    internal void NeitherWorks()
    {
        CloseSplitView();
        ShowNotice("Geht auch als Firefox nicht: Die Ursache liegt nicht an der Browser-Kennung, sondern in der Engine. Eine Maskierung hilft hier nicht.");
    }

    /// <summary>Closes the split view and the test side's page.</summary>
    internal void CloseSplitView()
    {
        if (_testView is not { } test)
        {
            return;
        }

        _testView = null;
        _testHost.Child = null;
        _ = _pages.Engine.SendAsync(new ClosePage(test.Page)).AsTask();
        _pages.Release(test.Page);
        SetSplitVisible(false);
    }

    private void SetSplitVisible(bool open)
    {
        _split.ColumnDefinitions[1].Width = new GridLength(open ? 4 : 0);
        _split.ColumnDefinitions[2].Width = open ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        _ownCaption.IsVisible = open;
        _testCaption.IsVisible = open;
        _splitBar.IsVisible = open;
        _notWorking.IsEnabled = !open && HasSite(_view.Source);
    }

    /// <summary>A login was submitted (#1392): the bar asks whether to remember it for this session (a test of the hooks).</summary>
    private void OfferLogin(WebViewLoginSubmittedEventArgs login)
    {
        // An opaque origin ("null": a file, data: or sandboxed page) names no site: nothing to remember it for.
        if ((login.NewPassword ?? login.Password) is null || login.FrameOrigin == "null")
        {
            return;
        }

        _pendingLogin = login;
        var site = Uri.TryCreate(login.FrameOrigin, UriKind.Absolute, out var origin) ? origin.Host : login.FrameOrigin;
        _loginText.Text = $"Passwort für {site} für diese Sitzung merken? (Test der Passwort-Hooks, kein Passwort-Manager)";
        _loginBar.IsVisible = true;
    }

    private void RememberLogin(bool remember)
    {
        if (remember && _pendingLogin is { } login && (login.NewPassword ?? login.Password) is { } password)
        {
            SessionLogins.Remember(login.FrameOrigin, login.Username, password);
        }

        _pendingLogin = null;
        _loginBar.IsVisible = false;
    }

    /// <summary>A page shows a login form of a site with a remembered login (#1392): the demo fills it.</summary>
    private void FillRememberedLogin(WebViewLoginFormsFoundEventArgs found)
    {
        if (found.FrameOrigin == "null" || !SessionLogins.TryGet(found.FrameOrigin, out var login))
        {
            return;
        }

        foreach (var form in found.Forms)
        {
            _view.FillLogin(form.FormId, found.FrameOrigin, login.Username, login.Password);
        }
    }

    private Border CreateSplitBar()
    {
        var rightWorks = new Button { Content = "Rechts funktioniert", Margin = new Thickness(4, 0, 0, 0) };
        var neither = new Button { Content = "Geht beides nicht", Margin = new Thickness(4, 0, 0, 0) };
        var close = new Button { Content = "Schließen", Margin = new Thickness(4, 0, 0, 0) };
        rightWorks.Click += (_, _) => RightWorks();
        neither.Click += (_, _) => NeitherWorks();
        close.Click += (_, _) => CloseSplitView();
        var question = new TextBlock
        {
            Text = "Welche Seite funktioniert? Rechts lädt die Seite mit der Kennung von Firefox.",
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        var bar = new DockPanel { Margin = new Thickness(8, 4) };
        foreach (var button in new[] { close, neither, rightWorks })
        {
            DockPanel.SetDock(button, Dock.Right);
        }

        bar.Children.AddRange([close, neither, rightWorks, question]);
        return new Border { Background = new SolidColorBrush(Color.FromRgb(0xe0, 0xf2, 0xfe)), Child = bar, IsVisible = false };
    }

    private void ShowNotice(string? message)
    {
        _notice.Text = message;
        _noticeBar.IsVisible = message is not null;
    }

    internal ScriptDialog ScriptDialog => _scriptDialog;

    internal AuthDialog AuthDialog => _authDialog;

    internal ClipboardDialog ClipboardDialog => _clipboardDialog;

    internal PermissionDialog PermissionDialog => _permissionDialog;

    internal SecurityKeyDialog SecurityKeyDialog => _securityKeyDialog;

    internal PasskeyList Passkeys => _passkeys;

    /// <summary>F12: docks the inspector below the page (a third of the window, resizable) or closes it.</summary>
    /// <summary>The find bar (#1297) is open.</summary>
    internal bool FindBarOpen => _findBar.IsVisible;

    /// <summary>The count of the find bar, for example "3 von 12"; empty without a search text.</summary>
    internal string FindCount => _findCount.Text ?? string.Empty;

    /// <summary>Opens the find bar (Ctrl+F) with its text selected, so typing starts a new search.</summary>
    internal void OpenFindBar()
    {
        _findBar.IsVisible = true;
        _findText.Focus();
        _findText.SelectAll();
        if (!string.IsNullOrEmpty(_findText.Text))
        {
            _view.Find(_findText.Text);
        }
    }

    /// <summary>Closes the find bar (Esc) and ends the search with its highlights; the page gets the focus back.</summary>
    internal void CloseFindBar()
    {
        _findBar.IsVisible = false;
        _findCount.Text = string.Empty;
        _view.StopFind();
        _view.Focus();
    }

    internal void ToggleDevTools()
    {
        var open = !_devTools.IsInspectorOpen;
        _pageArea.RowDefinitions[2].Height = open ? new GridLength(Math.Max(200, Bounds.Height / 3)) : new GridLength(0);
        _devTools.IsVisible = open;
        _devToolsSplitter.IsVisible = open;
        _devTools.IsInspectorOpen = open;
    }

    /// <summary>The page's context menu last opened (#1296); null before the first.</summary>
    internal ContextMenu? PageMenu { get; private set; }

    /// <summary>
    /// The page's context menu (#1296) at the point the page reported: link, image, selection and text field entries for what
    /// is under it, else back, forward and reload; "Untersuchen" always, which opens the inspector with the node selected.
    /// </summary>
    internal void ShowPageMenu(WebViewContextMenuRequestedEventArgs request)
    {
        request.Handled = true;
        var items = new List<Control>();
        void Group(params (string Header, Action Action, bool Enabled)[] entries)
        {
            if (items.Count > 0)
            {
                items.Add(new Separator());
            }

            foreach (var (header, action, enabled) in entries)
            {
                var item = new MenuItem { Header = header, IsEnabled = enabled };
                item.Click += (_, _) => action();
                items.Add(item);
            }
        }

        if (request.LinkUrl is { } link)
        {
            Group(("Link in neuem Fenster öffnen", () => OpenLinkWindow(link), true),
                ("Link-Adresse kopieren", () => _ = CopyTextAsync(link), true));
        }

        if (request is { MediaKind: ContextMenuMediaKind.Image, MediaUrl: { } image })
        {
            Group(("Bild speichern unter…", () => _view.Core.DownloadUrl(image), true),
                ("Bildadresse kopieren", () => _ = CopyTextAsync(image), true));
        }

        // Copy, cut, paste and select all act on the page's focus and selection, as their keys do.
        if (request.IsEditable)
        {
            Group(("Ausschneiden", () => PageShortcut("x"), true), ("Kopieren", () => PageShortcut("c"), true),
                ("Einfügen", () => PageShortcut("v"), true), ("Alles auswählen", () => PageShortcut("a"), true));
        }
        else if (request.SelectionText is not null)
        {
            Group(("Kopieren", () => _ = CopyTextAsync(request.SelectionText), true));
        }

        if (items.Count == 0)
        {
            Group(("Zurück", _view.GoBack, _view.CanGoBack), ("Vor", _view.GoForward, _view.CanGoForward), ("Neu laden", _view.Reload, true));
        }

        Group(("Untersuchen", () =>
        {
            if (!_devTools.IsInspectorOpen)
            {
                ToggleDevTools();
            }

            _devTools.Inspect(request.SelectedNodeId!.Value);
        }, request.SelectedNodeId is not null));

        PageMenu?.Close();
        PageMenu = new ContextMenu
        {
            ItemsSource = items,
            Placement = PlacementMode.BottomEdgeAlignedRight,
            PlacementRect = new Rect(request.X, request.Y, 1, 1),
        };
        PageMenu.Open(_view);
    }

    /// <summary>The window "Link in neuem Fenster öffnen" opened last (#1296); null before the first.</summary>
    internal MainWindow? LastLinkWindow { get; private set; }

    /// <summary>"Link in neuem Fenster öffnen": a demo window with a page of its own on the same engine, closed with its window.</summary>
    internal MainWindow OpenLinkWindow(string url)
    {
        var window = new MainWindow(_pages, url, _pages.NewPage());
        window.Closed += (_, _) => window._view.Core.ClosePage();
        LastLinkWindow = window;
        window.Show();
        return window;
    }

    private void PageShortcut(string key)
    {
        _view.Core.SendKey(new WebViewKeyInput(KeyAction.Down, key, key, Modifiers.Control));
        _view.Core.SendKey(new WebViewKeyInput(KeyAction.Up, key, key, Modifiers.Control));
    }

    private async Task CopyTextAsync(string text)
    {
        try
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
            }
        }
        catch (Exception exception)
        {
            DemoLog.Error($"Writing the clipboard failed: {exception.Message}", exception);
        }
    }

    /// <summary>The window title for a page title.</summary>
    /// <summary>The page's icon next to the address bar and as the window's icon; the window's own icon when it has none (#1298).</summary>
    private void ShowFavicon(WebViewFavicon? favicon)
    {
        Bitmap? bitmap = null;
        if (favicon is not null)
        {
            using var png = new MemoryStream(favicon.Png);
            bitmap = new Bitmap(png);
        }

        (_favicon.Source as IDisposable)?.Dispose();
        _favicon.Source = bitmap;
        _favicon.IsVisible = bitmap is not null;
        Icon = bitmap is null ? null : new WindowIcon(bitmap);
    }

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
        else if (e.Key == Key.P && e.KeyModifiers == KeyModifiers.Control)
        {
            _ = PrintAsync();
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
            ShowNotice(null);
            _notWorking.IsEnabled = _testView is null && HasSite(_view.Source);
        }
        else if (e.Property == WebView.IsUserAgentMaskedProperty || e.Property == WebView.MaskedSiteProperty)
        {
            _masked.IsVisible = _view.IsUserAgentMasked;
            ToolTip.SetTip(_masked, _view.MaskedSite is { } site ? $"{site} erhält die Kennung von Firefox" : null);
        }
        else if (e.Property == WebView.IsCertificateErrorAllowedProperty)
        {
            _notSecure.IsVisible = _view.IsCertificateErrorAllowed;
        }
        else if (e.Property == WebView.TitleProperty)
        {
            Title = WindowTitleFor(_view.Title);
        }
        else if (e.Property == WebView.FaviconProperty)
        {
            ShowFavicon(_view.Favicon);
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

    // The page asks for files (#1273): the system's file or folder dialog of the window's StorageProvider; the accept tokens
    // of the input become one filter (extensions as patterns, MIME types as MIME types), with "All files" next to it.
    private async Task PickFilesAsync(WebViewFilePickerRequestedEventArgs request)
    {
        try
        {
            if (request.Directory)
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
                if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } folder)
                {
                    request.ChooseFolder(folder);
                }
                else
                {
                    request.Cancel();
                }

                return;
            }

            var options = new FilePickerOpenOptions { AllowMultiple = request.Multiple };
            if (request.Accept.Count > 0)
            {
                options.FileTypeFilter =
                [
                    new FilePickerFileType(string.Join(", ", request.Accept))
                    {
                        Patterns = [.. request.Accept.Where(a => a.StartsWith('.')).Select(a => "*" + a)],
                        MimeTypes = [.. request.Accept.Where(a => a.Contains('/'))],
                    },
                    FilePickerFileTypes.All,
                ];
            }

            var files = await StorageProvider.OpenFilePickerAsync(options);
            request.Choose([.. files.Select(f => f.TryGetLocalPath()).OfType<string>()]);
        }
        catch (Exception exception)
        {
            request.Cancel();
            DemoLog.Error("The file dialog failed.", exception);
            ShowError($"The file dialog failed: {exception.Message}");
        }
    }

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
