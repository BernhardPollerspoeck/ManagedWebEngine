namespace ManagedWebEngine.Host;

// All messages are sealed records of plain data (design section 5): int, long, float, bool, string,
// enums of this assembly, other message records and arrays of them. No streams, delegates, interfaces or engine objects.

public readonly record struct PageId(int Value);

public readonly record struct NavigationId(long Value);

/// <summary>A download of a page (#1272), numbered by the engine.</summary>
public readonly record struct DownloadId(long Value);

/// <summary>Pixel format is always BGRA8 premultiplied.</summary>
public readonly record struct FrameBufferHandle(int BufferIndex, int Stride, long ByteLength);

public abstract record HostMessage(PageId Page);

public abstract record EngineMessage(PageId Page);

// Host to engine

/// <summary>
/// New page with a viewport in device pixels; every request of the page goes through Proxy, or directly when null. A popup the
/// host accepted (#1270) names the page that asked for it (<paramref name="Opener"/>) and the request
/// (<see cref="NewWindowRequested.RequestId"/>): in the same engine the new page becomes the window that <c>window.open</c>
/// returned, with its name and <c>window.opener</c>. An unknown opener or request makes a page without opener (as with noopener).
/// <paramref name="TopLevelUrl"/> is set by the process manager for a frame page (a cross-site iframe in a renderer of its own):
/// the URL of the top-level page that embeds it, whose site partitions the HTTP cache for all the frame page's requests (#1431).
/// <paramref name="Content"/> is the page's content policy (#1457, <see cref="SetContentPolicy"/>).
/// </summary>
public sealed record CreatePage(PageId Page, int Width, int Height, float DeviceScale, ProxySettings? Proxy = null,
    PageId? Opener = null, long? OpenerRequest = null, string? TopLevelUrl = null,
    ContentPolicy Content = ContentPolicy.Default) : HostMessage(Page);

/// <summary>
/// What a page may do with its content (#1457). Default: a page as in a browser. Mail (an HTML mail): no script runs (so
/// <c>noscript</c> shows), no remote content (http, https, ws, wss and file: URLs with a host other than localhost: images,
/// style sheets, fonts, media, iframes, icons, preloads) loads until the host sends <see cref="AllowRemoteContent"/> (the page
/// reports what it blocked with <see cref="RemoteContentBlocked"/>), and the engine never navigates by itself: every link
/// (also in an iframe and with any target) arrives as <see cref="LinkClicked"/>, every submitted form as
/// <see cref="FormSubmitted"/> and every declarative refresh as <see cref="NavigationRequested"/>. data: and blob: URLs and
/// the document the host navigates to always load.
/// </summary>
public enum ContentPolicy : byte { Default, Mail }

/// <summary>
/// The page's content policy (#1457): loads, links and forms follow it at once; a document already shown keeps its scripts,
/// the next one is parsed with the new policy.
/// </summary>
public sealed record SetContentPolicy(PageId Page, ContentPolicy Policy) : HostMessage(Page);

/// <summary>
/// The host releases the remote content of a page in <see cref="ContentPolicy.Mail"/> (#1457): it loads from now on, and a
/// document that blocked some loads again (a reload). The release holds until the host's next <see cref="Navigate"/> or
/// <see cref="LoadHtml"/>; reloads keep it.
/// </summary>
public sealed record AllowRemoteContent(PageId Page) : HostMessage(Page);

/// <summary>
/// The host's answer to <see cref="NewWindowRequested"/> when it opens no window (no handler, or the handler declined): the
/// window <c>window.open</c> returned reports <c>closed</c> from now on.
/// </summary>
public sealed record DeclineNewWindow(PageId Page, long RequestId) : HostMessage(Page);

/// <summary>The page's proxy from its next navigation (or reload) on; null connects directly. A running navigation keeps its proxy.</summary>
public sealed record SetProxy(PageId Page, ProxySettings? Proxy) : HostMessage(Page);

/// <summary>
/// Clears the engine's HTTP cache (#1431), shared by all its pages: all of it when <paramref name="Url"/> is null, otherwise the
/// responses of that URL's site and those stored for its pages, over http and https alike (e.g. "https://example.com" clears
/// example.com and www.example.com, also over http).
/// </summary>
public sealed record ClearHttpCache(PageId Page, string? Url = null) : HostMessage(Page);

/// <summary>Releases the page and its frame buffers.</summary>
public sealed record ClosePage(PageId Page) : HostMessage(Page);

/// <summary>
/// Starts a navigation; the host picks the id so it can match replies. Method is "GET" when null; a POST (a submitted form,
/// <see cref="FormSubmitted"/>) carries its Body and the body's ContentType (null: none). FramePolicy (#1425): only the
/// process manager sets it, on the navigations of a remote frame's page: the Permissions Policy its documents inherit
/// (<see cref="RemoteFrameChanged.FramePolicy"/>); the page keeps the last one it was given.
/// </summary>
public sealed record Navigate(PageId Page, NavigationId Navigation, string Url, string? Method = null, byte[]? Body = null,
    string? ContentType = null) : HostMessage(Page)
{
    public string? FramePolicy { get; init; }

    public bool Equals(Navigate? other) =>
        other is not null && base.Equals(other) && Navigation == other.Navigation && Url == other.Url && Method == other.Method
        && Body.AsSpan().SequenceEqual(other.Body) && ContentType == other.ContentType && FramePolicy == other.FramePolicy;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Navigation, Url, Method, Body?.Length, ContentType, FramePolicy);
}

/// <summary>
/// Shows Html as the page's document (#1458), without a URL to load it from; the host picks the id so it can match replies, as
/// for <see cref="Navigate"/>. The document's URL is about:blank and its origin is opaque (as Chrome's for such content);
/// relative URLs resolve against BaseUrl (a &lt;base&gt; element of Html wins), without one against about:blank, so they load
/// nothing. The navigation reports NavigationCommitted with the URL about:blank; a Reload shows the same Html again.
/// </summary>
public sealed record LoadHtml(PageId Page, NavigationId Navigation, string Html, string? BaseUrl = null) : HostMessage(Page);

/// <summary>
/// The host's answer to <see cref="InlineResourceRequested"/> with the same RequestId (#1458): the resource's MimeType (a
/// Content-Type, e.g. "image/png"; null leaves the decoder to sniff) and its bytes; Data null when the host has none, then the
/// load fails and an image stays empty. An unknown RequestId is ignored.
/// </summary>
public sealed record InlineResourceAnswered(PageId Page, long RequestId, string? MimeType, byte[]? Data) : HostMessage(Page)
{
    public bool Equals(InlineResourceAnswered? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && MimeType == other.MimeType
        && (Data is null ? other.Data is null : other.Data is not null && Data.AsSpan().SequenceEqual(other.Data));

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, MimeType, Data?.Length);
}

/// <summary>
/// The host's answer to <see cref="UnsafeUrlContinueRequested"/>: the person goes on to Url although the host's URL check
/// (EngineServices.UrlCheck) flagged it. The engine loads Url, without asking the check again, in every frame of the page that
/// shows its warning page for Url; for the top-level frame under the navigation that was blocked, so the host's history
/// entry stays. Without such a warning page nothing happens.
/// </summary>
public sealed record ContinueToUnsafeUrl(PageId Page, string Url) : HostMessage(Page);

/// <summary>
/// The host's answer to <see cref="CertificateErrorContinueRequested"/> (#1300): the person goes on to Url although the
/// certificate of Host is invalid. The engine accepts exactly the certificate with this SHA-256 fingerprint for Host until it
/// ends, and loads Url in every frame of the page that shows its certificate warning page for that certificate; for the
/// top-level frame under the navigation that was blocked. Without such a warning page, or for an HSTS host, nothing happens.
/// </summary>
public sealed record ContinueWithCertificateError(PageId Page, string Url, string Host, string Sha256Fingerprint) : HostMessage(Page);

/// <summary>
/// The engine-wide mask list the host keeps (#1274): the sites (scheme-less registrable domains, e.g. "example.com") whose
/// pages are sent the masked (Firefox) identity. The complete list, sent to each page at creation and on every change. A page
/// whose top-level document belongs to a listed site sends the masked User-Agent with every request (subresources, iframes and
/// third-party hosts too) and reports <see cref="UserAgentMaskActive"/>; a site that leaves the list ends it
/// (<see cref="UserAgentMaskEnded"/>). A page that shows the mask warning page for a site that enters the list loads the warning
/// page's URL masked.
/// </summary>
public sealed record SetUserAgentMasks(PageId Page, UserAgentMaskSite[] Sites) : HostMessage(Page)
{
    public bool Equals(SetUserAgentMasks? other) => other is not null && base.Equals(other) && Sites.AsSpan().SequenceEqual(other.Sites);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Sites.Length);
}

/// <summary>A site of <see cref="SetUserAgentMasks"/>: a scheme-less registrable domain, e.g. "example.com".</summary>
public readonly record struct UserAgentMaskSite(string Site);

/// <summary>
/// Marks the page as the split view's mask test page (#1274): while Enabled, every request of the page carries the masked
/// identity, whatever its site, and the page sends none of the mask events. Set before its first navigation.
/// </summary>
public sealed record SetUserAgentMaskTest(PageId Page, bool Enabled) : HostMessage(Page);

/// <summary>
/// Shows the engine's mask warning page (#1274) in the top-level frame for the current document's URL and site, in place:
/// no navigation, the host's history entry stays. Its buttons send <see cref="UserAgentMaskRequested"/> ("Continue as
/// Firefox") or load the URL again with the own identity ("Cancel").
/// </summary>
public sealed record ShowUserAgentMaskWarning(PageId Page) : HostMessage(Page);

/// <summary>
/// The host's answer to <see cref="JavaScriptDialogRequested"/> with the same RequestId (#1271): Accepted is OK (alert, confirm,
/// prompt) or Leave (beforeunload), false is Cancel or Stay; Text is the text a prompt returns (null: the dialog's default text).
/// Until it arrives the calling script and the page's other tasks wait. An unknown RequestId is ignored.
/// </summary>
public sealed record JavaScriptDialogClosed(PageId Page, long RequestId, bool Accepted, string? Text = null) : HostMessage(Page);

/// <summary>
/// The host's answer to <see cref="AuthenticationRequested"/> with the same RequestId (#1299): the user name and password to
/// retry with, or Cancelled (the 401 page of the server is shown). An unknown RequestId is ignored.
/// </summary>
public sealed record AuthenticationAnswered(PageId Page, long RequestId, bool Cancelled, string UserName = "", string Password = "")
    : HostMessage(Page);

/// <summary>
/// The host's answer to <see cref="WebAuthnRequested"/> with the same RequestId (#1386). Error null: success, with the
/// credential (Create: CredentialId, AttestationObject, Transports, Attachment "platform" or "cross-platform", ResidentKey for
/// credProps; Get: CredentialId, AuthenticatorData, Signature, UserHandle, Attachment) or Available
/// (IsUserVerifyingPlatformAuthenticatorAvailable). Otherwise Error is the DOMException's name (NotAllowedError,
/// InvalidStateError, NotSupportedError, ConstraintError, AbortError) and ErrorMessage its message. An unknown RequestId is
/// ignored.
/// </summary>
public sealed record WebAuthnAnswered(PageId Page, long RequestId, string? Error = null, string ErrorMessage = "",
    byte[]? CredentialId = null, byte[]? AttestationObject = null, byte[]? AuthenticatorData = null, byte[]? Signature = null,
    byte[]? UserHandle = null, WebAuthnTransports Transports = WebAuthnTransports.None, string? Attachment = null,
    bool Available = false, bool? ResidentKey = null) : HostMessage(Page)
{
    public bool Equals(WebAuthnAnswered? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Error == other.Error && ErrorMessage == other.ErrorMessage
        && WebAuthnCredentialDescriptor.Same(CredentialId, other.CredentialId)
        && WebAuthnCredentialDescriptor.Same(AttestationObject, other.AttestationObject)
        && WebAuthnCredentialDescriptor.Same(AuthenticatorData, other.AuthenticatorData)
        && WebAuthnCredentialDescriptor.Same(Signature, other.Signature) && WebAuthnCredentialDescriptor.Same(UserHandle, other.UserHandle)
        && Transports == other.Transports && Attachment == other.Attachment && Available == other.Available && ResidentKey == other.ResidentKey;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Error);
}

