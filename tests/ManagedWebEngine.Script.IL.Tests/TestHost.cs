using ManagedWebEngine.Dom;
using ManagedWebEngine.WebAudio;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>A host without a document: keeps the console lines, the queued microtasks and the timers (in order, without delays).</summary>
internal sealed class TestHost : IScriptHost
{
    public List<string> Lines { get; } = [];

    public Queue<ScriptCallback> Microtasks { get; } = new();

    /// <summary>When set, eval and the Function constructor are refused with this message (as by a CSP without 'unsafe-eval').</summary>
    public string? StringCompilationRefusal { get; set; }

    public string? CheckStringCompilation() => StringCompilationRefusal;

    public void Console(ScriptConsoleLevel level, string text, string url, int line) => Lines.Add(text);

    public Queue<ScriptCallback> Timers { get; } = new();

    /// <summary>The host's tasks with arguments, run in order after the microtasks and before the timers.</summary>
    public Queue<(ScriptCallback Callback, object?[] Arguments)> Tasks { get; } = new();

    public int SetTimer(ScriptCallback callback, double delayMilliseconds, bool repeat)
    {
        Timers.Enqueue(callback);
        return Timers.Count;
    }

    /// <summary>The event loop: every microtask, then one timer and its microtasks, until both are empty.</summary>
    public void RunEventLoop(IScriptRealm realm)
    {
        while (true)
        {
            while (Microtasks.TryDequeue(out var microtask))
            {
                var result = realm.Invoke(microtask);
                if (!result.Succeeded)
                {
                    Lines.Add("error: " + result.Error!.Message);
                }
            }

            // A task of the host with its arguments (an audio context's state change and completions) before the timers.
            if (Tasks.TryDequeue(out var task))
            {
                var taskResult = realm.Invoke(task.Callback, task.Arguments);
                if (!taskResult.Succeeded)
                {
                    Lines.Add("error: " + taskResult.Error!.Message);
                }

                continue;
            }

            if (!Timers.TryDequeue(out var timer))
            {
                return;
            }

            var timerResult = realm.Invoke(timer);
            if (!timerResult.Succeeded)
            {
                Lines.Add("error: " + timerResult.Error!.Message);
            }
        }
    }

    public void ClearTimer(int id)
    {
    }

    public void QueueMicrotask(ScriptCallback callback) => Microtasks.Enqueue(callback);

    /// <summary>The WebAssembly engine of the realm (#1496); null: no WebAssembly global.</summary>
    public ManagedWebEngine.Wasm.IWasmEngine? Wasm { get; init; }

    /// <summary>Compiles at once; the completion runs as a task of its own after the microtasks (queued as a timer).</summary>
    public Task<ManagedWebEngine.Wasm.IWasmModule> CompileWasm(byte[] bytes, ScriptCallback completion)
    {
        Timers.Enqueue(completion);
        try
        {
            return Task.FromResult(Wasm!.Compile(bytes));
        }
        catch (ManagedWebEngine.Wasm.WasmCompileError e)
        {
            return Task.FromException<ManagedWebEngine.Wasm.IWasmModule>(e);
        }
    }

    // ----- Permissions, clipboard, fullscreen and WebAuthn (#1575): answered at once, the completion runs as a task (a timer). -----

    public Task<string>? PermissionQuery(string name, ScriptCallback completion)
    {
        Timers.Enqueue(completion);
        Calls.Add($"permission {name}");
        return Task.FromResult(name == "camera" ? "granted" : "prompt");
    }

    public string ClipboardText { get; set; } = string.Empty;

    public string? ClipboardDenied(bool read) => null;

    public void ClipboardWrite(string text, string html) => ClipboardText = text;

    public Task<ScriptClipboardData>? ClipboardRead(ScriptCallback completion)
    {
        Timers.Enqueue(completion);
        return Task.FromResult(new ScriptClipboardData(true, ClipboardText, string.Empty, []));
    }

    public bool FullscreenEnabled => true;

    public Task<string?>? RequestFullscreen(Element element, ScriptCallback completion)
    {
        Timers.Enqueue(completion);
        Calls.Add($"fullscreen {element.LocalName}");
        return Task.FromResult<string?>(null);
    }

    public Task<string?>? ExitFullscreen(ScriptCallback completion)
    {
        Timers.Enqueue(completion);
        Calls.Add("exit fullscreen");
        return Task.FromResult<string?>(null);
    }

    /// <summary>The credential the WebAuthn operations answer with; null: they fail with NotAllowedError.</summary>
    public ScriptCredential? Credential { get; set; }

    public List<ScriptCredentialRequest> CredentialRequests { get; } = [];

