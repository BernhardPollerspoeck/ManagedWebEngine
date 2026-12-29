using System.Diagnostics;
using System.Globalization;
using ManagedWebEngine.Auth;
using ManagedWebEngine.Auth.Windows;
using ManagedWebEngine.Auth.Fido2;

namespace ManagedWebEngine.Host;

/// <summary>
/// The framework-neutral logic of a web view: drives one page of an engine connection the host passes in (creating the page,
/// reading its messages, the frames and their acks), the back/forward history, link and navigation decisions, zoom, scrolling,
/// input, the cursor, the crash state with Reload and the accessibility mirror. A wrapper in a UI framework only maps its
/// input onto the core, draws <see cref="Frame"/>, the scrollbar and the crash page, and maps <see cref="Accessibility"/>
/// onto its automation API. Holds no engine. The core raises every event on the synchronisation context it was given (the
/// wrapper's UI thread); every member must be used on that thread.
/// </summary>
public sealed class WebViewCore
{
    public const double MinZoomFactor = 0.25;

    public const double MaxZoomFactor = 5;

    // The page ids of popups (#1270): unique in the process, far above the ids hosts pick for their own pages.
    private static int s_lastPopupPage = 1 << 30;

    private readonly NavigationHistory _history = new();
    private readonly Dictionary<DownloadId, WebViewDownload> _downloads = [];
    // The running PrintToPdfAsync calls (#1301), the system print dialog's raster prints (#1304) and the print previews (#1456)
    // by request id.
    private readonly Dictionary<long, (Stream? Output, Action<PrintBand>? Bands, TaskCompletionSource<PrintFinished> Done)> _prints = [];
    private long _lastPrintRequest;
    private (NavigationId Navigation, NavigationHistory.Snapshot History, string? Source)? _beforeNavigation;
    private SynchronizationContext? _context;
    private IEngineConnection? _connection;
    private PageId _page = new(1);
    private long _nextNavigation;
    private NavigationId _currentNavigation;
    // The current navigation's certificate error (#1300): its navigation and the URL the engine's warning page stands for.
    private (NavigationId Navigation, string Url)? _certificateFailure;
    private (string Url, string? Method, byte[]? Body, string? ContentType, HistoryHtml? Html)? _pendingNavigation;
    private readonly List<WebViewCore> _popups = [];
    private WebViewCore? _openerCore;
    private (PageId Page, long Request)? _opener;
    private bool _pageClosed;
    private (int Width, int Height, float Scale) _reportedViewport;
    private (double Width, double Height, double Scale) _view = (0, 0, 1);
    private float _documentHeight;
    private double? _pendingScrollRatio;
    private Reader? _reading;
    private bool _followingUserAgentMasks;
    private double _zoomFactor = 1;
    private bool _accessibilityEnabled;
    private long _nextAccessibilityRequest;
    private UserAgentMaskList _userAgentMasks = UserAgentMaskList.Default;
    private bool _userAgentMaskTest;
    private bool _mailMode;
    private bool _allowRemoteContentOnCreate;
    private ProxySettings? _proxy;
    private bool _proxySet;
    private string[]? _sentUserAgentMasks;
    private string _maskUserAgent = string.Empty;

    // The history before the navigation that is running, restored when the page keeps its document (beforeunload, #1271).
    private NavigationHistory.Snapshot? _historyBefore;
    private NavigationHistory.Snapshot? _historyOfNavigation;
    private string? _sourceOfNavigation;
    private bool _navigationStarted;
    private TaskCompletionSource<bool>? _closeRequest;

    // The text and case option of the last Find, for FindNext (#1297); null when no search is on.
    private string? _findText;
    private bool _findMatchCase;

    /// <param name="context">
    /// The context the core raises its events on (the wrapper's UI thread); null takes the current one when reading starts.
    /// </param>
    public WebViewCore(SynchronizationContext? context = null)
    {
        _context = context;
        Scrollbar = new WebViewScrollbar(ScrollTo);
        if (OperatingSystem.IsWindows())
        {
            // #1387: passkeys through webauthn.dll, its dialog owned by the wrapper's window.
            Authenticator = new WindowsAuthenticator(() => OwnerWindow?.Invoke() ?? 0);
        }
        else if (OperatingSystem.IsLinux())
        {
            _authenticator = Fido2Authenticator.TryCreate(PromptAsync);
            _fido2Missing = _authenticator is null;
        }
    }

    /// <summary>A navigation of the view started.</summary>
    public event EventHandler<WebViewNavigationEventArgs>? NavigationStarted;

    /// <summary>The new document replaced the old one (the URL after redirects).</summary>
    public event EventHandler<WebViewNavigationEventArgs>? NavigationCommitted;

    /// <summary>A navigation failed; the engine shows its error page.</summary>
    public event EventHandler<WebViewNavigationFailedEventArgs>? NavigationFailed;

    public event EventHandler<WebViewTitleChangedEventArgs>? TitleChanged;

    /// <summary>
    /// <see cref="Favicon"/> changed (#1298): the engine sent the page's icon (also again when a script changes it), or a
    /// navigation committed and dropped the old one.
    /// </summary>
    public event EventHandler<WebViewFaviconChangedEventArgs>? FaviconChanged;

    /// <summary>
    /// A link was clicked; unless a handler sets Handled, the view navigates to it. In <see cref="MailMode"/> (#1457) the view
    /// never navigates: every link (also in an iframe and with a target), every submitted form and every declarative refresh
    /// of the page comes here, and Handled changes nothing; <see cref="WebViewLinkClickedEventArgs.Kind"/> says which, so a host
    /// never opens a refresh, which no person asked for, as if it were a click.
    /// </summary>
    public event EventHandler<WebViewLinkClickedEventArgs>? LinkClicked;

    /// <summary>
    /// The page in <see cref="MailMode"/> blocked remote content (#1457): how many loads and from which origins, once per
    /// document and again while the number grows. <see cref="AllowRemoteContent"/> lets it load.
    /// </summary>
    public event EventHandler<WebViewRemoteContentBlockedEventArgs>? RemoteContentBlocked;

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
    /// "Continue as Firefox" was clicked on the engine's mask warning page (#1275); unless a handler sets Cancel, the view
    /// adds the site to <see cref="UserAgentMasks"/> and the page loads masked.
    /// </summary>
    public event EventHandler<WebViewUserAgentMaskRequestedEventArgs>? UserAgentMaskRequested;

    /// <summary>A document of a site on the mask list committed: the page sends the masked identity from now on (#1275).</summary>
    public event EventHandler<WebViewUserAgentMaskEventArgs>? UserAgentMaskActive;

    /// <summary>The page left the masked site, or the site left the mask list: it sends the own identity again (#1275).</summary>
    public event EventHandler<WebViewUserAgentMaskEventArgs>? UserAgentMaskEnded;

    /// <summary>
    /// The page asks for a new window (#1270). A handler sets <see cref="WebViewNewWindowRequestedEventArgs.NewWindow"/> to the
    /// core of a new view to open it; without one the request is declined (as blocked).
    /// </summary>
    public event EventHandler<WebViewNewWindowRequestedEventArgs>? NewWindowRequested;

    /// <summary>
    /// A script of the page closed its window (<c>window.close()</c>, #1270): the host closes the window that shows the view and
    /// calls <see cref="ClosePage"/>.
    /// </summary>
    public event EventHandler? WindowCloseRequested;

    /// <summary>
    /// A script called alert, confirm or prompt, or the page asks whether to leave it (beforeunload): the page waits for the
    /// answer (<see cref="WebViewJavaScriptDialogEventArgs.Accept"/> or <see cref="WebViewJavaScriptDialogEventArgs.Dismiss"/>);
    /// without a handler the defaults apply (alert OK, confirm false, prompt null, beforeunload leave).
    /// </summary>
    public event EventHandler<WebViewJavaScriptDialogEventArgs>? JavaScriptDialogRequested;

    /// <summary>
    /// A navigation needs an HTTP login (#1299, Basic or Digest): the handler sets
    /// <see cref="WebViewAuthenticationEventArgs.UserName"/> and <see cref="WebViewAuthenticationEventArgs.Password"/> or
    /// <see cref="WebViewAuthenticationEventArgs.Cancel"/>, at once or later through a deferral; without a handler the request
    /// is cancelled and the server's 401 page is shown.
    /// </summary>
    public event EventHandler<WebViewAuthenticationEventArgs>? AuthenticationRequested;

    /// <summary>
    /// The authenticator the page's WebAuthn calls use (#1386: <c>navigator.credentials.create</c> and <c>get</c> with
    /// publicKey, passkeys and security keys). On Windows it is the Windows authenticator by default (#1387: webauthn.dll,
    /// Windows' own dialog owned by the view's window). The default on Linux (#1388) is the security key authenticator on the
    /// system's libfido2 when it loads (its prompts raise <see cref="AuthenticatorPromptRequested"/>), else null; on other
    /// systems null. A host may replace it with its own or set null: then every such call fails with NotAllowedError and
    /// <c>isUserVerifyingPlatformAuthenticatorAvailable()</c> is false. The engine has checked the request (the RP ID belongs
    /// to the page's origin) and built the client data before the authenticator is asked.
    /// </summary>
    public IAuthenticator? Authenticator
    {
        get => _authenticator;
        set
        {
            _authenticator = value;
            _fido2Missing = false;
        }
    }

    private IAuthenticator? _authenticator;

    /// <summary>
    /// The authenticator asks the person something (#1388): insert the security key, touch it, enter its PIN (with the tries
    /// left), choose one of its accounts for the site, or an error. The handler answers with
    /// <see cref="WebViewAuthenticatorPromptEventArgs.Pin"/>, <see cref="WebViewAuthenticatorPromptEventArgs.Account"/> or
    /// <see cref="WebViewAuthenticatorPromptEventArgs.Cancel"/>, at once or later through a deferral, and closes its dialog on
    /// <see cref="WebViewAuthenticatorPromptEventArgs.Closed"/>. Without a handler a PIN or account prompt is cancelled. Raised
    /// by the libfido2 authenticator on Linux; the Windows authenticator draws its own UI and does not raise it.
    /// </summary>
    public event EventHandler<WebViewAuthenticatorPromptEventArgs>? AuthenticatorPromptRequested;

    // Linux without libfido2 (#1388), while the host keeps the default: the WebAuthn calls fail with a message that names the
    // missing library. A host that sets Authenticator itself (null too) gets the usual answers.
    private bool _fido2Missing;
    private static int _fido2MissingLogged;

    internal const string Fido2MissingMessage = "No authenticator is available: the security key support needs libfido2 ("
        + Fido2Authenticator.LibraryName + "), which is not installed; install the distribution's libfido2-1.";

    /// <summary>
    /// The handle of the view's top-level window (HWND on Windows), read on the UI thread when a WebAuthn dialog opens: the
    /// wrappers set it, as they fill in <see cref="SystemPrintOptions.OwnerWindow"/>; without it the active window owns it.
    /// </summary>
    internal Func<nint>? OwnerWindow { get; set; }

    /// <summary>The clock of the headers' date (#1455); tests set a fake one.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, CancellationTokenSource> _webAuthnOperations = new();

    // The conditional gets that wait for the person's choice of a passkey (#1427), by RequestId.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, WebAuthnRequested> _conditionalWebAuthn = new();

    /// <summary>The engine reported a fault, or talking to the engine failed.</summary>
    public event EventHandler<WebViewErrorEventArgs>? Error;

    /// <summary>The page's renderer process died or stopped responding; the view shows its crash page with Reload.</summary>
    public event EventHandler<WebViewCrashedEventArgs>? Crashed;

    /// <summary>A console line of the page's scripts (console.log and the others, uncaught script errors).</summary>
    public event EventHandler<WebViewConsoleMessageEventArgs>? ConsoleMessageReceived;

    /// <summary>
    /// Every engine message of the view's page, before the core handles it: the core is the connection's one reader, so a host
    /// passes the messages on to other parts that talk to the same page (the DevTools inspector).
    /// </summary>
    public event EventHandler<EngineMessage>? EngineMessageReceived;

    /// <summary>
    /// A state property changed (<see cref="Source"/>, <see cref="Title"/>, <see cref="IsLoading"/>, <see cref="CanGoBack"/>,
    /// <see cref="CanGoForward"/>, <see cref="IsCrashed"/>, <see cref="ZoomFactor"/>, <see cref="IsUserAgentMasked"/>,
    /// <see cref="MaskedSite"/>, <see cref="IsCertificateErrorAllowed"/>, the scrollbar's range): the wrapper
    /// updates its own properties and controls.
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>A new <see cref="Frame"/> arrived: the wrapper copies it into its bitmap and redraws.</summary>
    public event EventHandler? FrameReceived;

    /// <summary>A video entered or left Picture-in-Picture, or its paused state changed (#1508); see <see cref="IsPictureInPicture"/>.</summary>
    public event EventHandler? PictureInPictureChanged;

    /// <summary>A new <see cref="PictureInPictureFrame"/> arrived (#1508).</summary>
    public event EventHandler? PictureInPictureFrameReceived;

    /// <summary>The page scrolled (<see cref="ScrollX"/>, <see cref="ScrollY"/>, the scrollbar's value).</summary>
    public event EventHandler? ScrollChanged;

    /// <summary>The page asks for another cursor (<see cref="Cursor"/>).</summary>
    public event EventHandler? CursorChanged;

