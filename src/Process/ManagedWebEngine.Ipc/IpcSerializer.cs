using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The wire format of the host messages (Q10): one UTF-8 JSON object per message, System.Text.Json with source generation.
/// The message records stay plain data in Host.Abstractions; the polymorphism (a "$type" property with the record's name)
/// is added here, so the contract carries no serializer attribute. Frames do not go through JSON (see <see cref="SharedFrames"/>).
/// </summary>
public static class IpcSerializer
{
    private static readonly Type[] HostMessageTypes =
    [
        typeof(CreatePage), typeof(DeclineNewWindow), typeof(SetProxy), typeof(ClearHttpCache), typeof(ClosePage), typeof(Navigate), typeof(Reload), typeof(Stop), typeof(Resize),
        typeof(PointerInput), typeof(WheelInput), typeof(KeyInput), typeof(TextInput), typeof(PasteText), typeof(CompositionUpdate), typeof(CompositionCommit),
        typeof(CompositionCancel), typeof(ScrollTo), typeof(PopState), typeof(SetHistoryLength),
        typeof(GetPageText), typeof(FrameAck), typeof(FramePresented), typeof(SerializeDocument), typeof(PrintToPdf), typeof(EndPrintPreview), typeof(GetAccessibilityTree),
        typeof(PerformAccessibilityAction), typeof(SelectOptions), typeof(FilesChosen), typeof(SetInspectorEnabled), typeof(GetDomChildren), typeof(GetNodeStyles),
        typeof(GetBoxModel), typeof(HighlightNode), typeof(ClearHighlight), typeof(SetInspectMode), typeof(RemoteFrameStateChanged), typeof(Heartbeat),
        typeof(HangForTest), typeof(ExhaustMemoryForTest), typeof(ProbeSandboxForTest), typeof(SandboxProbeForTest),
        typeof(EvaluateScript), typeof(CallScriptFunction), typeof(GetRemoteProperties), typeof(ReleaseRemoteObjects), typeof(SetInitScripts),
        typeof(ContinueToUnsafeUrl), typeof(ContinueWithCertificateError), typeof(SetUserAgentMasks), typeof(SetUserAgentMaskTest), typeof(ShowUserAgentMaskWarning),
        typeof(SetNetworkEnabled), typeof(GetResponseBody), typeof(GetPerformanceMetrics), typeof(SetRequestInterception), typeof(SetExtraRequestHeaders),
        typeof(SetCacheDisabled), typeof(ResolvePausedRequest),
        typeof(SetDebuggerEnabled), typeof(SetBreakpoint), typeof(RemoveBreakpoint), typeof(SetPauseOnExceptions), typeof(PauseScript),
        typeof(ResumeScript), typeof(EvaluateOnCallFrame), typeof(JavaScriptDialogClosed), typeof(RequestClose),
        typeof(AcceptDownload), typeof(CancelDownload), typeof(DownloadUrl), typeof(InspectNode), typeof(Find), typeof(StopFind), typeof(AuthenticationAnswered), typeof(WebAuthnAnswered), typeof(ClipboardReadAnswered), typeof(PermissionAnswered), typeof(FullscreenAnswered), typeof(ExitFullscreen), typeof(StopMediaCapture), typeof(DisplayCaptureAnswered), typeof(ExternalDrag),
        typeof(FillLogin), typeof(LoadHtml), typeof(InlineResourceAnswered), typeof(SetContentPolicy), typeof(AllowRemoteContent),
        typeof(UrlCheckReply), typeof(BroadcastDelivered), typeof(StorageChangeDelivered),
        typeof(PictureInPictureFrameAck), typeof(PictureInPictureControl), typeof(PictureInPictureResized),
    ];