    public Task<ScriptCredential>? WebAuthn(ScriptCredentialRequest request, ScriptCallback completion, CancellationToken abort)
    {
        Timers.Enqueue(completion);
        CredentialRequests.Add(request);
        return Credential is { } credential
            ? Task.FromResult(credential)
            : Task.FromException<ScriptCredential>(new ScriptCredentialException("NotAllowedError", "No authenticator."));
    }

    /// <summary>The bitmap of every canvas element's 2D context (#1577); null: getContext('2d') answers null.</summary>
    public ManagedWebEngine.Paint.ICanvas2DSurface? Canvas2D { get; set; }

    public ManagedWebEngine.Paint.ICanvas2DSurface? GetCanvas2D(Element canvas) => Canvas2D;

    public void CanvasDrawn(Element canvas) => Calls.Add("drawn " + canvas.LocalName);

    /// <summary>The colours the canvas tests use, as the color property parses them.</summary>
    public ManagedWebEngine.Primitives.Color? ParseCanvasColor(string text) => text switch
    {
        "red" => new ManagedWebEngine.Primitives.Color(255, 0, 0, 255),
        "rgba(0, 0, 255, 0.5)" => new ManagedWebEngine.Primitives.Color(0, 0, 255, 128),
        _ => null,
    };

    /// <summary>Makes a canvas's WebGL context (#1577), once per canvas; null: no WebGL.</summary>
    public Func<Gpu.WebGlContextAttributes, bool, Gpu.IWebGlContext>? WebGl { get; init; }

    private readonly Dictionary<Element, Gpu.IWebGlContext> _webGl = [];

    public Gpu.IWebGlContext? GetWebGl(Element canvas, Gpu.WebGlContextAttributes attributes, bool webgl2 = false)
    {
        if (!_webGl.TryGetValue(canvas, out var context) && WebGl is not null)
        {
            _webGl[canvas] = context = WebGl(attributes, webgl2);
        }

        return context;
    }

    /// <summary>The state every media element reports (#1496); null: the elements have no media.</summary>
    public ScriptMediaState? MediaState { get; set; }

    /// <summary>
    /// The capture devices (#1578): one test camera; getUserMedia answers at once with its track, the completion runs as a
    /// task of its own after the microtasks (queued as a timer).
    /// </summary>
    public Task<string>? GetUserMedia(string constraintsJson, ScriptCallback completion)
    {
        Calls.Add("getUserMedia " + constraintsJson);
        Timers.Enqueue(completion);
        return Task.FromResult("""{"tracks":[{"id":"cam-1","kind":"video","label":"Test camera","settings":{"width":640,"height":480},"capabilities":{},"constraints":{}}]}""");
    }

    public string EnumerateMediaDevices() =>
        """[{"deviceId":"cam","kind":"videoinput","label":"Test camera","groupId":"g"},{"deviceId":"mic","kind":"audioinput","label":"Test microphone","groupId":"g"}]""";

    public string MediaTrackCommand(string trackId, string command, string argumentJson)
    {
        Calls.Add($"track {trackId} {command}");
        return command == "describe"
            ? """{"id":"cam-1","kind":"video","label":"Test camera","settings":{"width":640,"height":480},"capabilities":{},"constraints":{}}"""
            : "{}";
    }

    /// <summary>The realm's handler of capture events (#1578).</summary>
    public ScriptCallback? CaptureListener { get; private set; }

    public void SetMediaCaptureListener(ScriptCallback onEvent) => CaptureListener = onEvent;

    public void SetMediaSourceObject(Element media, IReadOnlyList<string>? trackIds) =>
        Calls.Add($"srcObject {media.LocalName} {(trackIds is null ? "none" : string.Join(",", trackIds))}");

    /// <summary>The codecs (#1578): only "vp8"; its decoder turns a chunk into a 1×1 frame of the chunk's first four bytes.</summary>
    public bool IsCodecSupported(ManagedWebEngine.Media.MediaCodecConfig config) => config.Codec == "vp8";

    public IScriptCodec? CreateCodec(ManagedWebEngine.Media.MediaCodecConfig config, ScriptCallback onOutput) =>
        config.Codec == "vp8" ? new TestCodec(this, onOutput) : null;

    /// <summary>A decoder whose outputs are ready at once; the host's output callback runs as a timer.</summary>
    private sealed class TestCodec(TestHost host, ScriptCallback onOutput) : IScriptCodec
    {
        private readonly Queue<ScriptCodecOutput> _outputs = new();