/// <summary>
/// The host wants to close the page (#1271): the engine fires <c>beforeunload</c> first and answers with
/// <see cref="CloseAllowed"/>, after which the host sends <see cref="ClosePage"/>, or with <see cref="CloseCancelled"/> when the
/// page asked to stay and the person chose Stay. <see cref="ClosePage"/> alone closes the page without asking.
/// </summary>
public sealed record RequestClose(PageId Page) : HostMessage(Page);

/// <summary>Navigates to the current URL again; a document loaded by a POST is posted again with the same body.</summary>
public sealed record Reload(PageId Page, NavigationId Navigation) : HostMessage(Page);

/// <summary>Cancels the running navigation and outstanding loads.</summary>
public sealed record Stop(PageId Page) : HostMessage(Page);

/// <summary>New viewport size in device pixels and device pixel ratio.</summary>
public sealed record Resize(PageId Page, int Width, int Height, float DeviceScale) : HostMessage(Page);

/// <summary>Mouse and pen; X and Y in device px.</summary>
public sealed record PointerInput(PageId Page, PointerAction Action, float X, float Y, MouseButton Button, MouseButtons Buttons,
    Modifiers Modifiers, long TimestampMs) : HostMessage(Page)
{
    /// <summary>
    /// The host's number of this input (#1460), increasing per page over all inputs; 0 when the host does not number its
    /// inputs. The engine reports the last one it processed with each frame (<see cref="FrameReady.InputSequence"/>).
    /// </summary>
    public long Sequence { get; init; }
}

/// <summary>
/// Scroll wheel and touchpad. Smooth (#1459): a wheel click the engine animates in a short ease-out, as Chrome does; false
/// for deltas that apply at once (a touchpad's precise ones, a host that turned the animation off).
/// </summary>
public sealed record WheelInput(PageId Page, float X, float Y, float DeltaX, float DeltaY, WheelDeltaMode Mode, Modifiers Modifiers,
    long TimestampMs, bool Smooth = false) : HostMessage(Page)
{
    /// <summary>
    /// The host's number of this input (#1460), increasing per page over all inputs; 0 when the host does not number its
    /// inputs. The engine reports the last one it processed with each frame (<see cref="FrameReady.InputSequence"/>).
    /// </summary>
    public long Sequence { get; init; }
}

/// <summary>Keys, with DOM KeyboardEvent names (key, code) so no host key enum leaks in.</summary>
public sealed record KeyInput(PageId Page, KeyAction Action, string Key, string Code, Modifiers Modifiers, bool Repeat,
    long TimestampMs) : HostMessage(Page)
{
    /// <summary>
    /// The host's number of this input (#1460), increasing per page over all inputs; 0 when the host does not number its
    /// inputs. The engine reports the last one it processed with each frame (<see cref="FrameReady.InputSequence"/>).
    /// </summary>
    public long Sequence { get; init; }
}

/// <summary>Committed text (after IME).</summary>
public sealed record TextInput(PageId Page, string Text) : HostMessage(Page)
{
    /// <summary>
    /// The host's number of this input (#1460), increasing per page over all inputs; 0 when the host does not number its
    /// inputs. The engine reports the last one it processed with each frame (<see cref="FrameReady.InputSequence"/>).
    /// </summary>
    public long Sequence { get; init; }
}

/// <summary>
/// The user pasted (Ctrl+V): Text is the text on the host's clipboard (the engine owns no clipboard), Html its HTML (#1423;
/// empty when the clipboard holds none, the fragment only, without CF_HTML's header) and Files the files on it (images as
/// image/png). The engine fires a cancelable <c>paste</c> event whose clipboardData holds them; unless a listener cancels it,
/// a text field takes Text, an editing host the sanitized Html (Text without Html, and in a plaintext-only host).
/// </summary>
public sealed record PasteText(PageId Page, string Text, string Html = "", ClipboardFile[]? Files = null) : HostMessage(Page)
{
    public bool Equals(PasteText? other) =>
        other is not null && base.Equals(other) && Text == other.Text && Html == other.Html && WebAuthnCredentialDescriptor.Same(Files, other.Files);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Text, Html, Files?.Length);
}

/// <summary>
/// A drag from the operating system over the view (#1424): Enter, Over (every move), Leave and Drop, each with the local
/// paths of the dragged files (Paths; folders left out) and the dragged text, if any. X and Y are the point in the view in
/// device px (as <see cref="PointerInput"/>), Allowed the effects the source permits. While the drag moves the page sees
/// only the files' names and types; on Drop the engine reads them as for <see cref="FilesChosen"/> (a sandboxed renderer
/// through the network process, which the host grants exactly these files) and fires the page's drop with them. The engine
/// answers with <see cref="DropEffectChanged"/>.
/// </summary>
public sealed record ExternalDrag(PageId Page, ExternalDragAction Action, float X, float Y, DragEffects Allowed, Modifiers Modifiers = Modifiers.None,
    string Text = "", ChosenFile[]? Paths = null) : HostMessage(Page)
{
    public bool Equals(ExternalDrag? other) =>
        other is not null && base.Equals(other) && Action == other.Action && X == other.X && Y == other.Y && Allowed == other.Allowed
        && Modifiers == other.Modifiers && Text == other.Text && (Paths ?? []).AsSpan().SequenceEqual(other.Paths ?? []);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Action, X, Y, Allowed, Text, Paths?.Length);
}

/// <summary>A file on the clipboard (#1423): its name, MIME type (an image as "image/png") and bytes.</summary>
public readonly record struct ClipboardFile(string Name, string Type, byte[] Data)
{
    public bool Equals(ClipboardFile other) => Name == other.Name && Type == other.Type && WebAuthnCredentialDescriptor.Same(Data, other.Data);

    public override int GetHashCode() => HashCode.Combine(Name, Type, Data?.Length);
}

/// <summary>
/// The host's answer to <see cref="FullscreenRequested"/> with Fullscreen true (#1507): Granted true when the window is
/// (being) shown in fullscreen, so the element becomes the fullscreen element (fullscreenchange); false refuses it
/// (fullscreenerror, the promise rejects). An answer without a request is ignored.
/// </summary>
public sealed record FullscreenAnswered(PageId Page, bool Granted) : HostMessage(Page);

/// <summary>
/// The host left fullscreen by itself (#1507: the person pressed Esc in the host, or restored the window): the page fully
/// exits fullscreen (fullscreenchange) without asking the host again.
/// </summary>
public sealed record ExitFullscreen(PageId Page) : HostMessage(Page);

/// <summary>
/// The host's answer to <see cref="ClipboardReadRequested"/> with the same RequestId (#1423): Allowed false when the person
/// refused (the page's promise rejects NotAllowedError); otherwise the clipboard's Text, Html (the fragment only) and Files.
/// An unknown RequestId is ignored.
/// </summary>
public sealed record ClipboardReadAnswered(PageId Page, long RequestId, bool Allowed, string Text = "", string Html = "",
    ClipboardFile[]? Files = null) : HostMessage(Page)
{
    public bool Equals(ClipboardReadAnswered? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Allowed == other.Allowed && Text == other.Text
        && Html == other.Html && WebAuthnCredentialDescriptor.Same(Files, other.Files);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Allowed, Text, Html, Files?.Length);
}

/// <summary>
/// An IME composition in progress (#1384): Text is the whole composition text as the IME shows it now (empty when the
/// person deleted it all), SelectionStart and SelectionEnd the IME's caret or selection inside it, in UTF-16 code units of
/// Text. The first update starts the composition at the focused text field's selection; every update replaces the
/// composition text in the field, shown underlined. The engine fires compositionstart once, then compositionupdate,
/// beforeinput and input (insertCompositionText, isComposing true) per update.
/// </summary>
public sealed record CompositionUpdate(PageId Page, string Text, int SelectionStart, int SelectionEnd) : HostMessage(Page);

/// <summary>
/// The IME committed the composition with Text (#1384): it replaces the composition text, the caret goes after it, and
/// compositionend follows the final input. Without a composition in progress it is inserted as typed text.
/// </summary>
public sealed record CompositionCommit(PageId Page, string Text) : HostMessage(Page);

/// <summary>The IME canceled the composition (Esc, #1384): the field gets back its text and selection from before it.</summary>
public sealed record CompositionCancel(PageId Page) : HostMessage(Page);

/// <summary>Scrolls the viewport so its top left corner is at X, Y of the document in CSS px (clamped by the engine).</summary>
public sealed record ScrollTo(PageId Page, float X, float Y) : HostMessage(Page);

/// <summary>Asks for the page as text; the engine answers with <see cref="PageText"/> carrying the same RequestId.</summary>
public sealed record GetPageText(PageId Page, long RequestId) : HostMessage(Page);

/// <summary>
/// Find in page (#1297): searches the rendered text of the page and its same-process iframes, in document order, for Text
/// (white space collapsed as rendered; case-insensitive unless MatchCase). All matches are highlighted and the active one
/// is scrolled into view. FindNext false starts a search (the same text as the last search keeps its active match), true
/// moves the active match by one in the direction of Forward, wrapping around at the ends. The engine answers with
/// <see cref="FindResult"/>, and again whenever the count changes while the search is on (the page's text changed). An empty
/// Text ends the search like <see cref="StopFind"/> without a selection.
/// </summary>
public sealed record Find(PageId Page, string Text, bool Forward, bool MatchCase, bool FindNext) : HostMessage(Page);

/// <summary>Ends find in page: the highlights go away; with KeepSelection the active match becomes the page's text selection.</summary>
public sealed record StopFind(PageId Page, bool KeepSelection) : HostMessage(Page);

/// <summary>The host is done with the frame's buffer; the engine may reuse it and may send the next frame.</summary>
public sealed record FrameAck(PageId Page, long FrameId) : HostMessage(Page);

/// <summary>The host is done with a Picture-in-Picture frame's buffer (#1508); the engine may send the window's next frame.</summary>
public sealed record PictureInPictureFrameAck(PageId Page, long FrameId) : HostMessage(Page);

/// <summary>
/// A control of the host's Picture-in-Picture window was used (#1508): play or pause the video, back to the tab (the video
/// leaves Picture-in-Picture and keeps playing) or close (it leaves Picture-in-Picture and pauses, as in Chrome). The engine
/// fires leavepictureinpicture for the last two.
/// </summary>
public sealed record PictureInPictureControl(PageId Page, PictureInPictureAction Action) : HostMessage(Page);

public enum PictureInPictureAction : byte
{
    Play,
    Pause,
    BackToTab,
    Close,
}

/// <summary>The person resized the host's Picture-in-Picture window (#1508): its size in CSS px; the engine fires resize at the PictureInPictureWindow.</summary>
public sealed record PictureInPictureResized(PageId Page, int Width, int Height) : HostMessage(Page);

/// <summary>
/// The host drew a frame that shows new input (#1460): <paramref name="InputSequence"/> is the frame's
/// <see cref="FrameReady.InputSequence"/>, <paramref name="HostMs"/> the time from the arrival of the first frame with that
/// input at the host to its drawing. The engine counts it into the host part of the input latency
/// (<see cref="PerformanceMetricsReported.InputLatencies"/>). Hosts send it only for frames with new input.
/// </summary>
public sealed record FramePresented(PageId Page, long FrameId, long InputSequence, float HostMs) : HostMessage(Page);

/// <summary>Asks for the current document as HTML; the engine answers with <see cref="DocumentSerialized"/> and the same id.</summary>
public sealed record SerializeDocument(PageId Page, long RequestId) : HostMessage(Page);