    private static readonly Type[] EngineMessageTypes =
    [
        typeof(PageCreated), typeof(NavigationStarted), typeof(NavigationCommitted), typeof(NavigationFailed), typeof(LoadStateChanged),
        typeof(TitleChanged), typeof(FaviconChanged), typeof(FrameReady), typeof(DocumentSizeChanged), typeof(ScrollPositionChanged), typeof(CursorChanged),
        typeof(LinkClicked), typeof(NewWindowRequested), typeof(WindowCloseRequested), typeof(FormSubmitted), typeof(NavigationRequested), typeof(HistoryEntryChanged), typeof(HistoryTraversalRequested), typeof(PageText), typeof(DocumentSerialized), typeof(CopyToClipboard), typeof(TextInputCaret), typeof(AccessibilityTree),
        typeof(AccessibilityTreeChanged), typeof(OptionsSelected), typeof(FilePickerRequested), typeof(EngineFault), typeof(ConsoleMessage), typeof(DomChildren), typeof(DomChildrenChanged),
        typeof(DomNodeChanged), typeof(DomDocumentReplaced), typeof(NodeStyles), typeof(NodeBoxModel), typeof(NodeInspected),
        typeof(PageCrashed), typeof(RemoteFrameChanged), typeof(RemoteFrameRemoved), typeof(RemoteFramePointer), typeof(RemoteFrameWheel),
        typeof(RemoteFrameKey), typeof(RemoteFrameText), typeof(RemoteFrameComposition), typeof(HeartbeatReply), typeof(SandboxProbeResult), typeof(SandboxProbeReply),
        typeof(ScriptEvaluated), typeof(RemoteProperties), typeof(UnsafeUrlContinueRequested), typeof(CertificateErrorContinueRequested), typeof(UnsafeUrlBackRequested),
        typeof(UserAgentMaskRequested), typeof(UserAgentMaskActive), typeof(UserAgentMaskEnded),
        typeof(NetworkRequestStarted), typeof(NetworkResponseReceived), typeof(NetworkRequestFinished), typeof(NetworkRequestFailed),
        typeof(RequestPaused),
        typeof(ResponseBody), typeof(PerformanceMetricsReported), typeof(FullscreenRequested),
        typeof(PictureInPictureChanged), typeof(PictureInPictureFrame),
        typeof(DebuggerScriptParsed), typeof(DebuggerPaused), typeof(DebuggerResumed), typeof(JavaScriptDialogRequested),
        typeof(CloseAllowed), typeof(CloseCancelled), typeof(FindResult),
        typeof(DownloadStarted), typeof(DownloadData), typeof(DownloadFinished), typeof(ContextMenuRequested), typeof(AuthenticationRequested), typeof(ClipboardReadRequested), typeof(PermissionRequested), typeof(MediaCaptureStateChanged), typeof(DisplayCaptureRequested), typeof(DisplayCaptureEnded), typeof(DropEffectChanged),
        typeof(WebAuthnRequested), typeof(WebAuthnCancelled), typeof(WebAuthnFieldFocused),
        typeof(PrintData), typeof(PrintBand), typeof(PrintFinished), typeof(PrintRequested),
        typeof(LoginFormsFound), typeof(LoginFieldFocused), typeof(LoginSubmitted), typeof(InlineResourceRequested), typeof(RemoteContentBlocked),
        typeof(UrlCheckRequest), typeof(BroadcastPosted), typeof(NavigationTimingsReported), typeof(StorageChangePosted),
    ];

    private static readonly JsonSerializerOptions Options = new()
    {
        TypeInfoResolver = IpcJsonContext.Default.WithAddedModifier(AddMessageTypes),
    };

    private static readonly JsonTypeInfo<HostMessage> HostInfo = (JsonTypeInfo<HostMessage>)Options.GetTypeInfo(typeof(HostMessage));

    private static readonly JsonTypeInfo<EngineMessage> EngineInfo = (JsonTypeInfo<EngineMessage>)Options.GetTypeInfo(typeof(EngineMessage));

    public static byte[] Serialize(HostMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, HostInfo);

    public static byte[] Serialize(EngineMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, EngineInfo);

    /// <summary>Reads a host message; throws <see cref="JsonException"/> for anything that is not one.</summary>
    public static HostMessage DeserializeHostMessage(ReadOnlySpan<byte> json) =>
        JsonSerializer.Deserialize(json, HostInfo) ?? throw new JsonException("A host message cannot be null.");

    /// <summary>Reads an engine message; throws <see cref="JsonException"/> for anything that is not one.</summary>
    public static EngineMessage DeserializeEngineMessage(ReadOnlySpan<byte> json) =>
        JsonSerializer.Deserialize(json, EngineInfo) ?? throw new JsonException("An engine message cannot be null.");

    /// <summary>
    /// The identity options as one command line argument (<c>--user-agent &lt;json&gt;</c>) of the renderer and network
    /// programs (#1274).
    /// </summary>
    public static string SerializeUserAgent(UserAgentOptions options) => JsonSerializer.Serialize(options, IpcJsonContext.Default.UserAgentOptions);