        public void Decode(ManagedWebEngine.Media.EncodedMediaChunk chunk) =>
            Ready(new ScriptCodecOutput { Frame = new(1, 1, 4, chunk.Data[..4], chunk.Timestamp, chunk.Duration) });

        public void Encode(ManagedWebEngine.Media.CodecVideoFrame frame, bool keyFrame) =>
            Ready(new ScriptCodecOutput { Chunk = new(keyFrame, frame.Timestamp, frame.Duration, frame.Pixels[..4]) });

        public void Encode(ManagedWebEngine.Media.CodecAudioData data) => throw new NotSupportedException();

        public void Flush(int id) => Ready(new ScriptCodecOutput { Flushed = id });

        public void Reset() => _outputs.Clear();

        public void Close() => _outputs.Clear();

        public ScriptCodecOutput? TakeOutput() => _outputs.TryDequeue(out var output) ? output : null;

        private void Ready(ScriptCodecOutput output)
        {
            _outputs.Enqueue(output);
            host.Timers.Enqueue(onOutput);
        }
    }

    /// <summary>The media commands of the page, as "command value".</summary>
    public List<string> MediaCommands { get; } = [];

    public ScriptMediaState? GetMediaState(Element media) => MediaState;

    public void MediaCommand(Element media, ScriptMediaCommand command, double value) =>
        MediaCommands.Add(FormattableString.Invariant($"{command} {value}"));

    public string CanPlayMediaType(string type) => type.StartsWith("video/mp4", StringComparison.Ordinal) ? "maybe" : string.Empty;

    public bool IsMediaSourceTypeSupported(string type) => type.StartsWith("video/mp4", StringComparison.Ordinal);

    public bool MatchesSelector(Element element, string selectors) => throw new NotSupportedException();

    public Element? QuerySelector(Node root, string selectors) => throw new NotSupportedException();

    public IReadOnlyList<Element> QuerySelectorAll(Node root, string selectors) => throw new NotSupportedException();

    public DocumentFragment ParseFragment(string markup, Element context, bool allowDeclarativeShadowRoots) => throw new NotSupportedException();

    public Document ParseHtmlUnsafe(string html) => throw new NotSupportedException();

    public string SerializeNode(Node node, bool includeNode) => throw new NotSupportedException();

    public string GetHtml(Node node, bool serializableShadowRoots, IReadOnlyCollection<ShadowRoot> shadowRoots) => throw new NotSupportedException();

    /// <summary>A small declaration parser for the CSSOM tests (#1576): the properties it knows, the last declaration of each.</summary>
    public IReadOnlyList<StyleDeclaration> ParseStyleDeclarations(string text)
    {
        var declarations = new List<StyleDeclaration>();
        foreach (var part in text.Split(';'))
        {
            var colon = part.IndexOf(':', StringComparison.Ordinal);
            var property = colon < 0 ? string.Empty : part[..colon].Trim().ToLowerInvariant();
            if (property is not ("color" or "margin-top" or "font-size" or "float" or "src" or "font-family"))
            {
                continue;
            }

            var value = part[(colon + 1)..].Trim();
            var important = value.EndsWith("!important", StringComparison.OrdinalIgnoreCase);
            value = important ? value[..^"!important".Length].Trim() : value;
            declarations.RemoveAll(d => d.Property == property);
            declarations.Add(new StyleDeclaration(property, value, important));
        }

        return declarations;
    }

    /// <summary>A selector is valid unless it names the pseudo-class :bogus (#1576).</summary>
    public bool IsValidSelector(string selectors) => !selectors.Contains(":bogus", StringComparison.Ordinal);

    /// <summary>The module scripts the host serves, by URL (#1416).</summary>
    public Dictionary<string, string> Modules { get; } = new(StringComparer.Ordinal);

    /// <summary>The URLs <see cref="LoadModule"/> was asked for, in order.</summary>
    public List<string> LoadedModules { get; } = [];

    public string? ResolveModule(string specifier, string referrerUrl) =>
        Uri.TryCreate(new Uri(referrerUrl), specifier, out var url) ? url.AbsoluteUri : null;

    public ScriptSource? LoadModule(string url)
    {
        LoadedModules.Add(url);
        return Modules.TryGetValue(url, out var text) ? new ScriptSource(text, url) : null;
    }

    /// <summary>The computed style every element gets (#1475).</summary>
    public Dictionary<string, string> ComputedStyle { get; } = new(StringComparer.Ordinal) { ["color"] = "rgb(0, 0, 0)", ["font-size"] = "16px" };

    public IReadOnlyDictionary<string, string> GetComputedStyle(Element element, string? pseudoElement) => ComputedStyle;

