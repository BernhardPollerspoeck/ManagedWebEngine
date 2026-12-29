using System.Diagnostics;
using System.Text.Json.Nodes;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;

namespace ManagedWebEngine.Cdp;

/// <summary>The pixels of the last frame of a target, copied out of the engine's buffer (BGRA8 premultiplied).</summary>
internal sealed record CdpFrame(long Sequence, byte[] Pixels, int Width, int Height, int Stride);

/// <summary>
/// One page target: its engine page, the main frame's state (URL, title, loader, viewport, scroll), the last frame, and the
/// commands that wait for the engine (navigation, screenshot, HTML). State is guarded by the browser's lock.
/// </summary>
internal sealed class CdpTarget
{
    private readonly CdpBrowser _browser;

    // Keeps "this is the current navigation" and its Navigate message in the same order for the engine.
    private readonly SemaphoreSlim _navigationOrder = new(1, 1);
    private readonly Dictionary<long, string> _loaders = [];
    private readonly Dictionary<long, TaskCompletionSource<string?>> _navigations = [];
    private readonly Dictionary<long, TaskCompletionSource<string>> _serializations = [];
    private readonly Dictionary<long, TaskCompletionSource<ScriptEvaluated>> _evaluations = [];
    private readonly Dictionary<long, TaskCompletionSource<RemoteProperties>> _properties = [];

    // The execution contexts of the current document: the main world ("") and the isolated worlds by name, each with its id.
    private readonly Dictionary<string, int> _contexts = new(StringComparer.Ordinal) { [string.Empty] = 0 };
    private readonly Dictionary<string, (string Source, string? WorldName)> _initScripts = new(StringComparer.Ordinal);

    // DOM node ids of the DOM domain: each stands for a remote object of the current document.
    private readonly Dictionary<int, string> _nodes = [];
    // Node id 1 is the document (DOM.getDocument); the ids handed out for other nodes start after it.
    private const int DocumentNode = 1;
    private int _lastNode = DocumentNode;
    private readonly List<(Func<CdpFrame, bool> Match, TaskCompletionSource<CdpFrame> Waiter)> _frameWaiters = [];
    private long _currentNavigation;
    private string _url = "about:blank";

    // The script dialog the page waits on (#1271), answered by Page.handleJavaScriptDialog.
    private JavaScriptDialogRequested? _dialog;
    private string _title = string.Empty;
    private string _loaderId = CdpBrowser.NewId();

    // The Page.lifecycleEvent payloads of the current document, which Page.setLifecycleEventsEnabled sends again (#1359).
    private readonly List<JsonObject> _lifecycle = [];
    private float _scrollX;
    private float _scrollY;
    private CdpFrame? _frame;
    private long _frameSequence;

    // Screenshots take only frames from this sequence number on: the engine sends a frame after a commit and after load
    // state Complete, so a screenshot right after loadEventFired shows the finished page, not the frame before it.
    private long _firstCurrentFrame;
    private bool _closed;

    public CdpTarget(CdpBrowser browser, PageId page, int width, int height)
    {
        _browser = browser;
        Page = page;
        Width = width;
        Height = height;
        _contexts[string.Empty] = (int)browser.NextId();
        Network = new CdpNetwork(browser, this);
        Performance = new CdpPerformance(browser, this);
        WebAuthn = new CdpWebAuthn(browser, this);
    }

    public string Id { get; } = CdpBrowser.NewId();

    /// <summary>The Network and Fetch domains of the page (#1309).</summary>
    public CdpNetwork Network { get; }

    /// <summary>The Performance and Memory domains of the page (#1330).</summary>
    public CdpPerformance Performance { get; }

    /// <summary>The WebAuthn domain of the page: its virtual authenticators (#1428).</summary>
    public CdpWebAuthn WebAuthn { get; }

    /// <summary>The loader id of the current document (Page.frameNavigated's, and the Network events').</summary>
    public string LoaderId
    {
        get
        {
            lock (_browser.Gate)
            {
                return _loaderId;
            }
        }
    }

    public PageId Page { get; }

    /// <summary>The target whose page opened this one as a popup (#1270); null for none. Target info's openerId.</summary>
    public string? OpenerId { get; init; }

    /// <summary>The browser's lock, which guards the state of targets and sessions.</summary>
    public Lock Gate => _browser.Gate;

    /// <summary>The viewport in CSS px.</summary>
    public int Width { get; private set; }

    public int Height { get; private set; }

    /// <summary>Device pixels per CSS px.</summary>
    public float Scale { get; private set; } = 1;

    public int DeviceWidth => (int)MathF.Ceiling(Width * Scale);

    public int DeviceHeight => (int)MathF.Ceiling(Height * Scale);

    private IEngineConnection Engine => _browser.Engine;

