using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ManagedWebEngine.Host.Wpf;

/// <summary>
/// Shows one page of an engine and offers navigation, the back/forward history, its events and zoom. Holds no engine: the
/// host passes an <see cref="IEngineConnection"/> in <see cref="Connection"/> before the view is loaded. While the view is
/// loaded it reads the connection's messages on the UI thread; every member must be used on the UI thread. A thin wrapper of
/// <see cref="WebViewCore"/>: features newer than this control appear on <see cref="Core"/>.
/// </summary>
public sealed class WebView : FrameworkElement
{
    public const double MinZoomFactor = WebViewCore.MinZoomFactor;

    public const double MaxZoomFactor = WebViewCore.MaxZoomFactor;

    private static readonly DependencyPropertyKey TitlePropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(Title), typeof(string), typeof(WebView), new PropertyMetadata(string.Empty));

    private static readonly DependencyPropertyKey FaviconPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(Favicon), typeof(WebViewFavicon), typeof(WebView), new PropertyMetadata(null));

    private static readonly DependencyPropertyKey IsLoadingPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(IsLoading), typeof(bool), typeof(WebView), new PropertyMetadata(false));

    private static readonly DependencyPropertyKey CanGoBackPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(CanGoBack), typeof(bool), typeof(WebView), new PropertyMetadata(false));

    private static readonly DependencyPropertyKey CanGoForwardPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(CanGoForward), typeof(bool), typeof(WebView), new PropertyMetadata(false));

    private static readonly DependencyPropertyKey IsCrashedPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(IsCrashed), typeof(bool), typeof(WebView), new PropertyMetadata(false));

    private static readonly DependencyPropertyKey IsCertificateErrorAllowedPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(IsCertificateErrorAllowed), typeof(bool), typeof(WebView), new PropertyMetadata(false));

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(string), typeof(WebView),
        new PropertyMetadata(null, (o, e) => ((WebView)o).OnSourceChanged((string?)e.NewValue)));

    public static readonly DependencyProperty TitleProperty = TitlePropertyKey.DependencyProperty;

    public static readonly DependencyProperty FaviconProperty = FaviconPropertyKey.DependencyProperty;

    public static readonly DependencyProperty IsLoadingProperty = IsLoadingPropertyKey.DependencyProperty;

    public static readonly DependencyProperty CanGoBackProperty = CanGoBackPropertyKey.DependencyProperty;

    public static readonly DependencyProperty CanGoForwardProperty = CanGoForwardPropertyKey.DependencyProperty;

    public static readonly DependencyProperty IsCrashedProperty = IsCrashedPropertyKey.DependencyProperty;

    public static readonly DependencyProperty IsCertificateErrorAllowedProperty = IsCertificateErrorAllowedPropertyKey.DependencyProperty;

    public static readonly DependencyProperty ZoomFactorProperty = DependencyProperty.Register(nameof(ZoomFactor), typeof(double), typeof(WebView),
        new PropertyMetadata(1.0, (o, e) => ((WebView)o).Core.ZoomFactor = (double)e.NewValue));

    private readonly Grid _root = new();
    private readonly PageSurface _surface;
    private readonly ScrollBar _scrollBar = new() { Orientation = Orientation.Vertical, Minimum = 0, Maximum = 0 };
    private readonly Border _crashPage;
    private readonly TextBlock _crashHeading = new() { FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _crashDetails = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
        Margin = new Thickness(0, 8, 0, 0),
    };
    private bool _syncing;
    private Size _reportedSize;

    public WebView()
    {
        Focusable = true;
        Core = new WebViewCore();
        // The WebAuthn dialog's owner (#1387): the window's HWND, as for printing.
        Core.OwnerWindow = () => Window.GetWindow(this) is { } window ? new System.Windows.Interop.WindowInteropHelper(window).Handle : 0;
        _surface = new PageSurface(Core);

        // The crash page: over the last frame while the page's renderer is gone, until Reload.
        var reload = new Button { Content = "Reload", Margin = new Thickness(0, 16, 0, 0), Padding = new Thickness(16, 4, 16, 4), HorizontalAlignment = HorizontalAlignment.Left };
        reload.Click += (_, _) => Reload();
        var crashContent = new StackPanel
        {
            MaxWidth = 520,
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        crashContent.Children.Add(_crashHeading);
        crashContent.Children.Add(_crashDetails);
        crashContent.Children.Add(reload);
        _crashPage = new Border { Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5)), Child = crashContent, Visibility = Visibility.Collapsed };

        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_scrollBar, 1);
        Grid.SetColumnSpan(_crashPage, 2);
        _root.Children.Add(_surface);
        _root.Children.Add(_scrollBar);
        _root.Children.Add(_crashPage);
        AddVisualChild(_root);
        AddLogicalChild(_root);

        _scrollBar.Scroll += (_, e) => Core.ScrollTo(e.NewValue);
        Loaded += (_, _) => Core.StartReading();
        Unloaded += (_, _) => Core.StopReading();
        GotKeyboardFocus += (_, e) =>
        {
            // Focus on the view goes to its page surface, which takes the keys.
            if (e.NewFocus == this)
            {
                _surface.Focus();
            }
        };

        // The core's events, forwarded with the view as sender; its state goes into the view's properties and controls.
        Core.StateChanged += (_, _) => SyncState();
        Core.ScrollChanged += (_, _) => _scrollBar.Value = Core.Scrollbar.Value;
        Core.FrameReceived += (_, _) => _surface.ShowFrame(Core.Frame!);
        Core.CursorChanged += (_, _) => _surface.Cursor = PageSurface.CursorOf(Core.Cursor);
        // Files and text dragged from the operating system onto the page (#1424).
        _surface.AllowDrop = true;
        _surface.DragEnter += (_, e) => OnSystemDrag(ExternalDragAction.Enter, e);
        _surface.DragOver += (_, e) => OnSystemDrag(ExternalDragAction.Over, e);
        _surface.DragLeave += (_, e) => OnSystemDrag(ExternalDragAction.Leave, e);
        _surface.Drop += (_, e) => OnSystemDrag(ExternalDragAction.Drop, e);
        Core.CopyRequested += (_, e) => CopyToClipboard(e.Text, e.Html);
        Core.ClipboardReader = () => Task.FromResult(ReadClipboard());
        Core.PasteRequested += (_, _) => PasteFromClipboard();
        Core.NavigationStarted += (_, e) => NavigationStarted?.Invoke(this, e);
        Core.NavigationCommitted += (_, e) => NavigationCommitted?.Invoke(this, e);
        Core.NavigationFailed += (_, e) => NavigationFailed?.Invoke(this, e);
        Core.TitleChanged += (_, e) => TitleChanged?.Invoke(this, e);
        Core.FaviconChanged += (_, e) =>
        {
            SetValue(FaviconPropertyKey, e.Favicon);
            FaviconChanged?.Invoke(this, e);
        };
        Core.LinkClicked += (_, e) => LinkClicked?.Invoke(this, e);
        Core.ContextMenuRequested += (_, e) => ContextMenuRequested?.Invoke(this, e);
        Core.LoginFormsFound += (_, e) => LoginFormsFound?.Invoke(this, e);
        Core.LoginFieldFocused += (_, e) => LoginFieldFocused?.Invoke(this, e);
        Core.LoginSubmitted += (_, e) => LoginSubmitted?.Invoke(this, e);
        Core.PasskeysOffered += (_, e) => PasskeysOffered?.Invoke(this, e);
        Core.UnsafeUrlContinueRequested += (_, e) => UnsafeUrlContinueRequested?.Invoke(this, e);
        Core.CertificateErrorContinueRequested += (_, e) => CertificateErrorContinueRequested?.Invoke(this, e);
        Core.AuthenticationRequested += (_, e) => AuthenticationRequested?.Invoke(this, e);
        Core.AuthenticatorPromptRequested += (_, e) => AuthenticatorPromptRequested?.Invoke(this, e);
        Core.Error += (_, e) => Error?.Invoke(this, e);
        Core.Crashed += (_, e) => Crashed?.Invoke(this, e);
        Core.ConsoleMessageReceived += (_, e) => ConsoleMessageReceived?.Invoke(this, e);
        Core.PrintRequested += (_, e) => PrintRequested?.Invoke(this, e);
        Core.FindResultChanged += (_, e) => FindResultChanged?.Invoke(this, e);
        Core.EngineMessageReceived += (_, e) => EngineMessageReceived?.Invoke(this, e);
    }

    /// <summary>A navigation of the view started.</summary>
    public event EventHandler<WebViewNavigationEventArgs>? NavigationStarted;

    /// <summary>The new document replaced the old one (the URL after redirects).</summary>
    public event EventHandler<WebViewNavigationEventArgs>? NavigationCommitted;

    /// <summary>A navigation failed; the engine shows its error page.</summary>
    public event EventHandler<WebViewNavigationFailedEventArgs>? NavigationFailed;

    public event EventHandler<WebViewTitleChangedEventArgs>? TitleChanged;

    /// <summary>
    /// <see cref="Favicon"/> changed (#1298): the page's icon arrived or changed, or a navigation committed and dropped it.
    /// </summary>
    public event EventHandler<WebViewFaviconChangedEventArgs>? FaviconChanged;

    /// <summary>A link was clicked; unless a handler sets Handled, the view navigates to it.</summary>
    public event EventHandler<WebViewLinkClickedEventArgs>? LinkClicked;

    /// <summary>
    /// The person asked for a context menu on the page (#1296: a right click, Shift+F10 or the context menu key) and the page
    /// did not cancel it: show your own menu at the event's position with what is under it (link, media, selection, editable
    /// field). "Save image as" goes through <see cref="WebViewCore.DownloadUrl"/> of <see cref="Core"/>.
    /// </summary>
    public event EventHandler<WebViewContextMenuRequestedEventArgs>? ContextMenuRequested;

    /// <summary>The login forms of a frame of the page changed (#1392), for the host's password manager.</summary>
    public event EventHandler<WebViewLoginFormsFoundEventArgs>? LoginFormsFound;

    /// <summary>A field of a login form got the focus (#1392): the host may show its suggestions there.</summary>
    public event EventHandler<WebViewLoginFieldFocusedEventArgs>? LoginFieldFocused;

    /// <summary>The person submitted a login (#1392): the host may offer to save it.</summary>
    public event EventHandler<WebViewLoginSubmittedEventArgs>? LoginSubmitted;

    /// <summary>Fills a login into a login form of <see cref="LoginFormsFound"/> (#1392) as if the person typed it.</summary>
    public void FillLogin(string formId, string frameOrigin, string? username, string password) =>
        Core.FillLogin(formId, frameOrigin, username, password);

    /// <summary>The page waits for a passkey and its webauthn field got the focus (#1427), see <see cref="WebViewCore.PasskeysOffered"/>.</summary>
    public event EventHandler<WebViewPasskeysOfferedEventArgs>? PasskeysOffered;

    /// <summary>Signs in with the passkey the person chose of <see cref="PasskeysOffered"/> (#1427), see <see cref="WebViewCore.ChoosePasskeyAsync"/>.</summary>
    public Task<bool> ChoosePasskeyAsync(WebViewPasskey passkey) => Core.ChoosePasskeyAsync(passkey);

    /// <summary>
    /// "Continue anyway" was clicked on the engine's warning page for a URL the URL check flagged; unless a handler sets
    /// Handled, the view lets the person go on to it.
    /// </summary>
    public event EventHandler<WebViewUnsafeUrlContinueRequestedEventArgs>? UnsafeUrlContinueRequested;

    /// <summary>
    /// "Continue to host (unsafe)" was clicked on the engine's certificate warning page (#1300); unless a handler sets Cancel,
    /// the engine accepts exactly that certificate for that host until it ends and loads the page.
    /// </summary>
    public event EventHandler<WebViewCertificateErrorContinueRequestedEventArgs>? CertificateErrorContinueRequested;

    /// <summary>
    /// The page's security state (#1300): the shown document came over a connection whose invalid certificate the person
    /// accepted on the certificate warning page, so the page is not secure. A read-only dependency property, so a host binds
    /// to it (for example to show "Not secure" at its address bar).
    /// </summary>
    public bool IsCertificateErrorAllowed => (bool)GetValue(IsCertificateErrorAllowedProperty);

    /// <summary>
    /// A navigation needs an HTTP login (#1299, Basic or Digest): set UserName and Password or Cancel, at once or later
    /// through a deferral; without a handler the server's 401 page is shown.
    /// </summary>
    public event EventHandler<WebViewAuthenticationEventArgs>? AuthenticationRequested;

    /// <summary>
    /// The authenticator asks the person something (#1388: insert or touch the security key, its PIN, choose an account, an
    /// error), forwarded from <see cref="WebViewCore.AuthenticatorPromptRequested"/>; raised by the libfido2 authenticator on
    /// Linux, not by the Windows authenticator, which draws its own UI.
    /// </summary>
    public event EventHandler<WebViewAuthenticatorPromptEventArgs>? AuthenticatorPromptRequested;

    /// <summary>
    /// The authenticator of the page's WebAuthn calls (passkeys, #1386), forwarded to <see cref="WebViewCore.Authenticator"/>;
    /// null (the default): <c>navigator.credentials.create</c> and <c>get</c> fail with NotAllowedError.
    /// </summary>
    public ManagedWebEngine.Auth.IAuthenticator? Authenticator
    {
        get => Core.Authenticator;
        set => Core.Authenticator = value;
    }

    /// <summary>The engine reported a fault, or talking to the engine failed.</summary>
    public event EventHandler<WebViewErrorEventArgs>? Error;

    /// <summary>
    /// The page's script called window.print() (#1301): print it, e.g. with <see cref="PrintToPdfAsync"/> after a save dialog;
    /// without a handler nothing happens.
    /// </summary>
    public event EventHandler? PrintRequested;

    /// <summary>
    /// Prints the page to a PDF written to <paramref name="output"/> (#1301), see <see cref="WebViewCore.PrintToPdfAsync"/>;
    /// returns the number of pages.
    /// </summary>
    public Task<int> PrintToPdfAsync(System.IO.Stream output, PdfPrintOptions? options = null) => Core.PrintToPdfAsync(output, options);

    /// <summary>
    /// Prints the page through Windows' print dialog (#1304), owned by this view's window, see <see cref="WebViewCore.PrintAsync"/>.
    /// </summary>
    public Task<SystemPrintResult> PrintAsync(SystemPrintOptions? options = null)
    {
        options ??= new SystemPrintOptions();
        if (options.OwnerWindow == 0 && Window.GetWindow(this) is { } window)
        {
            options = options with { OwnerWindow = new System.Windows.Interop.WindowInteropHelper(window).Handle };
        }

        return Core.PrintAsync(options);
    }

    /// <summary>The page's renderer process died or stopped responding; the view shows its crash page with Reload.</summary>
    public event EventHandler<WebViewCrashedEventArgs>? Crashed;

    /// <summary>A console line of the page's scripts (console.log and the others, uncaught script errors).</summary>
    public event EventHandler<WebViewConsoleMessageEventArgs>? ConsoleMessageReceived;

    /// <summary>The number of matches of find in page or the active one changed (#1297).</summary>
    public event EventHandler<WebViewFindResultEventArgs>? FindResultChanged;

    /// <summary>
    /// Every engine message of the view's page, on the UI thread, before the view handles it: the view is the connection's
    /// one reader, so a host passes the messages on to other parts that talk to the same page (the DevTools inspector).
    /// </summary>
    public event EventHandler<EngineMessage>? EngineMessageReceived;

    /// <summary>
    /// The framework-neutral core behind the view: its state, commands and events. The view's own events and properties
    /// forward to it; features newer than this wrapper appear only on the core.
    /// </summary>
    public WebViewCore Core { get; }

    /// <summary>The engine's end of the channel; set it before the view is loaded. The host owns and disposes it.</summary>
    public IEngineConnection? Connection
    {
        get => Core.Connection;
        set => Core.Connection = value;
    }

    /// <summary>The id of the view's page on the connection (default 1); set it before the view is loaded.</summary>
    public PageId Page
    {
        get => Core.Page;
        set => Core.Page = value;
    }

    /// <summary>The current URL (the one navigated to, then the committed one); setting it navigates.</summary>
    public string? Source
    {
        get => (string?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public string Title => (string)GetValue(TitleProperty);

    /// <summary>The page's icon as PNG bytes (at most 64 px) and its URL; null while the page has none (#1298).</summary>
    public WebViewFavicon? Favicon => (WebViewFavicon?)GetValue(FaviconProperty);

    public bool IsLoading => (bool)GetValue(IsLoadingProperty);

    public bool CanGoBack => (bool)GetValue(CanGoBackProperty);

    public bool CanGoForward => (bool)GetValue(CanGoForwardProperty);

    /// <summary>The page's renderer is gone (<see cref="PageCrashed"/>) and the view shows its crash page until Reload or a navigation.</summary>
    public bool IsCrashed => (bool)GetValue(IsCrashedProperty);

    /// <summary>
    /// The page zoom (1 is 100 %), clamped to <see cref="MinZoomFactor"/> to <see cref="MaxZoomFactor"/>. It multiplies the
    /// device scale sent to the engine, so the viewport in CSS px shrinks or grows by it; the scroll position is kept
    /// proportionally.
    /// </summary>
    public double ZoomFactor
    {
        get => (double)GetValue(ZoomFactorProperty);
        set => SetValue(ZoomFactorProperty, value);
    }

    /// <summary>
    /// The view's own proxy (null: direct, the default); see <see cref="WebViewCore.Proxy"/>. Set before the first navigation
    /// or later: a change applies from the next navigation or reload on. A popup starts with its opener's proxy.
    /// </summary>
    public ProxySettings? Proxy
    {
        get => Core.Proxy;
        set => Core.Proxy = value;
    }

    /// <summary>The page surface (the view without its scrollbar): the frames have its size in device pixels.</summary>
    internal PageSurface Surface => _surface;

    internal ScrollBar ScrollBar => _scrollBar;

    internal Border CrashPage => _crashPage;

    protected override int VisualChildrenCount => 1;

    protected override System.Collections.IEnumerator LogicalChildren => new[] { _root }.GetEnumerator();

    /// <summary>Navigates to an absolute URL, as it is; a new history entry. Before the page exists it waits for it.</summary>
    public void Navigate(string url) => Core.Navigate(url);

    public void GoBack() => Core.GoBack();

    public void GoForward() => Core.GoForward();

    /// <summary>Navigates to the current URL again; after a crash this starts a new renderer for the page.</summary>
    public void Reload() => Core.Reload();

    /// <summary>Cancels the running navigation and outstanding loads.</summary>
    public void Stop() => Core.Stop();

    /// <summary>Clears the engine's HTTP cache: all of it, or one site's responses (see <see cref="WebViewCore.ClearHttpCache"/>).</summary>
    public void ClearHttpCache(string? url = null) => Core.ClearHttpCache(url);

    /// <summary>Searches the page's visible text; see <see cref="WebViewCore.Find"/> (#1297).</summary>
    public void Find(string text, FindOptions? options = null) => Core.Find(text, options);

    /// <summary>Moves to the next (or previous) match of the last <see cref="Find"/>, wrapping around.</summary>
    public void FindNext(bool forward = true) => Core.FindNext(forward);

    /// <summary>Ends the search and its highlights; with <paramref name="keepSelection"/> the active match becomes the selection.</summary>
    public void StopFind(bool keepSelection = false) => Core.StopFind(keepSelection);

    protected override Visual GetVisualChild(int index) =>
        index == 0 ? _root : throw new ArgumentOutOfRangeException(nameof(index));

    protected override Size MeasureOverride(Size availableSize)
    {
        _root.Measure(availableSize);
        return _root.DesiredSize;
    }

    /// <summary>Lays out the surface and the scrollbar; a new surface size goes to the core (the first one creates the page).</summary>
    protected override Size ArrangeOverride(Size finalSize)
    {
        _root.Arrange(new Rect(finalSize));
        if (_surface.RenderSize != _reportedSize)
        {
            _reportedSize = _surface.RenderSize;
            ReportViewport();
        }

        return finalSize;
    }

    /// <summary>The window moved to a monitor with another DPI: the frames follow its device scale.</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ReportViewport();
    }

    /// <summary>
    /// The peer that exposes the page's accessibility tree to screen readers. WPF creates it when an automation client
    /// (Narrator, NVDA) first reaches the view; only then does the core ask the engine for the tree and its updates.
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer()
    {
        var peer = new WebViewAutomationPeer(this);
        Core.EnableAccessibility();
        return peer;
    }

    /// <summary>A node's bounds (document CSS px) in screen pixels: scrolled and zoomed; empty while the view is not in a window.</summary>
    internal Rect PageToScreen(AccessibilityNode node)
    {
        if (PresentationSource.FromVisual(_surface) is null)
        {
            return Rect.Empty;
        }

        var bounds = Core.NodeBounds(node);
        return new Rect(_surface.PointToScreen(new Point(bounds.X, bounds.Y)), _surface.PointToScreen(new Point(bounds.Right, bounds.Bottom)));
    }

    /// <summary>The page surface in screen pixels (empty while the view is not in a window).</summary>
    internal Rect SurfaceOnScreen() =>
        PresentationSource.FromVisual(_surface) is null
            ? Rect.Empty
            : new Rect(_surface.PointToScreen(default), _surface.PointToScreen(new Point(_surface.ActualWidth, _surface.ActualHeight)));

    /// <summary>The page surface's size in DIPs and the window's device scale go to the core.</summary>
    private void ReportViewport() =>
        Core.SetViewport(_surface.RenderSize.Width, _surface.RenderSize.Height, VisualTreeHelper.GetDpi(this).DpiScaleX);

    private void OnSourceChanged(string? url)
    {
        if (!_syncing && url is not null && url != Core.Source)
        {
            Navigate(url);
        }
    }

    /// <summary>The core's state into the view's properties, its scrollbar and its crash page.</summary>
    private void SyncState()
    {
        _syncing = true;
        try
        {
            SetValue(SourceProperty, Core.Source);
            SetValue(ZoomFactorProperty, Core.ZoomFactor);
        }
        finally
        {
            _syncing = false;
        }

        SetValue(TitlePropertyKey, Core.Title);
        SetValue(IsLoadingPropertyKey, Core.IsLoading);
        SetValue(CanGoBackPropertyKey, Core.CanGoBack);
        SetValue(CanGoForwardPropertyKey, Core.CanGoForward);
        SetValue(IsCrashedPropertyKey, Core.IsCrashed);
        SetValue(IsCertificateErrorAllowedPropertyKey, Core.IsCertificateErrorAllowed);

        var scrollbar = Core.Scrollbar;
        _scrollBar.ViewportSize = scrollbar.ViewportSize;
        _scrollBar.Maximum = scrollbar.Maximum;
        _scrollBar.LargeChange = scrollbar.LargeChange;
        _scrollBar.SmallChange = scrollbar.SmallChange;

        _crashHeading.Text = Core.CrashHeading;
        _crashDetails.Text = Core.CrashDetails;
        _crashPage.Visibility = Core.IsCrashed ? Visibility.Visible : Visibility.Collapsed;
    }

    // A drag from the operating system: its files and text go to the page, the effect the page answered last goes back.
    private void OnSystemDrag(ExternalDragAction action, DragEventArgs e)
    {
        var paths = e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files ? files : [];
        var text = e.Data.GetDataPresent(DataFormats.UnicodeText) ? e.Data.GetData(DataFormats.UnicodeText) as string : null;
        var point = e.GetPosition(_surface);
        var modifiers = (e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey) ? Modifiers.Shift : Modifiers.None)
            | (e.KeyStates.HasFlag(DragDropKeyStates.ControlKey) ? Modifiers.Control : Modifiers.None)
            | (e.KeyStates.HasFlag(DragDropKeyStates.AltKey) ? Modifiers.Alt : Modifiers.None);
        e.Effects = (DragDropEffects)DragFromSystem(action, point.X, point.Y, paths, (DragEffects)(e.AllowedEffects & (DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link)),
            text, modifiers);
        e.Handled = true;
    }

    /// <summary>A drag from the operating system at a point of the page surface in DIPs (#1424): the effect to show.</summary>
    internal DragEffects DragFromSystem(ExternalDragAction action, double x, double y, IReadOnlyList<string> paths, DragEffects allowed,
        string? text, Modifiers modifiers = Modifiers.None) =>
        Core.DragFromSystem(action, x, y, paths, allowed, text, modifiers);

    /// <summary>
    /// The engine owns no clipboard: the copied selection goes on the system clipboard, as text and, when there is some, as
    /// CF_HTML (#1423).
    /// </summary>
    private void CopyToClipboard(string text, string html)
    {
        try
        {
            var data = new DataObject();
            data.SetText(text);
            if (html.Length > 0)
            {
                data.SetData(DataFormats.Html, ClipboardHtml.ToCfHtml(html));
            }

            Clipboard.SetDataObject(data, copy: true);
        }
        catch (Exception exception)
        {
            RaiseError($"Writing the clipboard failed: {exception.Message}", exception);
        }
    }

    /// <summary>The system clipboard (#1423): its text, its CF_HTML's fragment and an image on it as PNG.</summary>
    private static WebViewClipboardContent ReadClipboard()
    {
        var text = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
        var html = Clipboard.ContainsData(DataFormats.Html) && Clipboard.GetData(DataFormats.Html) is string cfHtml
            ? ClipboardHtml.FromCfHtml(cfHtml)
            : string.Empty;
        var files = new List<ClipboardFile>();
        if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
        {
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using var png = new System.IO.MemoryStream();
            encoder.Save(png);
            files.Add(new ClipboardFile("image.png", "image/png", png.ToArray()));
        }

        return new WebViewClipboardContent(text, html, files);
    }

    /// <summary>Ctrl+V on the page: the clipboard goes to the core, whose paste event and editing take it (#1423).</summary>
    private void PasteFromClipboard()
    {
        try
        {
            Core.Paste(ReadClipboard());
        }
        catch (Exception exception)
        {
            RaiseError($"Reading the clipboard failed: {exception.Message}", exception);
        }
    }

    private void RaiseError(string message, Exception? exception) => Error?.Invoke(this, new WebViewErrorEventArgs(message, exception));
}