    /// <summary>Reads <see cref="SerializeUserAgent"/>'s argument; throws <see cref="JsonException"/> for anything else.</summary>
    public static UserAgentOptions DeserializeUserAgent(string json) =>
        JsonSerializer.Deserialize(json, IpcJsonContext.Default.UserAgentOptions) ?? throw new JsonException("The user agent options cannot be null.");

    private static void AddMessageTypes(JsonTypeInfo info)
    {
        var derived = info.Type == typeof(HostMessage) ? HostMessageTypes : info.Type == typeof(EngineMessage) ? EngineMessageTypes : null;
        if (derived is null)
        {
            return;
        }

        info.PolymorphismOptions = new JsonPolymorphismOptions { UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization };
        foreach (var type in derived)
        {
            info.PolymorphismOptions.DerivedTypes.Add(new JsonDerivedType(type, type.Name));
        }
    }
}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(HostMessage))]
[JsonSerializable(typeof(CreatePage))]
[JsonSerializable(typeof(DeclineNewWindow))]
[JsonSerializable(typeof(NewWindowRequested))]
[JsonSerializable(typeof(WindowCloseRequested))]
[JsonSerializable(typeof(SetProxy))]
[JsonSerializable(typeof(ClearHttpCache))]
[JsonSerializable(typeof(ClosePage))]
[JsonSerializable(typeof(Navigate))]
[JsonSerializable(typeof(FormSubmitted))]
[JsonSerializable(typeof(Reload))]
[JsonSerializable(typeof(Stop))]
[JsonSerializable(typeof(Resize))]
[JsonSerializable(typeof(PointerInput))]
[JsonSerializable(typeof(WheelInput))]
[JsonSerializable(typeof(KeyInput))]
[JsonSerializable(typeof(TextInput))]
[JsonSerializable(typeof(PasteText))]
[JsonSerializable(typeof(CompositionUpdate))]
[JsonSerializable(typeof(CompositionCommit))]
[JsonSerializable(typeof(CompositionCancel))]
[JsonSerializable(typeof(ScrollTo))]
[JsonSerializable(typeof(PopState))]
[JsonSerializable(typeof(SetHistoryLength))]
[JsonSerializable(typeof(GetPageText))]
[JsonSerializable(typeof(Find))]
[JsonSerializable(typeof(StopFind))]
[JsonSerializable(typeof(FindResult))]
[JsonSerializable(typeof(FrameAck))]
[JsonSerializable(typeof(FramePresented))]
[JsonSerializable(typeof(SerializeDocument))]
[JsonSerializable(typeof(PrintToPdf))]
[JsonSerializable(typeof(EndPrintPreview))]
[JsonSerializable(typeof(PrintData))]
[JsonSerializable(typeof(PrintBand))]
[JsonSerializable(typeof(PrintFinished))]
[JsonSerializable(typeof(PrintRequested))]
[JsonSerializable(typeof(EvaluateScript))]
[JsonSerializable(typeof(CallScriptFunction))]
[JsonSerializable(typeof(GetRemoteProperties))]
[JsonSerializable(typeof(ReleaseRemoteObjects))]
[JsonSerializable(typeof(SetInitScripts))]
[JsonSerializable(typeof(GetAccessibilityTree))]
[JsonSerializable(typeof(PerformAccessibilityAction))]
[JsonSerializable(typeof(SelectOptions))]
[JsonSerializable(typeof(FilesChosen))]
[JsonSerializable(typeof(SetInspectorEnabled))]
[JsonSerializable(typeof(GetDomChildren))]
[JsonSerializable(typeof(GetNodeStyles))]
[JsonSerializable(typeof(GetBoxModel))]
[JsonSerializable(typeof(HighlightNode))]
[JsonSerializable(typeof(ClearHighlight))]
[JsonSerializable(typeof(SetInspectMode))]
[JsonSerializable(typeof(Heartbeat))]
[JsonSerializable(typeof(HangForTest))]
[JsonSerializable(typeof(ExhaustMemoryForTest))]
[JsonSerializable(typeof(ProbeSandboxForTest))]
[JsonSerializable(typeof(SandboxProbeForTest))]
[JsonSerializable(typeof(AcceptDownload))]
[JsonSerializable(typeof(CancelDownload))]
[JsonSerializable(typeof(DownloadUrl))]
[JsonSerializable(typeof(InspectNode))]
[JsonSerializable(typeof(EngineMessage))]
[JsonSerializable(typeof(DownloadStarted))]
[JsonSerializable(typeof(DownloadData))]
[JsonSerializable(typeof(DownloadFinished))]
[JsonSerializable(typeof(PageCreated))]
[JsonSerializable(typeof(NavigationStarted))]
[JsonSerializable(typeof(NavigationCommitted))]
[JsonSerializable(typeof(NavigationFailed))]
[JsonSerializable(typeof(LoadStateChanged))]
[JsonSerializable(typeof(TitleChanged))]
[JsonSerializable(typeof(FaviconChanged))]
[JsonSerializable(typeof(FrameReady))]
[JsonSerializable(typeof(DocumentSizeChanged))]
[JsonSerializable(typeof(ScrollPositionChanged))]
[JsonSerializable(typeof(CursorChanged))]
[JsonSerializable(typeof(LinkClicked))]
[JsonSerializable(typeof(FullscreenRequested))]
[JsonSerializable(typeof(PictureInPictureChanged))]
[JsonSerializable(typeof(PictureInPictureFrame))]
[JsonSerializable(typeof(PictureInPictureFrameAck))]
[JsonSerializable(typeof(PictureInPictureControl))]
[JsonSerializable(typeof(PictureInPictureResized))]
[JsonSerializable(typeof(UnsafeUrlContinueRequested))]
[JsonSerializable(typeof(UnsafeUrlBackRequested))]
[JsonSerializable(typeof(ContinueToUnsafeUrl))]
[JsonSerializable(typeof(ContinueWithCertificateError))]
[JsonSerializable(typeof(CertificateErrorContinueRequested))]
[JsonSerializable(typeof(SetUserAgentMasks))]
[JsonSerializable(typeof(SetUserAgentMaskTest))]
[JsonSerializable(typeof(SetContentPolicy))]
[JsonSerializable(typeof(AllowRemoteContent))]
[JsonSerializable(typeof(RemoteContentBlocked))]
[JsonSerializable(typeof(ShowUserAgentMaskWarning))]
[JsonSerializable(typeof(UserAgentMaskRequested))]
[JsonSerializable(typeof(UserAgentMaskActive))]
[JsonSerializable(typeof(UserAgentMaskEnded))]
[JsonSerializable(typeof(UserAgentOptions))]
[JsonSerializable(typeof(NavigationRequested))]
[JsonSerializable(typeof(JavaScriptDialogRequested))]
[JsonSerializable(typeof(JavaScriptDialogClosed))]
[JsonSerializable(typeof(AuthenticationRequested))]
[JsonSerializable(typeof(AuthenticationAnswered))]
[JsonSerializable(typeof(ClipboardReadRequested))]
[JsonSerializable(typeof(ClipboardReadAnswered))]
[JsonSerializable(typeof(PermissionRequested))]
[JsonSerializable(typeof(PermissionAnswered))]
[JsonSerializable(typeof(FullscreenAnswered))]
[JsonSerializable(typeof(ExitFullscreen))]
[JsonSerializable(typeof(StopMediaCapture))]
[JsonSerializable(typeof(MediaCaptureStateChanged))]
[JsonSerializable(typeof(DisplayCaptureRequested))]
[JsonSerializable(typeof(DisplayCaptureAnswered))]
[JsonSerializable(typeof(DisplayCaptureEnded))]
[JsonSerializable(typeof(LoadHtml))]
[JsonSerializable(typeof(InlineResourceRequested))]
[JsonSerializable(typeof(InlineResourceAnswered))]
[JsonSerializable(typeof(ClipboardFile))]
[JsonSerializable(typeof(ExternalDrag))]
[JsonSerializable(typeof(DropEffectChanged))]
[JsonSerializable(typeof(WebAuthnRequested))]
[JsonSerializable(typeof(WebAuthnAnswered))]
[JsonSerializable(typeof(WebAuthnCancelled))]
[JsonSerializable(typeof(WebAuthnFieldFocused))]
[JsonSerializable(typeof(RequestClose))]
[JsonSerializable(typeof(CloseAllowed))]
[JsonSerializable(typeof(CloseCancelled))]
[JsonSerializable(typeof(HistoryEntryChanged))]
[JsonSerializable(typeof(HistoryTraversalRequested))]
[JsonSerializable(typeof(PageText))]
[JsonSerializable(typeof(DocumentSerialized))]
[JsonSerializable(typeof(ScriptEvaluated))]
[JsonSerializable(typeof(SetNetworkEnabled))]
[JsonSerializable(typeof(GetResponseBody))]
[JsonSerializable(typeof(GetPerformanceMetrics))]
[JsonSerializable(typeof(SetRequestInterception))]
[JsonSerializable(typeof(SetExtraRequestHeaders))]
[JsonSerializable(typeof(SetCacheDisabled))]
[JsonSerializable(typeof(ResolvePausedRequest))]
[JsonSerializable(typeof(RequestPaused))]
[JsonSerializable(typeof(SetDebuggerEnabled))]
[JsonSerializable(typeof(SetBreakpoint))]
[JsonSerializable(typeof(RemoveBreakpoint))]
[JsonSerializable(typeof(SetPauseOnExceptions))]
[JsonSerializable(typeof(PauseScript))]
[JsonSerializable(typeof(ResumeScript))]
[JsonSerializable(typeof(EvaluateOnCallFrame))]
[JsonSerializable(typeof(DebuggerScriptParsed))]
[JsonSerializable(typeof(DebuggerPaused))]
[JsonSerializable(typeof(DebuggerResumed))]
[JsonSerializable(typeof(NetworkRequestStarted))]
[JsonSerializable(typeof(NetworkResponseReceived))]
[JsonSerializable(typeof(NetworkRequestFinished))]
[JsonSerializable(typeof(NetworkRequestFailed))]
[JsonSerializable(typeof(ResponseBody))]
[JsonSerializable(typeof(NavigationTimingsReported))]
[JsonSerializable(typeof(PerformanceMetricsReported))]
[JsonSerializable(typeof(RemoteProperties))]
[JsonSerializable(typeof(CopyToClipboard))]
[JsonSerializable(typeof(TextInputCaret))]
[JsonSerializable(typeof(ContextMenuRequested))]
[JsonSerializable(typeof(LoginFormsFound))]
[JsonSerializable(typeof(LoginFieldFocused))]
[JsonSerializable(typeof(LoginSubmitted))]
[JsonSerializable(typeof(FillLogin))]
[JsonSerializable(typeof(AccessibilityTree))]
[JsonSerializable(typeof(AccessibilityTreeChanged))]
[JsonSerializable(typeof(OptionsSelected))]
[JsonSerializable(typeof(FilePickerRequested))]
[JsonSerializable(typeof(EngineFault))]
[JsonSerializable(typeof(ConsoleMessage))]
[JsonSerializable(typeof(DomChildren))]
[JsonSerializable(typeof(DomChildrenChanged))]
[JsonSerializable(typeof(DomNodeChanged))]
[JsonSerializable(typeof(DomDocumentReplaced))]
[JsonSerializable(typeof(NodeStyles))]
[JsonSerializable(typeof(NodeBoxModel))]
[JsonSerializable(typeof(NodeInspected))]
[JsonSerializable(typeof(PageCrashed))]
[JsonSerializable(typeof(RemoteFrameChanged))]
[JsonSerializable(typeof(RemoteFrameRemoved))]
[JsonSerializable(typeof(RemoteFramePointer))]
[JsonSerializable(typeof(RemoteFrameWheel))]
[JsonSerializable(typeof(RemoteFrameKey))]
[JsonSerializable(typeof(RemoteFrameText))]
[JsonSerializable(typeof(RemoteFrameComposition))]
[JsonSerializable(typeof(RemoteFrameStateChanged))]
[JsonSerializable(typeof(HeartbeatReply))]
[JsonSerializable(typeof(SandboxProbeResult))]
[JsonSerializable(typeof(SandboxProbeReply))]
[JsonSerializable(typeof(UrlCheckRequest))]
[JsonSerializable(typeof(UrlCheckReply))]
[JsonSerializable(typeof(BroadcastPosted))]
[JsonSerializable(typeof(BroadcastDelivered))]
[JsonSerializable(typeof(StorageChangePosted))]
[JsonSerializable(typeof(StorageChangeDelivered))]
internal sealed partial class IpcJsonContext : JsonSerializerContext;