/// <summary>
/// Asks for the page's accessibility tree; the engine answers with <see cref="AccessibilityTree"/> carrying the same RequestId,
/// and from then on sends <see cref="AccessibilityTreeChanged"/> after a rendering update that changed the tree.
/// </summary>
public sealed record GetAccessibilityTree(PageId Page, long RequestId) : HostMessage(Page);

/// <summary>
/// Performs an action on a node of the accessibility tree (an <see cref="AccessibilityNode.Id"/>); unknown ids are ignored.
/// Its effects arrive as the usual messages (<see cref="LinkClicked"/>, <see cref="AccessibilityTreeChanged"/>, frames).
/// </summary>
public sealed record PerformAccessibilityAction(PageId Page, int Node, AccessibilityAction Action) : HostMessage(Page);

/// <summary>
/// Chooses options of the select node <paramref name="Node"/> (an <see cref="AccessibilityNode.Id"/>) as a user does: every
/// choice names an option by its value or, when no option has that value, by its label (its text); a single select takes the
/// one choice, a multiple select exactly the options chosen. The engine fires <c>input</c> and <c>change</c> at the select
/// when its selection changed and answers with <see cref="OptionsSelected"/> and the same RequestId.
/// </summary>
public sealed record SelectOptions(PageId Page, long RequestId, int Node, OptionChoice[] Choices) : HostMessage(Page)
{
    public bool Equals(SelectOptions? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Node == other.Node
        && Choices.AsSpan().SequenceEqual(other.Choices);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Node, Choices.Length);
}

/// <summary>An option of a select, named by <paramref name="Text"/>: its value, or else its label.</summary>
public readonly record struct OptionChoice(string Text);

/// <summary>
/// The answer to <see cref="FilePickerRequested"/> with the same RequestId (#1273): the local paths of the files the user chose,
/// in order; empty when the choice was cancelled (also the answer of a host without a picker). For a folder choice every file
/// below the chosen folder. The engine reads the files through its file access (a sandboxed renderer through the network
/// process, which the host grants exactly these files), fills the input and fires <c>input</c> and <c>change</c>; on cancel
/// it fires <c>cancel</c> and the input keeps its files.
/// </summary>
public sealed record FilesChosen(PageId Page, long RequestId, ChosenFile[] Paths) : HostMessage(Page)
{
    public bool Equals(FilesChosen? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Paths.AsSpan().SequenceEqual(other.Paths);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Paths.Length);
}

/// <summary>A chosen file of <see cref="FilesChosen"/> by its local path; for a folder choice also its path relative to the
/// chosen folder's parent with '/' separators (<c>webkitRelativePath</c>), else empty.</summary>
public readonly record struct ChosenFile(string Path, string RelativePath = "");

/// <summary>
/// Evaluates an expression in the page's script realm for a tool (CDP Runtime.evaluate); answered by
/// <see cref="ScriptEvaluated"/> with the same request id. <paramref name="AwaitPromise"/> waits for a returned promise.
/// </summary>
public sealed record EvaluateScript(PageId Page, long RequestId, string Expression, bool ReturnByValue, bool AwaitPromise,
    string? ObjectGroup) : HostMessage(Page);

/// <summary>
/// Calls a function, given as its source, with a remote object or value as <c>this</c> and the arguments (CDP
/// Runtime.callFunctionOn); answered by <see cref="ScriptEvaluated"/> with the same request id.
/// </summary>
public sealed record CallScriptFunction(PageId Page, long RequestId, string FunctionDeclaration, RemoteArgument This,
    RemoteArgument[] Arguments, bool ReturnByValue, bool AwaitPromise, string? ObjectGroup) : HostMessage(Page)
{
    public bool Equals(CallScriptFunction? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && FunctionDeclaration == other.FunctionDeclaration
        && This == other.This && Arguments.AsSpan().SequenceEqual(other.Arguments) && ReturnByValue == other.ReturnByValue
        && AwaitPromise == other.AwaitPromise && ObjectGroup == other.ObjectGroup;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, FunctionDeclaration, This, Arguments.Length);
}

/// <summary>The properties of a remote object (CDP Runtime.getProperties); answered by <see cref="RemoteProperties"/>.</summary>
public sealed record GetRemoteProperties(PageId Page, long RequestId, string ObjectId, bool OwnProperties) : HostMessage(Page);

/// <summary>Releases a remote object (<paramref name="ObjectId"/>) or all of an object group (<paramref name="ObjectGroup"/>).</summary>
public sealed record ReleaseRemoteObjects(PageId Page, string? ObjectId, string? ObjectGroup) : HostMessage(Page);

/// <summary>
/// The scripts to run in every new document of the page before its own scripts (CDP
/// Page.addScriptToEvaluateOnNewDocument); replaces the previous list.
/// </summary>
public sealed record SetInitScripts(PageId Page, InitScript[] Scripts) : HostMessage(Page)
{
    public bool Equals(SetInitScripts? other) => other is not null && base.Equals(other) && Scripts.AsSpan().SequenceEqual(other.Scripts);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Scripts.Length);
}

/// <summary>A script of <see cref="SetInitScripts"/>: its source text.</summary>
public readonly record struct InitScript(string Source);

/// <summary>
/// The host went back or forward (or <c>history.go</c>) to an entry of its history that the shown document added itself
/// (<see cref="HistoryEntryChanged"/>): the engine does not load anything, it sets the document's URL to Url and
/// <c>history.state</c> to State (the serialized state of the entry, null for none) and fires <c>popstate</c>, and
/// <c>hashchange</c> when only the fragment changed. An entry of another document is reached with <see cref="Navigate"/>.
/// </summary>
public sealed record PopState(PageId Page, string Url, string? State) : HostMessage(Page);

/// <summary>
/// The number of entries in the host's session history of the page (<c>history.length</c>), sent whenever it changes. The
/// engine assumes 1 until the host sends it.
/// </summary>
public sealed record SetHistoryLength(PageId Page, int Length) : HostMessage(Page);

/// <summary>
/// The host takes the download of <see cref="DownloadStarted"/> (#1272): the engine sends its bytes as <see cref="DownloadData"/>
/// chunks, then <see cref="DownloadFinished"/>.
/// </summary>
public sealed record AcceptDownload(PageId Page, DownloadId Download) : HostMessage(Page);

/// <summary>
/// The host refuses the download of <see cref="DownloadStarted"/>, or stops it while it runs (#1272): the engine sends no more
/// data and ends it with <see cref="DownloadFinished"/> (Failed, "Cancelled."). The page keeps its document.
/// </summary>
public sealed record CancelDownload(PageId Page, DownloadId Download) : HostMessage(Page);

/// <summary>
/// The host asks for <paramref name="Url"/> as a download (#1296, "Save image as"): the engine fetches it for the page's
/// document and reports it as <see cref="DownloadStarted"/>, as an <c>&lt;a download&gt;</c>; a failed fetch goes to the console.
/// </summary>
public sealed record DownloadUrl(PageId Page, string Url) : HostMessage(Page);

// Engine to host

/// <summary>
/// The page offers a file for download (#1272): a navigation response with <c>Content-Disposition: attachment</c> or of a content
/// type the engine neither renders nor shows, or an <c>&lt;a download&gt;</c>. SuggestedFileName is sanitised (from
/// Content-Disposition, else from the URL); TotalBytes is null when unknown. The engine waits for <see cref="AcceptDownload"/>
/// or <see cref="CancelDownload"/>; the page stays on its document.
/// </summary>
public sealed record DownloadStarted(PageId Page, DownloadId Download, string Url, string SuggestedFileName, string MimeType,
    long? TotalBytes) : EngineMessage(Page);

/// <summary>A chunk of an accepted download's bytes (#1272), at most <see cref="MaxChunk"/> bytes, in order.</summary>
public sealed record DownloadData(PageId Page, DownloadId Download, byte[] Chunk) : EngineMessage(Page)
{
    /// <summary>The largest chunk: 64 KiB.</summary>
    public const int MaxChunk = 64 * 1024;

    public bool Equals(DownloadData? other) =>
        other is not null && base.Equals(other) && Download == other.Download && Chunk.AsSpan().SequenceEqual(other.Chunk);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Download, Chunk.Length);
}

/// <summary>
/// The download ended (#1272): all data sent (Failed false), or it failed or was cancelled (Failed true, Reason says why).
/// Always the last message of a download, also after <see cref="CancelDownload"/>.
/// </summary>
public sealed record DownloadFinished(PageId Page, DownloadId Download, bool Failed, string Reason) : EngineMessage(Page);

/// <summary>
/// Prints the page to a PDF (#1301): the engine fires beforeprint, lays the document out for print (media type print, the
/// @page rules) on pages of the paper (CSS px; Landscape turns it) unless the page's @page size names one, with the margins
/// (CSS px; null takes the page's @page margin, else 1 cm), scaled by Scale (0.1 to 2), with background colours and images
/// only if Backgrounds, writes the pages of PageRanges ("1-3, 5"; empty: all) and fires afterprint. The answer is
/// <see cref="PrintData"/> chunks, then <see cref="PrintFinished"/>.
/// </summary>
public sealed record PrintToPdf(PageId Page, long RequestId, float PaperWidth, float PaperHeight, bool Landscape, float? MarginTop,
    float? MarginRight, float? MarginBottom, float? MarginLeft, float Scale, bool Backgrounds, string PageRanges) : HostMessage(Page)
{
    /// <summary>
    /// The system print dialog (#1304): 0 (default) answers with the PDF; above 0 the same pages are painted as pixels at
    /// this many device pixels per CSS px (the printer's DPI / 96) and sent as <see cref="PrintBand"/>s instead of
    /// <see cref="PrintData"/>, then <see cref="PrintFinished"/>.
    /// </summary>
    public float RasterScale { get; init; }

    /// <summary>
    /// Headers and footers as in Chrome (#1455): the date (<see cref="HeaderDate"/>) and the document's title at the top, its
    /// URL and "page/pages" at the bottom of every page, in the page margins; left out where a margin is too small, and on an
    /// edge where the page's own @page margin boxes are.
    /// </summary>
    public bool HeadersAndFooters { get; init; }

    /// <summary>The date of the headers, formatted by the host in its culture; null or empty leaves it out.</summary>
    public string? HeaderDate { get; init; }

    /// <summary>
    /// The print preview (#1456): null (default) prints; otherwise the pages of the preview to paint, 1-based page numbers
    /// of the document as in PageRanges ("2-4"; empty: all), of those PageRanges selects. They are painted as for printing
    /// and sent as <see cref="PrintBand"/>s at RasterScale (1 when 0), then <see cref="PrintFinished"/> with the document's
    /// TotalPages; a selection without pages is no error. The first preview request of a document fires beforeprint and
    /// opens its preview session, the next ones and printing during the session fire nothing; afterprint fires at
    /// <see cref="EndPrintPreview"/>. matchMedia('print') matches during the session.
    /// </summary>
    public string? PreviewPages { get; init; }
}

/// <summary>
/// Ends the print preview session of the page's document (#1456): the engine fires afterprint and matchMedia('print') stops
/// matching. Nothing happens without an open session.
/// </summary>
public sealed record EndPrintPreview(PageId Page) : HostMessage(Page);

/// <summary>
/// Rows of a printed page as pixels (#1304), for <see cref="PrintToPdf"/> with a RasterScale: page PageIndex (0-based among
/// the written pages) is Width x Height device pixels; Pixels are its rows from Top on, BGRA8 premultiplied, Width * 4 bytes
/// each, at most <see cref="MaxBytes"/>. The bands of a page come in order; the last one ends at Height.
/// </summary>
public sealed record PrintBand(PageId Page, long RequestId, int PageIndex, int Width, int Height, int Top, byte[] Pixels) : EngineMessage(Page)
{
    /// <summary>The page's 1-based number in the document (#1456).</summary>
    public int PageNumber { get; init; }

    /// <summary>The page's width in CSS px (#1456), its @page size or the paper; Width is it times RasterScale, rounded up.</summary>
    public float PageWidth { get; init; }

    /// <summary>The page's height in CSS px (#1456); Height is it times RasterScale, rounded up.</summary>
    public float PageHeight { get; init; }

