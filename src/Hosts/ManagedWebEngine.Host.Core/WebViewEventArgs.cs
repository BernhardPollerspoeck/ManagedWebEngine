using ManagedWebEngine.Auth;

namespace ManagedWebEngine.Host;

/// <summary>A navigation of a <see cref="WebView"/> started or committed.</summary>
public class WebViewNavigationEventArgs(string url) : EventArgs
{
    /// <summary>The URL; for a committed navigation the URL after redirects.</summary>
    public string Url { get; } = url;
}

/// <summary>A navigation of a <see cref="WebView"/> failed; the engine shows its error page.</summary>
public sealed class WebViewNavigationFailedEventArgs(string url, NavigationError error, string message) : WebViewNavigationEventArgs(url)
{
    public NavigationError Error { get; } = error;

    public string Message { get; } = message;
}

/// <summary>The page's title changed.</summary>
public sealed class WebViewTitleChangedEventArgs(string title) : EventArgs
{
    public string Title { get; } = title;
}

/// <summary>The page's icon (#1298): PNG bytes, at most 64 px on each edge, and the URL it came from.</summary>
public sealed record WebViewFavicon(string Url, byte[] Png);

/// <summary>The page's icon changed: a new one arrived, or a navigation committed and the page has none (null) yet.</summary>
public sealed class WebViewFaviconChangedEventArgs(WebViewFavicon? favicon) : EventArgs
{
    public WebViewFavicon? Favicon { get; } = favicon;
}

/// <summary>
/// A link was clicked; <see cref="Url"/> is already absolute. When a handler sets <see cref="Handled"/>, the view does not
/// navigate, so the host can open the link elsewhere (a new tab, the system browser). In mail mode (#1457) a submitted form
/// and a declarative refresh arrive here too; <see cref="Kind"/> tells them apart, and only <see cref="WebViewLinkKind.Link"/>
/// and <see cref="WebViewLinkKind.Form"/> come from the person.
/// </summary>
public sealed class WebViewLinkClickedEventArgs(string url, WebViewLinkKind kind = WebViewLinkKind.Link) : EventArgs
{
    public string Url { get; } = url;

    /// <summary>What led to the URL: a clicked link, a submitted form, or a refresh the document declared itself.</summary>
    public WebViewLinkKind Kind { get; } = kind;

    public bool Handled { get; set; }
}

/// <summary>
/// What led to a <see cref="WebViewLinkClickedEventArgs"/> (#1457). Link: the person clicked a link. Form: the person submitted
/// a form (its method and body are in the raw <see cref="FormSubmitted"/> message). Refresh: the document's own
/// <c>&lt;meta http-equiv="refresh"&gt;</c> or Refresh header, without any action of the person; a mail client must not open
/// it on its own, as that would tell the sender the mail was opened.
/// </summary>
public enum WebViewLinkKind { Link, Form, Refresh }

/// <summary>
/// The page in mail mode blocked remote content of its current document (#1457): <see cref="Count"/> loads so far, from
/// <see cref="Origins"/> (sorted, each once). It comes again while the number grows; a new document starts at zero.
/// </summary>
public sealed class WebViewRemoteContentBlockedEventArgs(int count, IReadOnlyList<string> origins) : EventArgs
{
    public int Count { get; } = count;

    public IReadOnlyList<string> Origins { get; } = origins;
}

/// <summary>
/// "Continue anyway" was clicked on the engine's warning page for <see cref="Url"/>, which the URL check flagged with
/// <see cref="Threat"/>. Unless a handler sets <see cref="Handled"/>, the view lets the person go on (sends
/// <see cref="ContinueToUnsafeUrl"/>); a handler that sets it decides itself (e.g. asks first, or never allows phishing).
/// </summary>
public sealed class WebViewUnsafeUrlContinueRequestedEventArgs(string url, UrlThreat threat) : EventArgs
{
    public string Url { get; } = url;

    public UrlThreat Threat { get; } = threat;

    public bool Handled { get; set; }
}