// The control messages of the boundary itself: they never reach the engine or the host.

/// <summary>The host asks the renderer whether it still answers; the renderer replies with <see cref="HeartbeatReply"/>.</summary>
internal sealed record Heartbeat(long Sequence) : HostMessage(new PageId(0));

/// <summary>The renderer's answer to <see cref="Heartbeat"/>.</summary>
internal sealed record HeartbeatReply(long Sequence) : EngineMessage(new PageId(0));

/// <summary>
/// The test hook of a hung renderer: a renderer started with --test-hooks stops reading and answering (it hangs) once it gets
/// this message; other renderers ignore it.
/// </summary>
internal sealed record HangForTest() : HostMessage(new PageId(0));

/// <summary>
/// The test hook of the memory limit (#1466): a renderer started with --test-hooks allocates until its memory limit ends it;
/// other renderers ignore it.
/// </summary>
internal sealed record ExhaustMemoryForTest() : HostMessage(new PageId(0));

/// <summary>
/// The test hook of the sandbox: a renderer started with --test-hooks tries from inside to read <paramref name="UserFile"/>,
/// to start a process and to connect to <paramref name="Port"/> on the loopback address, reads a system font file, and
/// answers with <see cref="SandboxProbeResult"/>; other renderers ignore it.
/// </summary>
internal sealed record ProbeSandboxForTest(string UserFile, int Port) : HostMessage(new PageId(0));

