using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Cdp;

/// <summary>A session: a client's attachment to a target (flatten mode), or the implicit one of a page WebSocket.</summary>
internal sealed class CdpSession(string? id, CdpTarget target)
{
    public string? Id { get; } = id;

    public CdpTarget Target { get; } = target;

    public bool PageEnabled { get; set; }

    public bool RuntimeEnabled { get; set; }

    /// <summary>Network.enable: the session gets the Network domain's events.</summary>
    public bool NetworkEnabled { get; set; }

    /// <summary>Fetch.enable: the session gets Fetch.requestPaused.</summary>
    public bool FetchEnabled { get; set; }

    /// <summary>Performance.enable: Performance.getMetrics answers with the page's metrics, before it with none.</summary>
    public bool PerformanceEnabled { get; set; }

    /// <summary>WebAuthn.enable: the session gets WebAuthn.credentialAdded and credentialAsserted (#1428).</summary>
    public bool WebAuthnEnabled { get; set; }
}

/// <summary>
/// One WebSocket connection: reads commands, runs each as its own task and answers in the order the answers are ready;
/// events and answers go out through one queue, so they keep their order.
/// </summary>
internal sealed class CdpClient
{
    private const int MethodNotFound = -32601;
    private const int ServerError = -32000;

    private readonly CdpBrowser _browser;
    private readonly WebSocket _socket;
    private readonly CdpSession? _pageSession;
    private readonly Dictionary<string, CdpSession> _sessions = [];

    // Sessions of Target.attachToBrowserTarget: their commands are the browser's, as without a session (Playwright's newCDPSession).
    private readonly HashSet<string> _browserSessions = [];
    private readonly Channel<string> _outgoing = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    public CdpClient(CdpBrowser browser, WebSocket socket, CdpTarget? pageTarget)
    {
        _browser = browser;
        _socket = socket;
        _pageSession = pageTarget is null ? null : new CdpSession(null, pageTarget);
    }

    /// <summary>Set by Target.setDiscoverTargets; read under the browser's lock.</summary>
    public bool DiscoversTargets { get; private set; }

    /// <summary>Set by Target.setAutoAttach on the browser: every new page target gets a session of this client.</summary>
    public bool AutoAttaches { get; private set; }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var writer = WriteLoopAsync(cancellationToken);
        try
        {
            var buffer = new byte[64 * 1024];
            using var message = new MemoryStream();
            while (_socket.State == WebSocketState.Open)
            {
                var received = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cancellationToken).ConfigureAwait(false);
                    break;
                }

