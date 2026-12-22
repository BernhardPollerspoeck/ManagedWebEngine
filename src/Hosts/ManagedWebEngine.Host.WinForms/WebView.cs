using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ManagedWebEngine.UrlCheck;
using FormsMouseButtons = System.Windows.Forms.MouseButtons;
using HostMouseButton = ManagedWebEngine.Host.MouseButton;
using HostMouseButtons = ManagedWebEngine.Host.MouseButtons;

namespace ManagedWebEngine.Host.WinForms;

/// <summary>
/// Shows one page of an engine and offers navigation, the back/forward history, its events and zoom. Holds no engine: the
/// host passes an <see cref="IEngineConnection"/> in <see cref="Connection"/> before the control's handle is created. While
/// the handle exists it reads the connection's messages on the UI thread; every member must be used on the UI thread.
/// The frames are drawn at the control's DPI (per-monitor V2: the control works in device pixels, the core in DIPs); the
/// vertical scrollbar on the right is drawn from the core's geometry; the crash page is a child control with Reload.
/// </summary>
[DesignerCategory("Code")]
public sealed class WebView : Control
{
    public const double MinZoomFactor = WebViewCore.MinZoomFactor;

    public const double MaxZoomFactor = WebViewCore.MaxZoomFactor;

    /// <summary>The scrollbar's width in DIPs.</summary>
    internal const double ScrollbarWidth = 14;

    private const int WmImeStartComposition = 0x010D;
    private const int WmImeEndComposition = 0x010E;
    private const int WmImeComposition = 0x010F;
    private const int WmImeSetContext = 0x0281;
    private const int GcsCompStr = 0x0008;
    private const int GcsCursorPos = 0x0080;
    private const int GcsResultStr = 0x0800;
    private const long IscShowUiCompositionWindow = 0x80000000;
    private const int CfsPoint = 0x0002;
    private const int CfsExclude = 0x0080;
    private const int WmMouseHWheel = 0x020E;

    private readonly Panel _crashPage;
    private readonly Label _crashHeading;
    private readonly Label _crashDetails;
    private readonly Button _crashReload;
    private Bitmap? _bitmap;
    private bool _scrollbarPressed;
    private char _highSurrogate;
    private bool _composing;
    private (double X, double Y) _lastPointer;

    public WebView()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Color.White;
        Core = new WebViewCore();
        // The WebAuthn dialog's owner (#1387): the form's HWND, as for printing.
        Core.OwnerWindow = () => IsHandleCreated ? FindForm()?.Handle ?? Handle : 0;