    /// <summary>The largest band: 4 MiB.</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    public bool Equals(PrintBand? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && PageIndex == other.PageIndex && Width == other.Width
        && Height == other.Height && Top == other.Top && PageNumber == other.PageNumber && PageWidth == other.PageWidth
        && PageHeight == other.PageHeight && Pixels.AsSpan().SequenceEqual(other.Pixels);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, PageIndex, Top, Pixels.Length);
}

/// <summary>A chunk of a PDF of <see cref="PrintToPdf"/> (#1301), at most <see cref="MaxChunk"/> bytes, in order.</summary>
public sealed record PrintData(PageId Page, long RequestId, byte[] Chunk) : EngineMessage(Page)
{
    /// <summary>The largest chunk: 64 KiB.</summary>
    public const int MaxChunk = 64 * 1024;

    public bool Equals(PrintData? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Chunk.AsSpan().SequenceEqual(other.Chunk);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Chunk.Length);
}

/// <summary>
/// The end of a <see cref="PrintToPdf"/> (#1301): PageCount pages written (Error null), or Error says why nothing was
/// (no document, invalid page ranges, a crashed renderer). Always the last message of the request.
/// </summary>
public sealed record PrintFinished(PageId Page, long RequestId, int PageCount, string? Error) : EngineMessage(Page)
{
    /// <summary>
    /// The pages of the document in this print layout (#1456), whichever PageRanges or the preview select; 0 when it was not
    /// laid out (no document, invalid page ranges, a crashed renderer).
    /// </summary>
    public int TotalPages { get; init; }
}

/// <summary>The page's script called window.print() (#1301): the host may print it, e.g. with <see cref="PrintToPdf"/>.</summary>
public sealed record PrintRequested(PageId Page) : EngineMessage(Page);

/// <summary>The page exists and accepts messages.</summary>
public sealed record PageCreated(PageId Page) : EngineMessage(Page);

public sealed record NavigationStarted(PageId Page, NavigationId Navigation, string Url) : EngineMessage(Page);

/// <summary>
/// The new document replaces the old one; Url after redirects. CertificateErrorAllowed (#1300): the document came over a
/// connection whose invalid certificate the person accepted on the certificate warning page, so the page is not secure.
/// </summary>
public sealed record NavigationCommitted(PageId Page, NavigationId Navigation, string Url, int HttpStatus) : EngineMessage(Page)
{
    public bool CertificateErrorAllowed { get; init; }
}

/// <summary>The engine shows nothing new; the host shows the error.</summary>
public sealed record NavigationFailed(PageId Page, NavigationId Navigation, string Url, NavigationError Error, string Message)
    : EngineMessage(Page);

/// <summary>Interactive: document parsed and first frame painted; Complete: style sheets and images done.</summary>
public sealed record LoadStateChanged(PageId Page, NavigationId Navigation, LoadState State) : EngineMessage(Page);

public sealed record TitleChanged(PageId Page, string Title) : EngineMessage(Page);

/// <summary>
/// The page's icon (#1298): the chosen icon of its link elements (rel contains icon) or /favicon.ico, decoded and scaled to at
/// most 64 px, as PNG bytes; <paramref name="Url"/> is the icon's URL. Sent again when a script changes the icon links. A page
/// without an icon sends none; the host drops the icon when a navigation commits.
/// </summary>
public sealed record FaviconChanged(PageId Page, string Url, byte[] Png) : EngineMessage(Page)
{
    public bool Equals(FaviconChanged? other) =>
        other is not null && base.Equals(other) && Url == other.Url && Png.AsSpan().SequenceEqual(other.Png);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Url, Png.Length);
}

/// <summary>A new frame; pixels via <see cref="IFrameBuffers.GetPixels"/>.</summary>
public sealed record FrameReady(PageId Page, long FrameId, int Width, int Height, float DeviceScale, FrameBufferHandle Buffer)
    : EngineMessage(Page)
{
    /// <summary>
    /// The places of protected surfaces that never reach the engine (#1201): the host shows the operating system's surface
    /// over each of them; the frame's own pixels there are the page beneath it. Empty for almost every frame.
    /// </summary>
    public FrameHole[] Holes { get; init; } = [];

    /// <summary>
    /// The input latency of #1460: the <see cref="KeyInput.Sequence"/> of the last input the engine processed before this
    /// frame (0 before the first numbered input), for every frame.
    /// </summary>
    public long InputSequence { get; init; }

    /// <summary>
    /// When the oldest input this frame is the first to show reached the engine, in microseconds on the engine process's
    /// monotonic clock (Stopwatch); 0 when the frame shows no new input.
    /// </summary>
    public long InputReceivedUs { get; init; }

    /// <summary>When the engine sent this frame, in microseconds on the same clock as <see cref="InputReceivedUs"/>.</summary>
    public long ReadyUs { get; init; }

    public bool Equals(FrameReady? other) =>
        other is not null && base.Equals(other) && FrameId == other.FrameId && Width == other.Width && Height == other.Height
        && DeviceScale.Equals(other.DeviceScale) && Buffer.Equals(other.Buffer) && Holes.AsSpan().SequenceEqual(other.Holes)
        && InputSequence == other.InputSequence && InputReceivedUs == other.InputReceivedUs && ReadyUs == other.ReadyUs;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), FrameId, Width, Height, DeviceScale, Buffer, Holes.Length);
}

/// <summary>
/// A hole of a frame (#1201): the protected surface <paramref name="Surface"/> (the engine's surface id) covers this
/// rectangle in frame pixels; the host composites the surface there.
/// </summary>
public readonly record struct FrameHole(long Surface, int X, int Y, int Width, int Height);

/// <summary>
/// The document's scrollable size in CSS px changed; sent before the frame that shows it. A host that renders the whole page
/// (headless full-page screenshots) resizes the viewport to it.
/// </summary>
public sealed record DocumentSizeChanged(PageId Page, float Width, float Height) : EngineMessage(Page);

/// <summary>The viewport's scroll position in CSS px changed; sent before the frame that shows it.</summary>
public sealed record ScrollPositionChanged(PageId Page, float X, float Y) : EngineMessage(Page);

/// <summary>
/// The cursor the host shows over the page changed: the CSS cursor of the element under the pointer, with <c>auto</c>
/// resolved by the engine (a hand over links, the text cursor over text, otherwise the default arrow).
/// </summary>
public sealed record CursorChanged(PageId Page, CursorKind Cursor) : EngineMessage(Page);

/// <summary>
/// The page's fullscreen (Fullscreen API, #1507; it replaces the media button's message of #1202). Fullscreen true: an
/// element asks for fullscreen (<c>requestFullscreen()</c> with user activation and the Permissions Policy's "fullscreen",
/// or the fullscreen button of a media element's controls); the host shows its window in fullscreen and answers with
/// <see cref="FullscreenAnswered"/>, and resizes the page with <see cref="Resize"/> as it shows it. Until the answer the
/// page's promise waits. False: the page left fullscreen (<c>exitFullscreen()</c>, Esc, the element was removed or the
/// document replaced); the host restores its window, no answer. A frame page's request reaches the host as the top-level page's.
/// </summary>
public sealed record FullscreenRequested(PageId Page, bool Fullscreen) : EngineMessage(Page);

/// <summary>
/// A video of the page entered or left Picture-in-Picture (#1508), or its paused state changed while it is in it. Active true
/// asks the host to show its always-on-top window of <paramref name="Width"/> × <paramref name="Height"/> CSS px (the video's
/// aspect ratio) with play/pause and back to the tab; false to close it. The window's pictures come as
/// <see cref="PictureInPictureFrame"/>s.
/// </summary>
public sealed record PictureInPictureChanged(PageId Page, bool Active, int Width, int Height, bool Paused) : EngineMessage(Page);

/// <summary>
/// The current frame of the video in Picture-in-Picture (#1508), the window's own frame stream beside the page's frames:
/// pixels via <see cref="IFrameBuffers.GetPixels"/> (BGRA8 premultiplied, in shared memory out of process), valid until the
/// host sends <see cref="PictureInPictureFrameAck"/>; the next one waits for it.
/// </summary>
public sealed record PictureInPictureFrame(PageId Page, long FrameId, int Width, int Height, FrameBufferHandle Buffer) : EngineMessage(Page);

/// <summary>
/// A link was clicked; Url is the link's href resolved against the document's base URL. The engine does not navigate:
/// the host decides (its history and address bar) and sends Navigate. Only links into the page itself: a link (and a form) whose
/// target is another window becomes <see cref="NewWindowRequested"/>, or <see cref="NavigationRequested"/> of the named window's
/// page when the engine has one (#1270).
/// </summary>
public sealed record LinkClicked(PageId Page, string Url) : EngineMessage(Page);

/// <summary>
/// The page asks for a new window (#1270): <c>window.open</c>, or a link or form whose target is <c>_blank</c> or a name no
/// window of the engine has. The engine already resolved the target and checked the popup blocker (a script without transient
/// user activation gets no window and no message). Url is absolute ("about:blank" for none); a submitted form carries its
/// Method, Body and ContentType as <see cref="FormSubmitted"/> does (Method null: GET). Name is the new window's name
/// ("" for <c>_blank</c>), Features the size and position <c>window.open</c> asked for, NoOpener: the new window gets no
/// <c>window.opener</c> (noopener, noreferrer, a <c>target=_blank</c> link without <c>rel=opener</c>). The host answers with
/// <see cref="CreatePage"/> carrying this page and RequestId as opener and then navigates the new page to Url, or with
/// <see cref="DeclineNewWindow"/>.
/// </summary>
public sealed record NewWindowRequested(PageId Page, long RequestId, string Url, string Name, WindowFeatures Features, bool NoOpener,
    bool UserGesture, string? Method = null, byte[]? Body = null, string? ContentType = null) : EngineMessage(Page)
{
    public bool Equals(NewWindowRequested? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Url == other.Url && Name == other.Name
        && Features == other.Features && NoOpener == other.NoOpener && UserGesture == other.UserGesture && Method == other.Method
        && Body.AsSpan().SequenceEqual(other.Body) && ContentType == other.ContentType;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Url, Name, Features, NoOpener, Body?.Length);
}

/// <summary>
/// The size and position <c>window.open</c>'s features asked for, in CSS px of the screen (null: not given). Popup: the
/// features asked for a popup window (any of them given, or <c>popup</c>) rather than a tab.
/// </summary>
public readonly record struct WindowFeatures(int? Left, int? Top, int? Width, int? Height, bool Popup);

/// <summary>
/// A script closed its window (<c>window.close()</c>, #1270) and may do so: the page was opened by a script or has one history
/// entry. The host closes the window and the page (<see cref="ClosePage"/>); the opener's handle reports <c>closed</c>.
/// </summary>
public sealed record WindowCloseRequested(PageId Page) : EngineMessage(Page);

/// <summary>
/// A form was submitted (HTML, form submission): the engine asks the host to navigate to Url with Method ("GET" or "POST"),
/// Body and its ContentType (both null for GET, whose form data is in the URL's query). Like <see cref="LinkClicked"/> the
/// engine does not navigate the top-level page itself: the host keeps its history and sends <see cref="Navigate"/> with
/// the same method, body and content type. Links keep <see cref="LinkClicked"/>.
/// </summary>
public sealed record FormSubmitted(PageId Page, string Url, string Method, byte[]? Body, string? ContentType) : EngineMessage(Page)
{
    public bool Equals(FormSubmitted? other) =>
        other is not null && base.Equals(other) && Url == other.Url && Method == other.Method && Body.AsSpan().SequenceEqual(other.Body)
        && ContentType == other.ContentType;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Url, Method, Body?.Length, ContentType);
}

/// <summary>
/// "Continue anyway" was clicked on the engine's warning page for a URL the host's URL check flagged (Threat). The engine
/// does not load it on its own: the host decides and answers with <see cref="ContinueToUnsafeUrl"/>, or does nothing.
/// </summary>
public sealed record UnsafeUrlContinueRequested(PageId Page, string Url, UrlThreat Threat) : EngineMessage(Page);