    /// <summary>The observers' and idle callbacks' callbacks by id (#1475), and the targets observed, as "kind id tag".</summary>
    public List<ScriptCallback> ObserverCallbacks { get; } = [];

    public int CreateIntersectionObserver(ScriptIntersectionOptions options, ScriptCallback callback)
    {
        Calls.Add($"intersection {string.Join(",", options.RootMargin.Select(m => m.Value + (m.Percent ? "%" : "px")))} {string.Join(",", options.Thresholds)}");
        ObserverCallbacks.Add(callback);
        return ObserverCallbacks.Count;
    }

    public void ObserveIntersection(int observer, Element target) => Calls.Add($"observe intersection {observer} {target.LocalName}");

    public int CreateResizeObserver(ScriptCallback callback)
    {
        ObserverCallbacks.Add(callback);
        return ObserverCallbacks.Count;
    }

    public void ObserveResize(int observer, Element target, ScriptResizeBox box) => Calls.Add($"observe resize {observer} {target.LocalName} {box}");

    public int RequestIdleCallback(ScriptCallback callback, double timeoutMilliseconds)
    {
        ObserverCallbacks.Add(callback);
        return ObserverCallbacks.Count;
    }

    public ElementLayout? GetElementLayout(Element element) => throw new NotSupportedException();

    public void ScrollElement(Element element, double left, double top, ScriptScrollBehavior behavior, bool relative) => throw new NotSupportedException();

    public void ScrollIntoView(Element element, bool alignToTop, ScriptScrollBehavior behavior) => throw new NotSupportedException();

    public ScriptViewport GetViewport() => new(800, 600, 1, 0, 0);

    public void ScrollViewport(double x, double y, ScriptScrollBehavior behavior, bool relative) => Calls.Add($"scroll {x} {y}");

    /// <summary>The animation frame callbacks, in the order they were requested (#1475).</summary>
    public List<ScriptCallback> Frames { get; } = [];

    public int RequestAnimationFrame(ScriptCallback callback)
    {
        Frames.Add(callback);
        return Frames.Count;
    }

    public void CancelAnimationFrame(int id) => Calls.Add($"cancelAnimationFrame {id}");

    /// <summary>The host calls of the window's bindings (navigation, history, dialogs, scrolling), in order (#1475).</summary>
    public List<string> Calls { get; } = [];

    /// <summary>When set, event handler content attributes are refused (as by a CSP without 'unsafe-inline').</summary>
    public bool RefuseHandlerAttributes { get; set; }

    public bool AllowsEventHandlerAttribute(Element element, string source) => !RefuseHandlerAttributes;

    public ScriptDialogAnswer ShowDialog(ScriptDialogKind kind, string message, string? defaultText)
    {
        Calls.Add($"{kind} {message}");
        return new ScriptDialogAnswer(true, kind == ScriptDialogKind.Prompt ? "answer" : null);
    }

    /// <summary>The media queries that match (#1475).</summary>
    public HashSet<string> MatchingMedia { get; } = new(StringComparer.Ordinal) { "(min-width: 100px)" };

    public bool MatchMedia(string query) => MatchingMedia.Contains(query);

    public string DocumentUrl { get; set; } = "about:blank";

    public void Navigate(string url, bool replace) => Calls.Add($"navigate {url} {replace}");

    public void Reload() => Calls.Add("reload");

    public void PushHistory(string url, string? state, bool replace)
    {
        Calls.Add($"push {url} {state} {replace}");
        HistoryState = state;
        HistoryLength++;
    }

    public void TraverseHistory(int delta) => Calls.Add($"traverse {delta}");

    public int HistoryLength { get; private set; } = 1;

    public string? HistoryState { get; private set; }

    public ScriptNavigator Navigator { get; } = new("test", "5.0", "Linux", null, ["en"]);

    /// <summary>When set, the answer of WebAuthn's operations (#1494); the completion runs as the next task.</summary>
    public Func<ScriptCredentialRequest, ScriptCredential>? WebAuthnAnswer { get; set; }

    public List<ScriptCredentialRequest> CredentialRequests { get; } = [];

    public Task<ScriptCredential>? WebAuthn(ScriptCredentialRequest request, ScriptCallback completion, CancellationToken abort)
    {
        if (WebAuthnAnswer is not { } answer)
        {
            return null;
        }

        CredentialRequests.Add(request);
        Timers.Enqueue(completion);
        try
        {
            return Task.FromResult(answer(request));
        }
        catch (ScriptCredentialException failure)
        {
            return Task.FromException<ScriptCredential>(failure);
        }
    }