        // The crash page: over the last frame while the page's renderer is gone, until Reload.
        _crashHeading = new Label { AutoSize = true, Font = new Font(Font.FontFamily, 16, FontStyle.Bold), Margin = new Padding(0, 0, 0, 8) };
        _crashDetails = new Label { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Color.FromArgb(0x55, 0x55, 0x55) };
        _crashReload = new Button { Text = "Reload", AutoSize = true, Margin = new Padding(0, 16, 0, 0) };
        _crashReload.Click += (_, _) => Reload();
        var crashContent = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        crashContent.Controls.AddRange([_crashHeading, _crashDetails, _crashReload]);
        _crashPage = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(0xF4, 0xF4, 0xF5), Visible = false };
        _crashPage.Controls.Add(crashContent);
        _crashPage.Layout += (_, _) => crashContent.Location = new Point(
            Math.Max(24, (_crashPage.ClientSize.Width - crashContent.Width) / 2), Math.Max(24, (_crashPage.ClientSize.Height - crashContent.Height) / 2));
        Controls.Add(_crashPage);

        // The core's events, forwarded with the control as sender; its state goes into the control's properties and children.
        Core.StateChanged += (_, _) => SyncState();
        Core.ScrollChanged += (_, _) => Invalidate(ScrollbarPixels());
        Core.FrameReceived += (_, _) => ShowFrame(Core.Frame!);
        Core.CursorChanged += (_, _) => Cursor = CursorOf(Core.Cursor);
        // Files and text dragged from the operating system onto the page (#1424).
        AllowDrop = true;
        Core.CopyRequested += (_, e) => CopyToClipboard(e.Text, e.Html);
        Core.ClipboardReader = () => Task.FromResult(ReadClipboard());
        Core.PasteRequested += (_, _) => PasteFromClipboard();
        // The IME's composition and candidate window follow the caret of the page's focused text field (#1384).
        Core.TextInputCaretChanged += (_, _) => PlaceImeWindows();
        Core.NavigationStarted += (_, e) => NavigationStarted?.Invoke(this, e);
        Core.NavigationCommitted += (_, e) => NavigationCommitted?.Invoke(this, e);
        Core.NavigationFailed += (_, e) => NavigationFailed?.Invoke(this, e);
        Core.TitleChanged += (_, e) => TitleChanged?.Invoke(this, e);
        Core.FaviconChanged += (_, e) => FaviconChanged?.Invoke(this, e);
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
    /// accepted on the certificate warning page, so the page is not secure.
    /// </summary>
    public bool IsCertificateErrorAllowed => Core.IsCertificateErrorAllowed;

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
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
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
    public Task<int> PrintToPdfAsync(Stream output, PdfPrintOptions? options = null) => Core.PrintToPdfAsync(output, options);

    /// <summary>
    /// Prints the page through Windows' print dialog (#1304), owned by this control's form, see <see cref="WebViewCore.PrintAsync"/>.
    /// </summary>
    public Task<SystemPrintResult> PrintAsync(SystemPrintOptions? options = null)
    {
        options ??= new SystemPrintOptions();
        if (options.OwnerWindow == 0)
        {
            options = options with { OwnerWindow = FindForm()?.Handle ?? Handle };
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

    /// <summary>A state property changed (<see cref="Source"/>, <see cref="Title"/>, <see cref="IsLoading"/>, the history, zoom, crash).</summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// The framework-neutral core behind the view: its state, commands and events. The view's own events and properties
    /// forward to it; features newer than this wrapper appear only on the core.
    /// </summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public WebViewCore Core { get; }

    /// <summary>The engine's end of the channel; set it before the handle is created. The host owns and disposes it.</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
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
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IUrlCheck? UrlCheck { get; set; }

    /// <summary>The id of the view's page on the connection (default 1); set it before the handle is created.</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public PageId Page
    {
        get => Core.Page;
        set => Core.Page = value;
    }

    /// <summary>The current URL (the one navigated to, then the committed one); setting it navigates.</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? Source
    {
        get => Core.Source;
        set
        {
            if (value is not null && value != Core.Source)
            {
                Navigate(value);
            }
        }
    }

    /// <summary>The page's title.</summary>
    [Browsable(false)]
    public string Title => Core.Title;

    /// <summary>The page's icon as PNG bytes (at most 64 px) and its URL; null while the page has none (#1298).</summary>
    public WebViewFavicon? Favicon => Core.Favicon;

    [Browsable(false)]
    public bool IsLoading => Core.IsLoading;

    [Browsable(false)]
    public bool CanGoBack => Core.CanGoBack;

    [Browsable(false)]
    public bool CanGoForward => Core.CanGoForward;

    /// <summary>The page's renderer is gone (<see cref="PageCrashed"/>) and the view shows its crash page until Reload or a navigation.</summary>
    [Browsable(false)]
    public bool IsCrashed => Core.IsCrashed;

    /// <summary>
    /// The page zoom (1 is 100 %), clamped to <see cref="MinZoomFactor"/> to <see cref="MaxZoomFactor"/>. It multiplies the
    /// device scale sent to the engine, so the viewport in CSS px shrinks or grows by it; the scroll position is kept
    /// proportionally.
    /// </summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double ZoomFactor
    {
        get => Core.ZoomFactor;
        set => Core.ZoomFactor = value;
    }

    /// <summary>
    /// The view's own proxy (null: direct, the default); see <see cref="WebViewCore.Proxy"/>. Set before the first navigation
    /// or later: a change applies from the next navigation or reload on. A popup starts with its opener's proxy.
    /// </summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ProxySettings? Proxy
    {
        get => Core.Proxy;
        set => Core.Proxy = value;
    }

    /// <summary>Device pixels per DIP at the control's DPI (zoom is not part of it).</summary>
    internal double DeviceScale => DeviceDpi / 96.0;

    /// <summary>The page area (the control without its scrollbar) in DIPs: the frames have its size in device pixels.</summary>
    internal (double Width, double Height) PageSize =>
        (Math.Max(0, ClientSize.Width / DeviceScale - ScrollbarWidth), ClientSize.Height / DeviceScale);

    /// <summary>The crash page, a child control over the page.</summary>
    internal Control CrashPage => _crashPage;

    internal Button CrashReloadButton => _crashReload;

    /// <summary>Reads the committed text of an IME composition from the window (Imm32); tests put a simulated IME in.</summary>
    internal Func<nint, string?> ImeResultReader = ReadImeResult;

    /// <summary>
    /// Reads the composition string of the window's current IME composition and the IME's cursor in it (Imm32, #1384); tests
    /// put a simulated IME in.
    /// </summary>
    internal Func<nint, (string Text, int Cursor)?> ImeCompositionReader = ReadImeComposition;

    /// <summary>Places the IME's windows at a caret rectangle in device px of the control; tests watch it.</summary>
    internal Action<nint, Rectangle> ImeWindowPlacer = PlaceImeWindows;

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

    /// <summary>A node's bounds (document CSS px) in screen pixels: scrolled, zoomed and at the control's DPI.</summary>
    internal Rectangle NodeToScreen(AccessibilityNode node)
    {
        var bounds = Core.NodeBounds(node);
        var scale = DeviceScale;
        var client = new Rectangle((int)Math.Round(bounds.X * scale), (int)Math.Round(bounds.Y * scale),
            (int)Math.Round(bounds.Width * scale), (int)Math.Round(bounds.Height * scale));
        return IsHandleCreated ? RectangleToScreen(client) : client;
    }

    /// <summary>
    /// The accessible object that exposes the page's accessibility tree to screen readers (MSAA, and UI Automation through
    /// WinForms' providers). WinForms creates it when an accessibility client first reaches the control; only then does the
    /// core ask the engine for the tree and its updates.
    /// </summary>
    protected override AccessibleObject CreateAccessibilityInstance()
    {
        var accessible = new WebViewAccessibleObject(this);
        Core.EnableAccessibility();
        return accessible;
    }

    /// <summary>
    /// Raises a WinEvent for a node of the page: its object id is the node's id (positive, an application-defined MSAA object
    /// id), so the client's AccessibleObjectFromEvent asks the window (WM_GETOBJECT) for that id and gets the node's
    /// accessible object (<see cref="GetAccessibilityObjectById"/>). Node 0 stands for the control's client object.
    /// </summary>
    internal void NotifyAccessibilityClients(AccessibleEvents accessibleEvent, int node)
    {
        if (node > 0)
        {
            AccessibilityNotifyClients(accessibleEvent, node, -1);
        }
        else
        {
            AccessibilityNotifyClients(accessibleEvent, -1);
        }
    }

    /// <summary>The accessible object of the page's node with this id (WM_GETOBJECT for a WinEvent of <see cref="NotifyAccessibilityClients"/>).</summary>
    protected override AccessibleObject? GetAccessibilityObjectById(int objectId) =>
        (AccessibilityObject as WebViewAccessibleObject)?.NodeObjectOf(objectId) ?? base.GetAccessibilityObjectById(objectId);

    protected override bool CanEnableIme => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Core.StartReading();
        ReportViewport();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        Core.StopReading();
        base.OnHandleDestroyed(e);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ReportViewport();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        ReportViewport();
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Core.StopReading();
            _bitmap?.Dispose();
            _bitmap = null;
        }

        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        var page = PagePixels();
        graphics.FillRectangle(Brushes.White, page);
        if (_bitmap is { } bitmap)
        {
            // The frame has the page area's size in device pixels (zoom changes only the device scale the engine lays out with).
            graphics.DrawImage(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
        }

        var track = ScrollbarPixels();
        using var trackBrush = new SolidBrush(Color.FromArgb(0xF0, 0xF0, 0xF0));
        graphics.FillRectangle(trackBrush, track);
        var thumb = Core.Scrollbar.ThumbBounds(ScrollbarTrack());
        if (thumb.Height > 0)
        {
            var scale = DeviceScale;
            using var thumbBrush = new SolidBrush(Core.Scrollbar.IsDragging ? Color.FromArgb(0x78, 0x78, 0x78) : Color.FromArgb(0xC1, 0xC1, 0xC1));
            graphics.FillRectangle(thumbBrush, (float)((thumb.X + 3) * scale), (float)(thumb.Y * scale),
                (float)((thumb.Width - 6) * scale), (float)(thumb.Height * scale));
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!ContainsFocus)
        {
            Focus();
        }

        var (x, y) = ToDip(e.Location);
        var track = ScrollbarTrack();
        if (track.Contains(x, y))
        {
            _scrollbarPressed = true;
            Core.Scrollbar.Press(track, x, y);
            Invalidate(ScrollbarPixels());
            return;
        }

        SendPointer(PointerAction.Down, x, y, ButtonOf(e.Button));
    }

    protected override void OnDragEnter(DragEventArgs drgevent)
    {
        base.OnDragEnter(drgevent);
        OnSystemDrag(ExternalDragAction.Enter, drgevent);
    }

    protected override void OnDragOver(DragEventArgs drgevent)
    {
        base.OnDragOver(drgevent);
        OnSystemDrag(ExternalDragAction.Over, drgevent);
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        Core.DragFromSystem(ExternalDragAction.Leave, 0, 0, [], DragEffects.None);
    }

    protected override void OnDragDrop(DragEventArgs drgevent)
    {
        base.OnDragDrop(drgevent);
        OnSystemDrag(ExternalDragAction.Drop, drgevent);
    }

    // A drag from the operating system: its files and text go to the page, the effect the page answered last goes back.
    private void OnSystemDrag(ExternalDragAction action, DragEventArgs e)
    {
        var paths = e.Data?.GetDataPresent(DataFormats.FileDrop) == true && e.Data.GetData(DataFormats.FileDrop) is string[] files ? files : [];
        var text = e.Data?.GetDataPresent(DataFormats.UnicodeText) == true ? e.Data.GetData(DataFormats.UnicodeText) as string : null;
        var (x, y) = ToDip(PointToClient(new Point(e.X, e.Y)));
        var modifiers = ((e.KeyState & 4) != 0 ? Modifiers.Shift : Modifiers.None) | ((e.KeyState & 8) != 0 ? Modifiers.Control : Modifiers.None)
            | ((e.KeyState & 32) != 0 ? Modifiers.Alt : Modifiers.None);
        e.Effect = (DragDropEffects)DragFromSystem(action, x, y, paths,
            (DragEffects)(e.AllowedEffect & (DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link)), text, modifiers);
    }

    /// <summary>A drag from the operating system at a point of the page in DIPs (#1424): the effect to show.</summary>
    internal DragEffects DragFromSystem(ExternalDragAction action, double x, double y, IReadOnlyList<string> paths, DragEffects allowed,
        string? text, Modifiers modifiers = Modifiers.None) =>
        Core.DragFromSystem(action, x, y, paths, allowed, text, modifiers);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var (x, y) = ToDip(e.Location);
        if (_scrollbarPressed)
        {
            Core.Scrollbar.Drag(ScrollbarTrack(), y);
            return;
        }

        if (x < PageSize.Width)
        {
            SendPointer(PointerAction.Move, x, y, HostMouseButton.None);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_scrollbarPressed)
        {
            _scrollbarPressed = false;
            Core.Scrollbar.Release();
            Invalidate(ScrollbarPixels());
            return;
        }

        var (x, y) = ToDip(e.Location);
        SendPointer(PointerAction.Up, x, y, ButtonOf(e.Button));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SendPointer(PointerAction.Leave, _lastPointer.X, _lastPointer.Y, HostMouseButton.None);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var (x, y) = ToDip(e.Location);
        // A notch is 120 with positive meaning up; the DOM's positive DeltaY scrolls down, in lines as Avalonia's notches.
        Core.SendWheel(new WebViewWheelInput(x, y, 0, -e.Delta / 120.0, WheelDeltaMode.Line, CurrentModifiers(), Environment.TickCount64));
        if (e is HandledMouseEventArgs handled)
        {
            handled.Handled = true;
        }
    }

    /// <summary>The keys the page handles go to it instead of the form's dialog navigation (Tab, arrows, Enter).</summary>
    protected override bool IsInputKey(Keys keyData) =>
        DomKeyOf(keyData & Keys.KeyCode, (keyData & Keys.Control) != 0) is not null || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (DomKeyOf(e.KeyCode, e.Control) is { } key)
        {
            Core.SendKey(new WebViewKeyInput(KeyAction.Down, key, key, ModifiersOf(e.Modifiers), TimestampMs: Environment.TickCount64));
            e.Handled = true;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (DomKeyOf(e.KeyCode, e.Control) is { } key)
        {
            Core.SendKey(new WebViewKeyInput(KeyAction.Up, key, key, ModifiersOf(e.Modifiers), TimestampMs: Environment.TickCount64));
            e.Handled = true;
        }
    }

    /// <summary>Typed characters (WM_CHAR) go to the page's focused text field; control characters are keys, not text.</summary>
    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        var c = e.KeyChar;
        if (char.IsHighSurrogate(c))
        {
            _highSurrogate = c;
        }
        else if (char.IsLowSurrogate(c))
        {
            if (_highSurrogate != 0)
            {
                Core.SendText(new string([_highSurrogate, c]));
            }

            _highSurrogate = '\0';
        }
        else if (c >= ' ' && c != '\u007F')
        {
            Core.SendText(c.ToString());
        }

        e.Handled = true;
    }

    /// <summary>
    /// IME composition (#1384): the composition string (WM_IME_COMPOSITION with GCS_COMPSTR, the cursor from GCS_CURSORPOS) goes
    /// to the page, which shows it inline (the IME's own composition window is switched off in WM_IME_SETCONTEXT); the result
    /// string (GCS_RESULTSTR) commits it, or is one text input without a composition; WM_IME_ENDCOMPOSITION without a result
    /// cancels it. The result flag is taken off before the default handling, so Windows does not send the same text again as
    /// WM_IME_CHAR and WM_CHAR. The IME's windows are placed at the page's caret (ImmSetCompositionWindow, ImmSetCandidateWindow). The
    /// horizontal wheel (WM_MOUSEHWHEEL) scrolls sideways.
    /// </summary>
    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WmImeSetContext:
                // The page shows the composition inline: the IME draws no composition window of its own.
                m.LParam = (nint)((long)m.LParam & ~IscShowUiCompositionWindow);
                break;

            case WmImeStartComposition:
                PlaceImeWindows();
                break;

            case WmImeComposition:
                var flags = (long)m.LParam;
                if ((flags & GcsResultStr) != 0)
                {
                    if (ImeResultReader(m.HWnd) is { Length: > 0 } text)
                    {
                        if (_composing)
                        {
                            Core.CommitComposition(text);
                        }
                        else
                        {
                            Core.SendText(text);
                        }
                    }
                    else if (_composing)
                    {
                        Core.CancelComposition();
                    }

                    _composing = false;
                    m.LParam = (nint)(flags & ~GcsResultStr);
                }

                if ((flags & GcsCompStr) != 0 && ImeCompositionReader(m.HWnd) is { } composition
                    && (composition.Text.Length > 0 || _composing))
                {
                    _composing = true;
                    var cursor = (flags & GcsCursorPos) != 0 ? Math.Clamp(composition.Cursor, 0, composition.Text.Length) : composition.Text.Length;
                    Core.UpdateComposition(composition.Text, cursor, cursor);
                }

                break;

            case WmImeEndComposition:
                // Ended without a result string: the composition was canceled (Esc, or everything deleted).
                if (_composing)
                {
                    _composing = false;
                    Core.CancelComposition();
                }

                break;

            case WmMouseHWheel:
                var point = PointToClient(new Point((short)((long)m.LParam & 0xFFFF), (short)(((long)m.LParam >> 16) & 0xFFFF)));
                var (x, y) = ToDip(point);
                var delta = (short)(((long)m.WParam >> 16) & 0xFFFF);
                Core.SendWheel(new WebViewWheelInput(x, y, delta / 120.0, 0, WheelDeltaMode.Line, CurrentModifiers(), Environment.TickCount64));
                m.Result = 0;
                return;
        }

        base.WndProc(ref m);
    }

    /// <summary>The nearest of WinForms' cursors to a CSS cursor (WinForms has no grab, zoom, copy or hidden cursors).</summary>
    internal static Cursor CursorOf(CursorKind cursor) => cursor switch
    {
        CursorKind.Pointer or CursorKind.Grab or CursorKind.Grabbing => Cursors.Hand,
        CursorKind.Help => Cursors.Help,
        CursorKind.Progress => Cursors.AppStarting,
        CursorKind.Wait => Cursors.WaitCursor,
        CursorKind.Cell or CursorKind.Crosshair => Cursors.Cross,
        CursorKind.Text or CursorKind.VerticalText => Cursors.IBeam,
        CursorKind.Move or CursorKind.AllScroll => Cursors.SizeAll,
        CursorKind.NoDrop or CursorKind.NotAllowed => Cursors.No,
        CursorKind.ColResize or CursorKind.EwResize or CursorKind.EResize or CursorKind.WResize => Cursors.SizeWE,
        CursorKind.RowResize or CursorKind.NsResize or CursorKind.NResize or CursorKind.SResize => Cursors.SizeNS,
        CursorKind.NeResize or CursorKind.SwResize or CursorKind.NeswResize => Cursors.SizeNESW,
        CursorKind.NwResize or CursorKind.SeResize or CursorKind.NwseResize => Cursors.SizeNWSE,
        CursorKind.Default => Cursors.Default,
        _ => Cursors.Arrow,
    };

    // DOM key names of the keys the engine handles: scrolling, Tab and Shift+Tab (focus), Enter (a focused link), editing,
    // and A, C, V and X with Ctrl (select all, copy, paste, cut); key and code are the same for these. Letters are keys only
    // with Ctrl (shortcuts); typed letters arrive as text (WM_CHAR, IME).
    internal static string? DomKeyOf(Keys key, bool control) => key switch
    {
        Keys.A or Keys.C or Keys.V or Keys.X when !control => null,
        Keys.Back => "Backspace",
        Keys.Delete => "Delete",
        Keys.Tab => "Tab",
        Keys.Enter => "Enter",
        Keys.Down => "ArrowDown",
        Keys.Up => "ArrowUp",
        Keys.Left => "ArrowLeft",
        Keys.Right => "ArrowRight",
        Keys.PageDown => "PageDown",
        Keys.PageUp => "PageUp",
        Keys.Home => "Home",
        Keys.End => "End",
        Keys.Space => " ",
        // The context menu key and Shift+F10 open the host's context menu (#1296).
        Keys.Apps => "ContextMenu",
        Keys.F10 => "F10",
        Keys.A => "a",
        Keys.C => "c",
        Keys.V => "v",
        Keys.X => "x",
        _ => null,
    };

    internal static HostMouseButton ButtonOf(FormsMouseButtons button) => button switch
    {
        FormsMouseButtons.Left => HostMouseButton.Left,
        FormsMouseButtons.Right => HostMouseButton.Right,
        FormsMouseButtons.Middle => HostMouseButton.Middle,
        FormsMouseButtons.XButton1 => HostMouseButton.Back,
        FormsMouseButtons.XButton2 => HostMouseButton.Forward,
        _ => HostMouseButton.None,
    };

    internal static Modifiers ModifiersOf(Keys modifiers) =>
        ((modifiers & Keys.Shift) != 0 ? Modifiers.Shift : 0)
        | ((modifiers & Keys.Control) != 0 ? Modifiers.Control : 0)
        | ((modifiers & Keys.Alt) != 0 ? Modifiers.Alt : 0);

    /// <summary>The track of the scrollbar in DIPs: right of the page area, as high as the control.</summary>
    internal WebViewRect ScrollbarTrack()
    {
        var (width, height) = PageSize;
        return new WebViewRect(width, 0, ScrollbarWidth, height);
    }

    private static Modifiers CurrentModifiers() => ModifiersOf(ModifierKeys);

    private static HostMouseButtons PressedButtons()
    {
        var buttons = MouseButtons;
        return ((buttons & FormsMouseButtons.Left) != 0 ? HostMouseButtons.Left : 0)
            | ((buttons & FormsMouseButtons.Right) != 0 ? HostMouseButtons.Right : 0)
            | ((buttons & FormsMouseButtons.Middle) != 0 ? HostMouseButtons.Middle : 0)
            | ((buttons & FormsMouseButtons.XButton1) != 0 ? HostMouseButtons.Back : 0)
            | ((buttons & FormsMouseButtons.XButton2) != 0 ? HostMouseButtons.Forward : 0);
    }

    private void SendPointer(PointerAction action, double x, double y, HostMouseButton button)
    {
        _lastPointer = (x, y);
        Core.SendPointer(new WebViewPointerInput(action, x, y, button, PressedButtons(), CurrentModifiers(), Environment.TickCount64));
    }

    private (double X, double Y) ToDip(Point point) => (point.X / DeviceScale, point.Y / DeviceScale);

    private Rectangle PagePixels()
    {
        var track = ScrollbarPixels();
        return new Rectangle(0, 0, track.X, ClientSize.Height);
    }

    private Rectangle ScrollbarPixels()
    {
        var width = (int)Math.Ceiling(ScrollbarWidth * DeviceScale);
        return new Rectangle(Math.Max(0, ClientSize.Width - width), 0, width, ClientSize.Height);
    }

    /// <summary>The page area's size in DIPs and the control's scale go to the core (the first one creates the page).</summary>
    private void ReportViewport()
    {
        if (!IsHandleCreated)
        {
            return;
        }

        var (width, height) = PageSize;
        Core.SetViewport(width, height, DeviceScale);
    }

    /// <summary>Copies the core's frame into the bitmap and redraws.</summary>
    private void ShowFrame(WebViewFrame frame)
    {
        if (_bitmap is null || _bitmap.Width != frame.Width || _bitmap.Height != frame.Height)
        {
            _bitmap?.Dispose();
            _bitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppPArgb);
        }

        // BGRA8 premultiplied is the byte order of a 32bpp PArgb bitmap on little-endian Windows.
        var data = _bitmap.LockBits(new Rectangle(0, 0, frame.Width, frame.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            for (var y = 0; y < frame.Height; y++)
            {
                Marshal.Copy(frame.Pixels, y * frame.Stride, data.Scan0 + y * data.Stride, frame.Stride);
            }
        }
        finally
        {
            _bitmap.UnlockBits(data);
        }

        Invalidate(PagePixels());
    }

    /// <summary>The core's state into the crash page and the scrollbar; raises <see cref="StateChanged"/>.</summary>
    private void SyncState()
    {
        _crashHeading.Text = Core.CrashHeading;
        _crashDetails.Text = Core.CrashDetails;
        _crashPage.Visible = Core.IsCrashed;
        Invalidate(ScrollbarPixels());
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The engine owns no clipboard: the copied selection goes on the clipboard of Windows, as text and, when there is some, as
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
                data.SetText(ClipboardHtml.ToCfHtml(html), TextDataFormat.Html);
            }

            Clipboard.SetDataObject(data, copy: true);
        }
        catch (Exception exception) when (exception is ExternalException or ThreadStateException or ArgumentException)
        {
            RaiseError($"Writing the clipboard failed: {exception.Message}", exception);
        }
    }

    /// <summary>The clipboard of Windows (#1423): its text, its CF_HTML's fragment and an image on it as PNG.</summary>
    private static WebViewClipboardContent ReadClipboard()
    {
        var text = Clipboard.GetText();
        var html = Clipboard.ContainsText(TextDataFormat.Html) ? ClipboardHtml.FromCfHtml(Clipboard.GetText(TextDataFormat.Html)) : string.Empty;
        var files = new List<ClipboardFile>();
        if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
        {
            using (image)
            {
                using var png = new MemoryStream();
                image.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                files.Add(new ClipboardFile("image.png", "image/png", png.ToArray()));
            }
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
        catch (Exception exception) when (exception is ExternalException or ThreadStateException)
        {
            RaiseError($"Reading the clipboard failed: {exception.Message}", exception);
        }
    }

    private void RaiseError(string message, Exception? exception) => Error?.Invoke(this, new WebViewErrorEventArgs(message, exception));

    // The caret of the page's focused text field, in device px of the control, places the IME's windows.
    private void PlaceImeWindows()
    {
        if (IsHandleCreated && Core.TextInputCaret is { } caret)
        {
            var scale = DeviceScale;
            ImeWindowPlacer(Handle, new Rectangle((int)Math.Round(caret.X * scale), (int)Math.Round(caret.Y * scale),
                Math.Max(1, (int)Math.Round(caret.Width * scale)), Math.Max(1, (int)Math.Round(caret.Height * scale))));
        }
    }

    /// <summary>The composition window at the caret and the candidate window below it, never over it (Imm32).</summary>
    private static void PlaceImeWindows(nint window, Rectangle caret)
    {
        var context = ImmGetContext(window);
        if (context == 0)
        {
            return;
        }

        try
        {
            var composition = new CompositionForm { Style = CfsPoint, X = caret.X, Y = caret.Y };
            ImmSetCompositionWindow(context, ref composition);
            var candidate = new CandidateForm
            {
                Style = CfsExclude, X = caret.X, Y = caret.Bottom,
                Left = caret.Left, Top = caret.Top, Right = caret.Right, Bottom = caret.Bottom,
            };
            ImmSetCandidateWindow(context, ref candidate);
        }
        finally
        {
            ImmReleaseContext(window, context);
        }
    }

    /// <summary>The composition string of the window's current IME composition and the IME's cursor in it (Imm32), or null.</summary>
    private static (string Text, int Cursor)? ReadImeComposition(nint window)
    {
        var context = ImmGetContext(window);
        if (context == 0)
        {
            return null;
        }

        try
        {
            var bytes = ImmGetCompositionStringW(context, GcsCompStr, null, 0);
            var buffer = new char[Math.Max(0, bytes / 2)];
            if (bytes > 0)
            {
                ImmGetCompositionStringW(context, GcsCompStr, buffer, bytes);
            }

            return (new string(buffer), ImmGetCompositionStringW(context, GcsCursorPos, null, 0));
        }
        finally
        {
            ImmReleaseContext(window, context);
        }
    }

    /// <summary>The result string of the window's current IME composition (Imm32), or null.</summary>
    private static string? ReadImeResult(nint window)
    {
        var context = ImmGetContext(window);
        if (context == 0)
        {
            return null;
        }

        try
        {
            var bytes = ImmGetCompositionStringW(context, GcsResultStr, null, 0);
            if (bytes <= 0)
            {
                return null;
            }

            var buffer = new char[bytes / 2];
            ImmGetCompositionStringW(context, GcsResultStr, buffer, bytes);
            return new string(buffer);
        }
        finally
        {
            ImmReleaseContext(window, context);
        }
    }

    [DllImport("imm32.dll")]
    private static extern nint ImmGetContext(nint window);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmReleaseContext(nint window, nint context);

    [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
    private static extern int ImmGetCompositionStringW(nint context, int index, [Out] char[]? buffer, int bufferBytes);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmSetCompositionWindow(nint context, ref CompositionForm form);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmSetCandidateWindow(nint context, ref CandidateForm form);

    // COMPOSITIONFORM: the style, the current position and the area (unused with CFS_POINT).
    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionForm
    {
        public int Style;
        public int X;
        public int Y;
        public int AreaLeft;
        public int AreaTop;
        public int AreaRight;
        public int AreaBottom;
    }

    // CANDIDATEFORM: the candidate list's index (0), the style, the current position and the area to keep free (CFS_EXCLUDE).
    [StructLayout(LayoutKind.Sequential)]
    private struct CandidateForm
    {
        public int Index;
        public int Style;
        public int X;
        public int Y;
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