/// <summary>
/// "Continue to Host (unsafe)" was clicked on the engine's certificate warning page (#1300): the server certificate of Host is
/// invalid for Reason; Issuer, Subject, NotBefore and NotAfter (Unix time in milliseconds, UTC) and Sha256Fingerprint (upper-case hex)
/// describe it. The engine does
/// not load Url on its own: the host decides and answers with <see cref="ContinueWithCertificateError"/>, or does nothing.
/// </summary>
public sealed record CertificateErrorContinueRequested(PageId Page, string Url, string Host, CertificateErrorKind Reason, string Issuer,
    string Subject, long NotBefore, long NotAfter, string Sha256Fingerprint) : EngineMessage(Page);

/// <summary>
/// "Back to safety" was clicked on one of the engine's warning pages in the top-level frame: the URL check's (Url is the
/// flagged URL) or the certificate warning page (#1300, Url is the URL whose certificate is invalid). The host, which
/// knows where in its history the page is, leaves it: back to the previous entry if there is one, otherwise for example to
/// about:blank in place of the current entry. In an iframe the engine shows about:blank in the frame itself and sends nothing.
/// </summary>
public sealed record UnsafeUrlBackRequested(PageId Page, string Url) : EngineMessage(Page);

/// <summary>
/// "Continue as Firefox" was clicked on the mask warning page for Site (#1274), with both identities the page showed. The
/// engine does not mask on its own: the host decides and answers by adding Site to the mask list (<see cref="SetUserAgentMasks"/>).
/// </summary>
public sealed record UserAgentMaskRequested(PageId Page, string Site, string OwnUserAgent, string MaskUserAgent) : EngineMessage(Page);

/// <summary>A top-level document of the listed Site committed in the page: its requests carry MaskUserAgent from now on (#1274).</summary>
public sealed record UserAgentMaskActive(PageId Page, string Site, string MaskUserAgent) : EngineMessage(Page);

/// <summary>
/// The masked page committed a document of another site, or Site left the mask list (#1274): requests from now on carry the
/// own identity. The shown document is not loaded again.
/// </summary>
public sealed record UserAgentMaskEnded(PageId Page, string Site) : EngineMessage(Page);

/// <summary>
/// A script of the page called <c>alert</c>, <c>confirm</c> or <c>prompt</c>, or the page asked to stay in its
/// <c>beforeunload</c> (#1271). The script, and every other task of the page, waits until the host answers with
/// <see cref="JavaScriptDialogClosed"/> and the same RequestId; the last frame stays. Message is the text to show (for
/// BeforeUnload empty: browsers show their own text), DefaultText the prompt's default (null for the other kinds), Origin the
/// serialized origin of the calling document (the dialog's title).
/// </summary>
public sealed record JavaScriptDialogRequested(PageId Page, long RequestId, JavaScriptDialogKind Kind, string Message,
    string? DefaultText, string Origin) : EngineMessage(Page);

/// <summary>
/// A top-level or frame navigation got a 401 with a Basic or Digest challenge (#1299) and the engine knows no working
/// credentials for it: the host asks the person for a user name and password and answers with
/// <see cref="AuthenticationAnswered"/> and the same RequestId; the navigation waits. Url is the requested URL, Origin its
/// serialized origin, Realm the server's realm (may be empty), Scheme "Basic" or "Digest", IsSecure true for https and
/// loopback (otherwise the password would cross the network readable for Basic). Wrong credentials ask again, at most three
/// times per navigation. Subresources, fetch and XMLHttpRequest never ask.
/// </summary>
public sealed record AuthenticationRequested(PageId Page, long RequestId, string Url, string Origin, string Realm, string Scheme,
    bool IsSecure) : EngineMessage(Page);

/// <summary>
/// A page called <c>navigator.credentials.create</c> or <c>get</c> with publicKey, or
/// <c>PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable()</c> (#1386): the host hands it to its
/// authenticator and answers with <see cref="WebAuthnAnswered"/> and the same RequestId; a host without one answers
/// NotAllowedError (false for the availability). The engine has checked the request: Origin is the calling document's
/// serialized origin (https, or http on localhost), RpId belongs to it (the origin's host or a registrable suffix of it),
/// ClientDataHash is the SHA-256 of the clientDataJSON it built. Create uses RpName, UserId, UserName, UserDisplayName,
/// Algorithms (COSE identifiers in the RP's order), Credentials as excludeCredentials, ResidentKey, UserVerification,
/// Attachment (null: any), Attestation and CredProps; Get uses Credentials as allowCredentials (empty: discoverable) and
/// UserVerification. ResidentKey and UserVerification are "discouraged", "preferred" or "required", Attachment "platform"
/// or "cross-platform", Attestation "none", "indirect", "direct" or "enterprise". One request per page at a time; the
/// engine sends <see cref="WebAuthnCancelled"/> when the page aborts, times out (TimeoutMs), navigates or closes.
/// ClientDataJson is the clientDataJSON itself (#1387): a system authenticator that hashes it itself (webauthn.dll) needs it.
/// Conditional (#1427): a Get with <c>mediation: 'conditional'</c>; the host shows no UI and asks no authenticator yet, it waits
/// for <see cref="WebAuthnFieldFocused"/> and offers the RP's passkeys there; the one the person chooses answers it. It has no
/// timeout and waits beside the availability requests; a modal Create or Get of the page cancels it (<see cref="WebAuthnCancelled"/>).
/// IsConditionalMediationAvailable (#1427): <c>PublicKeyCredential.isConditionalMediationAvailable()</c>, answered with
/// Available: the authenticator can list an RP's passkeys without asking the person.
/// </summary>
public sealed record WebAuthnRequested(PageId Page, long RequestId, WebAuthnOperation Operation, string Origin, string RpId,
    byte[] ClientDataHash, string RpName = "", byte[]? UserId = null, string UserName = "", string UserDisplayName = "",
    int[]? Algorithms = null, WebAuthnCredentialDescriptor[]? Credentials = null, string ResidentKey = "discouraged",
    string UserVerification = "preferred", string? Attachment = null, string Attestation = "none", int TimeoutMs = 0,
    bool CredProps = false, byte[]? ClientDataJson = null, bool Conditional = false) : EngineMessage(Page)
{
    public bool Equals(WebAuthnRequested? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Operation == other.Operation && Origin == other.Origin
        && RpId == other.RpId && WebAuthnCredentialDescriptor.Same(ClientDataHash, other.ClientDataHash) && RpName == other.RpName
        && WebAuthnCredentialDescriptor.Same(UserId, other.UserId) && UserName == other.UserName && UserDisplayName == other.UserDisplayName
        && WebAuthnCredentialDescriptor.Same(Algorithms, other.Algorithms) && WebAuthnCredentialDescriptor.Same(Credentials, other.Credentials)
        && ResidentKey == other.ResidentKey && UserVerification == other.UserVerification && Attachment == other.Attachment
        && Attestation == other.Attestation && TimeoutMs == other.TimeoutMs && CredProps == other.CredProps
        && WebAuthnCredentialDescriptor.Same(ClientDataJson, other.ClientDataJson) && Conditional == other.Conditional;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Operation, RpId);
}

/// <summary>
/// A field with the <c>autocomplete</c> token <c>webauthn</c> got the focus while the conditional <see cref="WebAuthnRequested"/>
/// RequestId of its document waits (#1427), or the request began while it had the focus: the host offers the passkeys of RpId
/// at Field.Bounds (next to its saved passwords) and answers the request with the assertion of the one the person chooses.
/// </summary>
public sealed record WebAuthnFieldFocused(PageId Page, long RequestId, string RpId, LoginField Field) : EngineMessage(Page);

/// <summary>
/// The page no longer waits for the <see cref="WebAuthnRequested"/> with this RequestId (#1386: aborted, timed out,
/// navigated or closed): the host cancels its authenticator's operation and sends no answer (one would be ignored).
/// </summary>
public sealed record WebAuthnCancelled(PageId Page, long RequestId) : EngineMessage(Page);

/// <summary>The operation of a <see cref="WebAuthnRequested"/>.</summary>
public enum WebAuthnOperation : byte { Create, Get, IsUserVerifyingPlatformAuthenticatorAvailable, IsConditionalMediationAvailable }

/// <summary>A credential of excludeCredentials or allowCredentials: its ID and its transports.</summary>
public readonly record struct WebAuthnCredentialDescriptor(byte[] Id, WebAuthnTransports Transports)
{
    public bool Equals(WebAuthnCredentialDescriptor other) => Same(Id, other.Id) && Transports == other.Transports;

    public override int GetHashCode() => HashCode.Combine(Id?.Length, Transports);

    internal static bool Same<T>(T[]? one, T[]? other) => one is null ? other is null : other is not null && one.AsSpan().SequenceEqual(other);
}

/// <summary>The transports of a WebAuthn credential (AuthenticatorTransport: "usb", "nfc", "ble", "smart-card", "hybrid", "internal").</summary>
[Flags]
public enum WebAuthnTransports : byte
{
    None = 0,
    Usb = 1,
    Nfc = 2,
    Ble = 4,
    SmartCard = 8,
    Hybrid = 16,
    Internal = 32,
}

/// <summary>The kind of a <see cref="JavaScriptDialogRequested"/>.</summary>
public enum JavaScriptDialogKind : byte { Alert, Confirm, Prompt, BeforeUnload }

/// <summary>The answer to <see cref="RequestClose"/>: the page may be closed; the host sends <see cref="ClosePage"/>.</summary>
public sealed record CloseAllowed(PageId Page) : EngineMessage(Page);

/// <summary>The answer to <see cref="RequestClose"/>: the page asked to stay and the person chose Stay; it stays open.</summary>
public sealed record CloseCancelled(PageId Page) : EngineMessage(Page);

/// <summary>What the host's URL check found at a URL the engine blocked.</summary>
public enum UrlThreat : byte { Malware, Phishing, UnwantedSoftware }

/// <summary>
/// Why a server certificate is invalid (#1300): expired, not yet valid, issued for another host name, issued by an untrusted
/// root or self-signed, a chain without its intermediate certificates, or another error of the system's chain validation.
/// </summary>
public enum CertificateErrorKind : byte { Expired, NotYetValid, NameMismatch, Untrusted, IncompleteChain, Other }

/// <summary>
/// A script asked to load another document (<c>location.assign</c>, <c>location.replace</c>, <c>location.reload</c>, setting
/// <c>location.href</c> or another part of the URL). Like <see cref="LinkClicked"/> the engine does not navigate the page
/// itself: the host sends <see cref="Navigate"/>. Replace: the new document replaces the current entry of the host's history
/// instead of adding one (<c>location.replace</c> and <c>location.reload</c>).
/// </summary>
public sealed record NavigationRequested(PageId Page, string Url, bool Replace) : EngineMessage(Page);

/// <summary>
/// A page in <see cref="ContentPolicy.Mail"/> blocked remote content of its current document (#1457): how many loads it blocked
/// so far and their origins (sorted, each once). Sent at most once per engine task while the number grows, so the host sees one
/// message per document that keeps up to date; a new document starts at zero.
/// </summary>
public sealed record RemoteContentBlocked(PageId Page, int Count, BlockedOrigin[] Origins) : EngineMessage(Page)
{
    public bool Equals(RemoteContentBlocked? other) =>
        other is not null && base.Equals(other) && Count == other.Count && Origins.AsSpan().SequenceEqual(other.Origins);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Count, Origins.Length);
}

/// <summary>An origin of <see cref="RemoteContentBlocked"/> (#1457), e.g. "https://cdn.example".</summary>
public readonly record struct BlockedOrigin(string Origin);

/// <summary>
/// The shown document added (<c>history.pushState</c>, a fragment navigation) or, with Replace, replaced
/// (<c>history.replaceState</c>, <c>location.replace</c> with only another fragment) an entry of the session history without
/// loading anything: the host adds the entry after its current one (dropping the entries after it) or replaces the current
/// one, and shows Url in its address bar. State is the entry's state serialized as JSON (null for none); the host keeps it
/// and hands it back with <see cref="PopState"/> when it goes back or forward to the entry.
/// </summary>
public sealed record HistoryEntryChanged(PageId Page, string Url, string? State, bool Replace) : EngineMessage(Page);