    /// <summary>
    /// The page asks for files (a file input was activated, #1273): a handler shows its file dialog and answers with
    /// <see cref="WebViewFilePickerRequestedEventArgs.Choose"/>, <see cref="WebViewFilePickerRequestedEventArgs.ChooseFolder"/>
    /// or <see cref="WebViewFilePickerRequestedEventArgs.Cancel"/>, also later. Without a handler the choice is cancelled; the
    /// core has no dialog of its own.
    /// </summary>
    public event EventHandler<WebViewFilePickerRequestedEventArgs>? FilePickerRequested;

    /// <summary>
    /// A copy or cut in the page, or a page's <c>navigator.clipboard.write</c>: the wrapper puts the text and the HTML (#1423;
    /// in its platform's HTML format, see <see cref="ClipboardHtml"/>) on its window's clipboard (the engine owns no clipboard).
    /// </summary>
    public event EventHandler<WebViewClipboardEventArgs>? CopyRequested;

    /// <summary>
    /// A page wants to read the clipboard (<c>navigator.clipboard.readText</c> or <c>read</c>, #1423): the handler asks the person
    /// (every time, nothing is stored) and sets <see cref="WebViewClipboardReadEventArgs.Allow"/>, at once or later through a
    /// deferral; then the core reads the clipboard with <see cref="ClipboardReader"/> and hands it to the page. Without a
    /// handler, or without a reader, the page is refused.
    /// </summary>
    public event EventHandler<WebViewClipboardReadEventArgs>? ClipboardReadRequested;

    /// <summary>
    /// The page's camera or microphone use changed (#1506): <see cref="IsCameraActive"/>, <see cref="IsMicrophoneActive"/>
    /// and <see cref="MediaCaptureOrigin"/> say what runs now. A host shows that the page records while one is true, and
    /// ends it with <see cref="StopMediaCapture"/>.
    /// </summary>
    public event EventHandler? MediaCaptureChanged;

    /// <summary>A camera track of getUserMedia runs in the page (#1506).</summary>
    public bool IsCameraActive { get; private set; }

    /// <summary>A microphone track of getUserMedia runs in the page (#1506).</summary>
    public bool IsMicrophoneActive { get; private set; }

    /// <summary>The origin of the document that records (the newest, when several do); null when nothing runs.</summary>
    public string? MediaCaptureOrigin { get; private set; }

    /// <summary>
    /// Ends every camera and microphone track of the page (#1506) and its screen sharing (#1515); its tracks fire ended and the
    /// devices are freed. <see cref="StopScreenSharing"/> ends only the screen sharing.
    /// </summary>
    public void StopMediaCapture()
    {
        if (IsCameraActive || IsMicrophoneActive || IsScreenShared)
        {
            Send(new Host.StopMediaCapture(_page));
        }
    }

    /// <summary>
    /// A getDisplayMedia track runs in the page (#1515): it shares a screen or a window. A host shows "Bildschirm wird geteilt"
    /// while it is true (<see cref="MediaCaptureChanged"/>) and ends it with <see cref="StopScreenSharing"/>.
    /// </summary>
    public bool IsScreenShared { get; private set; }

    /// <summary>
    /// Whether the system's sound is shared with the screen (#1516); the host shows "Bildschirm und Ton werden geteilt" while
    /// it is true; <see cref="StopScreenSharing"/> ends it with the screen.
    /// </summary>
    public bool IsScreenAudioShared { get; private set; }

    /// <summary>
    /// A site wants to share the screen (getDisplayMedia, #1515): the handler lets the person choose a screen or a window and
    /// sets <see cref="WebViewDisplayCaptureEventArgs.Source"/>. Asked every time; nothing is stored.
    /// </summary>
    public event EventHandler<WebViewDisplayCaptureEventArgs>? DisplayCaptureRequested;

    /// <summary>Ends the page's screen sharing (#1515); its tracks fire ended, the camera and microphone keep running.</summary>
    public void StopScreenSharing()
    {
        if (IsScreenShared)
        {
            Send(new Host.StopMediaCapture(_page, ScreenOnly: true));
        }
    }

    // What keeps the chosen screens open (the portal's sessions, #1515), by the request they answered, until the engine's DisplayCaptureEnded of that request.
    private readonly Dictionary<long, IAsyncDisposable> _screenKeepAlives = [];

    private void AnswerDisplayCapture(DisplayCaptureRequested request)
    {
        var args = new WebViewDisplayCaptureEventArgs(request.Origin, request.Cursor, (source, keepAlive) => OnContext(() =>
        {
            if (source is null || _pageClosed)
            {
                // Nothing is shared, or the page is gone: nothing to keep.
                _ = keepAlive?.DisposeAsync().AsTask();
            }
            else if (keepAlive is not null)
            {
                _screenKeepAlives[request.RequestId] = keepAlive;
            }

            Send(new DisplayCaptureAnswered(_page, request.RequestId, source));
        }), request.Audio);
        if (DisplayCaptureRequested is null)
        {
            args.Complete();
            return;
        }

        DisplayCaptureRequested.Invoke(this, args);
        args.CompleteUnlessDeferred();
    }

    // The page crashed or was closed: every share ended with it.
    private void EndScreenKeepAlives()
    {
        foreach (var keepAlive in _screenKeepAlives.Values)
        {
            _ = keepAlive.DisposeAsync().AsTask();
        }

        _screenKeepAlives.Clear();
    }

    /// <summary>
    /// The page enters or leaves fullscreen (#1507, the Fullscreen API and the fullscreen button of a video's controls): the
    /// handler shows its window in fullscreen or restores it; the page fills the view either way. Without a handler the
    /// request is granted, so the element fills the view. Esc in the page leaves fullscreen (the engine handles it).
    /// </summary>
    public event EventHandler<WebViewFullscreenEventArgs>? FullscreenRequested;

    /// <summary>
    /// Whether the page is in fullscreen (#1507): a request was granted and the page has not left it. A change raises
    /// <see cref="StateChanged"/>, so a view can hide its scrollbar meanwhile.
    /// </summary>
    public bool IsFullscreen { get; private set; }

    /// <summary>
    /// The host left fullscreen by itself (#1507: its own Esc or the window was restored): the page leaves it too, without
    /// another <see cref="FullscreenRequested"/>.
    /// </summary>
    public void ExitFullscreen()
    {
        if (!IsFullscreen)
        {
            return;
        }

        IsFullscreen = false;
        Send(new Host.ExitFullscreen(_page));
        OnStateChanged();
    }

    /// <summary>
    /// Reads the window's clipboard (#1423): its text, HTML (the fragment only) and files (images as PNG). The wrappers set
    /// it; it serves <see cref="ClipboardReadRequested"/> once the person allowed it.
    /// </summary>
    public Func<Task<WebViewClipboardContent>>? ClipboardReader { get; set; }

    /// <summary>
    /// A site wants the camera, the microphone or the screen (#1504) and <see cref="PermissionStore"/> holds no decision for
    /// all of it: the handler asks the person (allow, only this time, block) and sets <see cref="WebViewPermissionEventArgs.Allow"/>
    /// and <see cref="WebViewPermissionEventArgs.Remember"/>, at once or later through a deferral. Without a handler the site
    /// is refused. A stored decision answers without the event; so does every <c>navigator.permissions.query</c>.
    /// </summary>
    public event EventHandler<WebViewPermissionEventArgs>? PermissionRequested;

    /// <summary>
    /// The stored decisions per site (#1504), which answer without asking and which a remembered answer goes into; list
    /// and reset them there. Null (the default): nothing is stored, every request asks and every query says prompt.
    /// </summary>
    public SitePermissionStore? PermissionStore { get; set; }

    /// <summary>
    /// The caret of the page's focused text field moved, or the focus left it (#1384): the wrapper places its IME's
    /// composition and candidate window at <see cref="TextInputCaret"/>.
    /// </summary>
    public event EventHandler? TextInputCaretChanged;

    /// <summary>The caret of the page's focused text field in view units (as pointer input), null while none has the focus.</summary>
    public WebViewRect? TextInputCaret { get; private set; }

    /// <summary>Ctrl+V on the page: the wrapper reads its window's clipboard and passes the text to <see cref="Paste"/>.</summary>
    public event EventHandler? PasteRequested;

    /// <summary>
    /// Find in page (#1297): the number of matches and the active one changed, after <see cref="Find"/>,
    /// <see cref="FindNext"/>, a change of the page's text while the search is on, or a new document (no matches).
    /// </summary>
    public event EventHandler<WebViewFindResultEventArgs>? FindResultChanged;

    /// <summary>
    /// The page offers a file for download (#1272): accept it with a target stream or path, or cancel it; without a handler
    /// the core cancels it. The page stays on its document and the history as it was.
    /// </summary>
    public event EventHandler<WebViewDownloadRequestedEventArgs>? DownloadRequested;

    /// <summary>Bytes of an accepted download were written.</summary>
    public event EventHandler<WebViewDownloadEventArgs>? DownloadProgressChanged;

    /// <summary>A download ended: completed, failed or cancelled (<see cref="WebViewDownload.State"/>).</summary>
    public event EventHandler<WebViewDownloadEventArgs>? DownloadCompleted;

    /// <summary>
    /// The page's script called window.print() (#1301): the host may print it, e.g. with <see cref="PrintAsync"/> (the system
    /// print dialog, #1304) or with <see cref="PrintToPdfAsync"/> after asking where to save; without a handler nothing happens.
    /// </summary>
    public event EventHandler? PrintRequested;

    /// <summary>
    /// The person asked for a context menu on the page (#1296) and the page did not cancel it: the host shows its own menu with
    /// what is under the pointer. "Save image as" goes through <see cref="DownloadUrl"/>.
    /// </summary>
    public event EventHandler<WebViewContextMenuRequestedEventArgs>? ContextMenuRequested;

    /// <summary>The login forms of a frame of the page changed (#1392), for the host's password manager.</summary>
    public event EventHandler<WebViewLoginFormsFoundEventArgs>? LoginFormsFound;

    /// <summary>A field of a login form got the focus (#1392): the host may show its suggestions there.</summary>
    public event EventHandler<WebViewLoginFieldFocusedEventArgs>? LoginFieldFocused;

    /// <summary>The person submitted a login (#1392): the host may offer to save it.</summary>
    public event EventHandler<WebViewLoginSubmittedEventArgs>? LoginSubmitted;

    /// <summary>
    /// The page waits for a passkey (#1427: a conditional <c>navigator.credentials.get</c>) and a field with
    /// <c>autocomplete="... webauthn"</c> got the focus: the authenticator's passkeys of the site, for the host's suggestions at
    /// the field. Raised only when <see cref="Authenticator"/> can list them and holds at least one.
    /// </summary>
    public event EventHandler<WebViewPasskeysOfferedEventArgs>? PasskeysOffered;

    /// <summary>The engine's end of the channel; set it before reading starts. The host owns and disposes it.</summary>
    public IEngineConnection? Connection
    {
        get => _connection;
        set => _connection = value;
    }

    /// <summary>The id of the view's page on the connection (default 1); set it before the page is created.</summary>
    public PageId Page
    {
        get => _page;
        set => _page = value;
    }

    /// <summary>The current URL (the one navigated to, then the committed one).</summary>
    public string? Source { get; private set; }

    public string Title { get; private set; } = string.Empty;

    /// <summary>
    /// The page's icon (#1298) as PNG bytes and its URL, for tabs, the address bar and bookmarks; null while the page has none.
    /// A committed navigation resets it; storing icons across restarts is the host's business.
    /// </summary>
    public WebViewFavicon? Favicon { get; private set; }

    public bool IsLoading { get; private set; }

    public bool CanGoBack { get; private set; }

    public bool CanGoForward { get; private set; }

    /// <summary>The page's renderer is gone (<see cref="PageCrashed"/>) and the view shows its crash page until Reload or a navigation.</summary>
    public bool IsCrashed { get; private set; }

    /// <summary>Why the page's renderer is gone, while <see cref="IsCrashed"/>.</summary>
    public PageCrashReason CrashReason { get; private set; }

    /// <summary>The crash page's heading, while <see cref="IsCrashed"/>.</summary>
    public string CrashHeading { get; private set; } = string.Empty;

    /// <summary>The crash page's text below the heading, while <see cref="IsCrashed"/>; its button calls <see cref="Reload"/>.</summary>
    public string CrashDetails { get; private set; } = string.Empty;

    /// <summary>The cursor the page asks for over the pointer's position.</summary>
    public CursorKind Cursor { get; private set; }

    /// <summary>The page's scroll offset in CSS px.</summary>
    public float ScrollX { get; private set; }

    /// <summary>The page's scroll offset in CSS px.</summary>
    public float ScrollY { get; private set; }

    /// <summary>The document's size in CSS px.</summary>
    public float DocumentWidth { get; private set; }

    /// <summary>The document's size in CSS px.</summary>
    public float DocumentHeight => _documentHeight;

    /// <summary>The vertical scrollbar: its range in CSS px, and its geometry, hit testing and dragging for drawn scrollbars.</summary>
    public WebViewScrollbar Scrollbar { get; }

    /// <summary>The page's accessibility tree, filled after <see cref="EnableAccessibility"/>.</summary>
    public AccessibilityMirror Accessibility { get; } = new();

    /// <summary>The latest frame (null before the first one).</summary>
    public WebViewFrame? Frame { get; private set; }

    /// <summary>
    /// Whether a video of the page is in Picture-in-Picture (#1508): the wrapper shows its always-on-top window of
    /// <see cref="PictureInPictureWidth"/> × <see cref="PictureInPictureHeight"/> view units with
    /// <see cref="PictureInPictureFrame"/> and closes it when this turns false (<see cref="PictureInPictureChanged"/>).
    /// </summary>
    public bool IsPictureInPicture { get; private set; }