/// <summary>
/// "Continue to <see cref="Host"/> (unsafe)" was clicked on the engine's certificate warning page for <see cref="Url"/> (#1300):
/// the server certificate is invalid for <see cref="Reason"/>; <see cref="Issuer"/>, <see cref="Subject"/>, the validity and
/// <see cref="Sha256Fingerprint"/> describe it. Unless a handler sets <see cref="Cancel"/>, the view lets the person go on
/// (sends <see cref="ContinueWithCertificateError"/>): the engine accepts exactly this certificate for this host until it ends.
/// </summary>
public sealed class WebViewCertificateErrorContinueRequestedEventArgs(string url, string host, CertificateErrorKind reason, string issuer,
    string subject, DateTimeOffset notBefore, DateTimeOffset notAfter, string sha256Fingerprint) : EventArgs
{
    public string Url { get; } = url;

    public string Host { get; } = host;

    public CertificateErrorKind Reason { get; } = reason;

    public string Issuer { get; } = issuer;

    public string Subject { get; } = subject;

    public DateTimeOffset NotBefore { get; } = notBefore;

    public DateTimeOffset NotAfter { get; } = notAfter;

    /// <summary>The certificate's SHA-256 fingerprint, upper-case hex without separators.</summary>
    public string Sha256Fingerprint { get; } = sha256Fingerprint;

    /// <summary>Set by a handler: the person does not go on, the warning page stays.</summary>
    public bool Cancel { get; set; }
}

/// <summary>
/// A script of the page called <c>alert</c>, <c>confirm</c> or <c>prompt</c>, or the page asks whether to leave it
/// (<c>beforeunload</c>, #1271). The page waits until the dialog is answered with <see cref="Accept"/> or <see cref="Dismiss"/>,
/// at once or later (set <see cref="Handled"/> and answer after the event, e.g. when the person closed the host's dialog).
/// Unless a handler answered or set Handled, the defaults apply: alert OK, confirm false, prompt null, beforeunload leave.
/// Only the first answer counts.
/// </summary>
public sealed class WebViewJavaScriptDialogEventArgs(JavaScriptDialogKind kind, string message, string? defaultText, string origin,
    Action<bool, string?> answer) : EventArgs
{
    private int _answered;

    public JavaScriptDialogKind Kind { get; } = kind;

    /// <summary>The text of the dialog; empty for beforeunload (show an own text such as "Leave site?").</summary>
    public string Message { get; } = message;

    /// <summary>The default text of a prompt; null for the other kinds.</summary>
    public string? DefaultText { get; } = defaultText;

    /// <summary>The serialized origin of the calling document (e.g. https://example.com), the dialog's title.</summary>
    public string Origin { get; } = origin;

    /// <summary>The handler answers later; without it (and without an answer) the defaults apply after the event.</summary>
    public bool Handled { get; set; }

    /// <summary>True once the dialog was answered.</summary>
    public bool IsAnswered => _answered != 0;

    /// <summary>OK (alert, confirm, prompt) or Leave (beforeunload); <paramref name="text"/> is what prompt returns (null: its default text).</summary>
    public void Accept(string? text = null) => Answer(true, text);

    /// <summary>Cancel (confirm false, prompt null) or Stay (beforeunload); closes an alert.</summary>
    public void Dismiss() => Answer(false, null);

    internal void AnswerDefault() => Answer(Kind is JavaScriptDialogKind.Alert or JavaScriptDialogKind.BeforeUnload, null);

    private void Answer(bool accepted, string? text)
    {
        if (Interlocked.Exchange(ref _answered, 1) == 0)
        {
            answer(accepted, text);
        }
    }
}

/// <summary>
/// A navigation of the page (top-level or a frame) needs an HTTP login (#1299): the server answered 401 with a Basic or Digest
/// challenge. Set <see cref="UserName"/> and <see cref="Password"/> (the engine retries with them) or <see cref="Cancel"/> (the
/// server's 401 page is shown), in the handler or later through <see cref="GetDeferral"/> and <see cref="Complete"/>. Without
/// a handler, or when the handler set neither, the request is cancelled. Wrong credentials raise the event again, at most three
/// times per navigation. Only the first answer counts.
/// </summary>
public sealed class WebViewAuthenticationEventArgs(string url, string origin, string realm, string scheme, bool isSecure,
    Action<bool, string, string> answer) : EventArgs
{
    private int _answered;
    private bool _deferred;

    /// <summary>The requested URL.</summary>
    public string Url { get; } = url;

    /// <summary>The serialized origin of the site that asks (e.g. https://router.local), to name it in the dialog.</summary>
    public string Origin { get; } = origin;

    /// <summary>The server's realm (its own name for the protected area); may be empty.</summary>
    public string Realm { get; } = realm;

    /// <summary>"Basic" or "Digest".</summary>
    public string Scheme { get; } = scheme;

    /// <summary>True for https and loopback; false: the connection is not secure, so warn before the person types a password.</summary>
    public bool IsSecure { get; } = isSecure;

    /// <summary>The user name to log in with; null leaves the request cancelled unless set before <see cref="Complete"/>.</summary>
    public string? UserName { get; set; }

    /// <summary>The password to log in with.</summary>
    public string? Password { get; set; }

    /// <summary>True: the person cancelled, the server's 401 page is shown.</summary>
    public bool Cancel { get; set; }

    /// <summary>True once the request was answered.</summary>
    public bool IsAnswered => _answered != 0;

    /// <summary>The handler answers later (e.g. when the person closed the host's dialog) by calling <see cref="Complete"/>.</summary>
    public void GetDeferral() => _deferred = true;

    /// <summary>Answers with <see cref="UserName"/> and <see cref="Password"/>, or cancels when <see cref="Cancel"/> is set or no user name was given.</summary>
    public void Complete()
    {
        if (Interlocked.Exchange(ref _answered, 1) == 0)
        {
            var cancelled = Cancel || UserName is null;
            answer(cancelled, cancelled ? string.Empty : UserName!, cancelled ? string.Empty : Password ?? string.Empty);
        }
    }

    /// <summary>After the event: answers at once unless the handler deferred.</summary>
    internal void CompleteUnlessDeferred()
    {
        if (!_deferred)
        {
            Complete();
        }
    }
}