/// <summary>
/// A script asked to move through the host's history (<c>history.back</c> is -1, <c>history.forward</c> 1,
/// <c>history.go(delta)</c>, 0 reloads). The host goes there: with <see cref="PopState"/> for an entry of the shown document,
/// otherwise with <see cref="Navigate"/> (or <see cref="Reload"/> for 0); a delta beyond its history is ignored.
/// </summary>
public sealed record HistoryTraversalRequested(PageId Page, int Delta) : EngineMessage(Page);

/// <summary>
/// The answer to <see cref="GetPageText"/>: the rendered text of the document in reading order, one paragraph per block,
/// headings marked with "#" by level (Markdown style), and every link marked with "[n] " before its text, where n is
/// the link's <see cref="PageTextLink.Index"/>. Empty Title, Url and Text while the page has no document.
/// </summary>
public sealed record PageText(PageId Page, long RequestId, string Title, string Url, string Text, PageTextLink[] Links)
    : EngineMessage(Page)
{
    public bool Equals(PageText? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Title == other.Title && Url == other.Url
        && Text == other.Text && Links.AsSpan().SequenceEqual(other.Links);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Title, Url, Text, Links.Length);
}

/// <summary>
/// The state of find in page (<see cref="Find"/>): the number of matches and the 1-based ordinal of the active one (0 without
/// matches). Final is true when the count is complete (the engine searches at once, so always today).
/// </summary>
public sealed record FindResult(PageId Page, int Matches, int ActiveMatchOrdinal, bool Final) : EngineMessage(Page);

/// <summary>A link of <see cref="PageText"/>: Index from 1 in reading order, Href resolved, bounds in document CSS px.</summary>
public readonly record struct PageTextLink(int Index, string Text, string Href, float X, float Y, float Width, float Height);

/// <summary>
/// The answer to <see cref="SerializeDocument"/>: the doctype and the root element of the shown document as HTML (the error
/// page if the engine shows one), empty if the page has no document yet.
/// </summary>
public sealed record DocumentSerialized(PageId Page, long RequestId, string Html) : EngineMessage(Page);

/// <summary>
/// The answer to <see cref="EvaluateScript"/> and <see cref="CallScriptFunction"/>: the value, or the exception the script
/// threw (then <paramref name="Result"/> is null).
/// </summary>
public sealed record ScriptEvaluated(PageId Page, long RequestId, RemoteValue? Result, RemoteException? Exception) : EngineMessage(Page);

/// <summary>The answer to <see cref="GetRemoteProperties"/>; <paramref name="Exception"/> for an unknown object.</summary>
public sealed record RemoteProperties(PageId Page, long RequestId, RemoteProperty[] Properties, RemoteException? Exception)
    : EngineMessage(Page)
{
    public bool Equals(RemoteProperties? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Properties.AsSpan().SequenceEqual(other.Properties)
        && Exception == other.Exception;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Properties.Length, Exception);
}

/// <summary>
/// A script value as CDP's RemoteObject: type, subtype, class name, description, the value as JSON text, a value JSON cannot
/// hold ("NaN", "-0", "1n", ...) and the id of a remote object the page's realm keeps.
/// </summary>
public readonly record struct RemoteValue(string Type, string? Subtype, string? ClassName, string? Description, string? Json,
    string? Unserializable, string? ObjectId);

/// <summary>An argument of <see cref="CallScriptFunction"/>: a remote object, a JSON value or an unserializable one; all null is undefined.</summary>
public readonly record struct RemoteArgument(string? Json, string? Unserializable, string? ObjectId);

/// <summary>A property of a remote object.</summary>
public readonly record struct RemoteProperty(string Name, RemoteValue Value, bool IsOwn, bool Enumerable, bool Configurable, bool Writable);

/// <summary>An exception of an evaluation: its text ("Uncaught TypeError: ..."), position (0-based, as CDP) and the thrown value.</summary>
public readonly record struct RemoteException(string Text, string Url, int Line, int Column, RemoteValue? Exception);

/// <summary>
/// The effect a drop at the point of the last <see cref="ExternalDrag"/> would have (#1424): None while the page does not take
/// the drop there; the host shows it as the cursor of the operating system's drag and returns it from its drag events.
/// Sent when it changes and after a drop (the effect of the drop).
/// </summary>
public sealed record DropEffectChanged(PageId Page, DragEffects Effect) : EngineMessage(Page);

/// <summary>
/// The user copied or cut the selection (Ctrl+C, Ctrl+X), or a page wrote with <c>navigator.clipboard</c>; the host puts Text
/// and Html on the system clipboard (the engine owns no clipboard), replacing what was there. Text is the selected text as
/// rendered: white space collapsed, block boundaries and forced line breaks as line feeds. Html (#1423) is the selection as
/// an HTML fragment (empty for a text field's selection); the host writes it in its platform's HTML format (CF_HTML on
/// Windows, text/html on Linux). A copy or cut listener that canceled the event decides both with clipboardData.setData.
/// </summary>
public sealed record CopyToClipboard(PageId Page, string Text, string Html = "") : EngineMessage(Page);

/// <summary>
/// The top-level document of the host's HTML (<see cref="LoadHtml"/>) loads a cid: URL (#1458; RFC 2392, an embedded part of a
/// mail) as an image, a style sheet or a font. The host answers with <see cref="InlineResourceAnswered"/> and the same
/// RequestId, with the part's bytes or none; the load waits for the answer (a host that sends LoadHtml must answer every
/// request). Any other document, a frame, a script's fetch or XHR and a navigation get no part without asking. cid: never
/// goes to the network, so it is no external content.
/// </summary>
public sealed record InlineResourceRequested(PageId Page, long RequestId, string Url) : EngineMessage(Page);

/// <summary>
/// A document of Origin (its serialized origin; a frame's own, also out of process) wants to use Kinds (#1504), or with Query
/// only asks for their state (<c>navigator.permissions.query</c>, never shown to the person). The engine asks only for a
/// secure context whose Permissions Policy enables every kind (features camera, microphone and display-capture); otherwise
/// it refuses without asking. The host answers with <see cref="PermissionAnswered"/> and the same RequestId: from its stored
/// decision for the origin without asking, else after asking the person (allow, only this time, block); a host that does
/// not ask answers Allowed false. The page waits for the answer. For getUserMedia (#1506) Devices lists the cameras and
/// microphones that fit the page's constraints, the engine's pick of each kind first; the host may let the person choose one
/// per kind and returns it in <see cref="PermissionAnswered.Devices"/>. Null for other requests and for queries.
/// </summary>
public sealed record PermissionRequested(PageId Page, long RequestId, string Origin, PermissionKind[] Kinds, bool Query = false,
    CaptureDeviceChoice[]? Devices = null)
    : EngineMessage(Page)
{
    public bool Equals(PermissionRequested? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Origin == other.Origin && Query == other.Query
        && Kinds.AsSpan().SequenceEqual(other.Kinds) && (Devices ?? []).AsSpan().SequenceEqual(other.Devices ?? []);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Origin, Query, Kinds.Length);
}

/// <summary>
/// The host's answer to <see cref="PermissionRequested"/> with the same RequestId (#1504): Allowed true when the site may use
/// every kind it asked for (for a query: when the stored state is granted). States holds, per kind of the request and in its
/// order, what a query of that kind says from now on: <see cref="PermissionState.Granted"/> or
/// <see cref="PermissionState.Denied"/> for a stored decision, <see cref="PermissionState.Prompt"/> when nothing is stored
/// (also after "only this time"); null: every kind is prompt. Devices (#1506) holds the devices of
/// <see cref="PermissionRequested.Devices"/> the person chose, at most one per kind; null or a kind without one: the engine's
/// pick. An unknown RequestId is ignored.
/// </summary>
public sealed record PermissionAnswered(PageId Page, long RequestId, bool Allowed, PermissionState[]? States = null,
    CaptureDeviceChoice[]? Devices = null)
    : HostMessage(Page)
{
    public bool Equals(PermissionAnswered? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Allowed == other.Allowed
        && (States ?? []).AsSpan().SequenceEqual(other.States ?? []) && (Devices ?? []).AsSpan().SequenceEqual(other.Devices ?? []);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Allowed, States?.Length);

    /// <summary>The state of the request's kind at <paramref name="index"/>: prompt where States says nothing.</summary>
    public PermissionState StateAt(int index) => States is { } states && index < states.Length ? states[index] : PermissionState.Prompt;
}

/// <summary>
/// A camera or a microphone a getUserMedia request may use (#1506): its kind (<see cref="PermissionKind.Camera"/> or
/// <see cref="PermissionKind.Microphone"/>), its id (the capture backend's) and its name, for the device choice in the prompt.
/// </summary>
public readonly record struct CaptureDeviceChoice(PermissionKind Kind, string Id, string Name);

/// <summary>
/// The page's camera or microphone use changed (#1506): Camera and Microphone say whether a track of that kind runs in one of
/// its documents (getUserMedia), Origin is the origin of the document that holds them (the newest, when several do; empty
/// when none runs). Sent once with the first running track, on every change of the kinds, and with both false after the
/// last one stopped, so the host can show that the page records. The host ends every track with <see cref="StopMediaCapture"/>.
/// Screen (#1515) says whether a getDisplayMedia track runs (the page shares a screen or a window); the host shows "Bildschirm
/// wird geteilt" while it does and ends it with <see cref="StopMediaCapture"/> with ScreenOnly. ScreenAudio (#1516) says whether
/// the system's sound of a getDisplayMedia share runs too ("Bildschirm und Ton werden geteilt"); it is no microphone.
/// </summary>
public sealed record MediaCaptureStateChanged(PageId Page, string Origin, bool Camera, bool Microphone, bool Screen = false, bool ScreenAudio = false)
    : EngineMessage(Page);

/// <summary>
/// The host ends the page's camera and microphone use (#1506): every running track of its documents stops and fires ended,
/// the devices are freed, and <see cref="MediaCaptureStateChanged"/> reports nothing running. With ScreenOnly (#1515) only the
/// screen sharing of getDisplayMedia ends, the camera and microphone keep running.
/// </summary>
public sealed record StopMediaCapture(PageId Page, bool ScreenOnly = false) : HostMessage(Page);

/// <summary>
/// A document of Origin calls <c>navigator.mediaDevices.getDisplayMedia</c> (#1515): the engine has checked the user
/// activation, the secure context and the Permissions Policy display-capture. The host lets the person choose a screen or a
/// window every time (nothing is stored; under Wayland the portal, under X11 its own dialog) and answers with
/// <see cref="DisplayCaptureAnswered"/> and the same RequestId. Cursor is the page's cursor constraint: "always" (the default),
/// "motion" or "never". Audio (#1516): the page asked for sound too; the host may then offer the system's sound with the
/// choice (under X11 an option of its dialog, under Wayland a question after the portal's) and sets
/// <see cref="DisplayCaptureSource.SystemAudio"/> when the person allowed it. The page waits for the answer; a host that does
/// not show a choice answers without a source.
/// </summary>
public sealed record DisplayCaptureRequested(PageId Page, long RequestId, string Origin, string Cursor = "always", bool Audio = false)
    : EngineMessage(Page);

/// <summary>
/// The host's answer to <see cref="DisplayCaptureRequested"/> (#1515): the chosen Source, or null when the person cancelled
/// or no choice is possible (the page gets NotAllowedError). An unknown RequestId is ignored.
/// </summary>
public sealed record DisplayCaptureAnswered(PageId Page, long RequestId, DisplayCaptureSource? Source) : HostMessage(Page);

/// <summary>
/// The sharing of the source the host chose for <see cref="DisplayCaptureRequested"/> with this RequestId ended (#1515): its
/// last track stopped, the source ended, it did not open, or its document went away first. The host lets go of what it kept
/// open for the choice (the portal's session). Sent once per answer with a source.
/// </summary>
public sealed record DisplayCaptureEnded(PageId Page, long RequestId) : EngineMessage(Page);

