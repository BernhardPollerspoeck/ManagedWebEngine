using System.Text;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ManagedWebEngine.UrlCheck;

namespace ManagedWebEngine.Host.Avalonia;

/// <summary>
/// Shows one page of an engine and offers navigation, the back/forward history, its events and zoom. Holds no engine: the
/// host passes an <see cref="IEngineConnection"/> in <see cref="Connection"/> before the view is shown. While the view is in
/// the visual tree it reads the connection's messages on the UI thread; every member must be used on the UI thread.
/// </summary>
public sealed class WebView : Control
{
    public const double MinZoomFactor = WebViewCore.MinZoomFactor;

    public const double MaxZoomFactor = WebViewCore.MaxZoomFactor;

    public static readonly DirectProperty<WebView, string?> SourceProperty =
        AvaloniaProperty.RegisterDirect<WebView, string?>(nameof(Source), o => o.Source, (o, v) => o.Source = v);

    public static readonly DirectProperty<WebView, string> TitleProperty =
        AvaloniaProperty.RegisterDirect<WebView, string>(nameof(Title), o => o.Title);

    public static readonly DirectProperty<WebView, WebViewFavicon?> FaviconProperty =
        AvaloniaProperty.RegisterDirect<WebView, WebViewFavicon?>(nameof(Favicon), o => o.Favicon);

    public static readonly DirectProperty<WebView, bool> IsLoadingProperty =
        AvaloniaProperty.RegisterDirect<WebView, bool>(nameof(IsLoading), o => o.IsLoading);

    public static readonly DirectProperty<WebView, bool> CanGoBackProperty =
        AvaloniaProperty.RegisterDirect<WebView, bool>(nameof(CanGoBack), o => o.CanGoBack);

    public static readonly DirectProperty<WebView, bool> CanGoForwardProperty =
        AvaloniaProperty.RegisterDirect<WebView, bool>(nameof(CanGoForward), o => o.CanGoForward);

    public static readonly DirectProperty<WebView, bool> IsCrashedProperty =
        AvaloniaProperty.RegisterDirect<WebView, bool>(nameof(IsCrashed), o => o.IsCrashed);

    public static readonly DirectProperty<WebView, double> ZoomFactorProperty =
        AvaloniaProperty.RegisterDirect<WebView, double>(nameof(ZoomFactor), o => o.ZoomFactor, (o, v) => o.ZoomFactor = v, 1);

    public static readonly DirectProperty<WebView, bool> IsUserAgentMaskedProperty =
        AvaloniaProperty.RegisterDirect<WebView, bool>(nameof(IsUserAgentMasked), o => o.IsUserAgentMasked);

    public static readonly DirectProperty<WebView, bool> IsCertificateErrorAllowedProperty =
        AvaloniaProperty.RegisterDirect<WebView, bool>(nameof(IsCertificateErrorAllowed), o => o.IsCertificateErrorAllowed);

    public static readonly DirectProperty<WebView, string?> MaskedSiteProperty =
        AvaloniaProperty.RegisterDirect<WebView, string?>(nameof(MaskedSite), o => o.MaskedSite);