/// <summary>
/// An authenticator asks the person something (#1388): <see cref="Kind"/> says what. For
/// <see cref="AuthenticatorPromptKind.PinNeeded"/> set <see cref="Pin"/>, for <see cref="AuthenticatorPromptKind.ChooseAccount"/>
/// set <see cref="Account"/> (an index into <see cref="Accounts"/>), or set <see cref="Cancel"/> (the page's call fails with
/// NotAllowedError, a touch is cancelled on the key) — in the handler or later through <see cref="GetDeferral"/> and
/// <see cref="Complete"/>. InsertKey, TouchKey and Error need no answer but may be cancelled; the authenticator closes the
/// prompt (<see cref="Closed"/>) once it no longer waits for it. Only the first answer counts.
/// </summary>
public sealed class WebViewAuthenticatorPromptEventArgs(ManagedWebEngine.Auth.AuthenticatorPrompt prompt,
    Action<ManagedWebEngine.Auth.AuthenticatorPromptAnswer> answer) : EventArgs
{
    private int _answered;
    private bool _deferred;

    /// <summary>What the authenticator asks.</summary>
    public AuthenticatorPromptKind Kind { get; } = prompt.Kind;

    /// <summary>The RP ID (the site's domain) the operation is for.</summary>
    public string RpId { get; } = prompt.RpId;

    /// <summary>True: the page registers a new credential (<c>navigator.credentials.create</c>); false: it signs in (<c>get</c>).</summary>
    public bool IsRegistration { get; } = prompt.Registration;

    /// <summary>PinNeeded: the PIN tries left before the key locks (-1 unknown).</summary>
    public int RetriesLeft { get; } = prompt.RetriesLeft;

    /// <summary>ChooseAccount: the key's accounts for the site (user handle, name, display name).</summary>
    public IReadOnlyList<ManagedWebEngine.Auth.UserEntity> Accounts { get; } = prompt.Accounts ?? [];

    /// <summary>Error: what went wrong, for the person.</summary>
    public string Message { get; } = prompt.Message;

    /// <summary>PinNeeded: the PIN the person entered.</summary>
    public string? Pin { get; set; }

    /// <summary>ChooseAccount: the index of the chosen account in <see cref="Accounts"/>; -1 none.</summary>
    public int Account { get; set; } = -1;

    /// <summary>True: the person cancelled; the page's call fails with NotAllowedError.</summary>
    public bool Cancel { get; set; }

    /// <summary>True once the prompt was answered.</summary>
    public bool IsAnswered => _answered != 0;

    /// <summary>True once the authenticator no longer waits for this prompt.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>Raised on the UI thread when the authenticator no longer waits for this prompt (key inserted or touched, timeout, abort): close the dialog.</summary>
    public event EventHandler? Closed;

    /// <summary>The handler answers later (e.g. when the person closed the host's dialog) by calling <see cref="Complete"/>.</summary>
    public void GetDeferral() => _deferred = true;

    /// <summary>Answers with <see cref="Pin"/> or <see cref="Account"/>, or cancels when <see cref="Cancel"/> is set or the PIN or account is missing.</summary>
    public void Complete()
    {
        if (Interlocked.Exchange(ref _answered, 1) == 0)
        {
            var cancelled = Cancel || (Kind == AuthenticatorPromptKind.PinNeeded && Pin is null)
                || (Kind == AuthenticatorPromptKind.ChooseAccount && (Account < 0 || Account >= Accounts.Count));
            answer(new ManagedWebEngine.Auth.AuthenticatorPromptAnswer(cancelled, cancelled ? null : Pin, cancelled ? -1 : Account));
        }
    }

    /// <summary>After the event: answers at once unless the handler deferred.</summary>
    internal void CompleteUnlessDeferred()
    {
        if (!_deferred)
        {
            Complete();
        }
    }

    internal void Close()
    {
        if (!IsClosed)
        {
            IsClosed = true;
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>The engine reported a fault, or talking to the engine failed unexpectedly.</summary>
public sealed class WebViewErrorEventArgs(string message, Exception? exception) : EventArgs
{
    /// <summary>A message for the person.</summary>
    public string Message { get; } = message;

    /// <summary>The exception, or null for a fault the engine reported.</summary>
    public Exception? Exception { get; } = exception;
}

/// <summary>A console line of the page: its level, text, and the script URL and line it came from (empty and 0 if unknown).</summary>
public sealed class WebViewConsoleMessageEventArgs(ConsoleLevel level, string text, string source, int line) : EventArgs
{
    public ConsoleLevel Level { get; } = level;

    public string Text { get; } = text;

    public string Source { get; } = source;

    public int Line { get; } = line;
}

/// <summary>The page's renderer process died or stopped responding (see <see cref="PageCrashed"/>); the view shows its crash page.</summary>
public sealed class WebViewCrashedEventArgs(PageCrashReason reason, string message) : EventArgs
{
    public PageCrashReason Reason { get; } = reason;

    /// <summary>The reason as the engine connection reported it (the exit code or the heartbeat timeout).</summary>
    public string Message { get; } = message;
}

/// <summary>The engine copied text to the clipboard (a copy in the page): the wrapper puts it on its window's clipboard.</summary>
public sealed class WebViewClipboardEventArgs(string text, string html = "") : EventArgs
{
    public string Text { get; } = text;

    /// <summary>The copied selection as an HTML fragment (#1423); empty for a text field's selection or plain text.</summary>
    public string Html { get; } = html;
}

/// <summary>The part a cid: URL names (#1458): its MIME type (e.g. "image/png"; null lets the engine sniff it) and its bytes.</summary>
public sealed record WebViewInlineResource(string? MimeType, byte[] Data);

/// <summary>What is on the window's clipboard (#1423): text, HTML (the fragment only, without CF_HTML's header) and files.</summary>
public sealed record WebViewClipboardContent(string Text, string Html, IReadOnlyList<ClipboardFile> Files);

/// <summary>
/// A page wants to read the clipboard (#1423): set <see cref="Allow"/> when the person agreed, in the handler or later through
/// <see cref="GetDeferral"/> and <see cref="Complete"/>. Not allowed, the page's promise rejects NotAllowedError.
/// </summary>
public sealed class WebViewClipboardReadEventArgs(string origin, Action<bool> answer) : EventArgs
{
    private int _answered;
    private bool _deferred;

    /// <summary>The serialized origin of the site that asks (e.g. https://example.com), to name it in the question.</summary>
    public string Origin { get; } = origin;

    /// <summary>True: the person allowed the site to read the clipboard this once.</summary>
    public bool Allow { get; set; }

    /// <summary>True once the request was answered.</summary>
    public bool IsAnswered => _answered != 0;

    /// <summary>The handler answers later (e.g. when the person closed the host's question) by calling <see cref="Complete"/>.</summary>
    public void GetDeferral() => _deferred = true;

    /// <summary>Answers with <see cref="Allow"/>.</summary>
    public void Complete()
    {
        if (Interlocked.Exchange(ref _answered, 1) == 0)
        {
            answer(Allow);
        }
    }

    /// <summary>After the event: answers at once unless the handler deferred.</summary>
    internal void CompleteUnlessDeferred()
    {
        if (!_deferred)
        {
            Complete();
        }
    }
}

/// <summary>
/// A site wants the camera, the microphone or the screen (#1504) and nothing is stored for it: ask the person and set
/// <see cref="Allow"/> (allow or block) and <see cref="Remember"/> (true: stored for the origin, so it is not asked again;
/// false: only this time), in the handler or later through <see cref="GetDeferral"/> and <see cref="Complete"/>. Not
/// allowed, the page is refused. For getUserMedia (#1506) <see cref="Devices"/> lists the cameras and microphones that fit the
/// page's constraints, the engine's pick of each kind first; the handler may let the person choose one per kind and name it
/// in <see cref="ChosenDevices"/>.
/// </summary>
public sealed class WebViewPermissionEventArgs(string origin, IReadOnlyList<PermissionKind> kinds, Action<bool, bool> answer,
    IReadOnlyList<CaptureDeviceChoice>? devices = null) : EventArgs
{
    private int _answered;
    private bool _deferred;

    /// <summary>The devices the person may choose from (getUserMedia), the engine's pick of each kind first; empty otherwise.</summary>
    public IReadOnlyList<CaptureDeviceChoice> Devices { get; } = devices ?? [];

    /// <summary>The ids of the chosen devices of <see cref="Devices"/>, at most one per kind; a kind without one: the engine's pick.</summary>
    public IList<string> ChosenDevices { get; } = [];

    /// <summary>The serialized origin of the site that asks (e.g. https://meet.example), a frame's own, to name it in the question.</summary>
    public string Origin { get; } = origin;

    /// <summary>What the site wants: one or more of camera, microphone and display capture.</summary>
    public IReadOnlyList<PermissionKind> Kinds { get; } = kinds;

    /// <summary>True: the person allowed it.</summary>
    public bool Allow { get; set; }

    /// <summary>True: the decision is stored for <see cref="Origin"/> (<see cref="WebViewCore.PermissionStore"/>); false: only this time.</summary>
    public bool Remember { get; set; }

    /// <summary>True once the request was answered.</summary>
    public bool IsAnswered => _answered != 0;

    /// <summary>The handler answers later (e.g. when the person closed the host's question) by calling <see cref="Complete"/>.</summary>
    public void GetDeferral() => _deferred = true;

    /// <summary>Answers with <see cref="Allow"/> and <see cref="Remember"/>.</summary>
    public void Complete()
    {
        if (Interlocked.Exchange(ref _answered, 1) == 0)
        {
            answer(Allow, Remember);
        }
    }

    /// <summary>After the event: answers at once unless the handler deferred.</summary>
    internal void CompleteUnlessDeferred()
    {
        if (!_deferred)
        {
            Complete();
        }
    }
}

/// <summary>
/// A site calls getDisplayMedia (#1515): the host lets the person choose a screen or a window (under Wayland the portal, under
/// X11 its own dialog, <c>ScreenCaptureSelector</c>), every time, and sets <see cref="Source"/> to the choice (null: cancelled,
/// the page gets NotAllowedError), at once or later through a deferral. <see cref="KeepAlive"/> is what keeps the choice open
/// (the portal's session with the PipeWire remote): the web view disposes it once the sharing ended. Without a handler the
/// page gets no source.
/// </summary>
public sealed class WebViewDisplayCaptureEventArgs(string origin, string cursor, Action<DisplayCaptureSource?, IAsyncDisposable?> answer,
    bool audio = false)
    : EventArgs
{
    private int _answered;
    private bool _deferred;

    /// <summary>The serialized origin of the site that wants to share the screen, to name it in the choice.</summary>
    public string Origin { get; } = origin;

    /// <summary>The page's cursor constraint: "always", "motion" or "never" (the portal's cursor mode).</summary>
    public string Cursor { get; } = cursor;

    /// <summary>
    /// The page asked for sound too (#1516): the host may offer the system's sound with the choice
    /// (<see cref="ScreenCapture.ScreenCaptureOptions.SystemAudio"/>, where <see cref="ScreenCapture.ScreenCaptureSelector.IsSystemAudioAvailable"/>).
    /// </summary>
    public bool Audio { get; } = audio;

    /// <summary>
    /// The person allowed the system's sound with <see cref="Source"/> (#1516); counts only when the page asked for sound
    /// (<see cref="Audio"/>). The page then gets an audio track of what the system plays, without the engine's own sound.
    /// </summary>
    public bool SystemAudio { get; set; }

    /// <summary>The chosen screen or window; null: nothing is shared.</summary>
    public DisplayCaptureSource? Source { get; set; }

    /// <summary>Disposed by the web view once the sharing of <see cref="Source"/> ended (or never started).</summary>
    public IAsyncDisposable? KeepAlive { get; set; }

    /// <summary>
    /// Sets <see cref="Source"/> to the choice of <c>ScreenCaptureSelector</c> or the Avalonia web view's dialog and
    /// <see cref="KeepAlive"/> to <paramref name="source"/> itself, so its portal session stays open while it is shared: the
    /// portal's PipeWire remote, an X11 window, or an X11 monitor as its area of the screen (window 0).
    /// </summary>
    public void SetSource(ScreenCapture.ScreenCaptureSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var surface = source.Kind == ScreenCapture.ScreenCaptureKind.Window ? DisplaySurface.Window : DisplaySurface.Monitor;
        var label = source is ScreenCapture.X11CaptureSource { Title.Length: > 0 } titled ? titled.Title
            : surface == DisplaySurface.Window ? "Fenster" : "Bildschirm";
        Source = source switch
        {
            ScreenCapture.PipeWireCaptureSource pipeWire => new DisplayCaptureSource(DisplayCaptureSourceKind.PipeWire, surface, label,
                Descriptor: pipeWire.RemoteDescriptor, NodeId: pipeWire.NodeId, Width: source.Width, Height: source.Height),
            ScreenCapture.X11CaptureSource x11 => new DisplayCaptureSource(DisplayCaptureSourceKind.X11, surface, label,
                Window: surface == DisplaySurface.Window ? (long)x11.Window : 0, Width: source.Width, Height: source.Height,
                X: surface == DisplaySurface.Window ? 0 : x11.X, Y: surface == DisplaySurface.Window ? 0 : x11.Y),
            _ => throw new ArgumentException($"Unknown source {source.GetType().Name}.", nameof(source)),
        };
        KeepAlive = source;
    }

    /// <summary>True once the request was answered.</summary>
    public bool IsAnswered => _answered != 0;

    /// <summary>The handler answers later (when the person chose) by calling <see cref="Complete"/>.</summary>
    public void GetDeferral() => _deferred = true;

    /// <summary>Answers with <see cref="Source"/> and <see cref="KeepAlive"/>.</summary>
    public void Complete()
    {
        if (Interlocked.Exchange(ref _answered, 1) == 0)
        {
            answer(Source is { } source && SystemAudio && Audio ? source with { SystemAudio = true } : Source, KeepAlive);
        }
    }

    /// <summary>After the event: answers at once unless the handler deferred.</summary>
    internal void CompleteUnlessDeferred()
    {
        if (!_deferred)
        {
            Complete();
        }
    }
}

/// <summary>
/// The person asked for a context menu (#1296): a right click, Shift+F10 or the context menu key, and the page did not cancel
/// its <c>contextmenu</c> event. The host shows its own menu at <see cref="X"/>, <see cref="Y"/> (view coordinates; for the
/// keyboard the focused element's top-left corner) with what is under it. A handler that showed a menu sets
/// <see cref="Handled"/>, so a later handler leaves it.
/// </summary>
public sealed class WebViewContextMenuRequestedEventArgs(double x, double y, string? linkUrl, string? linkText, string? mediaUrl,
    ContextMenuMediaKind mediaKind, string? selectionText, bool isEditable, string pageUrl, string frameUrl, long? selectedNodeId)
    : EventArgs
{
    /// <summary>The menu's position in the view, in view coordinates.</summary>
    public double X { get; } = x;

    public double Y { get; } = y;

    /// <summary>The absolute URL of the link under the pointer (the nearest <c>a href</c> or <c>area href</c>), null without.</summary>
    public string? LinkUrl { get; } = linkUrl;

    /// <summary>The link's text (an area's alt text), null without link.</summary>
    public string? LinkText { get; } = linkText;

    /// <summary>The current source of the image, video or audio under the pointer, null without.</summary>
    public string? MediaUrl { get; } = mediaUrl;

    /// <summary>The kind of media under the pointer, <see cref="ContextMenuMediaKind.None"/> without.</summary>
    public ContextMenuMediaKind MediaKind { get; } = mediaKind;

    /// <summary>The selected text (in a focused text field its selection), null without selection.</summary>
    public string? SelectionText { get; } = selectionText;

    /// <summary>The menu is over a text field that can be changed (cut, paste).</summary>
    public bool IsEditable { get; } = isEditable;

    /// <summary>The URL of the top-level document.</summary>
    public string PageUrl { get; } = pageUrl;

    /// <summary>The URL of the document under the pointer: an iframe's, or the page's.</summary>
    public string FrameUrl { get; } = frameUrl;

    /// <summary>
    /// The node for "Inspect", as the DevTools inspector knows it (its <c>SelectedNodeId</c>; an iframe's element for a node
    /// inside it); null in a cross-site iframe in its own renderer.
    /// </summary>
    public long? SelectedNodeId { get; } = selectedNodeId;

    public bool Handled { get; set; }
}

/// <summary>
/// "Continue as Firefox" was clicked on the engine's mask warning page for <see cref="Site"/> (#1275). Unless a handler sets
/// <see cref="Cancel"/>, the view adds the site to its mask list, and the page loads masked.
/// </summary>
public sealed class WebViewUserAgentMaskRequestedEventArgs(string site, string ownUserAgent, string maskUserAgent) : EventArgs
{
    /// <summary>The site (a scheme-less registrable domain, e.g. "example.com").</summary>
    public string Site { get; } = site;

    /// <summary>The engine's own User-Agent, as the warning page showed it.</summary>
    public string OwnUserAgent { get; } = ownUserAgent;

    /// <summary>The masked (Firefox) User-Agent, as the warning page showed it.</summary>
    public string MaskUserAgent { get; } = maskUserAgent;

    /// <summary>Set it and the site is not added to the mask list.</summary>
    public bool Cancel { get; set; }
}

/// <summary>The view's page began or ended sending the masked identity for <see cref="Site"/> (#1275).</summary>
public sealed class WebViewUserAgentMaskEventArgs(string site, string maskUserAgent) : EventArgs
{
    /// <summary>The site (a scheme-less registrable domain, e.g. "example.com").</summary>
    public string Site { get; } = site;

    /// <summary>The masked (Firefox) User-Agent the page sends, or sent until now.</summary>
    public string MaskUserAgent { get; } = maskUserAgent;
}

/// <summary>
/// The page asks for a new window (#1270): <c>window.open</c>, or a link or form with a target of another window. A handler
/// that opens one sets <see cref="NewWindow"/> to a new web view core (of any wrapper, not shown yet): the core takes it over
/// on the same connection (a page id of its own, the opener, the navigation to <see cref="Url"/>) and passes it its page's
/// messages. Left null, the request is declined and the page's popup reports <c>closed</c>.
/// </summary>
public sealed class WebViewNewWindowRequestedEventArgs(string url, string name, WindowFeatures features, bool noOpener, bool userGesture)
    : EventArgs
{
    /// <summary>The absolute URL the new window loads ("about:blank" for none).</summary>
    public string Url { get; } = url;

    /// <summary>The window's name ("" for <c>_blank</c>).</summary>
    public string Name { get; } = name;

    /// <summary>The size and position the page asked for, in CSS px (null: not given).</summary>
    public WindowFeatures Features { get; } = features;

    /// <summary>The new window has no <c>window.opener</c>.</summary>
    public bool NoOpener { get; } = noOpener;

    /// <summary>The request came from a click or key press (the engine blocks popups without one).</summary>
    public bool UserGesture { get; } = userGesture;

    /// <summary>The core of the new window; null declines it.</summary>
    public WebViewCore? NewWindow { get; set; }
}

/// <summary>
/// The page asks for files (#1273): <see cref="Accept"/> holds the tokens of the input's accept attribute in lower case (MIME
/// types such as "image/*", extensions such as ".png"; empty: any file), <see cref="Multiple"/> allows several files,
/// <see cref="Directory"/> asks for a folder. Answer exactly once, now or later, on any thread: <see cref="Choose"/> with
/// the local paths, <see cref="ChooseFolder"/> with a folder (its files are passed), or <see cref="Cancel"/>; further
/// answers are ignored. The engine reads only the files passed here.
/// </summary>
public sealed class WebViewFilePickerRequestedEventArgs : EventArgs
{
    private readonly Action<ChosenFile[]> _answer;
    private int _answered;

    internal WebViewFilePickerRequestedEventArgs(IReadOnlyList<string> accept, bool multiple, bool directory, Action<ChosenFile[]> answer)
    {
        Accept = accept;
        Multiple = multiple;
        Directory = directory;
        _answer = answer;
    }

    public IReadOnlyList<string> Accept { get; }

    public bool Multiple { get; }

    public bool Directory { get; }

    /// <summary>The chosen files by their full local paths; an empty list cancels.</summary>
    public void Choose(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Answer([.. paths.Select(path => new ChosenFile(Path.GetFullPath(path)))]);
    }

    /// <summary>The chosen folder: every file below it, with its path relative to the folder's parent (webkitRelativePath).</summary>
    public void ChooseFolder(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(full) ?? full;
        Answer([.. System.IO.Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(path => new ChosenFile(path, Path.GetRelativePath(parent, path).Replace(Path.DirectorySeparatorChar, '/')))]);
    }

    /// <summary>No file: the input keeps what it had, the page gets a cancel event.</summary>
    public void Cancel() => Answer([]);

    private void Answer(ChosenFile[] files)
    {
        if (Interlocked.Exchange(ref _answered, 1) == 0)
        {
            _answer(files);
        }
    }
}

/// <summary>
/// The state of find in page (#1297): <see cref="Matches"/> found, <see cref="ActiveMatchOrdinal"/> the active one from 1 (0
/// without matches), <see cref="FinalUpdate"/> true when the count is complete.
/// </summary>
public sealed class WebViewFindResultEventArgs(int matches, int activeMatchOrdinal, bool finalUpdate) : EventArgs
{
    public int Matches { get; } = matches;

    public int ActiveMatchOrdinal { get; } = activeMatchOrdinal;

    public bool FinalUpdate { get; } = finalUpdate;
}

/// <summary>The options of <see cref="WebViewCore.Find"/>: search forward (the default) or backward, and match case (off by default).</summary>
public sealed record FindOptions
{
    public bool Forward { get; init; } = true;

    public bool MatchCase { get; init; }
}

/// <summary>
/// The login forms of a frame of the page (#1392), for a password manager of the host: <see cref="Forms"/> replaces what the
/// frame <see cref="FrameId"/> reported before (empty: it has none any more). The fields' bounds are in view coordinates.
/// </summary>
public sealed class WebViewLoginFormsFoundEventArgs(string frameId, string frameOrigin, bool isSecure, IReadOnlyList<LoginForm> forms) : EventArgs
{
    /// <summary>The frame within the page.</summary>
    public string FrameId { get; } = frameId;

    /// <summary>The origin of the frame's document (a cross-site iframe's own); fill only with a login saved for it.</summary>
    public string FrameOrigin { get; } = frameOrigin;

    /// <summary>Whether the frame is a secure context.</summary>
    public bool IsSecure { get; } = isSecure;

    public IReadOnlyList<LoginForm> Forms { get; } = forms;
}

/// <summary>A field of a login form got the focus (#1392): the host may show its suggestions at the field's bounds (view coordinates).</summary>
public sealed class WebViewLoginFieldFocusedEventArgs(string formId, string frameOrigin, LoginField field) : EventArgs
{
    public string FormId { get; } = formId;

    public string FrameOrigin { get; } = frameOrigin;

    public LoginField Field { get; } = field;
}

/// <summary>
/// A passkey the authenticator offers for a waiting conditional request (#1427): its credential ID and its account. Choose it
/// with <see cref="WebViewCore.ChoosePasskeyAsync"/>.
/// </summary>
public sealed class WebViewPasskey(long requestId, byte[] credentialId, string userName, string displayName)
{
    internal long RequestId { get; } = requestId;

    public byte[] CredentialId { get; } = credentialId;

    public string UserName { get; } = userName;

    public string DisplayName { get; } = displayName;
}

/// <summary>
/// A field with <c>autocomplete="... webauthn"</c> got the focus while the page waits for a passkey (#1427, a conditional
/// <c>navigator.credentials.get</c>): the host offers <see cref="Passkeys"/> at <see cref="FieldBounds"/> (view coordinates),
/// next to its saved passwords, and calls <see cref="WebViewCore.ChoosePasskeyAsync"/> with the one the person chooses.
/// </summary>
public sealed class WebViewPasskeysOfferedEventArgs(string rpId, BoxRect fieldBounds, IReadOnlyList<WebViewPasskey> passkeys) : EventArgs
{
    /// <summary>The RP ID (the site) the passkeys belong to.</summary>
    public string RpId { get; } = rpId;

    public BoxRect FieldBounds { get; } = fieldBounds;

    public IReadOnlyList<WebViewPasskey> Passkeys { get; } = passkeys;
}

/// <summary>
/// The person submitted a login (#1392): the host may offer to save it. The values are the person's own (typed or filled by
/// the host); keep them out of logs.
/// </summary>
public sealed class WebViewLoginSubmittedEventArgs(LoginSubmitted login) : EventArgs
{
    public string FrameOrigin { get; } = login.FrameOrigin;

    public string ActionUrl { get; } = login.ActionUrl;

    public string? Username { get; } = login.Username;

    public string? Password { get; } = login.Password;

    public string? NewPassword { get; } = login.NewPassword;

    public LoginSubmissionKind Kind { get; } = login.Kind;

    public bool IsSecure { get; } = login.IsSecure;
}

/// <summary>
/// The page's fullscreen (#1507): <see cref="Fullscreen"/> true when an element of the page asks for fullscreen; the handler
/// shows its window in fullscreen (and hides its own bars), or sets <see cref="Cancel"/> to refuse it. False when the page
/// left fullscreen (<c>exitFullscreen()</c>, Esc, the element is gone): the handler restores its window.
/// </summary>
public sealed class WebViewFullscreenEventArgs(bool fullscreen) : EventArgs
{
    public bool Fullscreen { get; } = fullscreen;

    /// <summary>Refuses the page's request (only when <see cref="Fullscreen"/> is true): the page gets fullscreenerror.</summary>
    public bool Cancel { get; set; }
}