    public (string Url, string Title) Info()
    {
        lock (_browser.Gate)
        {
            return (_url, _title);
        }
    }

    public JsonObject InfoJson()
    {
        var (url, title) = Info();
        var info = new JsonObject
        {
            ["targetId"] = Id,
            ["type"] = "page",
            ["title"] = title,
            ["url"] = url,
            ["attached"] = false,
            ["canAccessOpener"] = false,
            ["browserContextId"] = _browser.Id,
        };
        if (OpenerId is not null)
        {
            info["openerId"] = OpenerId;
        }

        return info;
    }

    /// <summary>The execution contexts of the current document as Runtime.executionContextCreated describes them.</summary>
    public List<JsonObject> ContextsJson()
    {
        lock (_browser.Gate)
        {
            return [.. _contexts.Select(c => new JsonObject
            {
                ["id"] = c.Value,
                ["origin"] = Origin(_url),
                ["name"] = c.Key,
                ["uniqueId"] = $"{Id}.{c.Value}",
                ["auxData"] = new JsonObject
                {
                    ["isDefault"] = c.Key.Length == 0,
                    ["type"] = c.Key.Length == 0 ? "default" : "isolated",
                    ["frameId"] = Id,
                },
            })];
        }
    }

    /// <summary>True if the context id belongs to the current document (0, no id, is the main world).</summary>
    public bool HasContext(int? contextId)
    {
        lock (_browser.Gate)
        {
            return contextId is null || _contexts.ContainsValue(contextId.Value);
        }
    }

    /// <summary>Adds an isolated world to the current and every later document; returns its context id.</summary>
    public int AddWorld(string name)
    {
        int id;
        bool created;
        lock (_browser.Gate)
        {
            created = !_contexts.TryGetValue(name, out id);
            if (created)
            {
                id = _contexts[name] = (int)_browser.NextId();
            }
        }

        if (created)
        {
            EmitContext(name);
        }

        return id;
    }

    public async Task<string> AddInitScriptAsync(string source, string? worldName)
    {
        var identifier = _browser.NextId().ToString(System.Globalization.CultureInfo.InvariantCulture);
        lock (_browser.Gate)
        {
            _initScripts[identifier] = (source, worldName);
        }

        if (!string.IsNullOrEmpty(worldName))
        {
            AddWorld(worldName);
        }

        await SendInitScriptsAsync().ConfigureAwait(false);
        return identifier;
    }

    public async Task RemoveInitScriptAsync(string identifier)
    {
        lock (_browser.Gate)
        {
            _initScripts.Remove(identifier);
        }

        await SendInitScriptsAsync().ConfigureAwait(false);
    }

    public Task<ScriptEvaluated> EvaluateAsync(string expression, bool returnByValue, bool awaitPromise, string? objectGroup) =>
        Request(_evaluations, request => new EvaluateScript(Page, request, expression, returnByValue, awaitPromise, objectGroup));

    public Task<ScriptEvaluated> CallFunctionAsync(string declaration, RemoteArgument self, RemoteArgument[] arguments, bool returnByValue,
        bool awaitPromise, string? objectGroup) =>
        Request(_evaluations, request => new CallScriptFunction(Page, request, declaration, self, arguments, returnByValue, awaitPromise,
            objectGroup));

    public Task<RemoteProperties> GetPropertiesAsync(string objectId, bool ownProperties) =>
        Request(_properties, request => new GetRemoteProperties(Page, request, objectId, ownProperties));

    public Task ReleaseAsync(string? objectId, string? objectGroup) =>
        Engine.SendAsync(new ReleaseRemoteObjects(Page, objectId, objectGroup)).AsTask();

    /// <summary>The DOM node id of a remote object (a new id for every object handed in).</summary>
    public int AddNode(string objectId)
    {
        lock (_browser.Gate)
        {
            _nodes[++_lastNode] = objectId;
            return _lastNode;
        }
    }

    /// <summary>The remote object of a DOM node id; null for an unknown id.</summary>
    public string? NodeObject(int nodeId)
    {
        lock (_browser.Gate)
        {
            return _nodes.GetValueOrDefault(nodeId);
        }
    }

    private async Task SendInitScriptsAsync()
    {
        InitScript[] sources;
        lock (_browser.Gate)
        {
            sources = [.. _initScripts.Values.Where(s => s.Source.Length > 0).Select(s => new InitScript(s.Source))];
        }

        await Engine.SendAsync(new SetInitScripts(Page, sources)).ConfigureAwait(false);
    }

    private async Task<T> Request<T>(Dictionary<long, TaskCompletionSource<T>> pending, Func<long, HostMessage> create)
    {
        var request = _browser.NextId();
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_browser.Gate)
        {
            if (_closed)
            {
                throw new CdpException(-32000, "Target closed.");
            }

            pending[request] = answer;
        }