    private readonly PageSurface _surface;
    private readonly ScrollBar _scrollBar = new() { Orientation = Orientation.Vertical, Minimum = 0, Maximum = 0, AllowAutoHide = false };
    private readonly Border _crashPage;
    private readonly TextBlock _crashHeading = new() { FontSize = 22, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _crashDetails = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)) };
    private TopLevel? _topLevel;
    private string? _source;
    private string _title = string.Empty;
    private WebViewFavicon? _favicon;
    private bool _isLoading;
    private bool _canGoBack;
    private bool _canGoForward;
    private bool _isCrashed;
    private double _zoomFactor = 1;
    private bool _isUserAgentMasked;
    private bool _isCertificateErrorAllowed;
    private string? _maskedSite;

    public WebView()
    {
        Focusable = true;
        Core = new WebViewCore();
        // The WebAuthn dialog's owner (#1387): the window's HWND, as for printing.
        Core.OwnerWindow = () => TopLevel.GetTopLevel(this)?.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle ? handle.Handle : 0;
        _surface = new PageSurface(Core);
        DockPanel.SetDock(_scrollBar, Dock.Right);
        var panel = new DockPanel();
        panel.Children.AddRange([_scrollBar, _surface]);

        // The crash page: over the last frame while the page's renderer is gone, until Reload.
        var reload = new Button { Content = "Reload", Margin = new Thickness(0, 8, 0, 0) };
        reload.Click += (_, _) => Reload();
        var crashContent = new StackPanel
        {
            MaxWidth = 520,
            Spacing = 8,
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        crashContent.Children.AddRange([_crashHeading, _crashDetails, reload]);
        _crashPage = new Border { Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5)), Child = crashContent, IsVisible = false };

        var root = new Panel();
        root.Children.AddRange([panel, _crashPage]);
        VisualChildren.Add(root);
        LogicalChildren.Add(root);

        _surface.SizeChanged += (_, _) => ReportViewport();
        // Files and text dragged from the operating system onto the page (#1424).
        DragDrop.SetAllowDrop(_surface, true);
        _surface.AddHandler(DragDrop.DragEnterEvent, (_, e) => OnSystemDrag(ExternalDragAction.Enter, e));
        _surface.AddHandler(DragDrop.DragOverEvent, (_, e) => OnSystemDrag(ExternalDragAction.Over, e));
        _surface.AddHandler(DragDrop.DragLeaveEvent, (_, e) => OnSystemDrag(ExternalDragAction.Leave, e));
        _surface.AddHandler(DragDrop.DropEvent, (_, e) => OnSystemDrag(ExternalDragAction.Drop, e));
        _scrollBar.Scroll += (_, e) => Core.ScrollTo(e.NewValue);

        // The core's events, forwarded with the view as sender; its state goes into the view's properties and controls.
        Core.StateChanged += (_, _) => SyncState();
        Core.ScrollChanged += (_, _) => _scrollBar.Value = Core.Scrollbar.Value;
        Core.FrameReceived += (_, _) => _surface.ShowFrame(Core.Frame!);
        Core.PictureInPictureChanged += (_, _) => SyncPictureInPicture();
        Core.PictureInPictureFrameReceived += (_, _) => PictureInPicture?.ShowFrame(Core.PictureInPictureFrame!);
        _surface.FrameRendered += Core.FramePresented;
        Core.CursorChanged += (_, _) => _surface.SetCursor(Core.Cursor);
        Core.CopyRequested += (_, e) => _ = CopyToClipboardAsync(e.Text, e.Html);
        Core.ClipboardReader = ReadClipboardAsync;
        Core.PasteRequested += (_, _) => _ = PasteFromClipboardAsync();
        Core.NavigationStarted += (_, e) => NavigationStarted?.Invoke(this, e);
        Core.NavigationCommitted += (_, e) => NavigationCommitted?.Invoke(this, e);
        Core.NavigationFailed += (_, e) => NavigationFailed?.Invoke(this, e);
        Core.TitleChanged += (_, e) => TitleChanged?.Invoke(this, e);
        Core.FaviconChanged += (_, e) =>
        {
            SetAndRaise(FaviconProperty, ref _favicon, e.Favicon);
            FaviconChanged?.Invoke(this, e);
        };
        Core.LinkClicked += (_, e) => LinkClicked?.Invoke(this, e);
        Core.ContextMenuRequested += (_, e) => ContextMenuRequested?.Invoke(this, e);
        Core.LoginFormsFound += (_, e) => LoginFormsFound?.Invoke(this, e);
        Core.LoginFieldFocused += (_, e) => LoginFieldFocused?.Invoke(this, e);
        Core.LoginSubmitted += (_, e) => LoginSubmitted?.Invoke(this, e);
        Core.PasskeysOffered += (_, e) => PasskeysOffered?.Invoke(this, e);
        Core.NewWindowRequested += (_, e) => NewWindowRequested?.Invoke(this, e);
        Core.WindowCloseRequested += (_, e) => WindowCloseRequested?.Invoke(this, e);
        Core.UnsafeUrlContinueRequested += (_, e) => UnsafeUrlContinueRequested?.Invoke(this, e);
        Core.CertificateErrorContinueRequested += (_, e) => CertificateErrorContinueRequested?.Invoke(this, e);
        Core.AuthenticationRequested += (_, e) => AuthenticationRequested?.Invoke(this, e);
        Core.AuthenticatorPromptRequested += (_, e) => AuthenticatorPromptRequested?.Invoke(this, e);
        Core.UserAgentMaskRequested += (_, e) => UserAgentMaskRequested?.Invoke(this, e);
        Core.UserAgentMaskActive += (_, e) => UserAgentMaskActive?.Invoke(this, e);
        Core.UserAgentMaskEnded += (_, e) => UserAgentMaskEnded?.Invoke(this, e);
        Core.FindResultChanged += (_, e) => FindResultChanged?.Invoke(this, e);
        Core.FilePickerRequested += (_, e) =>
        {
            // Without a handler of the view the choice is cancelled, as on the core: the view has no dialog of its own.
            if (FilePickerRequested is { } handler)
            {
                handler(this, e);
            }
            else
            {
                e.Cancel();
            }
        };
        Core.Error += (_, e) => Error?.Invoke(this, e);
        Core.Crashed += (_, e) => Crashed?.Invoke(this, e);
        Core.ConsoleMessageReceived += (_, e) => ConsoleMessageReceived?.Invoke(this, e);
        Core.PrintRequested += (_, e) => PrintRequested?.Invoke(this, e);
        Core.JavaScriptDialogRequested += (_, e) => JavaScriptDialogRequested?.Invoke(this, e);
        Core.EngineMessageReceived += (_, e) => EngineMessageReceived?.Invoke(this, e);
        // Without a handler of the view's own the download is cancelled, as in the core.
        Core.DownloadRequested += (_, e) =>
        {
            if (DownloadRequested is { } requested)
            {
                requested.Invoke(this, e);
            }
            else
            {
                e.Download.Cancel();
            }
        };
        Core.DownloadProgressChanged += (_, e) => DownloadProgressChanged?.Invoke(this, e);
        Core.DownloadCompleted += (_, e) => DownloadCompleted?.Invoke(this, e);
    }

    /// <summary>The open Picture-in-Picture window of the page's video (#1508), if any.</summary>
    public PictureInPictureWindow? PictureInPicture { get; private set; }

    /// <summary>
    /// The page offers a file for download (#1272): accept it with a target stream or path (e.g. after a save dialog), or
    /// cancel it; without a handler the view cancels it. The page stays on its document.
    /// </summary>
    public event EventHandler<WebViewDownloadRequestedEventArgs>? DownloadRequested;

    /// <summary>Bytes of an accepted download were written.</summary>
    public event EventHandler<WebViewDownloadEventArgs>? DownloadProgressChanged;

    /// <summary>A download ended: completed, failed or cancelled.</summary>
    public event EventHandler<WebViewDownloadEventArgs>? DownloadCompleted;

    /// <summary>
    /// The page asks for files (a file input was activated, #1273): answer with Choose, ChooseFolder or Cancel (e.g. after the
    /// window's StorageProvider dialog). Without a handler the choice is cancelled.
    /// </summary>
    public event EventHandler<WebViewFilePickerRequestedEventArgs>? FilePickerRequested;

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
    /// The page asks for a new window (#1270), see <see cref="WebViewCore.NewWindowRequested"/>: set
    /// <see cref="WebViewNewWindowRequestedEventArgs.NewWindow"/> to the <see cref="Core"/> of a new web view to open it.
    /// </summary>
    public event EventHandler<WebViewNewWindowRequestedEventArgs>? NewWindowRequested;

    /// <summary>A script closed its window (#1270), see <see cref="WebViewCore.WindowCloseRequested"/>.</summary>
    public event EventHandler? WindowCloseRequested;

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

    /// <summary>
    /// "Continue as Firefox" was clicked on the engine's mask warning page; unless a handler sets Cancel, the view adds the
    /// site to <see cref="UserAgentMasks"/> and the page loads masked.
    /// </summary>
    public event EventHandler<WebViewUserAgentMaskRequestedEventArgs>? UserAgentMaskRequested;

    /// <summary>A document of a site on the mask list committed: the page sends the masked identity from now on.</summary>
    public event EventHandler<WebViewUserAgentMaskEventArgs>? UserAgentMaskActive;

    /// <summary>The page left the masked site, or the site left the mask list: it sends the own identity again.</summary>
    public event EventHandler<WebViewUserAgentMaskEventArgs>? UserAgentMaskEnded;

    /// <summary>The number of matches of find in page or the active one changed (#1297).</summary>
    public event EventHandler<WebViewFindResultEventArgs>? FindResultChanged;

    /// <summary>The engine reported a fault, or talking to the engine failed.</summary>
    public event EventHandler<WebViewErrorEventArgs>? Error;

    /// <summary>
    /// The page's script called window.print() (#1301): print it, e.g. with <see cref="ShowPrintPreviewAsync"/> (#1485) or
    /// with <see cref="PrintToPdfAsync"/> after a save dialog; without a handler nothing happens.
    /// </summary>
    public event EventHandler? PrintRequested;

    /// <summary>
    /// Prints the page to a PDF written to <paramref name="output"/> (#1301), see <see cref="WebViewCore.PrintToPdfAsync"/>;
    /// returns the number of pages.
    /// </summary>
    public Task<int> PrintToPdfAsync(Stream output, PdfPrintOptions? options = null) => Core.PrintToPdfAsync(output, options);

    /// <summary>
    /// Prints the page through the operating system's print dialog (#1304), owned by this view's window (its HWND on Windows,
    /// its X11 window on Linux), see <see cref="WebViewCore.PrintAsync"/>; <see cref="SystemPrintResult.NotAvailable"/>
    /// without one, e.g. on Linux without xdg-desktop-portal.
    /// </summary>
    public Task<SystemPrintResult> PrintAsync(SystemPrintOptions? options = null)
    {
        options ??= new SystemPrintOptions();
        if (options.OwnerWindow == 0 && TopLevel.GetTopLevel(this)?.TryGetPlatformHandle() is { HandleDescriptor: "HWND" or "XID" } handle)
        {
            options = options with { OwnerWindow = handle.Handle };
        }

        return Core.PrintAsync(options);
    }

    /// <summary>
    /// Opens the print preview (#1485), as Chrome does for Ctrl+P and window.print(): a <see cref="PrintPreviewDialog"/> owned by
    /// this view's window, with the page images on the left and the options on the right; "Drucken" opens the system print
    /// dialog with these options, "Als PDF speichern" asks for a file name and saves the PDF. Completes when the dialog closes.
    /// </summary>
    public Task ShowPrintPreviewAsync()
    {
        var dialog = new PrintPreviewDialog(this);
        PrintPreviewOpening?.Invoke(dialog);
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            return dialog.ShowDialog(owner);
        }

        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) => closed.TrySetResult();
        dialog.Show();
        return closed.Task;
    }

    /// <summary>Called with each print preview before it opens; tests replace its printer, file dialog and printer check.</summary>
    internal Action<PrintPreviewDialog>? PrintPreviewOpening { get; set; }

    /// <summary>The page's renderer process died or stopped responding; the view shows its crash page with Reload.</summary>
    public event EventHandler<WebViewCrashedEventArgs>? Crashed;

    /// <summary>A console line of the page's scripts (console.log and the others, uncaught script errors).</summary>
    public event EventHandler<WebViewConsoleMessageEventArgs>? ConsoleMessageReceived;

    /// <summary>
    /// A script called alert, confirm or prompt, or the page asks whether to leave it (beforeunload, #1271): answer it with
    /// <see cref="WebViewJavaScriptDialogEventArgs.Accept"/> or <see cref="WebViewJavaScriptDialogEventArgs.Dismiss"/>, also
    /// later after setting <see cref="WebViewJavaScriptDialogEventArgs.Handled"/>; without a handler the defaults apply
    /// (alert OK, confirm false, prompt null, beforeunload leave).
    /// </summary>
    public event EventHandler<WebViewJavaScriptDialogEventArgs>? JavaScriptDialogRequested;

    /// <summary>Asks the page whether it may be closed (beforeunload may ask the person); false: the person chose to stay.</summary>
    public Task<bool> RequestCloseAsync() => Core.RequestCloseAsync();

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

    /// <summary>The engine's end of the channel; set it before the view is shown. The host owns and disposes it.</summary>
    public IEngineConnection? Connection
    {
        get => Core.Connection;
        set => Core.Connection = value;
    }

    /// <summary>
    /// The host's URL check (#1194, e.g. Safe Browsing), or null for none. The view holds no engine, so the check reaches it
    /// only through the host's composition root: the code that builds the engine for this view passes it as
    /// EngineServices.UrlCheck (ManagedWebEngine.Core). The view itself handles the warning page's "Continue anyway"
    /// (<see cref="UnsafeUrlContinueRequested"/>).
    /// </summary>
    public IUrlCheck? UrlCheck { get; set; }

    /// <summary>
    /// Whether mouse wheel clicks scroll the page animated, in a short ease-out as in Chrome (#1459; default true). A
    /// touchpad's precise scrolling always follows the fingers at once; false makes wheel clicks jump too.
    /// </summary>
    public bool IsSmoothWheelScrollingEnabled
    {
        get => _surface.IsSmoothWheelScrollingEnabled;
        set => _surface.IsSmoothWheelScrollingEnabled = value;
    }

    /// <summary>The id of the view's page on the connection (default 1); set it before the view is shown.</summary>
    public PageId Page
    {
        get => Core.Page;
        set => Core.Page = value;
    }

    /// <summary>The current URL (the one navigated to, then the committed one); setting it navigates.</summary>
    public string? Source
    {
        get => _source;
        set
        {
            if (value is not null && value != _source)
            {
                Navigate(value);
            }
        }
    }

    public string Title
    {
        get => _title;
        private set => SetAndRaise(TitleProperty, ref _title, value);
    }

    /// <summary>The page's icon as PNG bytes (at most 64 px) and its URL; null while the page has none (#1298).</summary>
    public WebViewFavicon? Favicon => _favicon;

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetAndRaise(IsLoadingProperty, ref _isLoading, value);
    }

    public bool CanGoBack
    {
        get => _canGoBack;
        private set => SetAndRaise(CanGoBackProperty, ref _canGoBack, value);
    }

    public bool CanGoForward
    {
        get => _canGoForward;
        private set => SetAndRaise(CanGoForwardProperty, ref _canGoForward, value);
    }

    /// <summary>The page's renderer is gone (<see cref="PageCrashed"/>) and the view shows its crash page until Reload or a navigation.</summary>
    public bool IsCrashed
    {
        get => _isCrashed;
        private set => SetAndRaise(IsCrashedProperty, ref _isCrashed, value);
    }

    /// <summary>
    /// The page zoom (1 is 100 %), clamped to <see cref="MinZoomFactor"/> to <see cref="MaxZoomFactor"/>. It multiplies the
    /// device scale sent to the engine, so the viewport in CSS px shrinks or grows by it; the scroll position is kept
    /// proportionally.
    /// </summary>
    public double ZoomFactor
    {
        get => _zoomFactor;
        set => Core.ZoomFactor = value;
    }

    /// <summary>
    /// The mask list the view sends to its page (default <see cref="UserAgentMaskList.Default"/>, the one list of the process
    /// that all views share).
    /// </summary>
    public UserAgentMaskList UserAgentMasks
    {
        get => Core.UserAgentMasks;
        set => Core.UserAgentMasks = value;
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

    /// <summary>The split view's test side: every request carries the masked identity, no mask events. Set it before navigating.</summary>
    public bool UserAgentMaskTest
    {
        get => Core.UserAgentMaskTest;
        set => Core.UserAgentMaskTest = value;
    }

    /// <summary>The page sends the masked (Firefox) identity for <see cref="MaskedSite"/>.</summary>
    public bool IsUserAgentMasked
    {
        get => _isUserAgentMasked;
        private set => SetAndRaise(IsUserAgentMaskedProperty, ref _isUserAgentMasked, value);
    }

    /// <summary>
    /// The page's security state (#1300): the shown document came over a connection whose invalid certificate the person
    /// accepted on the certificate warning page, so the page is not secure.
    /// </summary>
    public bool IsCertificateErrorAllowed
    {
        get => _isCertificateErrorAllowed;
        private set => SetAndRaise(IsCertificateErrorAllowedProperty, ref _isCertificateErrorAllowed, value);
    }

    /// <summary>The site the page is masked for, while <see cref="IsUserAgentMasked"/>.</summary>
    public string? MaskedSite
    {
        get => _maskedSite;
        private set => SetAndRaise(MaskedSiteProperty, ref _maskedSite, value);
    }

    /// <summary>The page exists in the engine (the view reported its first viewport).</summary>
    internal bool IsPageCreated => Core.IsPageCreated;

    internal NavigationHistory History => Core.History;

    /// <summary>The last frame shown.</summary>
    internal FrameReady? LastFrame => Core.LastFrame;

    /// <summary>The page surface (the view without its scrollbar): the frames have its size in device pixels.</summary>
    internal Control Surface => _surface;

    internal ScrollBar ScrollBar => _scrollBar;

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

    /// <summary>Shows the engine's mask warning page for the current document, in place.</summary>
    public void ShowUserAgentMaskWarning() => Core.ShowUserAgentMaskWarning();

    /// <summary>Removes the site from <see cref="UserAgentMasks"/> and reloads the page with the own identity.</summary>
    public void EndUserAgentMask(string site) => Core.EndUserAgentMask(site);

    /// <summary>Focus on the view goes to its page surface, which takes the keys.</summary>
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (e.Source == this)
        {
            _surface.Focus();
        }
    }

    /// <summary>
    /// The peer that exposes the page's accessibility tree to screen readers. Avalonia creates it when an automation client
    /// (Narrator, NVDA, Orca) first reaches the view; only then does the core ask the engine for the tree and its updates.
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer()
    {
        var peer = new WebViewAutomationPeer(this);
        Core.EnableAccessibility();
        return peer;
    }

    /// <summary>A node's bounds (document CSS px) in the coordinates of the view's window: scrolled and zoomed.</summary>
    internal Rect PageToRoot(AccessibilityNode node)
    {
        var surface = SurfaceRect();
        var bounds = Core.NodeBounds(node);
        return new Rect(surface.X + bounds.X, surface.Y + bounds.Y, bounds.Width, bounds.Height);
    }

    /// <summary>The page surface in the coordinates of the view's window (empty while the view is not in a window).</summary>
    internal Rect SurfaceRect() =>
        TopLevel.GetTopLevel(this) is { } root && _surface.TranslatePoint(default, root) is { } origin
            ? new Rect(origin, _surface.Bounds.Size)
            : default;

    /// <summary>Puts the owner control of the node peers on the page surface (null removes it).</summary>
    internal void SetAutomationAnchor(Control? anchor) => _surface.AutomationAnchor = anchor;

    /// <summary>Tells the page surface the peer of the page's focused node, for its focus proxy.</summary>
    internal void SetFocusedNode(AutomationPeer? node) => _surface.FocusedNode = node;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.ScalingChanged += OnScalingChanged;
        }

        Core.StartReading();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.ScalingChanged -= OnScalingChanged;
            _topLevel = null;
        }

        // The Picture-in-Picture window ends with its view (#1508), when the view's window closes or the view leaves it: as
        // its close button, it tells the page, whose video leaves Picture-in-Picture.
        var pictureInPicture = PictureInPicture;
        PictureInPicture = null;
        pictureInPicture?.Close();
        Core.StopReading();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnScalingChanged(object? sender, EventArgs e) => ReportViewport();

    /// <summary>The page surface's size in DIPs and the window's scale go to the core (the first one creates the page).</summary>
    private void ReportViewport() => Core.SetViewport(_surface.Bounds.Width, _surface.Bounds.Height, _surface.Scale);

    // Opens the window when the page's video enters Picture-in-Picture, updates its play/pause button, closes it when it leaves.
    private void SyncPictureInPicture()
    {
        if (!Core.IsPictureInPicture)
        {
            var open = PictureInPicture;
            PictureInPicture = null;
            open?.CloseByPage();
            return;
        }

        if (PictureInPicture is null)
        {
            var window = new PictureInPictureWindow(Core);
            window.Closed += (_, _) =>
            {
                if (PictureInPicture == window)
                {
                    PictureInPicture = null;
                }
            };
            PictureInPicture = window;
            window.Show();
        }

        PictureInPicture.UpdateState();
    }

    /// <summary>The core's state into the view's properties, its scrollbar and its crash page.</summary>
    private void SyncState()
    {
        SetAndRaise(SourceProperty, ref _source, Core.Source);
        Title = Core.Title;
        IsLoading = Core.IsLoading;
        CanGoBack = Core.CanGoBack;
        CanGoForward = Core.CanGoForward;
        IsCrashed = Core.IsCrashed;
        SetAndRaise(ZoomFactorProperty, ref _zoomFactor, Core.ZoomFactor);
        MaskedSite = Core.MaskedSite;
        IsUserAgentMasked = Core.IsUserAgentMasked;
        IsCertificateErrorAllowed = Core.IsCertificateErrorAllowed;
        // In fullscreen (#1507) the view shows the page's scrollbar only while there is something to scroll: an element in
        // fullscreen fills the view without it, a root in fullscreen that is longer than the view keeps it, as in Chrome.
        _scrollBar.IsVisible = !Core.IsFullscreen || Core.Scrollbar.Maximum > 0;

        var scrollbar = Core.Scrollbar;
        _scrollBar.ViewportSize = scrollbar.ViewportSize;
        _scrollBar.Maximum = scrollbar.Maximum;
        _scrollBar.LargeChange = scrollbar.LargeChange;
        _scrollBar.SmallChange = scrollbar.SmallChange;

        _crashHeading.Text = Core.CrashHeading;
        _crashDetails.Text = Core.CrashDetails;
        _crashPage.IsVisible = Core.IsCrashed;
    }

    // The platform's HTML format (#1423): CF_HTML ("HTML Format") on Windows, text/html elsewhere; both as UTF-8 bytes.
    private static readonly DataFormat<byte[]> HtmlFormat =
        DataFormat.CreateBytesPlatformFormat(OperatingSystem.IsWindows() ? "HTML Format" : "text/html");

    // A drag from the operating system: its local files and text go to the page, the effect the page answered last goes back.
    private void OnSystemDrag(ExternalDragAction action, DragEventArgs e)
    {
        var paths = e.DataTransfer.TryGetFiles()?.Select(item => item.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        var text = e.DataTransfer.TryGetText();
        var point = e.GetPosition(_surface);
        e.DragEffects = (DragDropEffects)DragFromSystem(action, point, paths, (DragEffects)e.DragEffects, text, e.KeyModifiers);
        e.Handled = true;
    }

    /// <summary>A drag from the operating system at <paramref name="point"/> of the page surface (#1424): the effect to show.</summary>
    internal DragEffects DragFromSystem(ExternalDragAction action, Point point, IReadOnlyList<string> paths, DragEffects allowed, string? text,
        KeyModifiers keys = KeyModifiers.None)
    {
        var modifiers = (keys.HasFlag(KeyModifiers.Shift) ? Modifiers.Shift : Modifiers.None)
            | (keys.HasFlag(KeyModifiers.Control) ? Modifiers.Control : Modifiers.None)
            | (keys.HasFlag(KeyModifiers.Alt) ? Modifiers.Alt : Modifiers.None);
        return Core.DragFromSystem(action, point.X, point.Y, paths, allowed, text, modifiers);
    }

    /// <summary>
    /// The engine owns no clipboard: the copied selection goes on the clipboard of the view's window, as text and, when there
    /// is some, as HTML in the platform's format (#1423).
    /// </summary>
    private async Task CopyToClipboardAsync(string text, string html)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                var item = new DataTransferItem();
                item.SetText(text);
                if (html.Length > 0)
                {
                    item.Set(HtmlFormat, Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? ClipboardHtml.ToCfHtml(html) : html));
                }

                var data = new DataTransfer();
                data.Add(item);
                await clipboard.SetDataAsync(data);
            }
        }
        catch (Exception exception)
        {
            RaiseError($"Writing the clipboard failed: {exception.Message}", exception);
        }
    }

    /// <summary>
    /// The window's clipboard (#1423): its text, its HTML fragment and an image on it as PNG; for pasting and for
    /// navigator.clipboard.read.
    /// </summary>
    private async Task<WebViewClipboardContent> ReadClipboardAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return new WebViewClipboardContent(string.Empty, string.Empty, []);
        }

        var text = await clipboard.TryGetTextAsync() ?? string.Empty;
        var html = await clipboard.TryGetValueAsync(HtmlFormat) is { } bytes ? ClipboardHtml.FromCfHtml(Encoding.UTF8.GetString(bytes).TrimEnd('\0')) : string.Empty;
        var files = new List<ClipboardFile>();
        if (await clipboard.TryGetBitmapAsync() is { } bitmap)
        {
            using (bitmap)
            {
                using var png = new MemoryStream();
                bitmap.Save(png, global::Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                files.Add(new ClipboardFile("image.png", "image/png", png.ToArray()));
            }
        }

        return new WebViewClipboardContent(text, html, files);
    }

    /// <summary>
    /// Ctrl+V on the page: the text on the window's clipboard goes to the core (the engine owns no clipboard, as for copying);
    /// the engine inserts it into the focused text field.
    /// </summary>
    private async Task PasteFromClipboardAsync()
    {
        try
        {
            Core.Paste(await ReadClipboardAsync());
        }
        catch (Exception exception)
        {
            RaiseError($"Reading the clipboard failed: {exception.Message}", exception);
        }
    }

    private void RaiseError(string message, Exception? exception) => Error?.Invoke(this, new WebViewErrorEventArgs(message, exception));
}