    /// <summary>The clipboard of the async Clipboard API (#1494): always allowed, read answers with its text.</summary>
    public (string Text, string Html) Clipboard { get; set; } = (string.Empty, string.Empty);

    public string? ClipboardDenied(bool read) => null;

    public void ClipboardWrite(string text, string html) => Clipboard = (text, html);

    public Task<ScriptClipboardData>? ClipboardRead(ScriptCallback completion)
    {
        Timers.Enqueue(completion);
        return Task.FromResult(new ScriptClipboardData(true, Clipboard.Text, Clipboard.Html, []));
    }

    /// <summary>The answer of fetch's requests, kept with them; without it a request is not supported.</summary>
    public Func<ScriptRequest, ScriptResponse>? FetchResponse { get; set; }

    public List<ScriptRequest> Requests { get; } = [];

    /// <summary>Answers at once; the completion runs as the next task, as the engine's network task would.</summary>
    public Task<ScriptResponse> Fetch(ScriptRequest request, ScriptCallback completion, CancellationToken abort)
    {
        var respond = FetchResponse ?? throw new NotSupportedException();
        Requests.Add(request);
        Timers.Enqueue(completion);
        return Task.FromResult(respond(request));
    }

    /// <summary>The streamed requests of the realm (EventSource): the request and the callback the test reports to.</summary>
    public List<(ScriptRequest Request, ScriptCallback OnEvent)> Streams { get; } = [];

    public int ClosedStreams { get; private set; }

    public IScriptStream FetchStream(ScriptRequest request, ScriptCallback onEvent)
    {
        Streams.Add((request, onEvent));
        return new TestStream(this);
    }

    private sealed class TestStream(TestHost host) : IScriptStream
    {
        public void Close() => host.ClosedStreams++;
    }

    /// <summary>The WebSockets the realm opened: the URL, the event callback and what the script sent.</summary>
    public List<(string Url, ScriptCallback OnEvent, List<string> Sent)> Sockets { get; } = [];

    public IScriptWebSocket OpenWebSocket(string url, IReadOnlyList<string> protocols, ScriptCallback onEvent)
    {
        var socket = new TestWebSocket();
        Sockets.Add((url, onEvent, socket.Sent));
        return socket;
    }

    private sealed class TestWebSocket : IScriptWebSocket
    {
        public List<string> Sent { get; } = [];

        public void Send(bool text, byte[] data) => Sent.Add((text ? "text " : "binary ") + System.Text.Encoding.UTF8.GetString(data));

        public void Close(int? code, string reason) => Sent.Add($"close {code} {reason}");
    }

    /// <summary>The Web Audio engine of the audio contexts (#1579); null: no Web Audio.</summary>
    public IWebAudioEngine? WebAudio { get; init; }

    /// <summary>A real-time context over a graph of <see cref="WebAudio"/>: suspended until resume, its changes as tasks.</summary>
    public IScriptAudioContext? CreateAudioContext(float? sampleRate, ScriptCallback onStateChange, ScriptCallback onEnded) =>
        WebAudio is null ? null : new TestAudioContext(this, WebAudio.CreateGraph(sampleRate ?? 48000, 2), onStateChange);

    public IAudioGraph? CreateOfflineAudioGraph(int channels, float sampleRate, ScriptCallback onEnded) =>
        WebAudio?.CreateGraph(sampleRate, channels);

    /// <summary>Renders at once; the completion runs as a task of its own after the microtasks (queued as a timer).</summary>
    public Task<float[][]>? RenderOfflineAudio(IAudioGraph graph, int length, ScriptCallback completion)
    {
        Timers.Enqueue(completion);
        return Task.FromResult(graph.RenderOffline(length));
    }

    /// <summary>An audio context without an audio device: the state changes at once, the completion follows the state change.</summary>
    private sealed class TestAudioContext(TestHost host, IAudioGraph graph, ScriptCallback onStateChange) : IScriptAudioContext
    {
        public IAudioGraph Graph { get; } = graph;

        public string State { get; private set; } = "suspended";

        public double CurrentTime => 0.25;

        public double BaseLatency => 0.01;

        public double OutputLatency => 0.02;

        public Task Resume(ScriptCallback completion) => Change("running", completion);

        public Task Suspend(ScriptCallback completion) => Change("suspended", completion);

        public Task Close(ScriptCallback completion) => Change("closed", completion);

        private Task Change(string state, ScriptCallback completion)
        {
            if (State != state)
            {
                State = state;
                host.Tasks.Enqueue((onStateChange, [state]));
            }

            host.Tasks.Enqueue((completion, [null]));
            return Task.CompletedTask;
        }
    }
}