/// <summary>
/// A screen or window the person chose for getDisplayMedia (#1515), as the engine's capture backend opens it: Kind says which
/// fields count. <see cref="DisplayCaptureSourceKind.PipeWire"/>: the portal's PipeWire remote (Descriptor, a file descriptor
/// of the host's process that the host keeps open while the share runs) and its NodeId; <see cref="DisplayCaptureSourceKind.X11"/>:
/// Display (null: the default) and Window (a window's XID; 0: the screen, of which only the monitor's area at X, Y of
/// Width × Height is recorded, the whole screen when Width is 0); <see cref="DisplayCaptureSourceKind.Test"/>: the capture
/// backend's moving test picture of Width × Height. Surface is what the page sees as displaySurface, Label the track's label.
/// SystemAudio (#1516): the person allowed the system's sound with it (only when <see cref="DisplayCaptureRequested.Audio"/>
/// asked for it), without the engine's own sound; with Kind Test the capture backend's test tone.
/// </summary>
public readonly record struct DisplayCaptureSource(DisplayCaptureSourceKind Kind, DisplaySurface Surface, string Label, int Descriptor = -1,
    long NodeId = 0, string? Display = null, long Window = 0, int Width = 0, int Height = 0, int X = 0, int Y = 0, bool SystemAudio = false);

/// <summary>Which capture source a <see cref="DisplayCaptureSource"/> names (#1515).</summary>
public enum DisplayCaptureSourceKind
{
    PipeWire,
    X11,
    Test,
}

/// <summary>What is shared (#1515), as the track's <c>displaySurface</c>: a whole monitor or a window.</summary>
public enum DisplaySurface
{
    Monitor,
    Window,
}

/// <summary>What a site may ask for per origin (#1504), as the Permissions API names them: camera, microphone, display-capture.</summary>
public enum PermissionKind
{
    Camera,
    Microphone,
    DisplayCapture,
}

/// <summary>The state of a permission of an origin (#1504), as <c>PermissionStatus.state</c>: prompt, granted or denied.</summary>
public enum PermissionState
{
    Prompt,
    Granted,
    Denied,
}

/// <summary>
/// The Permissions API's names of <see cref="PermissionKind"/> (camera, microphone, display-capture, also the Permissions
/// Policy features) and of <see cref="PermissionState"/> (prompt, granted, denied), for the engine, the script bindings'
/// host and the host's store (#1504).
/// </summary>
public static class PermissionNames
{
    /// <summary>The name of <paramref name="kind"/>; null for a value outside the enum.</summary>
    public static string? Of(PermissionKind kind) => kind switch
    {
        PermissionKind.Camera => "camera",
        PermissionKind.Microphone => "microphone",
        PermissionKind.DisplayCapture => "display-capture",
        _ => null,
    };

    /// <summary>The name of <paramref name="state"/>.</summary>
    public static string Of(PermissionState state) => state switch
    {
        PermissionState.Granted => "granted",
        PermissionState.Denied => "denied",
        _ => "prompt",
    };

    /// <summary>The kind of <paramref name="name"/>; null for any other name.</summary>
    public static PermissionKind? KindOf(string? name) => name switch
    {
        "camera" => PermissionKind.Camera,
        "microphone" => PermissionKind.Microphone,
        "display-capture" => PermissionKind.DisplayCapture,
        _ => null,
    };

    /// <summary>The state of <paramref name="name"/>; null for any other name.</summary>
    public static PermissionState? StateOf(string? name) => name switch
    {
        "prompt" => PermissionState.Prompt,
        "granted" => PermissionState.Granted,
        "denied" => PermissionState.Denied,
        _ => null,
    };
}

/// <summary>
/// A page called <c>navigator.clipboard.readText()</c> or <c>read()</c> with user activation (#1423): the host asks the person
/// whether Origin (the calling document's serialized origin) may read the clipboard, every time (no stored permission), and
/// answers with <see cref="ClipboardReadAnswered"/> and the same RequestId; the page's promise waits. A host that does not
/// ask answers Allowed false.
/// </summary>
public sealed record ClipboardReadRequested(PageId Page, long RequestId, string Origin) : EngineMessage(Page);

/// <summary>
/// The caret of the focused text field (#1384), for the IME's candidate window: X and Y its top left corner in device px of
/// the view, Width and Height its size. Sent whenever it moves; Editable false (and the rectangle empty) when no text field
/// has the focus any more.
/// </summary>
public sealed record TextInputCaret(PageId Page, bool Editable, float X, float Y, float Width, float Height) : EngineMessage(Page);

/// <summary>
/// A right click (or Shift+F10, or the context menu key) whose <c>contextmenu</c> event the page did not cancel (#1296): the
/// host shows its own context menu. X and Y are the point in the page's viewport in device px (as <see cref="PointerInput"/>;
/// for the keyboard the focused element's top-left corner). LinkUrl and LinkText are the nearest <c>&lt;a href&gt;</c> or
/// <c>&lt;area href&gt;</c> around the node, MediaUrl the image, video or audio under it (its current source); null without.
/// SelectionText is the selected text (in a focused text field its selection), null without. IsEditable: the node is a text
/// field (input or textarea) that can be changed, or inside an editing host (contenteditable). PageUrl is the top-level document's URL, FrameUrl the URL of the document
/// the node is in. NodeId is the node of the top-level document for <see cref="InspectNode"/> (over an iframe the iframe
/// element), null if there is none (a cross-site frame in its own renderer).
/// </summary>
public sealed record ContextMenuRequested(PageId Page, float X, float Y, string? LinkUrl, string? LinkText, string? MediaUrl,
    ContextMenuMediaKind MediaKind, string? SelectionText, bool IsEditable, string PageUrl, string FrameUrl, long? NodeId)
    : EngineMessage(Page);

// Password manager hooks (#1392): the engine finds login forms and reports logins, the host keeps the passwords.

/// <summary>What a field of a login form is for (#1392).</summary>
public enum LoginFieldKind
{
    Username,

    /// <summary>The password of an existing account (<c>autocomplete=current-password</c>, or the only password field).</summary>
    CurrentPassword,

    /// <summary>A new password (<c>autocomplete=new-password</c>, or two or three password fields: sign-up or change).</summary>
    NewPassword,
}

/// <summary>What a submitted login does (#1392).</summary>
public enum LoginSubmissionKind { SignIn, SignUp, ChangePassword }

/// <summary>
/// A field of a login form (#1392): FieldId names it within the page, Autocomplete is its <c>autocomplete</c> attribute (null
/// without), Bounds its border box in the top-level page's viewport in device px (as <see cref="ContextMenuRequested"/>), at the
/// time of the message; empty while the field has no box.
/// </summary>
public readonly record struct LoginField(string FieldId, LoginFieldKind Kind, string? Autocomplete, BoxRect Bounds);

/// <summary>
/// A login form (#1392): a form with at least one password field, or, without a form element, the password fields and the
/// username field in the same container. FormId names it for <see cref="FillLogin"/>; ActionOrigin is the origin its
/// submission goes to (the frame's own for a group without form); Username is null when the form has no username field.
/// </summary>
public readonly record struct LoginForm(string FormId, string ActionOrigin, LoginField? Username, LoginField[] Passwords)
{
    public bool Equals(LoginForm other) =>
        FormId == other.FormId && ActionOrigin == other.ActionOrigin && Equals(Username, other.Username)
        && Passwords.AsSpan().SequenceEqual(other.Passwords);

    public override int GetHashCode() => HashCode.Combine(FormId, ActionOrigin, Username, Passwords.Length);
}

/// <summary>
/// The login forms of a frame (#1392), after it loaded and whenever such fields are inserted, removed or change their type;
/// an empty list when its last one went away. FrameId names the frame within the page (its forms replace the ones it reported
/// before), FrameOrigin is the origin of the frame's document (a cross-site iframe's own), IsSecure whether it is a secure
/// context. Only to the host: never contains a value.
/// </summary>
public sealed record LoginFormsFound(PageId Page, string FrameId, string FrameOrigin, bool IsSecure, LoginForm[] Forms) : EngineMessage(Page)
{
    public bool Equals(LoginFormsFound? other) =>
        other is not null && base.Equals(other) && FrameId == other.FrameId && FrameOrigin == other.FrameOrigin && IsSecure == other.IsSecure
        && Forms.AsSpan().SequenceEqual(other.Forms);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), FrameId, FrameOrigin, IsSecure, Forms.Length);
}

/// <summary>A field of a login form got the focus (#1392): the host may show its suggestions at Field.Bounds.</summary>
public sealed record LoginFieldFocused(PageId Page, string FormId, string FrameOrigin, LoginField Field) : EngineMessage(Page);

/// <summary>
/// The person submitted a login (#1392): a form submission (button, Enter, <c>requestSubmit()</c>, <c>submit()</c>), or a
/// page without form submission that removed or hid the password field, or changed its URL with pushState or replaceState,
/// within 5 s after a request it started. Only values the person entered or the host filled (<see cref="FillLogin"/>), never
/// ones a script set; once per entered password. Password is the current password (null for a sign-up), NewPassword the new
/// one (null for a sign-in). Only to the host: never logged, never in CDP or MCP output.
/// </summary>
public sealed record LoginSubmitted(PageId Page, string FrameOrigin, string ActionUrl, string? Username, string? Password,
    string? NewPassword, LoginSubmissionKind Kind, bool IsSecure) : EngineMessage(Page)
{
    // Never the values: the record's printed form ends up in logs and exception messages.
    protected override bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Page = ").Append(Page.Value).Append(", FrameOrigin = ").Append(FrameOrigin).Append(", Kind = ").Append(Kind);
        return true;
    }
}

/// <summary>
/// Host to engine (#1392): fill Username and Password into the login form FormId (of <see cref="LoginFormsFound"/>) as if the
/// person typed them. The engine refuses (does nothing) when the frame's origin is no longer FrameOrigin or the fields are
/// gone. The filled fields match <c>:autofill</c> until the person edits them; the password reads empty from scripts until
/// the person presses a key or clicks in the page. A null Username leaves the username field alone.
/// </summary>
public sealed record FillLogin(PageId Page, string FormId, string FrameOrigin, string? Username, string Password) : HostMessage(Page)
{
    protected override bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Page = ").Append(Page.Value).Append(", FormId = ").Append(FormId).Append(", FrameOrigin = ").Append(FrameOrigin);
        return true;
    }
}

/// <summary>
/// The answer to <see cref="GetAccessibilityTree"/>: every node of the tree in tree order (a parent before its children,
/// siblings in order), the document node first. Empty while the page has no document.
/// </summary>
public sealed record AccessibilityTree(PageId Page, long RequestId, AccessibilityNode[] Nodes) : EngineMessage(Page)
{
    public bool Equals(AccessibilityTree? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Nodes.AsSpan().SequenceEqual(other.Nodes);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Nodes.Length);
}

/// <summary>
/// The user activated an input of type file (#1273: a click, Enter or Space, or a click on its label): the host shows its file
/// dialog and answers with <see cref="FilesChosen"/> and the same RequestId (an empty list cancels). Accept holds the tokens of
/// the input's accept attribute (lower case: MIME types such as "image/*" or "text/plain", extensions such as ".png"); Multiple
/// allows more than one file; Directory (webkitdirectory) asks for a folder. A new request of the page replaces an unanswered one.
/// </summary>
public sealed record FilePickerRequested(PageId Page, long RequestId, FileAcceptToken[] Accept, bool Multiple, bool Directory)
    : EngineMessage(Page)
{
    public bool Equals(FilePickerRequested? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && Accept.AsSpan().SequenceEqual(other.Accept)
        && Multiple == other.Multiple && Directory == other.Directory;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, Accept.Length, Multiple, Directory);
}

/// <summary>A token of an input's accept attribute: a MIME type ("image/png"), a type with a wildcard ("image/*") or an extension (".png").</summary>
public readonly record struct FileAcceptToken(string Value);