        await Engine.SendAsync(create(request)).ConfigureAwait(false);
        return await answer.Task.ConfigureAwait(false);
    }

    private void EmitContext(string name)
    {
        var context = ContextsJson().First(c => c["name"]!.GetValue<string>() == name);
        _browser.EmitPageEvent(this, "Runtime.executionContextCreated", new JsonObject { ["context"] = context });
    }

    private void Resolve<T>(Dictionary<long, TaskCompletionSource<T>> pending, long request, T answer)
    {
        TaskCompletionSource<T>? waiter;
        lock (_browser.Gate)
        {
            pending.Remove(request, out waiter);
        }

        waiter?.TrySetResult(answer);
    }

    public JsonObject FrameJson()
    {
        lock (_browser.Gate)
        {
            return new JsonObject
            {
                ["id"] = Id,
                ["loaderId"] = _loaderId,
                ["url"] = _url,
                ["domainAndRegistry"] = string.Empty,
                ["securityOrigin"] = Origin(_url),
                ["mimeType"] = "text/html",
                ["secureContextType"] = "InsecureScheme",
                ["crossOriginIsolatedContextType"] = "NotIsolated",
                ["gatedAPIFeatures"] = new JsonArray(),
            };
        }
    }

    /// <summary>Starts a navigation and returns its id and loader id; the task completes with the error text or null on commit.</summary>
    /// <param name="form">A submitted form: the navigation carries its method, body and content type.</param>
    public async Task<(string LoaderId, Task<string?> Committed)> StartNavigationAsync(string url, FormSubmitted? form = null)
    {
        var navigation = _browser.NextId();
        var loaderId = CdpBrowser.NewId();
        var committed = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _navigationOrder.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_browser.Gate)
            {
                _currentNavigation = navigation;
                _loaders[navigation] = loaderId;
                _navigations[navigation] = committed;
            }

            await Engine.SendAsync(new Navigate(Page, new NavigationId(navigation), url, form?.Method, form?.Body, form?.ContentType))
                .ConfigureAwait(false);
        }
        finally
        {
            _navigationOrder.Release();
        }

        return (loaderId, committed.Task);
    }

    /// <summary>Page.handleJavaScriptDialog: answers the open dialog (#1271); an error when none is open.</summary>
    public async Task HandleDialogAsync(bool accept, string? promptText)
    {
        JavaScriptDialogRequested dialog;
        lock (_browser.Gate)
        {
            dialog = _dialog ?? throw new CdpException(-32000, "No dialog is showing");
            _dialog = null;
        }

        await _browser.Engine.SendAsync(new JavaScriptDialogClosed(Page, dialog.RequestId, accept, accept ? promptText : null))
            .ConfigureAwait(false);
        _browser.EmitPageEvent(this, "Page.javascriptDialogClosed", new JsonObject
        {
            ["frameId"] = Id,
            ["result"] = accept,
            ["userInput"] = accept ? promptText ?? dialog.DefaultText ?? string.Empty : string.Empty,
        });
    }

    public async Task ReloadAsync()
    {
        var navigation = _browser.NextId();
        await _navigationOrder.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_browser.Gate)
            {
                _currentNavigation = navigation;
                _loaders[navigation] = CdpBrowser.NewId();
            }

            await Engine.SendAsync(new Reload(Page, new NavigationId(navigation))).ConfigureAwait(false);
        }
        finally
        {
            _navigationOrder.Release();
        }
    }

    /// <summary>New viewport in CSS px and device scale; zero keeps the current value (as in Chrome).</summary>
    public async Task SetViewportAsync(int width, int height, float scale)
    {
        lock (_browser.Gate)
        {
            Width = width > 0 ? width : Width;
            Height = height > 0 ? height : Height;
            Scale = scale > 0 ? scale : Scale;
        }

        await Engine.SendAsync(new Resize(Page, DeviceWidth, DeviceHeight, Scale)).ConfigureAwait(false);
    }

    public async Task<string> SerializeDocumentAsync()
    {
        var request = _browser.NextId();
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_browser.Gate)
        {
            _serializations[request] = answer;
        }

        await Engine.SendAsync(new SerializeDocument(Page, request)).ConfigureAwait(false);
        return await answer.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// A PNG of the viewport, or of <paramref name="clip"/> (document CSS px, scaled by its own scale). With
    /// <paramref name="beyondViewport"/> the viewport grows to the clip for one frame and is set back afterwards.
    /// </summary>
    public async Task<byte[]> CaptureScreenshotAsync(Clip? clip, bool beyondViewport, CancellationToken cancellationToken)
    {
        float scale, scrollX, scrollY;
        int deviceWidth, deviceHeight;
        lock (_browser.Gate)
        {
            (scale, scrollX, scrollY, deviceWidth, deviceHeight) = (Scale, _scrollX, _scrollY, DeviceWidth, DeviceHeight);
        }

        if (clip is null)
        {
            var frame = await NextFrameAsync(f => f.Width == deviceWidth && f.Height == deviceHeight, cancellationToken).ConfigureAwait(false);
            return PngEncoder.Encode(frame.Pixels, frame.Width, frame.Height, frame.Stride);
        }

        var area = clip.Value;
        var neededWidth = (int)MathF.Ceiling((area.X + area.Width - scrollX) * scale);
        var neededHeight = (int)MathF.Ceiling((area.Y + area.Height - scrollY) * scale);
        var grow = beyondViewport && (neededWidth > deviceWidth || neededHeight > deviceHeight);
        var (frameWidth, frameHeight) = grow ? (Math.Max(deviceWidth, neededWidth), Math.Max(deviceHeight, neededHeight)) : (deviceWidth, deviceHeight);
        if (grow)
        {
            await Engine.SendAsync(new Resize(Page, frameWidth, frameHeight, scale), cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var frame = await NextFrameAsync(f => f.Width == frameWidth && f.Height == frameHeight, cancellationToken).ConfigureAwait(false);
            return Crop(frame, area with { X = area.X - scrollX, Y = area.Y - scrollY }, scale);
        }
        finally
        {
            if (grow)
            {
                await Engine.SendAsync(new Resize(Page, deviceWidth, deviceHeight, scale), CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    // The downloads of the page being saved (#1272): the file, its guid and the bytes so far.
    private readonly Dictionary<DownloadId, (FileStream File, string Guid, long? Total, long Received)> _downloads = [];

    /// <summary>Handles one engine message of this page; runs on the browser's pump.</summary>
    /// <summary>Page.setInterceptFileChooserDialog: a request for files waits for DOM.setFileInputFiles (#1273).</summary>
    public bool InterceptFileChooser { get; set; }

    private string[]? _filesToChoose;
    private FilePickerRequested? _openChooser;

    /// <summary>Answers the file chooser that Page.fileChooserOpened announced; false when none is open.</summary>
    public bool AnswerFileChooser(string[] files)
    {
        FilePickerRequested? open;
        lock (_browser.Gate)
        {
            open = _openChooser;
            _openChooser = null;
        }

        if (open is null)
        {
            return false;
        }

        _ = Engine.SendAsync(new FilesChosen(Page, open.RequestId, [.. files.Select(file => new ChosenFile(file))])).AsTask();
        return true;
    }

    /// <summary>Activates the focused file input with Enter; its request for files is answered with <paramref name="files"/>.</summary>
    public async Task ChooseFilesAsync(string[] files)
    {
        lock (_browser.Gate)
        {
            _filesToChoose = files;
        }

        await Engine.SendAsync(new KeyInput(Page, KeyAction.Down, "Enter", "Enter", Modifiers.None, false, 0)).ConfigureAwait(false);
        await Engine.SendAsync(new KeyInput(Page, KeyAction.Up, "Enter", "Enter", Modifiers.None, false, 0)).ConfigureAwait(false);
    }

    // A file input asked for files: the files of DOM.setFileInputFiles, else Page.fileChooserOpened while interception is on
    // (with the focused file input as its node), else a cancel, as a browser without a person at it.
    private async Task FilePickerAsync(FilePickerRequested picker)
    {
        string[]? files;
        bool intercept;
        lock (_browser.Gate)
        {
            files = _filesToChoose;
            _filesToChoose = null;
            intercept = InterceptFileChooser && files is null;
            if (intercept)
            {
                _openChooser = picker;
            }
        }

        if (!intercept)
        {
            await Engine.SendAsync(new FilesChosen(Page, picker.RequestId, [.. (files ?? []).Select(file => new ChosenFile(file))]))
                .ConfigureAwait(false);
            return;
        }

        // The activated input has the focus (the engine has no document.activeElement yet, :focus matches it).
        var input = await EvaluateAsync("document.querySelector('input[type=file]:focus')", false, false, null).ConfigureAwait(false);
        var backendNodeId = input.Result?.ObjectId is { } objectId ? AddNode(objectId) : 0;
        _browser.EmitPageEvent(this, "Page.fileChooserOpened", new JsonObject
        {
            ["frameId"] = Id,
            ["mode"] = picker.Multiple ? "selectMultiple" : "selectSingle",
            ["backendNodeId"] = backendNodeId,
        });
    }

    public async Task HandleAsync(EngineMessage message)
    {
        switch (message)
        {
            case NetworkRequestStarted or NetworkResponseReceived or NetworkRequestFinished or NetworkRequestFailed or ResponseBody
                or RequestPaused:
                await Network.HandleAsync(message).ConfigureAwait(false);
                break;

            case PerformanceMetricsReported metrics:
                Performance.Handle(metrics);
                break;

            case DownloadStarted started:
                await StartDownloadAsync(started).ConfigureAwait(false);
                break;

            case DownloadData data when _downloads.TryGetValue(data.Download, out var saving):
                await saving.File.WriteAsync(data.Chunk).ConfigureAwait(false);
                _downloads[data.Download] = saving with { Received = saving.Received + data.Chunk.Length };
                EmitDownloadProgress(saving.Guid, saving.Total, saving.Received + data.Chunk.Length, "inProgress");
                break;

            case DownloadFinished finished when _downloads.Remove(finished.Download, out var saved):
                await saved.File.DisposeAsync().ConfigureAwait(false);
                if (finished.Failed)
                {
                    File.Delete(saved.File.Name);
                }

                EmitDownloadProgress(saved.Guid, saved.Total, saved.Received, finished.Failed ? "canceled" : "completed");
                break;

            case FilePickerRequested picker:
                // Not awaited: finding the input asks the engine, whose answer comes through this same message pump.
                _ = FilePickerAsync(picker);
                break;

            case NavigationCommitted committed:
                bool superseded;
                lock (_browser.Gate)
                {
                    superseded = committed.Navigation.Value != _currentNavigation;
                    if (!superseded)
                    {
                        // A new document: new execution contexts for the main world and every isolated world, no node ids.
                        foreach (var world in _contexts.Keys.ToList())
                        {
                            _contexts[world] = (int)_browser.NextId();
                        }

                        _nodes.Clear();
                        _lastNode = DocumentNode;
                        _url = committed.Url;
                        _loaderId = _loaders.GetValueOrDefault(committed.Navigation.Value) ?? CdpBrowser.NewId();
                        _lifecycle.Clear();
                        _scrollX = _scrollY = 0;
                        _firstCurrentFrame = _frameSequence + 1;
                    }

                    _loaders.Remove(committed.Navigation.Value);
                }

                if (superseded)
                {
                    // A newer navigation started while this commit was on its way; its document is not shown.
                    Complete(committed.Navigation, "net::ERR_ABORTED");
                    break;
                }

                _browser.EmitPageEvent(this, "Runtime.executionContextsCleared", []);
                _browser.EmitPageEvent(this, "Page.frameNavigated", new JsonObject { ["frame"] = FrameJson(), ["type"] = "Navigation" });
                foreach (var context in ContextsJson())
                {
                    _browser.EmitPageEvent(this, "Runtime.executionContextCreated", new JsonObject { ["context"] = context });
                }

                EmitLifecycle("init");
                EmitLifecycle("commit");
                _browser.BroadcastToDiscovering("Target.targetInfoChanged", new JsonObject { ["targetInfo"] = InfoJson() });
                Complete(committed.Navigation, null);
                break;

            case NavigationFailed failed:
                lock (_browser.Gate)
                {
                    _loaders.Remove(failed.Navigation.Value);
                }

                Complete(failed.Navigation, ErrorText(failed.Error));
                break;

            case LoadStateChanged { State: LoadState.Interactive } state when IsCurrent(state.Navigation):
                _browser.EmitPageEvent(this, "Page.domContentEventFired", new JsonObject { ["timestamp"] = Timestamp() });
                EmitLifecycle("DOMContentLoaded");
                break;

            case LoadStateChanged { State: LoadState.Complete } state when IsCurrent(state.Navigation):
                lock (_browser.Gate)
                {
                    _firstCurrentFrame = _frameSequence + 1;
                }

                _browser.EmitPageEvent(this, "Page.loadEventFired", new JsonObject { ["timestamp"] = Timestamp() });
                EmitLifecycle("load");
                _browser.EmitPageEvent(this, "Page.frameStoppedLoading", new JsonObject { ["frameId"] = Id });
                break;

            case NavigationStarted started when IsCurrent(started.Navigation):
                _browser.EmitPageEvent(this, "Page.frameStartedLoading", new JsonObject { ["frameId"] = Id });
                break;

            case ScriptEvaluated evaluated:
                Resolve(_evaluations, evaluated.RequestId, evaluated);
                break;

            case RemoteProperties properties:
                Resolve(_properties, properties.RequestId, properties);
                break;

            case PermissionRequested permission:
                // No CDP client answers permission questions here (#1504): refused, prompt, so a page's query does not wait forever.
                await _browser.Engine.SendAsync(new PermissionAnswered(Page, permission.RequestId, Allowed: false)).ConfigureAwait(false);
                break;

            case DisplayCaptureRequested display:
                // Nor a screen to choose (#1515): no source, the page gets NotAllowedError.
                await _browser.Engine.SendAsync(new DisplayCaptureAnswered(Page, display.RequestId, null)).ConfigureAwait(false);
                break;

            case AuthenticationRequested login:
                // No CDP client answers HTTP logins here (#1299): cancelled, the server's 401 page is shown, so no tool hangs.
                await _browser.Engine.SendAsync(new AuthenticationAnswered(Page, login.RequestId, Cancelled: true)).ConfigureAwait(false);
                break;

            case WebAuthnRequested webAuthn:
                // The WebAuthn domain's virtual authenticators answer (#1428), NotAllowedError without one. Not awaited: an
                // operation without presence simulation waits for its WebAuthnCancelled, which comes through this same pump.
                _ = WebAuthn.AnswerAsync(webAuthn);
                break;

            case WebAuthnCancelled cancelled:
                WebAuthn.Cancel(cancelled.RequestId);
                break;

            case JavaScriptDialogRequested dialog:
                if (!_browser.HasPageListener(this))
                {
                    // Nobody can answer it: the defaults (alert OK, confirm false, prompt null, beforeunload leave), so no tool hangs.
                    await _browser.Engine.SendAsync(new JavaScriptDialogClosed(Page, dialog.RequestId,
                        dialog.Kind is JavaScriptDialogKind.Alert or JavaScriptDialogKind.BeforeUnload)).ConfigureAwait(false);
                    break;
                }

                lock (_browser.Gate)
                {
                    _dialog = dialog;
                }

                var opening = new JsonObject
                {
                    ["url"] = _url,
                    ["frameId"] = Id,
                    ["message"] = dialog.Message,
                    ["type"] = dialog.Kind.ToString().ToLowerInvariant(),
                    ["hasBrowserHandler"] = false,
                };
                if (dialog.DefaultText is { } defaultPrompt)
                {
                    opening["defaultPrompt"] = defaultPrompt;
                }

                _browser.EmitPageEvent(this, "Page.javascriptDialogOpening", opening);
                break;

            case ConsoleMessage console:
                EmitConsole(console);
                break;

            case TitleChanged title:
                lock (_browser.Gate)
                {
                    _title = title.Title;
                }

                _browser.BroadcastToDiscovering("Target.targetInfoChanged", new JsonObject { ["targetInfo"] = InfoJson() });
                break;

            case ScrollPositionChanged scroll:
                lock (_browser.Gate)
                {
                    (_scrollX, _scrollY) = (scroll.X, scroll.Y);
                }

                break;

            case FrameReady ready:
                var pixels = Engine.Frames.GetPixels(ready.Buffer).ToArray();
                CdpFrame frame;
                List<TaskCompletionSource<CdpFrame>> matched;
                lock (_browser.Gate)
                {
                    frame = new CdpFrame(++_frameSequence, pixels, ready.Width, ready.Height, ready.Buffer.Stride);
                    _frame = frame;
                    matched = [.. _frameWaiters.Where(w => w.Match(frame)).Select(w => w.Waiter)];
                    _frameWaiters.RemoveAll(w => matched.Contains(w.Waiter));
                }

                await Engine.SendAsync(new FrameAck(Page, ready.FrameId)).ConfigureAwait(false);
                matched.ForEach(waiter => waiter.TrySetResult(frame));
                break;

            case LinkClicked link:
                // The engine leaves link navigation to the host; this host follows every link.
                await StartNavigationAsync(link.Url).ConfigureAwait(false);
                break;

            case NewWindowRequested request:
                // A popup (#1270): a new target with this one as its opener; an auto-attaching client gets a session for it,
                // so Playwright reports it as the opener page's "popup".
                await _browser.CreateTargetAsync(request.Url, null, null, this, request).ConfigureAwait(false);
                break;

            case WindowCloseRequested:
                await _browser.CloseTargetAsync(Id).ConfigureAwait(false);
                break;

            case FormSubmitted form:
                // So it does with submitted forms, with their method and body.
                await StartNavigationAsync(form.Url, form).ConfigureAwait(false);
                break;

            case NavigationRequested requested:
                // And with what a script asks for (location); the server keeps no history, so Replace changes nothing here.
                await StartNavigationAsync(requested.Url).ConfigureAwait(false);
                break;

            case HistoryEntryChanged entry:
                // pushState, replaceState or a fragment: the target's URL follows, nothing loads.
                lock (_browser.Gate)
                {
                    _url = entry.Url;
                }

                break;

            // HistoryTraversalRequested: the server keeps no history (CDP has no back or forward here), so it is ignored.

            case DocumentSerialized serialized:
                TaskCompletionSource<string>? answer;
                lock (_browser.Gate)
                {
                    _serializations.Remove(serialized.RequestId, out answer);
                }

                answer?.TrySetResult(serialized.Html);
                break;

            case EngineFault fault:
                List<TaskCompletionSource<string?>> pending;
                lock (_browser.Gate)
                {
                    pending = [.. _navigations.Values];
                    _navigations.Clear();
                }

                pending.ForEach(navigation => navigation.TrySetResult($"Engine fault: {fault.Message}"));
                FailRequests(new CdpException(-32000, $"Engine fault: {fault.Message}"));
                break;
        }
    }

    /// <summary>Fails every waiting command; the target is gone.</summary>
    public void Close()
    {
        List<Action> fail;
        lock (_browser.Gate)
        {
            _closed = true;
            fail =
            [
                .. _navigations.Values.Select(t => (Action)(() => t.TrySetResult("net::ERR_ABORTED"))),
                .. _serializations.Values.Select(t => (Action)(() => t.TrySetException(new CdpException(-32000, "Target closed.")))),
                .. _frameWaiters.Select(w => (Action)(() => w.Waiter.TrySetException(new CdpException(-32000, "Target closed.")))),
            ];
            _navigations.Clear();
            _serializations.Clear();
            _frameWaiters.Clear();
        }

        fail.ForEach(action => action());
        FailRequests(new CdpException(-32000, "Target closed."));
        Network.Close();
        Performance.Close();
        WebAuthn.Close();
    }

    private void FailRequests(Exception exception)
    {
        List<TaskCompletionSource<ScriptEvaluated>> evaluations;
        List<TaskCompletionSource<RemoteProperties>> properties;
        lock (_browser.Gate)
        {
            evaluations = [.. _evaluations.Values];
            properties = [.. _properties.Values];
            _evaluations.Clear();
            _properties.Clear();
        }

        evaluations.ForEach(t => t.TrySetException(exception));
        properties.ForEach(t => t.TrySetException(exception));
    }

    /// <summary>
    /// A console line of the page as Runtime.consoleAPICalled, an uncaught error as Runtime.exceptionThrown; the message
    /// carries the text only, so it arrives as one string argument.
    /// </summary>
    private void EmitConsole(ConsoleMessage console)
    {
        int context;
        lock (_browser.Gate)
        {
            context = _contexts[string.Empty];
        }

        var line = Math.Max(0, console.Line - 1);
        if (console.Level == ConsoleLevel.Error && console.Text.StartsWith("Uncaught ", StringComparison.Ordinal))
        {
            var description = console.Text["Uncaught ".Length..];
            _browser.EmitPageEvent(this, "Runtime.exceptionThrown", new JsonObject
            {
                ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ["exceptionDetails"] = new JsonObject
                {
                    ["exceptionId"] = _browser.NextId(),
                    ["text"] = "Uncaught",
                    ["lineNumber"] = line,
                    ["columnNumber"] = 0,
                    ["url"] = console.Source,
                    ["executionContextId"] = context,
                    ["exception"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["subtype"] = "error",
                        ["className"] = description.Split(':')[0],
                        ["description"] = description,
                    },
                },
            });
            return;
        }

        _browser.EmitPageEvent(this, "Runtime.consoleAPICalled", new JsonObject
        {
            ["type"] = console.Level switch
            {
                ConsoleLevel.Info => "info",
                ConsoleLevel.Warn => "warning",
                ConsoleLevel.Error => "error",
                ConsoleLevel.Debug => "debug",
                _ => "log",
            },
            ["args"] = new JsonArray(new JsonObject { ["type"] = "string", ["value"] = console.Text }),
            ["executionContextId"] = context,
            ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["stackTrace"] = new JsonObject
            {
                ["callFrames"] = new JsonArray(new JsonObject
                {
                    ["functionName"] = string.Empty,
                    ["scriptId"] = "0",
                    ["url"] = console.Source,
                    ["lineNumber"] = line,
                    ["columnNumber"] = 0,
                }),
            },
        });
    }

    private Task<CdpFrame> NextFrameAsync(Func<CdpFrame, bool> matchSize, CancellationToken cancellationToken)
    {
        lock (_browser.Gate)
        {
            var first = _firstCurrentFrame;
            Func<CdpFrame, bool> match = frame => frame.Sequence >= first && matchSize(frame);
            if (_closed)
            {
                throw new CdpException(-32000, "Target closed.");
            }

            if (_frame is { } current && match(current))
            {
                return Task.FromResult(current);
            }

            var waiter = new TaskCompletionSource<CdpFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            _frameWaiters.Add((match, waiter));
            return waiter.Task.WaitAsync(cancellationToken);
        }
    }

    private static byte[] Crop(CdpFrame frame, Clip clip, float deviceScale)
    {
        var factor = deviceScale * clip.Scale;
        var width = Math.Max(1, (int)MathF.Round(clip.Width * factor));
        var height = Math.Max(1, (int)MathF.Round(clip.Height * factor));
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var sourceY = (int)MathF.Floor(clip.Y * deviceScale + y / clip.Scale);
            for (var x = 0; x < width; x++)
            {
                var sourceX = (int)MathF.Floor(clip.X * deviceScale + x / clip.Scale);
                if (sourceX >= 0 && sourceY >= 0 && sourceX < frame.Width && sourceY < frame.Height)
                {
                    frame.Pixels.AsSpan(sourceY * frame.Stride + sourceX * 4, 4).CopyTo(pixels.AsSpan((y * width + x) * 4));
                }
            }
        }

        return PngEncoder.Encode(pixels, width, height, width * 4);
    }

    private bool IsCurrent(NavigationId navigation)
    {
        lock (_browser.Gate)
        {
            return navigation.Value == _currentNavigation;
        }
    }

    private void Complete(NavigationId navigation, string? errorText)
    {
        TaskCompletionSource<string?>? waiter;
        lock (_browser.Gate)
        {
            _navigations.Remove(navigation.Value, out waiter);
        }

        waiter?.TrySetResult(errorText);
    }

    private void EmitLifecycle(string name)
    {
        // Recorded and sent under one lock, so a replay (LifecycleEvents) never misses an event that a session did not get.
        lock (_browser.Gate)
        {
            var lifecycleEvent = new JsonObject { ["frameId"] = Id, ["loaderId"] = _loaderId, ["name"] = name, ["timestamp"] = Timestamp() };
            _lifecycle.Add(lifecycleEvent);
            _browser.EmitPageEvent(this, "Page.lifecycleEvent", lifecycleEvent);
        }
    }

    /// <summary>
    /// The lifecycle events the current document has had so far, as Chrome sends them again on Page.setLifecycleEventsEnabled:
    /// Playwright listens to them only after Page.getFrameTree answered, so a new page's load that came before would be lost
    /// (#1359). Called under the browser's lock.
    /// </summary>
    public IEnumerable<JsonObject> LifecycleEvents() => _lifecycle.Select(e => (JsonObject)e.DeepClone());

    private static double Timestamp() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private static string Origin(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.GetLeftPart(UriPartial.Authority)
            : "://";

    /// <summary>
    /// A download of the page (#1272): saved into the folder of Browser.setDownloadBehavior ("allow": its suggested name,
    /// "allowAndName": its guid), announced with Browser.downloadWillBegin; refused without such a behavior.
    /// </summary>
    private async Task StartDownloadAsync(DownloadStarted started)
    {
        var behavior = _browser.DownloadBehavior;
        if (behavior is not ({ Behavior: "allow" or "allowAndName", Path: { Length: > 0 } }) || behavior.Value.Path is not { } folder)
        {
            await Engine.SendAsync(new CancelDownload(Page, started.Download)).ConfigureAwait(false);
            return;
        }

        var guid = Guid.NewGuid().ToString();
        Directory.CreateDirectory(folder);
        var file = new FileStream(Path.Combine(folder, behavior.Value.Behavior == "allow" ? started.SuggestedFileName : guid),
            FileMode.Create, FileAccess.Write, FileShare.Read);
        _downloads[started.Download] = (file, guid, started.TotalBytes, 0);
        _browser.EmitDownloadEvent("Browser.downloadWillBegin", new JsonObject
        {
            ["frameId"] = Id, ["guid"] = guid, ["url"] = started.Url, ["suggestedFilename"] = started.SuggestedFileName,
        });
        EmitDownloadProgress(guid, started.TotalBytes, 0, "inProgress");
        await Engine.SendAsync(new AcceptDownload(Page, started.Download)).ConfigureAwait(false);
    }

    private void EmitDownloadProgress(string guid, long? total, long received, string state) =>
        _browser.EmitDownloadEvent("Browser.downloadProgress", new JsonObject
        {
            ["guid"] = guid, ["totalBytes"] = total ?? 0, ["receivedBytes"] = received, ["state"] = state,
        });

    private static string ErrorText(NavigationError error) => error switch
    {
        NavigationError.Download => "net::ERR_ABORTED",
        NavigationError.NameResolution => "net::ERR_NAME_NOT_RESOLVED",
        NavigationError.ConnectionFailed => "net::ERR_CONNECTION_REFUSED",
        NavigationError.Timeout => "net::ERR_TIMED_OUT",
        NavigationError.Tls => "net::ERR_SSL_PROTOCOL_ERROR",
        NavigationError.Certificate => "net::ERR_CERT_INVALID",
        NavigationError.InvalidUrl => "net::ERR_INVALID_URL",
        NavigationError.UnsupportedScheme => "net::ERR_UNKNOWN_URL_SCHEME",
        NavigationError.Cancelled => "net::ERR_ABORTED",
        _ => "net::ERR_FAILED",
    };
}

/// <summary>A screenshot clip in document CSS px with its own scale.</summary>
internal readonly record struct Clip(float X, float Y, float Width, float Height, float Scale);

/// <summary>A command error with its protocol error code.</summary>
internal sealed class CdpException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}