    /// <summary>The size the page asked for the Picture-in-Picture window, in view units (CSS px).</summary>
    public int PictureInPictureWidth { get; private set; }

    /// <summary>The height the page asked for the Picture-in-Picture window, in view units (CSS px).</summary>
    public int PictureInPictureHeight { get; private set; }

    /// <summary>Whether the video in Picture-in-Picture is paused (the window's play/pause button shows play).</summary>
    public bool PictureInPicturePaused { get; private set; }

    /// <summary>The latest frame of the video in Picture-in-Picture, already acknowledged; null while none is.</summary>
    public WebViewFrame? PictureInPictureFrame { get; private set; }

    /// <summary>The view's page area in view units (device-independent pixels), as the wrapper reported it.</summary>
    public double ViewportWidth => _view.Width;

    /// <summary>The view's page area in view units (device-independent pixels), as the wrapper reported it.</summary>
    public double ViewportHeight => _view.Height;

    /// <summary>Device pixels per view unit of the view's window (without zoom).</summary>
    public double Scale => _view.Scale;

    /// <summary>
    /// The page zoom (1 is 100 %), clamped to <see cref="MinZoomFactor"/> to <see cref="MaxZoomFactor"/>. It multiplies the
    /// device scale sent to the engine, so the viewport in CSS px shrinks or grows by it; the scroll position is kept
    /// proportionally.
    /// </summary>
    public double ZoomFactor
    {
        get => _zoomFactor;
        set
        {
            var zoom = Math.Clamp(value, MinZoomFactor, MaxZoomFactor);
            if (zoom == _zoomFactor)
            {
                return;
            }

            _zoomFactor = zoom;
            if (_documentHeight > 0)
            {
                _pendingScrollRatio = ScrollY / _documentHeight;
            }

            ReportViewport();
            UpdateScrollRange();
            OnStateChanged();
        }
    }

    /// <summary>The page exists in the engine (the core reported its first viewport).</summary>
    public bool IsPageCreated { get; private set; }

    /// <summary>
    /// The mask list the view sends to its page (#1275): at creation and on every change. Default is
    /// <see cref="UserAgentMaskList.Default"/>, the one list of the process, so the list is engine-wide without host code.
    /// </summary>
    public UserAgentMaskList UserAgentMasks
    {
        get => _userAgentMasks;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value == _userAgentMasks)
            {
                return;
            }

            if (_followingUserAgentMasks)
            {
                _userAgentMasks.Changed -= OnUserAgentMasksChanged;
                value.Changed += OnUserAgentMasksChanged;
            }