/// <summary>What the renderer could do from inside (<see cref="ProbeSandboxForTest"/>), and why not.</summary>
internal sealed record SandboxProbeResult(bool UserFileRead, bool ProcessStarted, bool SocketConnected, bool SystemFontRead, string Details)
    : EngineMessage(new PageId(0));

/// <summary>
/// The Linux sandbox's test hook: a renderer started with --test-hooks tries to create a socket, to list $HOME, to write a
/// file and to execute a program, and answers with <see cref="SandboxProbeReply"/>; other renderers ignore it.
/// </summary>
internal sealed record SandboxProbeForTest() : HostMessage(new PageId(0));

/// <summary>The renderer's answer to <see cref="SandboxProbeForTest"/>: true for each attempt that failed.</summary>
internal sealed record SandboxProbeReply(bool SocketBlocked, bool HomeBlocked, bool WriteBlocked, bool ExecveBlocked) : EngineMessage(new PageId(0));

/// <summary>
/// The renderer asks the host's URL check (<see cref="RendererProcessOptions.UrlCheck"/>, #1487) for its verdict on
/// <paramref name="Url"/>; the host answers with <see cref="UrlCheckReply"/> under the same <paramref name="Id"/>.
/// </summary>
internal sealed record UrlCheckRequest(long Id, string Url) : EngineMessage(new PageId(0));