                message.Write(buffer, 0, received.Count);
                if (received.EndOfMessage)
                {
                    var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                    message.SetLength(0);
                    _ = HandleMessageAsync(text);
                }
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or WebSocketException)
        {
        }
        finally
        {
            _outgoing.Writer.TryComplete();
            try
            {
                await writer.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or WebSocketException)
            {
            }
        }
    }

    public void SendEvent(string method, JsonObject parameters, string? sessionId)
    {
        var message = new JsonObject { ["method"] = method, ["params"] = parameters };
        if (sessionId is not null)
        {
            message["sessionId"] = sessionId;
        }

        _outgoing.Writer.TryWrite(message.ToJsonString());
    }

    /// <summary>True when a session of this client has the Fetch domain of <paramref name="target"/> enabled; called under the browser's lock.</summary>
    public bool Intercepts(CdpTarget target) => Sessions().Any(s => s.Target == target && s.FetchEnabled);

    /// <summary>The targets this client intercepts requests of; called under the browser's lock.</summary>
    public List<CdpTarget> InterceptedTargets() => [.. Sessions().Where(s => s.FetchEnabled).Select(s => s.Target).Distinct()];

    /// <summary>True when a session of this client has the Page domain of <paramref name="target"/> enabled; called under the browser's lock.</summary>
    public bool ListensToPage(CdpTarget target) => Sessions().Any(s => s.Target == target && s.PageEnabled);

    /// <summary>Called under the browser's lock.</summary>
    public void EmitPageEvent(CdpTarget target, string method, JsonObject parameters)
    {
        var domain = method[..method.IndexOf('.', StringComparison.Ordinal)];
        foreach (var session in Sessions().Where(s => s.Target == target && domain switch
        {
            "Runtime" => s.RuntimeEnabled,
            "Network" => s.NetworkEnabled,
            "Fetch" => s.FetchEnabled,
            "WebAuthn" => s.WebAuthnEnabled,
            _ => s.PageEnabled,
        }))
        {
            SendEvent(method, (JsonObject)parameters.DeepClone(), session.Id);
        }
    }

    /// <summary>Drops the sessions of a closed target and tells the client.</summary>
    public void Detach(CdpTarget target)
    {
        List<CdpSession> detached;
        lock (_browser.Gate)
        {
            detached = [.. _sessions.Values.Where(s => s.Target == target)];
            foreach (var session in detached)
            {
                _sessions.Remove(session.Id!);
            }
        }

        foreach (var session in detached)
        {
            SendEvent("Target.detachedFromTarget", new JsonObject { ["sessionId"] = session.Id, ["targetId"] = target.Id }, null);
        }
    }

    private IEnumerable<CdpSession> Sessions() => _pageSession is null ? _sessions.Values : [_pageSession, .. _sessions.Values];

    private async Task WriteLoopAsync(CancellationToken cancellationToken)
    {
        await foreach (var text in _outgoing.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            await _socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task HandleMessageAsync(string text)
    {
        JsonNode? id = null;
        string? sessionId = null;
        JsonObject response;
        try
        {
            var request = JsonNode.Parse(text) as JsonObject ?? throw new CdpException(-32600, "Message must be an object.");
            id = request["id"]?.DeepClone() ?? throw new CdpException(-32600, "Message must have integer 'id' property.");
            var method = request["method"]?.GetValue<string>() ?? throw new CdpException(-32600, "Message must have string 'method' property.");
            sessionId = request["sessionId"]?.GetValue<string>();
            var parameters = request["params"] as JsonObject ?? [];
            CdpSession? session;
            bool browserSession;
            lock (_browser.Gate)
            {
                session = sessionId is null ? _pageSession : _sessions.GetValueOrDefault(sessionId);
                browserSession = sessionId is not null && _browserSessions.Contains(sessionId);
            }

            if (sessionId is not null && session is null && !browserSession)
            {
                throw new CdpException(-32001, "Session with given id not found.");
            }

            var result = await DispatchAsync(method, parameters, session, browserSession ? sessionId : null).ConfigureAwait(false);
            response = new JsonObject { ["id"] = id, ["result"] = result };
        }
        catch (Exception exception)
        {
            var (code, message) = exception switch
            {
                CdpException cdp => (cdp.Code, cdp.Message),
                JsonException or InvalidOperationException or FormatException => (-32602, $"Invalid parameters: {exception.Message}"),
                _ => (ServerError, exception.Message),
            };
            response = new JsonObject { ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
        }

        if (sessionId is not null)
        {
            response["sessionId"] = sessionId;
        }

        _outgoing.Writer.TryWrite(response.ToJsonString());
    }

    private async Task<JsonObject> DispatchAsync(string method, JsonObject parameters, CdpSession? session, string? browserSessionId)
    {
        switch (method)
        {
            case "Browser.getVersion":
                return new JsonObject
                {
                    ["protocolVersion"] = CdpBrowser.ProtocolVersion,
                    ["product"] = CdpBrowser.Product,
                    ["revision"] = string.Empty,
                    ["userAgent"] = _browser.UserAgent,
                    ["jsVersion"] = string.Empty,
                };

            case "Browser.getWindowForTarget":
                var window = (String(parameters, "targetId") is { } windowTarget ? _browser.FindTarget(windowTarget) : session?.Target)
                    ?? throw new CdpException(ServerError, "No target with given id found");
                return new JsonObject
                {
                    ["windowId"] = 1,
                    ["bounds"] = new JsonObject
                    {
                        ["left"] = 0, ["top"] = 0, ["width"] = window.Width, ["height"] = window.Height, ["windowState"] = "normal",
                    },
                };

            case "Target.getBrowserContexts":
                return new JsonObject { ["browserContextIds"] = new JsonArray() };

            case "Target.getTargetInfo":
                var infoTarget = (String(parameters, "targetId") is { } infoId ? _browser.FindTarget(infoId) : session?.Target);
                return new JsonObject
                {
                    ["targetInfo"] = infoTarget?.InfoJson() ?? new JsonObject
                    {
                        ["targetId"] = _browser.Id, ["type"] = "browser", ["title"] = string.Empty, ["url"] = string.Empty,
                        ["attached"] = true, ["canAccessOpener"] = false,
                    },
                };

            case "Target.setAutoAttach" when session is null:
                var autoAttach = parameters["autoAttach"]?.GetValue<bool>() ?? false;
                if (autoAttach && parameters["flatten"]?.GetValue<bool>() != true)
                {
                    throw new CdpException(ServerError, "Only flatten sessions are supported (flatten: true).");
                }

                List<CdpTarget> unattached;
                lock (_browser.Gate)
                {
                    unattached = autoAttach && !AutoAttaches ? _browser.Targets() : [];
                    AutoAttaches = autoAttach;
                }

                unattached.ForEach(AttachSession);
                return [];

            case "Browser.close":
                _browser.Close();
                return [];

            case "Target.getTargets":
                return new JsonObject { ["targetInfos"] = new JsonArray([.. _browser.Targets().Select(t => t.InfoJson())]) };

            case "Target.createTarget":
                var createUrl = String(parameters, "url") ?? "about:blank";
                var (created, committed) = await _browser.CreateTargetAsync(createUrl, (int?)Number(parameters, "width"),
                    (int?)Number(parameters, "height")).ConfigureAwait(false);
                if (createUrl == "about:blank")
                {
                    // Chrome's new page has its initial about:blank at once: a client's first Page.navigate must not race with it.
                    await committed.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                }

                return new JsonObject { ["targetId"] = created.Id };

            case "Target.closeTarget":
                return new JsonObject { ["success"] = await _browser.CloseTargetAsync(RequiredString(parameters, "targetId")).ConfigureAwait(false) };

            case "Target.attachToTarget":
                return Attach(parameters, browserSessionId);

            case "Target.attachToBrowserTarget" when session is null:
                var newBrowserSession = CdpBrowser.NewId();
                lock (_browser.Gate)
                {
                    _browserSessions.Add(newBrowserSession);
                }

                return new JsonObject { ["sessionId"] = newBrowserSession };

            case "Target.setDiscoverTargets":
                var discover = parameters["discover"]?.GetValue<bool>() ?? false;
                List<CdpTarget> existing;
                lock (_browser.Gate)
                {
                    existing = discover && !DiscoversTargets ? _browser.Targets() : [];
                    DiscoversTargets = discover;
                }

                existing.ForEach(t => SendEvent("Target.targetCreated", new JsonObject { ["targetInfo"] = t.InfoJson() }, null));
                return [];

            case "Browser.setDownloadBehavior":
                lock (_browser.Gate)
                {
                    _browser.DownloadBehavior = (parameters?["behavior"]?.GetValue<string>() ?? "default",
                        parameters?["downloadPath"]?.GetValue<string>(), this);
                }

                return [];
        }

        // The domains of a page: only in a session of a target.
        if (session is null || !method.Contains('.', StringComparison.Ordinal))
        {
            throw new CdpException(MethodNotFound, $"'{method}' wasn't found");
        }

        var target = session.Target;
        if (method.StartsWith("Runtime.", StringComparison.Ordinal) || method.StartsWith("DOM.", StringComparison.Ordinal)
            && method is not ("DOM.getDocument" or "DOM.getOuterHTML"))
        {
            return await CdpRuntime.DispatchAsync(method, parameters, session, this).ConfigureAwait(false);
        }

        switch (method)
        {
            case "Page.enable":
                lock (_browser.Gate)
                {
                    session.PageEnabled = true;
                }

                return [];

            case "Page.navigate":
                var (loaderId, committed) = await target.StartNavigationAsync(RequiredString(parameters, "url")).ConfigureAwait(false);
                var result = new JsonObject { ["frameId"] = target.Id, ["loaderId"] = loaderId };
                if (await committed.ConfigureAwait(false) is { } errorText)
                {
                    result["errorText"] = errorText;
                }

                return result;

            case "Page.reload":
                await target.ReloadAsync().ConfigureAwait(false);
                return [];

            case "Page.handleJavaScriptDialog":
                await target.HandleDialogAsync(parameters["accept"]?.GetValue<bool>()
                        ?? throw new CdpException(-32602, "Invalid parameters: accept: boolean value expected."),
                    parameters["promptText"]?.GetValue<string>()).ConfigureAwait(false);
                return [];

            case "Page.stopLoading":
                await _browser.Engine.SendAsync(new Stop(target.Page)).ConfigureAwait(false);
                return [];

            case "Page.getFrameTree":
                return new JsonObject { ["frameTree"] = new JsonObject { ["frame"] = target.FrameJson() } };

            case "Page.captureScreenshot":
                return new JsonObject { ["data"] = Convert.ToBase64String(await CaptureScreenshotAsync(target, parameters).ConfigureAwait(false)) };

            case "Emulation.setDeviceMetricsOverride":
                await target.SetViewportAsync((int)(Number(parameters, "width") ?? 0), (int)(Number(parameters, "height") ?? 0),
                    (float)(Number(parameters, "deviceScaleFactor") ?? 0)).ConfigureAwait(false);
                return [];

            case "Input.dispatchMouseEvent":
                await _browser.Engine.SendAsync(MouseMessage(target, parameters)).ConfigureAwait(false);
                return [];

            case "Input.dispatchKeyEvent":
                foreach (var message in KeyMessages(target, parameters))
                {
                    await _browser.Engine.SendAsync(message).ConfigureAwait(false);
                }

                return [];

            case "Input.insertText":
                await _browser.Engine.SendAsync(new TextInput(target.Page, RequiredString(parameters, "text"))).ConfigureAwait(false);
                return [];

            case "DOM.getDocument":
                var url = target.Info().Url;
                return new JsonObject
                {
                    ["root"] = new JsonObject
                    {
                        ["nodeId"] = 1,
                        ["backendNodeId"] = 1,
                        ["nodeType"] = 9,
                        ["nodeName"] = "#document",
                        ["localName"] = string.Empty,
                        ["nodeValue"] = string.Empty,
                        ["documentURL"] = url,
                        ["baseURL"] = url,
                        ["xmlVersion"] = string.Empty,
                    },
                };

            case "DOM.getOuterHTML":
                // Only the document node exists in this minimal DOM domain (DOM.getDocument returns the root only).
                if ((Number(parameters, "nodeId") ?? Number(parameters, "backendNodeId")) != 1)
                {
                    throw new CdpException(ServerError, "Could not find node with given id");
                }

                return new JsonObject { ["outerHTML"] = await target.SerializeDocumentAsync().ConfigureAwait(false) };

            case "Page.addScriptToEvaluateOnNewDocument":
                var source = RequiredString(parameters, "source");
                var identifier = await target.AddInitScriptAsync(source, String(parameters, "worldName")).ConfigureAwait(false);
                if (parameters["runImmediately"]?.GetValue<bool>() == true && source.Length > 0)
                {
                    await target.EvaluateAsync(source, true, false, null).ConfigureAwait(false);
                }

                return new JsonObject { ["identifier"] = identifier };

            case "Page.removeScriptToEvaluateOnNewDocument":
                await target.RemoveInitScriptAsync(RequiredString(parameters, "identifier")).ConfigureAwait(false);
                return [];

            case "Page.createIsolatedWorld":
                return new JsonObject { ["executionContextId"] = target.AddWorld(String(parameters, "worldName") ?? string.Empty) };

            case "Page.getLayoutMetrics":
                var viewport = new JsonObject
                {
                    ["pageX"] = 0, ["pageY"] = 0, ["clientWidth"] = target.Width, ["clientHeight"] = target.Height,
                };
                var visual = new JsonObject
                {
                    ["offsetX"] = 0, ["offsetY"] = 0, ["pageX"] = 0, ["pageY"] = 0, ["clientWidth"] = target.Width,
                    ["clientHeight"] = target.Height, ["scale"] = 1, ["zoom"] = 1,
                };
                var content = new JsonObject { ["x"] = 0, ["y"] = 0, ["width"] = target.Width, ["height"] = target.Height };
                return new JsonObject
                {
                    ["layoutViewport"] = viewport.DeepClone(), ["visualViewport"] = visual.DeepClone(), ["contentSize"] = content.DeepClone(),
                    ["cssLayoutViewport"] = viewport, ["cssVisualViewport"] = visual, ["cssContentSize"] = content,
                };

            // Calls of Playwright's and Puppeteer's page set-up that change nothing here (no overrides, no interception,
            // no auxiliary targets): they succeed, as in Chrome.
            case "Page.setInterceptFileChooserDialog":
                // While on, a file input's request for files waits for DOM.setFileInputFiles after Page.fileChooserOpened (#1273).
                lock (_browser.Gate)
                {
                    session.Target.InterceptFileChooser = parameters["enabled"]?.GetValue<bool>() == true;
                }

                return [];

            // The Network and Fetch domains (#1309). Network.setUserAgentOverride stays a no-op below: the identity is the
            // engine's decision (#1274/#1275), a client cannot override it.
            case "Network.enable" or "Network.disable":
                lock (_browser.Gate)
                {
                    session.NetworkEnabled = method == "Network.enable";
                }

                await target.Network.SetEnabledAsync(method == "Network.enable").ConfigureAwait(false);
                return [];

            case "Network.setExtraHTTPHeaders":
                await target.Network.SetExtraHeadersAsync(parameters["headers"] as JsonObject).ConfigureAwait(false);
                return [];

            case "Network.setCacheDisabled":
                await target.Network.SetCacheDisabledAsync(parameters["cacheDisabled"]?.GetValue<bool>() == true).ConfigureAwait(false);
                return [];

            case "Network.getResponseBody":
                return await target.Network.GetResponseBodyAsync(RequiredString(parameters, "requestId")).ConfigureAwait(false);

            case "Network.getRequestPostData":
                return target.Network.GetRequestPostData(RequiredString(parameters, "requestId"));

            case "Fetch.enable" or "Fetch.disable":
                lock (_browser.Gate)
                {
                    session.FetchEnabled = method == "Fetch.enable";
                }

                await target.Network.SetInterceptionAsync(parameters["patterns"] as JsonArray, method == "Fetch.enable").ConfigureAwait(false);
                return [];

            case "Fetch.continueRequest" or "Fetch.fulfillRequest" or "Fetch.failRequest":
                await target.Network.ResolveAsync(method, parameters).ConfigureAwait(false);
                return [];

            // The Performance and Memory domains (#1330): a snapshot of the engine's figures of the page per call.
            case "Performance.enable" or "Performance.disable":
                lock (_browser.Gate)
                {
                    session.PerformanceEnabled = method == "Performance.enable";
                }

                return [];

            case "Performance.getMetrics":
                bool performanceEnabled;
                lock (_browser.Gate)
                {
                    performanceEnabled = session.PerformanceEnabled;
                }

                return performanceEnabled
                    ? await target.Performance.GetMetricsAsync().ConfigureAwait(false)
                    : new JsonObject { ["metrics"] = new JsonArray() };

            case "Memory.getDOMCounters":
                return await target.Performance.GetDomCountersAsync().ConfigureAwait(false);

            // The WebAuthn domain (#1428): virtual authenticators of the target, which then answer the page's WebAuthn requests.
            case "WebAuthn.enable" or "WebAuthn.disable":
                var webAuthnResult = target.WebAuthn.Dispatch(method, parameters);
                lock (_browser.Gate)
                {
                    session.WebAuthnEnabled = method == "WebAuthn.enable";
                }

                return webAuthnResult;

            case not null when method.StartsWith("WebAuthn.", StringComparison.Ordinal):
                return target.WebAuthn.Dispatch(method, parameters);

            case "Page.setLifecycleEventsEnabled":
                lock (_browser.Gate)
                {
                    if (parameters["enabled"]?.GetValue<bool>() == true && session.PageEnabled)
                    {
                        foreach (var lifecycleEvent in target.LifecycleEvents())
                        {
                            SendEvent("Page.lifecycleEvent", lifecycleEvent, session.Id);
                        }
                    }
                }

                return [];

            case "Page.setBypassCSP" or "Page.bringToFront"
                or "Page.setDownloadBehavior" or "Page.setFontFamilies" or "Page.setAdBlockingEnabled" or "Page.disable"
                or "Target.setAutoAttach" or "Log.enable" or "Log.disable" or "Network.setUserAgentOverride"
                or "Network.emulateNetworkConditions" or "Network.setBypassServiceWorker"
                or "Security.setIgnoreCertificateErrors" or "Inspector.enable" or "CSS.enable" or "Overlay.enable"
                or "ServiceWorker.enable" or "Audits.enable" or "Emulation.setFocusEmulationEnabled" or "Emulation.setEmulatedMedia"
                or "Emulation.setTouchEmulationEnabled" or "Emulation.setUserAgentOverride" or "Emulation.setLocaleOverride"
                or "Emulation.setTimezoneOverride" or "Emulation.setAutoDarkModeOverride" or "Emulation.setEmulatedVisionDeficiency"
                or "Emulation.setDefaultBackgroundColorOverride" or "Emulation.setScriptExecutionDisabled"
                or "Emulation.clearDeviceMetricsOverride" or "Emulation.setPageScaleFactor" or "Emulation.setScrollbarsHidden"
                or "Emulation.setGeolocationOverride" or "Emulation.setCPUThrottlingRate":
                return [];

            default:
                throw new CdpException(MethodNotFound, $"'{method}' wasn't found");
        }
    }

    private JsonObject Attach(JsonObject parameters, string? browserSessionId)
    {
        var target = _browser.FindTarget(RequiredString(parameters, "targetId"))
            ?? throw new CdpException(ServerError, "No target with given id found");
        if (parameters["flatten"]?.GetValue<bool>() != true)
        {
            throw new CdpException(ServerError, "Only flatten sessions are supported (flatten: true).");
        }

        return new JsonObject { ["sessionId"] = NewSession(target, browserSessionId) };
    }

    /// <summary>A session for a new or existing target of a client that auto-attaches (Target.setAutoAttach).</summary>
    public void AttachSession(CdpTarget target) => NewSession(target, null);

    /// <summary>A new session of a target; Target.attachedToTarget goes to the browser session that attached it, if any.</summary>
    private string NewSession(CdpTarget target, string? browserSessionId)
    {
        var session = new CdpSession(CdpBrowser.NewId(), target);
        lock (_browser.Gate)
        {
            _sessions[session.Id!] = session;
        }

        var info = target.InfoJson();
        info["attached"] = true;
        SendEvent("Target.attachedToTarget",
            new JsonObject { ["sessionId"] = session.Id, ["targetInfo"] = info, ["waitingForDebugger"] = false }, browserSessionId);
        return session.Id!;
    }

    private static async Task<byte[]> CaptureScreenshotAsync(CdpTarget target, JsonObject parameters)
    {
        if (String(parameters, "format") is { } format && format != "png")
        {
            throw new CdpException(ServerError, $"Screenshot format \"{format}\" is not supported; only png.");
        }

        Clip? clip = null;
        if (parameters["clip"] is JsonObject area)
        {
            clip = new Clip((float)(Number(area, "x") ?? 0), (float)(Number(area, "y") ?? 0), (float)(Number(area, "width") ?? 0),
                (float)(Number(area, "height") ?? 0), (float)(Number(area, "scale") ?? 1));
            if (clip.Value.Width <= 0 || clip.Value.Height <= 0 || clip.Value.Scale <= 0)
            {
                throw new CdpException(-32602, "Invalid clip: width, height and scale must be positive.");
            }
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            return await target.CaptureScreenshotAsync(clip, parameters["captureBeyondViewport"]?.GetValue<bool>() ?? false, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new CdpException(ServerError, "No frame within 30 s.");
        }
    }

    private static HostMessage MouseMessage(CdpTarget target, JsonObject parameters)
    {
        var type = RequiredString(parameters, "type");
        var x = (float)(Number(parameters, "x") ?? 0) * target.Scale;
        var y = (float)(Number(parameters, "y") ?? 0) * target.Scale;
        if (type == "mouseWheel")
        {
            // CDP's deltas are CSS px; the engine reads Pixel deltas as device px, so they are scaled like x and y.
            return new WheelInput(target.Page, x, y, (float)(Number(parameters, "deltaX") ?? 0) * target.Scale,
                (float)(Number(parameters, "deltaY") ?? 0) * target.Scale, WheelDeltaMode.Pixel, ModifiersOf(parameters), Environment.TickCount64);
        }

        var action = type switch
        {
            "mousePressed" => PointerAction.Down,
            "mouseReleased" => PointerAction.Up,
            "mouseMoved" => PointerAction.Move,
            _ => throw new CdpException(-32602, $"Unsupported mouse event type \"{type}\"."),
        };
        var button = String(parameters, "button") switch
        {
            "left" => MouseButton.Left,
            "middle" => MouseButton.Middle,
            "right" => MouseButton.Right,
            "back" => MouseButton.Back,
            "forward" => MouseButton.Forward,
            _ => MouseButton.None,
        };
        // CDP's buttons bits (left 1, right 2, middle 4, back 8, forward 16) are the same as MouseButtons.
        var buttons = (MouseButtons)(int)(Number(parameters, "buttons") ?? 0);
        return new PointerInput(target.Page, action, x, y, button, buttons, ModifiersOf(parameters), Environment.TickCount64);
    }

    private static List<HostMessage> KeyMessages(CdpTarget target, JsonObject parameters)
    {
        var type = RequiredString(parameters, "type");
        var key = String(parameters, "key") ?? string.Empty;
        var code = String(parameters, "code") ?? string.Empty;
        var text = String(parameters, "text") ?? string.Empty;
        var repeat = parameters["autoRepeat"]?.GetValue<bool>() ?? false;
        var modifiers = ModifiersOf(parameters);
        return type switch
        {
            "keyDown" when text.Length > 0 =>
                [new KeyInput(target.Page, KeyAction.Down, key, code, modifiers, repeat, Environment.TickCount64), new TextInput(target.Page, text)],
            "keyDown" or "rawKeyDown" => [new KeyInput(target.Page, KeyAction.Down, key, code, modifiers, repeat, Environment.TickCount64)],
            "keyUp" => [new KeyInput(target.Page, KeyAction.Up, key, code, modifiers, repeat, Environment.TickCount64)],
            "char" => [new TextInput(target.Page, text)],
            _ => throw new CdpException(-32602, $"Unsupported key event type \"{type}\"."),
        };
    }

    // CDP: Alt 1, Ctrl 2, Meta 4, Shift 8.
    private static Modifiers ModifiersOf(JsonObject parameters)
    {
        var bits = (int)(Number(parameters, "modifiers") ?? 0);
        var modifiers = Modifiers.None;
        if ((bits & 1) != 0) modifiers |= Modifiers.Alt;
        if ((bits & 2) != 0) modifiers |= Modifiers.Control;
        if ((bits & 4) != 0) modifiers |= Modifiers.Meta;
        if ((bits & 8) != 0) modifiers |= Modifiers.Shift;
        return modifiers;
    }

    internal static string? String(JsonObject parameters, string name) => parameters[name]?.GetValue<string>();

    internal static string RequiredString(JsonObject parameters, string name) =>
        String(parameters, name) ?? throw new CdpException(-32602, $"Invalid parameters: '{name}' is required.");

    internal static double? Number(JsonObject parameters, string name) => parameters[name]?.GetValue<double>();
}