/// <summary>
/// The answer to <see cref="SelectOptions"/>: <paramref name="Error"/> is null when the options were chosen; otherwise the
/// reason nothing changed (the node is no select, the select or an option is disabled, a choice matches no option or more
/// than one for a single select).
/// </summary>
public sealed record OptionsSelected(PageId Page, long RequestId, string? Error) : EngineMessage(Page);

/// <summary>
/// The accessibility tree changed since the last <see cref="AccessibilityTree"/> or <see cref="AccessibilityTreeChanged"/>:
/// Changed holds the new and the changed nodes (in tree order), Removed the ids of the nodes that are gone. Sent at most
/// once per rendering update (frame), only after the host asked for the tree once.
/// </summary>
public sealed record AccessibilityTreeChanged(PageId Page, AccessibilityNode[] Changed, int[] Removed) : EngineMessage(Page)
{
    public bool Equals(AccessibilityTreeChanged? other) =>
        other is not null && base.Equals(other) && Changed.AsSpan().SequenceEqual(other.Changed)
        && Removed.AsSpan().SequenceEqual(other.Removed);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Changed.Length, Removed.Length);
}

/// <summary>
/// A node of the accessibility tree. Id is stable for the node while its document is shown; Parent is the parent's Id (0 for
/// the document node) and Index the node's position among the parent's children. Role is an ARIA role name ("document" for
/// the root, "text" for a run of text); Name and Description follow accname 1.2, Value is the current value of a control
/// (empty if none). Level is the heading level (0 otherwise). Bounds in document CSS px (the union of the node's fragments).
/// </summary>
public readonly record struct AccessibilityNode(int Id, int Parent, int Index, string Role, string Name, string Description,
    string Value, AccessibilityStates States, int Level, float X, float Y, float Width, float Height);

/// <summary>
/// The states of an <see cref="AccessibilityNode"/>. Checked with Mixed is the mixed (indeterminate) state; Expanded and
/// Collapsed are both missing on nodes that cannot expand.
/// </summary>
[Flags]
public enum AccessibilityStates : ushort
{
    None = 0,
    Focusable = 1 << 0,
    Focused = 1 << 1,
    Checked = 1 << 2,
    Mixed = 1 << 3,
    Selected = 1 << 4,
    Expanded = 1 << 5,
    Collapsed = 1 << 6,
    Disabled = 1 << 7,
    Required = 1 << 8,
    Invalid = 1 << 9,

    /// <summary>The user can edit the node's text: a text field that is not read-only, or an editing host (contenteditable).</summary>
    Editable = 1 << 10,

    /// <summary>The text box takes more than one line: a textarea, an editing host (unless aria-multiline is false).</summary>
    Multiline = 1 << 11,
}

/// <summary>
/// Focus: moves the focus to the node (as from the keyboard); Click: its default action (a link reports
/// <see cref="LinkClicked"/>, a focusable node takes the focus); ScrollIntoView: scrolls the viewport so the node is visible.
/// </summary>
public enum AccessibilityAction : byte { Focus, Click, ScrollIntoView }

/// <summary>An unexpected error inside the engine for this page (bug), so the host can show it instead of hanging.</summary>
public sealed record EngineFault(PageId Page, string Message) : EngineMessage(Page);

/// <summary>
/// The renderer process of the page died (Exited), stopped answering its heartbeat (Unresponsive, then the process is
/// ended) or ran out of memory under its memory limit (OutOfMemory, #1466). Other pages keep running. The page is gone until the host sends Reload (or Navigate): that starts a new renderer
/// process for the page, recreates it with its last viewport and proxy, and navigates to its last URL (or the new one).
/// Only a connection with a process per page (the IPC process manager) sends it.
/// </summary>
public sealed record PageCrashed(PageId Page, PageCrashReason Reason, string Message) : EngineMessage(Page);

/// <summary>
/// Why a page's renderer is gone: the process ended, it did not answer the heartbeat in time, or it ran out of memory under
/// its memory limit (<c>RendererProcessOptions.MemoryLimitBytes</c>) and ended (#1466).
/// </summary>
public enum PageCrashReason : byte { Exited, Unresponsive, OutOfMemory }

// Site isolation (#1218): a cross-site iframe runs in its own renderer process. Only an engine with site isolation on (the
// renderer program behind the IPC process manager) sends these, and only the process manager answers them; a host never
// sees them.

/// <summary>
/// A cross-site iframe of the page is a remote frame: its document runs in another process. Sent when the frame appears and
/// whenever its URL or its place changes: the iframe's content box (X, Y, Width, Height) and the part of it that is
/// visible (Clip...), both in CSS px of the page's viewport. Width or Height 0: the iframe has no box (display: none).
/// FramePolicy (#1425): the Permissions Policy the frame's document inherits from the iframe's document and its allow and
/// allowfullscreen attributes, as the text of a Permissions-Policy header (per feature the origins it is enabled for).
/// </summary>
public sealed record RemoteFrameChanged(PageId Page, int Frame, string Url, float X, float Y, float Width, float Height,
    float ClipX, float ClipY, float ClipWidth, float ClipHeight) : EngineMessage(Page)
{
    public string? FramePolicy { get; init; }
}

/// <summary>The remote frame is gone (its iframe or its document was removed).</summary>
public sealed record RemoteFrameRemoved(PageId Page, int Frame) : EngineMessage(Page);

/// <summary>A <see cref="PointerInput"/> over the remote frame's content box, X and Y moved into the frame's viewport (device px).</summary>
public sealed record RemoteFramePointer(PageId Page, int Frame, PointerAction Action, float X, float Y, MouseButton Button,
    MouseButtons Buttons, Modifiers Modifiers, long TimestampMs) : EngineMessage(Page);

/// <summary>A <see cref="WheelInput"/> over the remote frame's content box, X and Y moved into the frame's viewport (device px).</summary>
public sealed record RemoteFrameWheel(PageId Page, int Frame, float X, float Y, float DeltaX, float DeltaY, WheelDeltaMode Mode,
    Modifiers Modifiers, long TimestampMs, bool Smooth = false) : EngineMessage(Page);

/// <summary>A <see cref="KeyInput"/> while the remote frame has the focus (it was clicked last).</summary>
public sealed record RemoteFrameKey(PageId Page, int Frame, KeyAction Action, string Key, string Code, Modifiers Modifiers, bool Repeat,
    long TimestampMs) : EngineMessage(Page);

/// <summary>A <see cref="TextInput"/> (Paste false) or <see cref="PasteText"/> (Paste true) while the remote frame has the focus.</summary>
public sealed record RemoteFrameText(PageId Page, int Frame, string Text, bool Paste, string Html = "", ClipboardFile[]? Files = null)
    : EngineMessage(Page)
{
    public bool Equals(RemoteFrameText? other) =>
        other is not null && base.Equals(other) && Frame == other.Frame && Text == other.Text && Paste == other.Paste && Html == other.Html
        && WebAuthnCredentialDescriptor.Same(Files, other.Files);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Frame, Text, Paste, Html, Files?.Length);
}

/// <summary>
/// A <see cref="CompositionUpdate"/>, <see cref="CompositionCommit"/> or <see cref="CompositionCancel"/> while the remote frame
/// has the focus (#1384); SelectionStart and SelectionEnd matter only for an update.
/// </summary>
public sealed record RemoteFrameComposition(PageId Page, int Frame, CompositionAction Action, string Text, int SelectionStart,
    int SelectionEnd) : EngineMessage(Page);

/// <summary>Which composition message a <see cref="RemoteFrameComposition"/> carries.</summary>
public enum CompositionAction : byte { Update, Commit, Cancel }

/// <summary>The process manager's answer about a remote frame: its document finished loading, or its process is gone.</summary>
public sealed record RemoteFrameStateChanged(PageId Page, int Frame, RemoteFrameState State) : HostMessage(Page);

/// <summary>Loaded: the frame's document finished loading (or failed and shows its error page). Crashed: its process died.</summary>
public enum RemoteFrameState : byte { Loaded, Crashed }

/// <summary>
/// A proxy for the requests of a page. User and Password (both or neither) authenticate at the proxy. Bypass lists the hosts
/// that connect directly, separated by commas or semicolons: "example.com" matches the host and its subdomains, "*" is a
/// wildcard ("*.internal", "10.*"). Loopback hosts (localhost, 127.0.0.0/8, ::1) always connect directly.
/// </summary>
public readonly record struct ProxySettings(ProxyScheme Scheme, string Host, int Port, string? User = null, string? Password = null,
    string? Bypass = null)
{
    // ToString (and so that of CreatePage and SetProxy in a host's log) masks the password.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Scheme = {Scheme}, Host = {Host}, Port = {Port}, User = {User}, Password = {(Password is null ? "" : "***")}, ")
            .Append($"Bypass = {Bypass}");
        return true;
    }
}

/// <summary>Http and Https: an HTTP proxy reached over plain TCP or over TLS; Socks5: a SOCKS5 proxy.</summary>
public enum ProxyScheme : byte { Http, Https, Socks5 }

/// <summary>
/// A console line of the page: a script's console call, or an error the engine reports there (an uncaught script error,
/// a script that failed to load or was skipped). Source is the script's URL, Line its 1-based line (0 if unknown).
/// </summary>
public sealed record ConsoleMessage(PageId Page, ConsoleLevel Level, string Text, string Source, int Line) : EngineMessage(Page);

public enum PointerAction : byte { Move, Down, Up, Leave }

public enum MouseButton : byte { None, Left, Middle, Right, Back, Forward }

[Flags]
public enum MouseButtons : byte { None = 0, Left = 1, Right = 2, Middle = 4, Back = 8, Forward = 16 }

[Flags]
public enum Modifiers : byte { None = 0, Shift = 1, Control = 2, Alt = 4, Meta = 8 }

public enum WheelDeltaMode : byte { Pixel, Line, Page }

public enum KeyAction : byte { Down, Up }

/// <summary>
/// Why a navigation failed. UnsafeUrl: the host's URL check flagged the URL; the engine shows its warning page instead of the
/// document (see <see cref="UnsafeUrlContinueRequested"/>).
/// Download: the response is a file to save (#1272, <see cref="DownloadStarted"/>); the page keeps its document and its history.
/// Certificate: the server certificate is invalid; the engine shows its certificate warning page (#1300, see
/// <see cref="CertificateErrorContinueRequested"/>). Tls stays for the other TLS failures.
/// </summary>
public enum NavigationError : byte { NameResolution, ConnectionFailed, Timeout, Tls, InvalidUrl, UnsupportedScheme, Cancelled, Other, UnsafeUrl, Download, Certificate }

public enum LoadState : byte { Loading, Interactive, Complete }

/// <summary>The CSS cursor keywords (CSS UI 4, §7.1.1) without auto, which the engine resolves; url() cursors are not sent.</summary>
public enum CursorKind : byte
{
    Default, Pointer, None, ContextMenu, Help, Progress, Wait, Cell, Crosshair, Text, VerticalText, Alias, Copy, Move, NoDrop,
    NotAllowed, Grab, Grabbing, AllScroll, ColResize, RowResize, NResize, EResize, SResize, WResize, NeResize, NwResize, SeResize,
    SwResize, EwResize, NsResize, NeswResize, NwseResize, ZoomIn, ZoomOut,
}

/// <summary>The phase of a drag from the operating system (<see cref="ExternalDrag"/>, #1424).</summary>
public enum ExternalDragAction : byte { Enter, Over, Leave, Drop }

/// <summary>Drop effects (#1424): what a drop does with the dragged data.</summary>
[Flags]
public enum DragEffects : byte
{
    None = 0,
    Copy = 1,
    Move = 2,
    Link = 4,
}

public enum ConsoleLevel : byte { Log, Info, Warn, Error, Debug }

/// <summary>The kind of media under a context menu (<see cref="ContextMenuRequested"/>, #1296).</summary>
public enum ContextMenuMediaKind
{
    None, Image, Video, Audio,
}