            _userAgentMasks = value;
            SendUserAgentMasks();
        }
    }

    /// <summary>
    /// Makes the view the split view's test side (#1275): every request of its page carries the masked (Firefox) identity,
    /// whatever the site, and the page raises none of the mask events. Set it before navigating.
    /// </summary>
    public bool UserAgentMaskTest
    {
        get => _userAgentMaskTest;
        set
        {
            if (value == _userAgentMaskTest)
            {
                return;
            }

            _userAgentMaskTest = value;
            if (IsPageCreated)
            {
                Send(new SetUserAgentMaskTest(_page, value));
            }
        }
    }

    /// <summary>
    /// The proxy of this view's page (#1481), null for a direct connection (the default). Every request of the page goes through
    /// it: the documents, their sub-resources, fetch and XMLHttpRequest, WebSocket connections and the iframes (also those of
    /// another site in a renderer of their own); only loopback hosts connect directly. A page with a proxy uses no service
    /// workers (they belong to the whole engine and load directly): it has no <c>navigator.serviceWorker</c> and no worker
    /// answers its requests; the Cache API (<c>caches</c>) stays. A popup the page opens starts with the proxy its opener has at
    /// that moment, unless the host set the popup core's own <see cref="Proxy"/> before setting it as
    /// <see cref="WebViewNewWindowRequestedEventArgs.NewWindow"/>; afterwards it keeps its own.
    /// Set before the first navigation, the page is created with it; set later (also while the page shows a document), it applies
    /// from the page's next navigation or reload on, the requests of a navigation that is already running and of the document
    /// it shows keep the old proxy. The proxy survives a restart of the page's renderer process.
    /// </summary>
    public ProxySettings? Proxy
    {
        get => _proxy;
        set
        {
            _proxySet = true;
            if (value.Equals(_proxy))
            {
                return;
            }

            _proxy = value;
            if (IsPageCreated)
            {
                Send(new SetProxy(_page, value));
            }
        }
    }

    /// <summary>
    /// Mail mode (#1457), for HTML mails: the page runs no script (<c>noscript</c> shows), loads no remote content (http, https,
    /// ws, file: shares on another machine) until <see cref="AllowRemoteContent"/> and reports what it blocked
    /// (<see cref="RemoteContentBlocked"/>), and never navigates by itself: links, forms and refreshes raise
    /// <see cref="LinkClicked"/> only, with <see cref="WebViewLinkClickedEventArgs.Kind"/> telling a refresh (no action of the
    /// person) from a clicked link or a submitted form. Loads, links and forms follow it at once; the scripts of a document already shown keep
    /// running, so set it before navigating.
    /// </summary>
    public bool MailMode
    {
        get => _mailMode;
        set
        {
            if (value == _mailMode)
            {
                return;
            }

            _mailMode = value;
            if (IsPageCreated)
            {
                Send(new SetContentPolicy(_page, value ? ContentPolicy.Mail : ContentPolicy.Default));
            }
        }
    }

    /// <summary>
    /// Lets the page in <see cref="MailMode"/> load its remote content (#1457): what it blocked loads (the document is loaded
    /// again), and so does everything else until the next navigation (<see cref="Navigate(string)"/>, back, forward);
    /// <see cref="Reload"/> keeps the release. Call it after navigating to release the content of that document.
    /// </summary>
    public void AllowRemoteContent()
    {
        if (IsPageCreated)
        {
            Send(new AllowRemoteContent(_page));
        }
        else
        {
            _allowRemoteContentOnCreate = true;
        }
    }

    /// <summary>The page sends the masked (Firefox) identity for <see cref="MaskedSite"/> (#1275).</summary>
    public bool IsUserAgentMasked { get; private set; }

    /// <summary>The site the page is masked for, while <see cref="IsUserAgentMasked"/>.</summary>
    public string? MaskedSite { get; private set; }

    /// <summary>
    /// The page's security state (#1300): the shown document came over a connection whose invalid certificate the person
    /// accepted on the certificate warning page. A host shows the page as not secure, e.g. "Not secure" at the address bar.
    /// </summary>
    public bool IsCertificateErrorAllowed { get; private set; }

    internal NavigationHistory History => _history;

    /// <summary>The last frame message shown.</summary>
    internal FrameReady? LastFrame { get; private set; }

    // The input latency (#1460): the number of the last input sent, the input the last reported drawing showed, and the frame
    // with newer input that waits for its drawing (its arrival at the host as Stopwatch ticks, 0 if none).
    private long _inputSequence;
    private long _presentedInputSequence;
    private long _pendingInputSequence;
    private long _pendingInputFrame;
    private long _pendingInputArrival;

    /// <summary>
    /// Starts reading the connection's messages (the wrapper calls it when the view is shown). A popup's core does not read:
    /// the core that opened it passes it its page's messages.
    /// </summary>
    public void StartReading()
    {
        _context ??= SynchronizationContext.Current;
        // A shown view follows the mask list (#1275), also a popup's (#1270), which reads nothing itself.
        if (!_followingUserAgentMasks && !_pageClosed && _connection is not null)
        {
            _followingUserAgentMasks = true;
            _userAgentMasks.Changed += OnUserAgentMasksChanged;
            // The list may have changed while the view did not follow it.
            SendUserAgentMasks();
        }

        if (_reading is null && _openerCore is null && !_pageClosed && _connection is { } connection)
        {
            _reading = new Reader(new CancellationTokenSource(), this);
            _ = ReadAsync(connection, _reading);
        }
    }

    /// <summary>
    /// Stops reading the connection's messages (the wrapper calls it when the view is hidden or closed). While popups of the
    /// view are open the reading goes on (#1270): the first popup takes it over and passes the messages on to the others, and
    /// to this view as long as its page is open.
    /// </summary>
    public void StopReading()
    {
        if (_followingUserAgentMasks)
        {
            _followingUserAgentMasks = false;
            _userAgentMasks.Changed -= OnUserAgentMasksChanged;
        }

        if (_reading is not { } reader)
        {
            return;
        }
        _reading = null;
        if (_popups.Count == 0)
        {
            reader.Stop.Cancel();
            return;
        }

        var heir = _popups[0];
        _popups.RemoveAt(0);
        heir._openerCore = null;
        foreach (var popup in _popups)
        {
            popup._openerCore = heir;
            heir._popups.Add(popup);
        }

        _popups.Clear();
        if (!_pageClosed)
        {
            _openerCore = heir;
            heir._popups.Add(this);
        }

        reader.Root = heir;
        heir._reading = reader;
    }

    /// <summary>
    /// Shows the engine's mask warning page for the current document, in place (#1275): the person confirms there that the
    /// site gets the Firefox identity ("Continue as Firefox" raises <see cref="UserAgentMaskRequested"/>) or cancels.
    /// </summary>
    public void ShowUserAgentMaskWarning() => Send(new Host.ShowUserAgentMaskWarning(_page));

    /// <summary>Removes the site from <see cref="UserAgentMasks"/> and reloads the page with the own identity (#1275).</summary>
    public void EndUserAgentMask(string site)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(site);
        _userAgentMasks.Remove(site);
        // The page gets the list before the reload, whatever thread the list's change notification reached the view on.
        SendUserAgentMasks();
        Reload();
    }

    /// <summary>
    /// The size of the view's page area in view units and the window's device pixels per view unit. The first size creates
    /// the page and starts a navigation that waited for it, later ones resize it.
    /// </summary>
    public void SetViewport(double width, double height, double scale)
    {
        _view = (width, height, scale);
        ReportViewport();
        UpdateScrollRange();
        OnStateChanged();
    }

    /// <summary>Navigates to an absolute URL, as it is; a new history entry. Before the page exists it waits for it.</summary>
    public void Navigate(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        RememberHistory();
        var before = _history.Save();
        _history.Push(url);
        OnHistoryChanged();
        SendNavigate(url, before: before);
    }

    /// <summary>
    /// Shows <paramref name="html"/> without a URL to load it from (#1458), a new history entry. The document's URL (and
    /// <see cref="Source"/>) is about:blank and its origin opaque; relative URLs resolve against <paramref name="baseUrl"/>, without
    /// one against about:blank. The history entry is about:blank and keeps the HTML: going back or forward to it, and Reload,
    /// show the same HTML again. Every call is a new entry. Before the page exists it waits for it.
    /// </summary>
    public void LoadHtml(string html, string? baseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        RememberHistory();
        var before = _history.Save();
        _history.PushHtml(html, baseUrl);
        OnHistoryChanged();
        SendNavigate("about:blank", before: before, html: new HistoryHtml(html, baseUrl));
    }

    /// <summary>
    /// Answers the page's cid: URLs (#1458; an embedded part of a mail, RFC 2392): called on the view's context with the URL
    /// (e.g. "cid:part1@mail"), it returns the part's MIME type and bytes, or null when there is none (the image stays empty).
    /// Without it every cid: URL has none. cid: never goes to the network.
    /// </summary>
    public Func<string, Task<WebViewInlineResource?>>? InlineResourceResolver { get; set; }

    public void GoBack() => Go(-1);

    public void GoForward() => Go(1);

    /// <summary>Navigates to the current URL again; after a crash this starts a new renderer for the page.</summary>
    public void Reload()
    {
        if (!IsPageCreated || (_history.Current is null && !IsCrashed))
        {
            return;
        }

        var crashed = IsCrashed;
        HideCrashPage();
        _currentNavigation = new NavigationId(++_nextNavigation);
        _navigationStarted = false;
        _historyOfNavigation = null;
        // A crashed page that never navigated comes back empty: no navigation follows, so it does not load.
        SetLoading(_history.Current is not null);
        Send(new Reload(_page, _currentNavigation));
        if (crashed)
        {
            // The reload starts a new renderer whose page knows no history yet.
            SendHistoryLength();
        }
    }

    /// <summary>Cancels the running navigation and outstanding loads.</summary>
    public void Stop()
    {
        if (!IsPageCreated)
        {
            return;
        }

        Send(new Stop(_page));
        SetLoading(false);
    }

    /// <summary>
    /// Clears the engine's HTTP cache (#1431), which all pages of the engine share: all of it when <paramref name="url"/> is
    /// null, otherwise the responses of that URL's site and those stored for its pages, over http and https alike. Needs a created page.
    /// </summary>
    public void ClearHttpCache(string? url = null)
    {
        if (IsPageCreated)
        {
            Send(new Host.ClearHttpCache(_page, url));
        }
    }

    /// <summary>
    /// Asks the page whether it may be closed (#1271): its beforeunload may ask the person (<see cref="JavaScriptDialogRequested"/>).
    /// True: close it (the wrapper disposes the view or the connection); false: the person chose to stay. A page that does
    /// not exist yet, or crashed, may always be closed.
    /// </summary>
    public Task<bool> RequestCloseAsync()
    {
        if (!IsPageCreated || IsCrashed || _connection is null)
        {
            return Task.FromResult(true);
        }

        if (_closeRequest is { } running)
        {
            return running.Task;
        }

        var request = _closeRequest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Send(new RequestClose(_page));
        return request.Task;
    }

    /// <summary>
    /// Prints the page to a PDF written to <paramref name="output"/> (#1301): the page gets beforeprint, is laid out for print
    /// (@media print, @page), split into pages and written with selectable text and clickable links; then afterprint. Returns
    /// the number of pages written. Fails with <see cref="InvalidOperationException"/> when the page cannot be printed (no page
    /// yet, crashed, invalid page ranges).
    /// </summary>
    public Task<int> PrintToPdfAsync(Stream output, PdfPrintOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        return PageCountOf(StartPrint(output, null, options ?? new PdfPrintOptions(), 0, null));
    }

    /// <summary>
    /// Renders the print preview (#1456): the pages of <paramref name="pages"/> (1-based page numbers of the document, e.g.
    /// "2-4"; empty: all) among those <see cref="PdfPrintOptions.PageRanges"/> selects, as pixels at <paramref name="scale"/>
    /// device pixels per CSS px (96 DPI: 1), painted by the same layout, pagination and painting as
    /// <see cref="PrintToPdfAsync"/> and <see cref="PrintAsync"/>, so page N of the preview is page N of the printout. Returns
    /// the document's page count in this layout and the pages asked for that exist. The first call opens a preview session:
    /// the page gets beforeprint once, the next calls (other options, other pages) and printing during the session fire nothing
    /// again, and afterprint follows <see cref="EndPrintPreview"/>, as in Chrome's print preview. Every call lays the document
    /// out anew for its options. Fails with <see cref="InvalidOperationException"/> when the page cannot be printed (no page
    /// yet, crashed, invalid page ranges).
    /// </summary>
    public async Task<PrintPreview> RenderPrintPreviewAsync(PdfPrintOptions? options = null, double scale = 1, string pages = "")
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        ArgumentNullException.ThrowIfNull(pages);
        var rendered = new List<PrintPreviewPage>();
        var finished = await StartPrint(null, band =>
        {
            if (band.Top == 0)
            {
                rendered.Add(new PrintPreviewPage(band.PageNumber, band.PageWidth / PxPerMm, band.PageHeight / PxPerMm, band.Width,
                    band.Height, new byte[band.Width * band.Height * 4]));
            }

            band.Pixels.CopyTo(rendered[^1].Pixels, band.Top * band.Width * 4);
        }, options ?? new PdfPrintOptions(), (float)scale, pages);
        return new PrintPreview(finished.TotalPages, rendered);
    }

    /// <summary>
    /// Ends the print preview session of <see cref="RenderPrintPreviewAsync"/> (#1456), e.g. when its dialog closes: the page
    /// gets afterprint. Does nothing without a session.
    /// </summary>
    public void EndPrintPreview()
    {
        if (IsPageCreated && !IsCrashed && _connection is not null)
        {
            Send(new Host.EndPrintPreview(_page));
        }
    }

    /// <summary>
    /// Prints the page through the operating system's print dialog (#1304): the dialog opens with the paper, orientation and
    /// pages of <paramref name="options"/> (the print preview's, #1484), the person picks the printer, copies, duplex, colour
    /// and may change paper, orientation and pages, and the page is printed with the same print layout and pagination as
    /// <see cref="PrintToPdfAsync"/> on the paper and orientation chosen there, with the margins, scale, backgrounds and
    /// headers and footers of <paramref name="options"/>. On Windows the dialog is PrintDlgEx and the
    /// pages go to the printer through GDI at its resolution; on Linux it is xdg-desktop-portal's Print portal, which gets the
    /// PDF. Call it on the UI thread; <see cref="SystemPrintOptions.OwnerWindow"/> owns the dialog (the wrappers fill it in).
    /// Returns <see cref="SystemPrintResult.NotAvailable"/> without a dialog (no portal, no printer, another system), so the
    /// host can offer printing to PDF instead. Fails with <see cref="InvalidOperationException"/> when the page cannot be
    /// printed (no page yet, crashed, invalid page ranges) or the printer fails.
    /// </summary>
    public Task<SystemPrintResult> PrintAsync(SystemPrintOptions? options = null)
    {
        options ??= new SystemPrintOptions();
        if (!IsPageCreated || IsCrashed || _connection is null)
        {
            return Task.FromException<SystemPrintResult>(new InvalidOperationException("The page cannot be printed: it does not exist or crashed."));
        }

        if (OperatingSystem.IsWindows())
        {
            return Printing.WindowsPrinter.PrintAsync(this, options);
        }

        return OperatingSystem.IsLinux()
            ? Printing.PortalPrinter.PrintAsync(this, options, Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS"))
            : Task.FromResult(SystemPrintResult.NotAvailable);
    }

    /// <summary>
    /// Whether <see cref="PrintAsync"/> has a system print dialog here (#1485), without opening it: a default printer on
    /// Windows, xdg-desktop-portal's Print interface on the session bus on Linux, none on other systems. The print preview
    /// greys out "Drucker" without one.
    /// </summary>
    public Task<bool> IsSystemPrintAvailableAsync()
    {
        if (OperatingSystem.IsWindows())
        {
            return Task.FromResult(Printing.WindowsPrinter.HasDefaultPrinter());
        }

        return OperatingSystem.IsLinux()
            ? Printing.PortalPrinter.IsAvailableAsync(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS"))
            : Task.FromResult(false);
    }

    /// <summary>
    /// Prints the page as <see cref="PrintToPdfAsync"/> does, but hands each page to <paramref name="bands"/> as pixels at
    /// <paramref name="rasterScale"/> device pixels per CSS px, band by band on the core's context (#1304, GDI printing).
    /// </summary>
    internal Task<int> PrintToRasterAsync(PdfPrintOptions options, float rasterScale, Action<PrintBand> bands) =>
        PageCountOf(StartPrint(null, bands, options, rasterScale, null));

    private static async Task<int> PageCountOf(Task<PrintFinished> print) => (await print.ConfigureAwait(false)).PageCount;

    private const double PxPerMm = 96 / 25.4;

    private Task<PrintFinished> StartPrint(Stream? output, Action<PrintBand>? bands, PdfPrintOptions options, float rasterScale, string? previewPages)
    {
        if (!IsPageCreated || IsCrashed || _connection is null)
        {
            return Task.FromException<PrintFinished>(new InvalidOperationException("The page cannot be printed: it does not exist or crashed."));
        }

        var done = new TaskCompletionSource<PrintFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = ++_lastPrintRequest;
        _prints[id] = (output, bands, done);
        var margins = options.Margins;
        Send(new PrintToPdf(_page, id, (float)(options.PaperSize.WidthMm * PxPerMm), (float)(options.PaperSize.HeightMm * PxPerMm),
            options.Orientation == PdfOrientation.Landscape, (float?)(margins?.TopMm * PxPerMm), (float?)(margins?.RightMm * PxPerMm),
            (float?)(margins?.BottomMm * PxPerMm), (float?)(margins?.LeftMm * PxPerMm), (float)options.Scale, options.PrintBackground,
            options.PageRanges)
        {
            RasterScale = rasterScale,
            PreviewPages = previewPages,
            HeadersAndFooters = options.HeadersAndFooters,
            HeaderDate = options.HeadersAndFooters ? Clock.GetLocalNow().ToString("d", CultureInfo.CurrentCulture) : null,
        });
        return done.Task;
    }

    /// <summary>
    /// Saves <paramref name="url"/> (e.g. "Save image as" of the context menu, #1296): the engine fetches it for the page and
    /// offers it as a download, which raises <see cref="DownloadRequested"/> as every other download.
    /// </summary>
    public void DownloadUrl(string url) => Send(new Host.DownloadUrl(_page, url));

    /// <summary>
    /// Fills a login into the form <paramref name="formId"/> of <see cref="LoginFormsFound"/> (#1392) as if the person typed it.
    /// The engine refuses when the frame's origin is no longer <paramref name="frameOrigin"/> or the fields are gone.
    /// </summary>
    public void FillLogin(string formId, string frameOrigin, string? username, string password) =>
        Send(new Host.FillLogin(_page, formId, frameOrigin, username, password));

    /// <summary>Scrolls the page to a vertical offset in CSS px (the person moved the scrollbar).</summary>
    public void ScrollTo(double y) => Send(new ScrollTo(_page, 0, (float)y));

    /// <summary>A mouse or pen event of the view.</summary>
    public void SendPointer(WebViewPointerInput input) =>
        Send(new PointerInput(_page, input.Action, ToDevice(input.X), ToDevice(input.Y), input.Button, input.Buttons, input.Modifiers,
            input.TimestampMs) { Sequence = ++_inputSequence });

    /// <summary>
    /// A drag from the operating system over the view (#1424): <paramref name="paths"/> are the dragged files' local paths
    /// (folders are left out), X and Y the point in the view (as <see cref="SendPointer"/>), <paramref name="allowed"/> the
    /// effects the source permits. The engine reads the files on Drop as it reads a file input's (nothing is read here, on
    /// the UI thread), so the page's drop gets them as File objects. Returns the effect of the last answer of the engine
    /// (<see cref="DropEffect"/>), which the wrapper gives back to the operating system; the answer to this call comes later.
    /// </summary>
    public DragEffects DragFromSystem(ExternalDragAction action, double x, double y, IReadOnlyList<string> paths, DragEffects allowed,
        string? text = null, Modifiers modifiers = Modifiers.None)
    {
        ChosenFile[] files = [.. paths.Where(path => Path.IsPathFullyQualified(path) && !Directory.Exists(path)).Select(path => new ChosenFile(path))];
        if (action is ExternalDragAction.Leave or ExternalDragAction.Enter)
        {
            DropEffect = DragEffects.None;
        }

        Send(new ExternalDrag(_page, action, ToDevice(x), ToDevice(y), allowed, modifiers, text ?? string.Empty, files.Length > 0 ? files : null));
        return action == ExternalDragAction.Leave ? DragEffects.None : DropEffect;
    }

    /// <summary>The effect a drop from the operating system would have now (#1424), as the engine answered last.</summary>
    public DragEffects DropEffect { get; private set; }

    /// <summary>A wheel or touchpad scroll of the view.</summary>
    public void SendWheel(WebViewWheelInput input) =>
        Send(new WheelInput(_page, ToDevice(input.X), ToDevice(input.Y), (float)input.DeltaX, (float)input.DeltaY, input.Mode,
            input.Modifiers, input.TimestampMs, input.Smooth) { Sequence = ++_inputSequence });

    /// <summary>A key of the view; Ctrl+V also raises <see cref="PasteRequested"/>.</summary>
    public void SendKey(WebViewKeyInput input)
    {
        Send(new KeyInput(_page, input.Action, input.Key, input.Code, input.Modifiers, input.Repeat, input.TimestampMs) { Sequence = ++_inputSequence });
        if (input is { Action: KeyAction.Down, Key: "v" } && input.Modifiers.HasFlag(Modifiers.Control))
        {
            PasteRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Committed text (typing, or text an IME commits without a composition shown) for the page's focused text field; an IME
    /// composition goes through <see cref="UpdateComposition"/> and <see cref="CommitComposition"/>.
    /// </summary>
    public void SendText(string text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            Send(new TextInput(_page, text) { Sequence = ++_inputSequence });
        }
    }

    /// <summary>
    /// The IME's composition in progress (#1384): <paramref name="text"/> as the IME shows it now, with its caret or selection
    /// from <paramref name="selectionStart"/> to <paramref name="selectionEnd"/> inside it. The page shows it underlined in the
    /// focused text field and fires compositionstart (on the first update), compositionupdate and input.
    /// </summary>
    public void UpdateComposition(string text, int selectionStart, int selectionEnd) =>
        Send(new CompositionUpdate(_page, text ?? string.Empty, selectionStart, selectionEnd));

    /// <summary>The IME committed <paramref name="text"/>: it replaces the composition, which ends (compositionend).</summary>
    public void CommitComposition(string text) => Send(new CompositionCommit(_page, text ?? string.Empty));

    /// <summary>The IME canceled the composition (Esc): the field gets back its text from before it.</summary>
    public void CancelComposition() => Send(new CompositionCancel(_page));

    /// <summary>The text of the window's clipboard after <see cref="PasteRequested"/>: the engine inserts it into the focused field.</summary>
    public void Paste(string text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            Send(new PasteText(_page, text));
        }
    }

    /// <summary>
    /// The window's clipboard after <see cref="PasteRequested"/> (#1423): its text, HTML (the fragment only) and files. The page's
    /// paste event gets all of them; a text field takes the text, an editing host the sanitized HTML.
    /// </summary>
    public void Paste(WebViewClipboardContent content)
    {
        if (content.Text.Length > 0 || content.Html.Length > 0 || content.Files.Count > 0)
        {
            Send(new PasteText(_page, content.Text, content.Html, content.Files.Count > 0 ? [.. content.Files] : null));
        }
    }

    // The answer to a cid: request: the resolver's bytes, or none without a resolver or when it fails.
    private async Task AnswerInlineResourceAsync(long request, string url)
    {
        WebViewInlineResource? resource = null;
        // The resolver hears only cid: URLs, whatever a renderer sends.
        if (InlineResourceResolver is { } resolver && url.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                resource = await resolver(url);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A resolver that fails has no part: the image stays empty.
            }
        }

        Send(new InlineResourceAnswered(_page, request, resource?.MimeType, resource?.Data));
    }

    // The answer to a clipboard read: the clipboard's content when the person allowed it and the wrapper can read it.
    private async Task AnswerClipboardReadAsync(long request, bool allowed)
    {
        if (!allowed || ClipboardReader is not { } reader)
        {
            Send(new ClipboardReadAnswered(_page, request, Allowed: false));
            return;
        }

        try
        {
            var content = await reader();
            Send(new ClipboardReadAnswered(_page, request, Allowed: true, content.Text, content.Html,
                content.Files.Count > 0 ? [.. content.Files] : null));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // An unreadable clipboard refuses the page, as a person who said no.
            Send(new ClipboardReadAnswered(_page, request, Allowed: false));
        }
    }

    // A permission request or query (#1504): a query and a request the store decides for every kind are answered at once,
    // the rest asks the person through PermissionRequested. A request without kinds, with a kind outside the enum or with an
    // origin that is no http(s) tuple origin (an opaque "null" would be one key for every sandboxed document) is refused
    // without asking or storing.
    private void AnswerPermission(PermissionRequested request)
    {
        var id = request.RequestId;
        var origin = request.Origin;
        PermissionKind[] kinds = [.. (request.Kinds ?? []).Distinct()];
        if (kinds.Length == 0 || kinds.Any(kind => PermissionNames.Of(kind) is null) || !IsPermissionOrigin(origin))
        {
            Send(new PermissionAnswered(_page, id, Allowed: false, [.. kinds.Select(_ => PermissionState.Denied)]));
            return;
        }

        var store = PermissionStore;
        PermissionState[] states = [.. kinds.Select(kind => store?.Get(origin, kind) ?? PermissionState.Prompt)];
        if (request.Query || states.Contains(PermissionState.Denied) || states.All(state => state == PermissionState.Granted))
        {
            // A query, a stored denial of any kind or a stored grant of every kind: the stored states, without asking.
            Send(new PermissionAnswered(_page, id, states.All(state => state == PermissionState.Granted), states));
            return;
        }

        var devices = (request.Devices ?? []).Where(d => kinds.Contains(d.Kind)).ToArray();
        WebViewPermissionEventArgs? args = null;
        args = new WebViewPermissionEventArgs(origin, kinds, (allow, remember) =>
        {
            var decided = states;
            if (remember && store is not null)
            {
                var state = allow ? PermissionState.Granted : PermissionState.Denied;
                decided = [.. kinds.Select(_ => state)];
                try
                {
                    foreach (var kind in kinds)
                    {
                        store.Set(origin, kind, state);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Not stored (a full disk, no write access): the page still gets the person's answer, this time only.
                    decided = states;
                }
            }

            // The chosen devices (#1506): only ids the engine offered, one per kind.
            CaptureDeviceChoice[]? chosen = allow && devices.Length > 0
                ? [.. devices.Where(d => args!.ChosenDevices.Contains(d.Id)).GroupBy(d => d.Kind).Select(g => g.First())]
                : null;
            Send(new PermissionAnswered(_page, id, allow, decided, chosen is { Length: > 0 } ? chosen : null));
        }, devices);
        PermissionRequested?.Invoke(this, args);
        args.CompleteUnlessDeferred();
    }

    private static bool IsPermissionOrigin(string? origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0
        && uri.GetLeftPart(UriPartial.Authority).Equals(origin, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Searches the page's visible text for <paramref name="text"/> (#1297): every match is highlighted, the active one in its
    /// own colour and scrolled into view; <see cref="FindResultChanged"/> reports the count. Case-insensitive unless
    /// <see cref="FindOptions.MatchCase"/>; the same text again stays on the active match. An empty text ends the search.
    /// </summary>
    public void Find(string text, FindOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        options ??= new FindOptions();
        _findText = text;
        _findMatchCase = options.MatchCase;
        Send(new Host.Find(_page, text, options.Forward, options.MatchCase, FindNext: false));
    }

    /// <summary>
    /// A control of the Picture-in-Picture window (#1508): play, pause, back to the tab or close (the window's close button,
    /// which pauses the video); the last two leave Picture-in-Picture.
    /// </summary>
    public void ControlPictureInPicture(PictureInPictureAction action) => Send(new PictureInPictureControl(_page, action));

    /// <summary>The person resized the Picture-in-Picture window to this size in view units (#1508).</summary>
    public void ResizePictureInPicture(int width, int height) => Send(new PictureInPictureResized(_page, width, height));

    /// <summary>Moves to the next match of the last <see cref="Find"/> (or the previous one), wrapping around at the ends.</summary>
    public void FindNext(bool forward = true)
    {
        if (_findText is { Length: > 0 } text)
        {
            Send(new Host.Find(_page, text, forward, _findMatchCase, FindNext: true));
        }
    }

    /// <summary>Ends the search and its highlights; with <paramref name="keepSelection"/> the active match becomes the selection.</summary>
    public void StopFind(bool keepSelection = false)
    {
        _findText = null;
        Send(new Host.StopFind(_page, keepSelection));
    }

    /// <summary>
    /// A screen reader reached the view: the core asks the engine for the accessibility tree and its updates and keeps
    /// <see cref="Accessibility"/> filled from now on.
    /// </summary>
    public void EnableAccessibility()
    {
        _accessibilityEnabled = true;
        if (IsPageCreated)
        {
            RequestAccessibilityTree();
        }
    }

    /// <summary>A screen reader acts on a node (focus, click, scroll into view).</summary>
    public void PerformAccessibilityAction(int node, AccessibilityAction action) =>
        Send(new Host.PerformAccessibilityAction(_page, node, action));

    /// <summary>A node's bounds (document CSS px) in the view's coordinates: scrolled and zoomed.</summary>
    public WebViewRect NodeBounds(AccessibilityNode node)
    {
        var zoom = _zoomFactor;
        return new WebViewRect((node.X - ScrollX) * zoom, (node.Y - ScrollY) * zoom, Math.Max(0, node.Width * zoom),
            Math.Max(0, node.Height * zoom));
    }

    /// <summary>
    /// Closes the view's page in the engine (<see cref="ClosePage"/>; a popup's opener sees it closed). The host calls it when
    /// it closes the window of a popup, for example after <see cref="WindowCloseRequested"/>.
    /// </summary>
    public void ClosePage()
    {
        if (IsPageCreated && !_pageClosed)
        {
            Send(new Host.ClosePage(_page));
        }

        // Its screen shares (#1515) end with the page: no DisplayCaptureEnded comes for them any more.
        EndScreenKeepAlives();
        // The view stays without a page: no new page, no reading. Its own popups stay reachable: the reading goes to the first
        // of them (StopReading), or their messages come through this view's opener from now on.
        _pageClosed = true;
        StopReading();
        if (_openerCore is { } opener)
        {
            opener._popups.Remove(this);
            foreach (var popup in _popups)
            {
                popup._openerCore = opener;
                opener._popups.Add(popup);
            }

            _popups.Clear();
        }

        _openerCore = null;
    }

    /// <summary>Handles one message of the engine (the read loop calls it on the core's synchronisation context).</summary>
    /// <summary>
    /// Handles an engine message of this core's page or of one of its popups; <paramref name="arrived"/> is when the message
    /// reached the host (Stopwatch ticks, 0: now), the start of the host part of a frame's input latency (#1460).
    /// </summary>
    internal async Task HandleAsync(EngineMessage message, long arrived = 0)
    {
        if (message.Page != _page)
        {
            // A popup's page (#1270): its core reads nothing itself.
            foreach (var popup in _popups.ToArray())
            {
                await popup.HandleAsync(message, arrived);
            }

            return;
        }

        EngineMessageReceived?.Invoke(this, message);
        switch (message)
        {
            case Host.NavigationStarted started when started.Navigation == _currentNavigation:
                _certificateFailure = null;
                _navigationStarted = true;
                SetLoading(true);
                NavigationStarted?.Invoke(this, new WebViewNavigationEventArgs(started.Url));
                break;

            case Host.NavigationCommitted committed when committed.Navigation == _currentNavigation:
                _history.ReplaceCurrent(committed.Url);
                SetCertificateErrorAllowed(committed.CertificateErrorAllowed);
                SetSource(committed.Url);
                SetFavicon(null);
                NavigationCommitted?.Invoke(this, new WebViewNavigationEventArgs(committed.Url));
                break;

            case Host.NavigationFailed { Error: NavigationError.Download } download when download.Navigation == _currentNavigation:
                // The URL was a file (#1272): the page keeps its document, the history and the address go back to it.
                if (_beforeNavigation is { } before && before.Navigation == download.Navigation)
                {
                    _history.Restore(before.History);
                    OnHistoryChanged();
                    if (before.Source is { } previous)
                    {
                        SetSource(previous);
                    }
                }

                _beforeNavigation = null;
                SetLoading(false);
                break;

            case DownloadStarted started:
                OnDownloadStarted(started);
                break;

            case Host.PrintRequested:
                PrintRequested?.Invoke(this, EventArgs.Empty);
                break;

            case PrintData data when _prints.TryGetValue(data.RequestId, out var printing) && printing.Output is { } output:
                try
                {
                    await output.WriteAsync(data.Chunk);
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException or NotSupportedException)
                {
                    _prints.Remove(data.RequestId);
                    printing.Done.TrySetException(exception);
                }

                break;

            case PrintBand band when _prints.TryGetValue(band.RequestId, out var rastering) && rastering.Bands is { } bands:
                try
                {
                    bands(band);
                }
                catch (Exception exception)
                {
                    // The printer failed (e.g. GDI refused a page): the rest of the bands of this print are dropped.
                    _prints.Remove(band.RequestId);
                    rastering.Done.TrySetException(exception);
                }

                break;

            case PrintFinished finished when _prints.Remove(finished.RequestId, out var printed):
                if (finished.Error is { } error)
                {
                    printed.Done.TrySetException(new InvalidOperationException(error));
                }
                else
                {
                    printed.Done.TrySetResult(finished);
                }

                break;

            case DownloadData data when _downloads.TryGetValue(data.Download, out var receiving):
                await receiving.WriteAsync(data.Chunk);
                DownloadProgressChanged?.Invoke(this, new WebViewDownloadEventArgs(receiving));
                break;

            case DownloadFinished finished when _downloads.Remove(finished.Download, out var ended):
                ended.End(finished.Failed ? WebViewDownloadState.Failed : WebViewDownloadState.Completed, finished.Reason);
                DownloadCompleted?.Invoke(this, new WebViewDownloadEventArgs(ended));
                break;

            case Host.NavigationFailed failed when failed.Navigation == _currentNavigation:
                // The engine shows its error page; Complete for it ends the loading state.
                if (failed.Error == NavigationError.Cancelled)
                {
                    SetLoading(false);
                    if (!_navigationStarted)
                    {
                        // Cancelled before it started: the page kept its document (beforeunload), so the history and the
                        // address go back to it.
                        KeepDocument();
                    }
                }

                if (failed.Error != NavigationError.Cancelled)
                {
                    // An engine page (error or warning page) replaced the document.
                    SetCertificateErrorAllowed(false);
                }

                if (failed.Error == NavigationError.Certificate)
                {
                    _certificateFailure = (failed.Navigation, failed.Url);
                }

                NavigationFailed?.Invoke(this, new WebViewNavigationFailedEventArgs(failed.Url, failed.Error, failed.Message));
                break;

            case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == _currentNavigation:
                SetLoading(false);
                break;

            case Host.FaviconChanged favicon:
                SetFavicon(new WebViewFavicon(favicon.Url, favicon.Png));
                break;

            case Host.TitleChanged title:
                Title = title.Title;
                OnStateChanged();
                TitleChanged?.Invoke(this, new WebViewTitleChangedEventArgs(title.Title));
                break;

            case FrameReady frame:
                FrameArrived(frame, arrived == 0 ? Stopwatch.GetTimestamp() : arrived);
                await ShowFrameAsync(frame);
                break;

            case Host.PictureInPictureChanged picture:
                IsPictureInPicture = picture.Active;
                PictureInPictureWidth = picture.Width;
                PictureInPictureHeight = picture.Height;
                PictureInPicturePaused = picture.Paused;
                PictureInPictureFrame = picture.Active ? PictureInPictureFrame : null;
                PictureInPictureChanged?.Invoke(this, EventArgs.Empty);
                break;

            case Host.PictureInPictureFrame picture:
                await ShowPictureInPictureFrameAsync(picture);
                break;

            case DropEffectChanged drop:
                DropEffect = drop.Effect;
                break;

            case Host.CursorChanged cursor:
                Cursor = cursor.Cursor;
                CursorChanged?.Invoke(this, EventArgs.Empty);
                break;

            case Host.ContextMenuRequested menu:
                ContextMenuRequested?.Invoke(this, new WebViewContextMenuRequestedEventArgs(menu.X / _view.Scale, menu.Y / _view.Scale,
                    menu.LinkUrl, menu.LinkText, menu.MediaUrl, menu.MediaKind, menu.SelectionText, menu.IsEditable, menu.PageUrl,
                    menu.FrameUrl, menu.NodeId));
                break;

            case Host.LoginFormsFound forms:
                LoginFormsFound?.Invoke(this, new WebViewLoginFormsFoundEventArgs(forms.FrameId, forms.FrameOrigin, forms.IsSecure,
                    [.. forms.Forms.Select(f => f with
                    {
                        Username = f.Username is { } user ? ToView(user) : null, Passwords = [.. f.Passwords.Select(ToView)],
                    })]));
                break;

            case Host.LoginFieldFocused focused:
                LoginFieldFocused?.Invoke(this, new WebViewLoginFieldFocusedEventArgs(focused.FormId, focused.FrameOrigin, ToView(focused.Field)));
                break;

            case Host.LoginSubmitted login:
                LoginSubmitted?.Invoke(this, new WebViewLoginSubmittedEventArgs(login));
                break;

            case FindResult found:
                FindResultChanged?.Invoke(this, new WebViewFindResultEventArgs(found.Matches, found.ActiveMatchOrdinal, found.Final));
                break;

            case CopyToClipboard copy:
                CopyRequested?.Invoke(this, new WebViewClipboardEventArgs(copy.Text, copy.Html));
                break;

            case InlineResourceRequested inline:
                _ = AnswerInlineResourceAsync(inline.RequestId, inline.Url);
                break;

            case MediaCaptureStateChanged capture:
                var any = capture.Camera || capture.Microphone || capture.Screen;
                if ((IsCameraActive, IsMicrophoneActive, IsScreenShared, IsScreenAudioShared, MediaCaptureOrigin) != (capture.Camera,
                    capture.Microphone, capture.Screen, capture.ScreenAudio, any ? capture.Origin : null))
                {
                    (IsCameraActive, IsMicrophoneActive, IsScreenShared, IsScreenAudioShared) = (capture.Camera, capture.Microphone, capture.Screen,
                        capture.ScreenAudio);
                    MediaCaptureOrigin = any ? capture.Origin : null;
                    MediaCaptureChanged?.Invoke(this, EventArgs.Empty);
                }

                break;
            case DisplayCaptureRequested display:
                AnswerDisplayCapture(display);
                break;
            case DisplayCaptureEnded ended:
                if (_screenKeepAlives.Remove(ended.RequestId, out var keptOpen))
                {
                    _ = keptOpen.DisposeAsync().AsTask();
                }

                break;
            case PermissionRequested permission:
                AnswerPermission(permission);
                break;

            case Host.FullscreenRequested { Fullscreen: true }:
                var enter = new WebViewFullscreenEventArgs(true);
                FullscreenRequested?.Invoke(this, enter);
                IsFullscreen = !enter.Cancel;
                Send(new FullscreenAnswered(_page, IsFullscreen));
                OnStateChanged();
                break;

            case Host.FullscreenRequested:
                if (IsFullscreen)
                {
                    IsFullscreen = false;
                    FullscreenRequested?.Invoke(this, new WebViewFullscreenEventArgs(false));
                    OnStateChanged();
                }

                break;

            case ClipboardReadRequested read:
                var readRequest = read.RequestId;
                var readArgs = new WebViewClipboardReadEventArgs(read.Origin, allowed => _ = AnswerClipboardReadAsync(readRequest, allowed));
                ClipboardReadRequested?.Invoke(this, readArgs);
                readArgs.CompleteUnlessDeferred();
                break;

            case Host.TextInputCaret caret:
                TextInputCaret = caret.Editable
                    ? new WebViewRect(caret.X / _view.Scale, caret.Y / _view.Scale, caret.Width / _view.Scale, caret.Height / _view.Scale)
                    : null;
                TextInputCaretChanged?.Invoke(this, EventArgs.Empty);
                break;

            // Pasting goes the other way: the wrapper answers PasteRequested with Paste, which sends PasteText.

            case ScrollPositionChanged scroll:
                ScrollX = scroll.X;
                ScrollY = scroll.Y;
                Scrollbar.Value = scroll.Y;
                ScrollChanged?.Invoke(this, EventArgs.Empty);
                break;

            case DocumentSizeChanged size:
                DocumentWidth = size.Width;
                _documentHeight = size.Height;
                UpdateScrollRange();
                OnStateChanged();
                break;

            case Host.LinkClicked or NavigationRequested or FormSubmitted when _mailMode:
                // Mail mode (#1457): the view never navigates; links, refreshes and forms are the host's.
                LinkClicked?.Invoke(this, message switch
                {
                    Host.LinkClicked clicked => new WebViewLinkClickedEventArgs(clicked.Url),
                    NavigationRequested requested => new WebViewLinkClickedEventArgs(requested.Url, WebViewLinkKind.Refresh),
                    _ => new WebViewLinkClickedEventArgs(((FormSubmitted)message).Url, WebViewLinkKind.Form),
                });
                break;

            case Host.RemoteContentBlocked blocked:
                RemoteContentBlocked?.Invoke(this, new WebViewRemoteContentBlockedEventArgs(blocked.Count, [.. blocked.Origins.Select(origin => origin.Origin)]));
                break;

            case Host.LinkClicked link:
                var args = new WebViewLinkClickedEventArgs(link.Url);
                LinkClicked?.Invoke(this, args);
                if (!args.Handled)
                {
                    // Already an absolute URL (resolved by the engine).
                    Navigate(link.Url);
                }

                break;

            case Host.FilePickerRequested picker:
                var page = _page;
                var pickerArgs = new WebViewFilePickerRequestedEventArgs([.. picker.Accept.Select(a => a.Value)], picker.Multiple,
                    picker.Directory, files => Send(new FilesChosen(page, picker.RequestId, files)));
                if (FilePickerRequested is { } pickerHandler)
                {
                    pickerHandler(this, pickerArgs);
                }
                else
                {
                    pickerArgs.Cancel();
                }

                break;

            case Host.UnsafeUrlContinueRequested proceed:
                var proceedArgs = new WebViewUnsafeUrlContinueRequestedEventArgs(proceed.Url, proceed.Threat);
                UnsafeUrlContinueRequested?.Invoke(this, proceedArgs);
                if (!proceedArgs.Handled)
                {
                    // The warning page already holds the URL's history entry: the engine loads the document in its place.
                    Send(new ContinueToUnsafeUrl(_page, proceed.Url));
                }

                break;

            case Host.CertificateErrorContinueRequested certificate
                when _certificateFailure is { } failure && failure.Navigation == _currentNavigation && failure.Url == certificate.Url:
                // Only while the current navigation ended on the certificate warning page for this URL: the request comes from
                // the renderer, which must not get certificates accepted on its own.
                var certificateArgs = new WebViewCertificateErrorContinueRequestedEventArgs(certificate.Url, certificate.Host, certificate.Reason,
                    certificate.Issuer, certificate.Subject, DateTimeOffset.FromUnixTimeMilliseconds(certificate.NotBefore),
                    DateTimeOffset.FromUnixTimeMilliseconds(certificate.NotAfter), certificate.Sha256Fingerprint);
                CertificateErrorContinueRequested?.Invoke(this, certificateArgs);
                if (!certificateArgs.Cancel)
                {
                    // The warning page already holds the URL's history entry: the engine loads the document in its place.
                    Send(new ContinueWithCertificateError(_page, certificate.Url, certificate.Host, certificate.Sha256Fingerprint));
                }

                break;

            case Host.UserAgentMaskRequested requested:
                var maskArgs = new WebViewUserAgentMaskRequestedEventArgs(requested.Site, requested.OwnUserAgent, requested.MaskUserAgent);
                UserAgentMaskRequested?.Invoke(this, maskArgs);
                if (!maskArgs.Cancel)
                {
                    // The page shows the warning page for the site: with the site on the list it loads the URL masked. The
                    // list goes to the page even when the site was on it already, or the warning page would stay.
                    _userAgentMasks.Add(requested.Site);
                    SendUserAgentMasks(always: true);
                }

                break;

            case Host.UserAgentMaskActive active:
                _maskUserAgent = active.MaskUserAgent;
                SetMasked(active.Site);
                UserAgentMaskActive?.Invoke(this, new WebViewUserAgentMaskEventArgs(active.Site, active.MaskUserAgent));
                break;

            case Host.UserAgentMaskEnded ended:
                if (MaskedSite == ended.Site)
                {
                    SetMasked(null);
                }

                UserAgentMaskEnded?.Invoke(this, new WebViewUserAgentMaskEventArgs(ended.Site, _maskUserAgent));
                break;

            case UnsafeUrlBackRequested:
                // "Back to safety": the previous entry, or about:blank in place of the flagged one when there is none.
                if (CanGoBack)
                {
                    GoBack();
                }
                else
                {
                    _history.Replace("about:blank");
                    OnHistoryChanged();
                    SendNavigate("about:blank");
                }

                break;

            case NavigationRequested requested:
                RememberHistory();
                // A script set location: a new entry, or with Replace the current one replaced (location.replace, reload).
                var beforeRequested = _history.Save();
                // The host's HTML reloaded by its own script or refresh (location.reload, a refresh to its own URL) shows
                // that HTML again (#1458).
                var reloadedHtml = requested.Replace && _history.CurrentEntry is { Html: { } kept } current && current.Url == requested.Url
                    ? kept
                    : null;
                if (requested.Replace)
                {
                    _history.Replace(requested.Url, reloadedHtml);
                }
                else
                {
                    _history.Push(requested.Url);
                }

                OnHistoryChanged();
                SendNavigate(requested.Url, before: beforeRequested, html: reloadedHtml);
                break;

            case HistoryEntryChanged entry:
                // pushState, replaceState or a fragment navigation: the history and the address follow, nothing loads.
                _history.PushSameDocument(entry.Url, entry.State, entry.Replace);
                OnHistoryChanged();
                SetSource(entry.Url);
                break;

            case HistoryTraversalRequested traversal when traversal.Delta == 0:
                Reload();
                break;

            case HistoryTraversalRequested traversal:
                Go(traversal.Delta);
                break;

            case Host.NewWindowRequested request:
                var windowArgs = new WebViewNewWindowRequestedEventArgs(request.Url, request.Name, request.Features, request.NoOpener,
                    request.UserGesture);
                NewWindowRequested?.Invoke(this, windowArgs);
                if (windowArgs.NewWindow is not { } popup || popup == this || _connection is null)
                {
                    Send(new DeclineNewWindow(_page, request.RequestId));
                    break;
                }

                popup.OpenAsPopup(this, request);
                break;

            case Host.WindowCloseRequested:
                WindowCloseRequested?.Invoke(this, EventArgs.Empty);
                break;

            case FormSubmitted form:
                RememberHistory();
                // A submitted form: a new history entry, loaded with the form's method and body (the engine resends a POST on reload).
                var beforeForm = _history.Save();
                _history.Push(form.Url);
                OnHistoryChanged();
                SendNavigate(form.Url, form.Method, form.Body, form.ContentType, beforeForm);
                break;

            case AccessibilityTree tree when _accessibilityEnabled && tree.RequestId == _nextAccessibilityRequest:
                Accessibility.Apply(tree.Nodes, [], replace: true);
                break;

            case AccessibilityTreeChanged changed when _accessibilityEnabled:
                Accessibility.Apply(changed.Changed, changed.Removed, replace: false);
                break;

            case Host.JavaScriptDialogRequested dialog:
                var dialogRequest = dialog.RequestId;
                var dialogArgs = new WebViewJavaScriptDialogEventArgs(dialog.Kind, dialog.Message, dialog.DefaultText, dialog.Origin,
                    (accepted, text) => Send(new JavaScriptDialogClosed(_page, dialogRequest, accepted, text)));
                JavaScriptDialogRequested?.Invoke(this, dialogArgs);
                if (!dialogArgs.Handled)
                {
                    dialogArgs.AnswerDefault();
                }

                break;

            case WebAuthnRequested { Conditional: true } conditional:
                // Answered once the person chooses a passkey (#1427): ChoosePasskeyAsync.
                _conditionalWebAuthn[conditional.RequestId] = conditional;
                break;

            case WebAuthnRequested webAuthn:
                _ = AnswerWebAuthnAsync(webAuthn);
                break;

            case WebAuthnFieldFocused webAuthnField:
                _ = OfferPasskeysAsync(webAuthnField);
                break;

            case WebAuthnCancelled webAuthnCancelled:
                _conditionalWebAuthn.TryRemove(webAuthnCancelled.RequestId, out _);
                if (_webAuthnOperations.TryRemove(webAuthnCancelled.RequestId, out var webAuthnOperation))
                {
                    webAuthnOperation.Cancel();
                }

                break;

            case Host.AuthenticationRequested authentication:
                var authenticationRequest = authentication.RequestId;
                var authenticationArgs = new WebViewAuthenticationEventArgs(authentication.Url, authentication.Origin, authentication.Realm,
                    authentication.Scheme, authentication.IsSecure,
                    (cancelled, user, password) => Send(new AuthenticationAnswered(_page, authenticationRequest, cancelled, user, password)));
                AuthenticationRequested?.Invoke(this, authenticationArgs);
                authenticationArgs.CompleteUnlessDeferred();
                break;

            case CloseAllowed or CloseCancelled:
                var close = _closeRequest;
                _closeRequest = null;
                close?.TrySetResult(message is CloseAllowed);
                break;

            case ConsoleMessage line:
                ConsoleMessageReceived?.Invoke(this, new WebViewConsoleMessageEventArgs(line.Level, line.Text, line.Source, line.Line));
                break;

            case PageCrashed crashed:
                // A crashed page asks nothing any more: a waiting close may go on, a running print fails, and its video is no
                // longer in Picture-in-Picture (#1508), so the wrapper closes the window.
                CompleteCloseRequest();
                EndPictureInPicture();
                foreach (var (_, (_, _, done)) in _prints)
                {
                    done.TrySetException(new InvalidOperationException(crashed.Message));
                }

                _prints.Clear();
                // Its tracks died with it (#1506).
                EndScreenKeepAlives();
                if (IsCameraActive || IsMicrophoneActive || IsScreenShared)
                {
                    (IsCameraActive, IsMicrophoneActive, IsScreenShared, IsScreenAudioShared, MediaCaptureOrigin) = (false, false, false, false, null);
                    MediaCaptureChanged?.Invoke(this, EventArgs.Empty);
                }

                IsLoading = false;
                IsCrashed = true;
                CrashReason = crashed.Reason;
                CrashHeading = crashed.Reason switch
                {
                    PageCrashReason.Unresponsive => "This page is not responding",
                    PageCrashReason.OutOfMemory => "This page ran out of memory",
                    _ => "This page crashed",
                };
                CrashDetails = $"{crashed.Message} Other pages keep running. Reload starts the page again.";
                if (IsFullscreen)
                {
                    // A crashed page in fullscreen (#1507) has left it, as if it had told so.
                    IsFullscreen = false;
                    FullscreenRequested?.Invoke(this, new WebViewFullscreenEventArgs(false));
                }

                OnStateChanged();
                Crashed?.Invoke(this, new WebViewCrashedEventArgs(crashed.Reason, crashed.Message));
                break;

            case EngineFault fault:
                SetLoading(false);
                Error?.Invoke(this, new WebViewErrorEventArgs($"The engine reported an error: {fault.Message}", null));
                break;
        }
    }

    /// <summary>
    /// This core becomes the popup <paramref name="opener"/> asked for: a page of its own on the opener's connection, created
    /// with the opener and request id, navigated to the request's URL (with a form's method and body) as a new history entry.
    /// </summary>
    private void OpenAsPopup(WebViewCore opener, Host.NewWindowRequested request)
    {
        _connection = opener._connection;
        _page = new PageId(Interlocked.Increment(ref s_lastPopupPage));
        _openerCore = opener;
        _opener = (opener._page, request.RequestId);
        // A popup goes through the proxy its opener has now (#1481), unless the host already gave it one of its own.
        if (!_proxySet)
        {
            _proxy = opener._proxy;
        }

        _context ??= opener._context;
        opener._popups.Add(this);
        _history.Push(request.Url);
        OnHistoryChanged();
        SendNavigate(request.Url, request.Method, request.Body, request.ContentType);
    }

    /// <summary>
    /// Moves through the history: to an entry of the shown document with <see cref="PopState"/> (no load), to any other with a
    /// navigation. Nothing happens beyond the ends of the history.
    /// </summary>
    private void Go(int delta)
    {
        var before = _history.Save();
        if (_history.Go(delta) is not { } target)
        {
            return;
        }

        OnHistoryChanged();
        if (target.SameDocument && IsPageCreated && !IsCrashed)
        {
            SetSource(target.Entry.Url);
            Send(new PopState(_page, target.Entry.Url, target.Entry.State));
            return;
        }

        _historyBefore = before;
        SendNavigate(target.Entry.Url, html: target.Entry.Html);
    }

    /// <summary>Copies the frame out of the engine's buffer, lets the wrapper show it and acks it.</summary>
    private async Task ShowFrameAsync(FrameReady frame)
    {
        var connection = _connection!;
        try
        {
            var target = CopyRows(connection.Frames.GetPixels(frame.Buffer), frame.Buffer.Stride, frame.Width, frame.Height, Frame?.Pixels);
            LastFrame = frame;
            Frame = new WebViewFrame(frame.FrameId, frame.Width, frame.Height, frame.DeviceScale, target);
            FrameReceived?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            await connection.SendAsync(new FrameAck(_page, frame.FrameId));
        }

        // The first frame laid out at the new zoom: its document size is known (sent before the frame), so the scroll
        // position goes back to the same share of the document.
        if (_pendingScrollRatio is { } ratio && frame.DeviceScale == _reportedViewport.Scale)
        {
            _pendingScrollRatio = null;
            Send(new ScrollTo(_page, 0, (float)(ratio * _documentHeight)));
        }
    }

    // A frame's BGRA rows out of the engine's buffer into a tight array: reuse when it has the size, else a new one.
    private static byte[] CopyRows(ReadOnlySpan<byte> pixels, int stride, int width, int height, byte[]? reuse)
    {
        var rowBytes = width * 4;
        var target = reuse is { } last && last.Length == rowBytes * height ? last : new byte[rowBytes * height];
        for (var y = 0; y < height; y++)
        {
            pixels.Slice(y * stride, rowBytes).CopyTo(target.AsSpan(y * rowBytes, rowBytes));
        }

        return target;
    }

    // The page's video is no longer in Picture-in-Picture without the page saying so (its renderer crashed).
    private void EndPictureInPicture()
    {
        if (!IsPictureInPicture)
        {
            return;
        }

        IsPictureInPicture = false;
        PictureInPictureWidth = 0;
        PictureInPictureHeight = 0;
        PictureInPictureFrame = null;
        PictureInPictureChanged?.Invoke(this, EventArgs.Empty);
    }

    // The window's frame stream (#1508): copied out of the engine's buffer and acknowledged, as the page's frames.
    private async Task ShowPictureInPictureFrameAsync(Host.PictureInPictureFrame frame)
    {
        var connection = _connection!;
        try
        {
            var target = CopyRows(connection.Frames.GetPixels(frame.Buffer), frame.Buffer.Stride, frame.Width, frame.Height, null);
            PictureInPictureFrame = new WebViewFrame(frame.FrameId, frame.Width, frame.Height, 1, target);
            PictureInPictureFrameReceived?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            await connection.SendAsync(new PictureInPictureFrameAck(_page, frame.FrameId));
        }
    }

    /// <summary>The read loop of a connection and the core it hands every message to (it moves to a popup, see <see cref="StopReading"/>).</summary>
    private sealed class Reader(CancellationTokenSource stop, WebViewCore root)
    {
        public CancellationTokenSource Stop { get; } = stop;

        public WebViewCore Root { get; set; } = root;
    }

    private static async Task ReadAsync(IEngineConnection connection, Reader reader)
    {
        var cancellationToken = reader.Stop.Token;
        try
        {
            await foreach (var message in connection.ReadMessagesAsync(cancellationToken))
            {
                var root = reader.Root;
                // The message's arrival at the host, before the UI thread's queue: for a frame, the start of the host part of
                // the input latency (#1460).
                var arrived = Stopwatch.GetTimestamp();
                await root.OnContextAsync(async () =>
                {
                    try
                    {
                        await root.HandleAsync(message, arrived);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        root.RaiseError($"Handling {message.GetType().Name} failed: {exception.Message}", exception);
                    }
                });
            }

            // The connection ended: no answer to a waiting close can come any more.
            var ended = reader.Root;
            await ended.OnContextAsync(() =>
            {
                ended.CompleteCloseRequest();
                return Task.CompletedTask;
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            var root = reader.Root;
            await root.OnContextAsync(() =>
            {
                root.CompleteCloseRequest();
                root.RaiseError($"Reading the engine's messages failed: {exception.Message}", exception);
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>Runs the work on the core's synchronisation context (directly when already there) and waits for it.</summary>
    private Task OnContextAsync(Func<Task> work)
    {
        if (_context is null || SynchronizationContext.Current == _context)
        {
            return work();
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Post(async _ =>
        {
            try
            {
                await work();
                done.SetResult();
            }
            catch (Exception exception)
            {
                done.SetException(exception);
            }
        }, null);
        return done.Task;
    }

    /// <summary>
    /// Sends the viewport (the page area's size in device pixels, the device scale times zoom) when it changed: the first one
    /// creates the page and starts a navigation that waited for it, later ones resize it.
    /// </summary>
    private void ReportViewport()
    {
        var scale = _view.Scale;
        var width = (int)Math.Ceiling(_view.Width * scale);
        var height = (int)Math.Ceiling(_view.Height * scale);
        var viewport = (width, height, (float)(scale * _zoomFactor));
        if (_connection is null || _pageClosed || width <= 0 || height <= 0 || viewport == _reportedViewport)
        {
            return;
        }

        _reportedViewport = viewport;
        if (IsPageCreated)
        {
            Send(new Resize(_page, width, height, viewport.Item3));
            return;
        }

        IsPageCreated = true;
        Send(new CreatePage(_page, width, height, viewport.Item3, _proxy, _opener?.Page, _opener?.Request,
            Content: _mailMode ? ContentPolicy.Mail : ContentPolicy.Default));
        SendHistoryLength();
        SendUserAgentMasks();
        if (_userAgentMaskTest)
        {
            Send(new SetUserAgentMaskTest(_page, true));
        }

        if (_accessibilityEnabled)
        {
            RequestAccessibilityTree();
        }

        if (_pendingNavigation is { } pending)
        {
            _pendingNavigation = null;
            SendNavigate(pending.Url, pending.Method, pending.Body, pending.ContentType, html: pending.Html);
        }

        // A release asked for before the page existed holds for its first document (#1457).
        if (_allowRemoteContentOnCreate)
        {
            _allowRemoteContentOnCreate = false;
            Send(new AllowRemoteContent(_page));
        }
    }

    private void SendNavigate(string url, string? method = null, byte[]? body = null, string? contentType = null,
        NavigationHistory.Snapshot? before = null, HistoryHtml? html = null)
    {
        var source = Source;
        SetSource(url);
        if (!IsPageCreated)
        {
            _pendingNavigation = (url, method, body, contentType, html);
            return;
        }

        var crashed = IsCrashed;
        HideCrashPage();
        _currentNavigation = new NavigationId(++_nextNavigation);
        _navigationStarted = false;
        _historyOfNavigation = _historyBefore;
        _sourceOfNavigation = _historyBefore is { } saved && saved.Index >= 0 ? saved.Entries[saved.Index].Url : null;
        _historyBefore = null;
        _beforeNavigation = before is { } snapshot ? (_currentNavigation, snapshot, source) : null;
        SetLoading(true);
        Send(html is { } content
            ? new LoadHtml(_page, _currentNavigation, content.Html, content.BaseUrl)
            : new Navigate(_page, _currentNavigation, url, method, body, contentType));
        if (crashed)
        {
            // The navigation starts a new renderer whose page knows no history yet.
            SendHistoryLength();
        }
    }

    /// <summary>The list changed (on any thread): the page gets the complete list on the view's context.</summary>
    private void OnUserAgentMasksChanged(object? sender, EventArgs e) =>
        _ = OnContextAsync(() =>
        {
            SendUserAgentMasks();
            return Task.CompletedTask;
        });

    /// <summary>
    /// Sends the complete mask list to the page once it exists: when it differs from the one sent last, or
    /// <paramref name="always"/>.
    /// </summary>
    private void SendUserAgentMasks(bool always = false)
    {
        if (!IsPageCreated)
        {
            return;
        }

        var sites = _userAgentMasks.Sites.ToArray();
        if (!always && _sentUserAgentMasks is { } sent && sent.SequenceEqual(sites))
        {
            return;
        }

        _sentUserAgentMasks = sites;
        Send(new SetUserAgentMasks(_page, [.. sites.Select(site => new UserAgentMaskSite(site))]));
    }

    private void SetCertificateErrorAllowed(bool allowed)
    {
        if (IsCertificateErrorAllowed != allowed)
        {
            IsCertificateErrorAllowed = allowed;
            OnStateChanged();
        }
    }

    private void SetMasked(string? site)
    {
        if (MaskedSite != site)
        {
            MaskedSite = site;
            IsUserAgentMasked = site is not null;
            OnStateChanged();
        }
    }

    /// <summary>Ends a waiting <see cref="RequestCloseAsync"/> with "close it": no answer of the page can come any more.</summary>
    private void CompleteCloseRequest()
    {
        var close = _closeRequest;
        _closeRequest = null;
        close?.TrySetResult(true);
    }

    /// <summary>Notes the history before a navigation changes it.</summary>
    private void RememberHistory() => _historyBefore = _history.Save();

    /// <summary>The page kept its document: the history and the address of before the navigation come back.</summary>
    private void KeepDocument()
    {
        if (_historyOfNavigation is not { } saved)
        {
            return;
        }

        _historyOfNavigation = null;
        _history.Restore(saved);
        OnHistoryChanged();
        if (_sourceOfNavigation is { } source)
        {
            SetSource(source);
        }
    }

    private void OnDownloadStarted(DownloadStarted started)
    {
        var download = new WebViewDownload(started.Download, started.Url, started.SuggestedFileName, started.MimeType, started.TotalBytes,
            accepted => Send(new AcceptDownload(_page, accepted.Id)),
            cancelled =>
            {
                Send(new CancelDownload(_page, cancelled.Id));
                if (_downloads.Remove(cancelled.Id))
                {
                    // The engine's DownloadFinished for it no longer finds it: the event goes out here, once the state is set.
                    _context?.Post(_ => DownloadCompleted?.Invoke(this, new WebViewDownloadEventArgs(cancelled)), null);
                }
            });
        _downloads[started.Download] = download;
        if (DownloadRequested is null)
        {
            download.Cancel();
            return;
        }

        DownloadRequested.Invoke(this, new WebViewDownloadRequestedEventArgs(download));
    }

    private void RequestAccessibilityTree() => Send(new GetAccessibilityTree(_page, ++_nextAccessibilityRequest));

    private void HideCrashPage()
    {
        if (IsCrashed)
        {
            IsCrashed = false;
            OnStateChanged();
        }
    }

    private void SetFavicon(WebViewFavicon? favicon)
    {
        if (favicon is null && Favicon is null)
        {
            return;
        }

        Favicon = favicon;
        FaviconChanged?.Invoke(this, new WebViewFaviconChangedEventArgs(favicon));
    }

    private void SetSource(string url)
    {
        if (Source != url)
        {
            Source = url;
            OnStateChanged();
        }
    }

    private void SetLoading(bool loading)
    {
        if (IsLoading != loading)
        {
            IsLoading = loading;
            OnStateChanged();
        }
    }

    private void OnHistoryChanged()
    {
        CanGoBack = _history.CanGoBack;
        CanGoForward = _history.CanGoForward;
        OnStateChanged();
        SendHistoryLength();
    }

    /// <summary>
    /// Tells the engine the history's length (history.length) after every change of the history (the engine counts a pushed
    /// entry on top until then, which is wrong after going back), and to a page the engine created anew (first or after a crash).
    /// </summary>
    private void SendHistoryLength()
    {
        if (IsPageCreated)
        {
            Send(new SetHistoryLength(_page, Math.Max(1, _history.Count)));
        }
    }

    /// <summary>The scrollbar works in CSS px: the viewport's height in CSS px is its height in view units divided by the zoom.</summary>
    private void UpdateScrollRange()
    {
        var viewport = _view.Height / _zoomFactor;
        Scrollbar.ViewportSize = viewport;
        Scrollbar.Maximum = Math.Max(0, _documentHeight - viewport);
        Scrollbar.LargeChange = viewport * 0.875;
        Scrollbar.SmallChange = 40;
    }

    /// <summary>View units to device pixels: the window's scale, without zoom (the engine divides by the device scale it got).</summary>
    private float ToDevice(double value) => (float)(value * _view.Scale);

    private void OnStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    // A WebAuthn request of the page (#1386): the authenticator's answer goes back unless the engine cancelled the request.
    private async Task AnswerWebAuthnAsync(WebAuthnRequested request)
    {
        using var cancel = new CancellationTokenSource();
        _webAuthnOperations[request.RequestId] = cancel;
        var answer = _fido2Missing && request.Operation is WebAuthnOperation.Create or WebAuthnOperation.Get
            ? Fido2Missing(request)
            : await WebAuthnAnswer(Authenticator, request, cancel.Token);
        _webAuthnOperations.TryRemove(request.RequestId, out _);
        if (!cancel.IsCancellationRequested)
        {
            Send(answer);
        }
    }

    // The passkeys of a waiting conditional get for its focused webauthn field (#1427), raised on the core's context.
    private async Task OfferPasskeysAsync(WebAuthnFieldFocused focused)
    {
        if (!_conditionalWebAuthn.TryGetValue(focused.RequestId, out var request))
        {
            return;
        }

        var passkeys = await ListPasskeys(Authenticator, request, CancellationToken.None);
        if (passkeys.Count == 0 || !_conditionalWebAuthn.ContainsKey(focused.RequestId))
        {
            return;
        }

        var bounds = ToView(focused.Field).Bounds;
        OnContext(() => PasskeysOffered?.Invoke(this, new WebViewPasskeysOfferedEventArgs(request.RpId, bounds, passkeys)));
    }

    /// <summary>
    /// The passkeys <paramref name="authenticator"/> lists for the conditional <paramref name="request"/> (#1427): its RP's, and of
    /// those only the ones of allowCredentials when the page named any; empty when it cannot list them or the listing fails.
    /// </summary>
    internal static async Task<IReadOnlyList<WebViewPasskey>> ListPasskeys(IAuthenticator? authenticator, WebAuthnRequested request,
        CancellationToken cancellationToken)
    {
        if (authenticator is not { IsAvailable: true, CanListDiscoverableCredentials: true })
        {
            return [];
        }

        IReadOnlyList<DiscoverableCredential> listed;
        try
        {
            listed = await authenticator.GetDiscoverableCredentialsAsync(request.RpId, cancellationToken);
        }
        catch (Exception exception) when (exception is AuthenticatorException or OperationCanceledException)
        {
            return [];
        }

        var allowed = request.Credentials ?? [];
        return [.. listed
            .Where(c => allowed.Length == 0 || allowed.Any(a => a.Id.AsSpan().SequenceEqual(c.CredentialId)))
            .Select(c => new WebViewPasskey(request.RequestId, c.CredentialId, c.User.Name, c.User.DisplayName))];
    }

    /// <summary>
    /// Completes the waiting conditional request of <paramref name="passkey"/> with it (#1427): the authenticator signs in with
    /// only this credential (Windows may verify the person first) and the page's promise resolves with the assertion. False when
    /// the request no longer waits, or the authenticator failed (the person cancelled): then the request keeps waiting.
    /// </summary>
    public async Task<bool> ChoosePasskeyAsync(WebViewPasskey passkey)
    {
        ArgumentNullException.ThrowIfNull(passkey);
        if (!_conditionalWebAuthn.TryRemove(passkey.RequestId, out var request))
        {
            return false;
        }

        using var cancel = new CancellationTokenSource();
        _webAuthnOperations[request.RequestId] = cancel;
        var answer = await WebAuthnAnswer(Authenticator, request with
        {
            Credentials = [new WebAuthnCredentialDescriptor(passkey.CredentialId, WebAuthnTransports.Internal)],
        }, cancel.Token);
        _webAuthnOperations.TryRemove(request.RequestId, out _);
        if (cancel.IsCancellationRequested)
        {
            return false;
        }

        if (answer.Error is not null)
        {
            _conditionalWebAuthn.TryAdd(request.RequestId, request);
            return false;
        }

        Send(answer);
        return true;
    }

    // NotAllowedError naming libfido2; the process's console gets the message once.
    internal static WebAuthnAnswered Fido2Missing(WebAuthnRequested request)
    {
        if (Interlocked.Exchange(ref _fido2MissingLogged, 1) == 0)
        {
            Console.Error.WriteLine($"WebAuthn: {Fido2MissingMessage}");
        }

        return new WebAuthnAnswered(request.Page, request.RequestId, "NotAllowedError", Fido2MissingMessage);
    }

    /// <summary>
    /// Shows an authenticator's prompt (#1388): raises <see cref="AuthenticatorPromptRequested"/> on the core's context and returns
    /// the answer; when <paramref name="closed"/> is cancelled the prompt closes and its task is cancelled.
    /// </summary>
    internal Task<AuthenticatorPromptAnswer> PromptAsync(AuthenticatorPrompt prompt, CancellationToken closed)
    {
        var answer = new TaskCompletionSource<AuthenticatorPromptAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        OnContext(() =>
        {
            var args = new WebViewAuthenticatorPromptEventArgs(prompt, result => answer.TrySetResult(result));
            AuthenticatorPromptRequested?.Invoke(this, args);
            args.CompleteUnlessDeferred();
            var registration = closed.Register(() => OnContext(() =>
            {
                args.Close();
                answer.TrySetCanceled(closed);
            }));
            answer.Task.ContinueWith(_ => registration.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        });
        return answer.Task;
    }

    private void OnContext(Action action)
    {
        if (_context is null || SynchronizationContext.Current == _context)
        {
            action();
        }
        else
        {
            _context.Post(_ => action(), null);
        }
    }

    /// <summary>The answer of <paramref name="authenticator"/> to <paramref name="request"/>; NotAllowedError without one.</summary>
    internal static async Task<WebAuthnAnswered> WebAuthnAnswer(IAuthenticator? authenticator, WebAuthnRequested request,
        CancellationToken cancellationToken)
    {
        var (page, id) = (request.Page, request.RequestId);
        try
        {
            if (request.Operation == WebAuthnOperation.IsUserVerifyingPlatformAuthenticatorAvailable)
            {
                return new WebAuthnAnswered(page, id, Available: authenticator is { IsAvailable: true }
                    && await authenticator.IsUserVerifyingPlatformAuthenticatorAvailableAsync(cancellationToken));
            }

            if (request.Operation == WebAuthnOperation.IsConditionalMediationAvailable)
            {
                // #1427: true where the authenticator can list a site's passkeys without asking the person (not libfido2's keys).
                return new WebAuthnAnswered(page, id, Available: authenticator is { IsAvailable: true, CanListDiscoverableCredentials: true });
            }

            if (authenticator is not { IsAvailable: true })
            {
                return new WebAuthnAnswered(page, id, "NotAllowedError", "No authenticator is available.");
            }

            var credentials = (request.Credentials ?? []).Select(c => new CredentialDescriptor(c.Id, TransportNames(c.Transports))).ToArray();
            var timeout = TimeSpan.FromMilliseconds(request.TimeoutMs);
            if (request.Operation == WebAuthnOperation.Create)
            {
                var made = await authenticator.MakeCredentialAsync(new MakeCredentialRequest(
                    new RelyingParty(request.RpId, request.RpName), new UserEntity(request.UserId ?? [], request.UserName, request.UserDisplayName),
                    request.ClientDataHash, request.Algorithms ?? [], credentials,
                    new AuthenticatorSelection(Requirement<ResidentKeyRequirement>(request.ResidentKey),
                        Requirement<UserVerificationRequirement>(request.UserVerification), Attachment(request.Attachment)),
                    Enum.TryParse<AttestationPreference>(request.Attestation, true, out var attestation) ? attestation : AttestationPreference.None,
                    timeout, request.CredProps, request.ClientDataJson), cancellationToken);
                return new WebAuthnAnswered(page, id, CredentialId: made.CredentialId, AttestationObject: made.AttestationObject,
                    Transports: Transports(made.Transports), Attachment: AttachmentName(made.Attachment),
                    ResidentKey: request.CredProps ? made.ResidentKey : null);
            }

            var assertion = await authenticator.GetAssertionAsync(new GetAssertionRequest(request.RpId, request.ClientDataHash, credentials,
                Requirement<UserVerificationRequirement>(request.UserVerification), timeout, request.ClientDataJson), cancellationToken);
            return new WebAuthnAnswered(page, id, CredentialId: assertion.CredentialId, AuthenticatorData: assertion.AuthenticatorData,
                Signature: assertion.Signature, UserHandle: assertion.UserHandle, Attachment: AttachmentName(assertion.Attachment));
        }
        catch (AuthenticatorException exception)
        {
            return new WebAuthnAnswered(page, id, exception.DomExceptionName, exception.Message);
        }
        catch (OperationCanceledException)
        {
            return new WebAuthnAnswered(page, id, "AbortError", "The operation was aborted.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // An authenticator that fails otherwise must not leave the page waiting.
            return new WebAuthnAnswered(page, id, "NotAllowedError", exception.Message);
        }

        static T Requirement<T>(string value) where T : struct, Enum => Enum.TryParse<T>(value, true, out var parsed) ? parsed : default;

        static AuthenticatorAttachment? Attachment(string? value) => value switch
        {
            "platform" => AuthenticatorAttachment.Platform,
            "cross-platform" => AuthenticatorAttachment.CrossPlatform,
            _ => null,
        };

        static string? AttachmentName(AuthenticatorAttachment? value) => value switch
        {
            AuthenticatorAttachment.Platform => "platform",
            AuthenticatorAttachment.CrossPlatform => "cross-platform",
            _ => null,
        };
    }

    private static readonly (WebAuthnTransports Flag, string Name)[] TransportTable =
    [
        (WebAuthnTransports.Usb, "usb"), (WebAuthnTransports.Nfc, "nfc"), (WebAuthnTransports.Ble, "ble"),
        (WebAuthnTransports.SmartCard, "smart-card"), (WebAuthnTransports.Hybrid, "hybrid"), (WebAuthnTransports.Internal, "internal"),
    ];

    private static string[] TransportNames(WebAuthnTransports transports) =>
        [.. TransportTable.Where(t => (transports & t.Flag) != 0).Select(t => t.Name)];

    private static WebAuthnTransports Transports(IEnumerable<string> names) =>
        names.Aggregate(WebAuthnTransports.None, (all, name) => all | TransportTable.FirstOrDefault(t => t.Name == name).Flag);

    // A login field's bounds from device px to view coordinates (#1392).
    private LoginField ToView(LoginField field) => field with
    {
        Bounds = new BoxRect((float)(field.Bounds.X / _view.Scale), (float)(field.Bounds.Y / _view.Scale), (float)(field.Bounds.Width / _view.Scale), (float)(field.Bounds.Height / _view.Scale)),
    };

    /// <summary>
    /// A frame arrived (#1460): the first frame with input the host has not drawn yet starts the host part of its latency, which
    /// ends with <see cref="FramePresented"/>; a later frame before that drawing shows the same and newer input.
    /// </summary>
    private void FrameArrived(FrameReady frame, long arrived)
    {
        if (frame.FrameId < _pendingInputFrame)
        {
            // A new engine process (the renderer was restarted): its frame ids start again, the waiting frame is gone.
            _pendingInputArrival = _pendingInputFrame = 0;
        }

        if (frame.InputSequence <= _presentedInputSequence || frame.InputReceivedUs == 0 && _pendingInputArrival == 0)
        {
            return;
        }

        _pendingInputArrival = _pendingInputArrival == 0 ? arrived : _pendingInputArrival;
        _pendingInputFrame = frame.FrameId;
        _pendingInputSequence = frame.InputSequence;
    }

    /// <summary>
    /// The wrapper drew the current <see cref="Frame"/> on screen (#1460): if it shows input not drawn before, the time from that
    /// frame's arrival to now goes to the engine (<see cref="Host.FramePresented"/>), the host part of the input latency of the
    /// performance metrics. Cheap when nothing is pending; wrappers call it after each drawing of the page.
    /// </summary>
    internal void FramePresented()
    {
        if (_pendingInputArrival == 0 || LastFrame is not { } shown || shown.FrameId < _pendingInputFrame)
        {
            return;
        }

        var hostMs = (float)Stopwatch.GetElapsedTime(_pendingInputArrival).TotalMilliseconds;
        _presentedInputSequence = _pendingInputSequence;
        _pendingInputArrival = 0;
        Send(new Host.FramePresented(_page, shown.FrameId, _pendingInputSequence, hostMs));
    }

    private void Send(HostMessage message)
    {
        if (_connection is { } connection)
        {
            _ = SendAsync(connection, message);
        }
    }

    private async Task SendAsync(IEngineConnection connection, HostMessage message)
    {
        try
        {
            await connection.SendAsync(message);
        }
        catch (Exception exception)
        {
            RaiseError($"Sending {message.GetType().Name} failed: {exception.Message}", exception);
        }
    }

    private void RaiseError(string message, Exception? exception) => Error?.Invoke(this, new WebViewErrorEventArgs(message, exception));
}