/// <summary>The host's answer to <see cref="UrlCheckRequest"/>: the check's verdict (Unknown when it failed).</summary>
internal sealed record UrlCheckReply(long Id, ManagedWebEngine.UrlCheck.UrlVerdict Verdict) : HostMessage(new PageId(0));

/// <summary>
/// A BroadcastChannel message of the renderer (#1487) for the channels of <paramref name="Origin"/> (the origin that keys
/// storage) named <paramref name="Name"/> in the other renderers; <paramref name="Data"/> is the structured clone, encoded.
/// </summary>
internal sealed record BroadcastPosted(string Origin, string Name, byte[] Data) : EngineMessage(new PageId(0));

/// <summary>A <see cref="BroadcastPosted"/> of another renderer, for this renderer's channels of the origin and name.</summary>
internal sealed record BroadcastDelivered(string Origin, string Name, byte[] Data) : HostMessage(new PageId(0));

/// <summary>
/// A change of the renderer's localStorage (#1565) for the storage events of the documents of <paramref name="Origin"/> in the
/// other renderers, which share the items through the network process: the key, the old and the new value (all three null for
/// a clear) and the URL of the document that made it.
/// </summary>
internal sealed record StorageChangePosted(string Origin, string? Key, string? OldValue, string? NewValue, string Url) : EngineMessage(new PageId(0));

/// <summary>A <see cref="StorageChangePosted"/> of another renderer, for the storage events of this renderer's documents.</summary>
internal sealed record StorageChangeDelivered(string Origin, string? Key, string? OldValue, string? NewValue, string Url) : HostMessage(new PageId(0));
