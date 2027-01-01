using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The process model of stage 2: one renderer process per page, behind the same <see cref="IEngineConnection"/> as one
/// engine. <see cref="CreatePage"/> starts a renderer process for the page, <see cref="ClosePage"/> ends it; a process
/// serves only its own page and is never handed to another one. When a page's renderer dies or stops answering its heartbeat,
/// the host gets <see cref="PageCrashed"/> for that page only, and the other pages keep running. Reload (or Navigate) of a
/// crashed page starts a new process, recreates the page with its last viewport and proxy, and navigates to its last URL
/// (or the new one).
/// </summary>
/// <remarks>
/// Site isolation (#1218): the renderers run with site isolation on, so a cross-site iframe is a remote frame of its page.
/// The manager runs each remote frame as an internal page in a renderer process of its own (a frame page, never seen by the
/// host), passes the input the page hands over to it, tells the page when the frame's document loaded or its process
/// died, navigates the frame in its own process when a link or form in it is followed, and composites the frame's pixels
/// into the page's frames at the iframe's content box (frame-level composition: what the page paints over the iframe is
/// covered by the frame). A frame page can have remote frames of its own; they are composited into it the same way.
/// </remarks>
public sealed class RendererProcessManager : IEngineConnection, IFrameBuffers
{
    private readonly Channel<EngineMessage> _toHost =
        Channel.CreateUnbounded<EngineMessage>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _lock = new();
    private readonly Dictionary<PageId, PageState> _pages = [];
    private readonly Dictionary<int, Buffer> _buffers = [];
    private readonly List<Task> _running = [];
    private readonly string _rendererPath;
    private readonly string[] _rendererArguments;
    private readonly RendererProcessOptions _options;
    private readonly NetworkProcess _network;

    // The engine's GPU process (#1222), started on the first use of WebGPU or WebGL; null with RendererProcessOptions.GpuInProcess.
    private readonly GpuProcess? _gpu;

    // The engine's media process (#1486), started on the first use of a media element; null with RendererProcessOptions.MediaInProcess.
    private readonly MediaProcess? _media;
    private int _nextBuffer;
    private int _nextFramePage;
    private bool _disposed;

    // WebAuthn requests of frame pages that went to the host as their top-level page's (#1426): by the id the host knows
    // (negative, so it never meets an id of the top-level page's own renderer), the frame page and its own id.
    private readonly Dictionary<long, (PageState Top, PageState Frame, long RequestId)> _frameWebAuthn = [];
    // Per top-level page, the frame page in fullscreen or asking for it (#1507), called under _lock.
    private readonly Dictionary<PageState, PageState> _fullscreenFrames = [];
    private long _nextFrameWebAuthn;

    // Permission requests and queries of frame pages that went to the host as their top-level page's (#1504): by the id the
    // host knows (negative), the top-level page, the frame page and the frame renderer's own id.
    private readonly Dictionary<long, (PageState Top, PageState Frame, long RequestId)> _framePermissions = [];
    private long _nextFramePermission;

    // The performance figures of pages with remote frames being gathered (#1487): by the id the manager asked the page's and
    // its frame pages' renderers with (negative, as the WebAuthn ids).
    private readonly Dictionary<long, MetricsGathering> _metrics = [];
    private long _nextMetrics;

    /// <summary>
    /// <paramref name="rendererPath"/> and <paramref name="rendererArguments"/> as for <see cref="IpcEngineConnection.Start"/>;
    /// <paramref name="options"/> default to a heartbeat every second with a timeout of 10 s and no memory limit. Throws
    /// <see cref="FileNotFoundException"/> when the renderer program is missing; a renderer that does not start later is a
    /// <see cref="PageCrashed"/> of its page. All renderers share one network process (the network program next to the
    /// renderer), started here and ended on dispose, so the pages share cookies and the HTTP cache.
    /// </summary>
    public RendererProcessManager(string rendererPath, IEnumerable<string>? rendererArguments = null, RendererProcessOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(rendererPath);
        _ = IpcEngineConnection.RendererStartInfo(rendererPath);
        _rendererPath = rendererPath;
        _rendererArguments = [.. rendererArguments ?? [], "--site-isolation"];
        _options = options ?? new RendererProcessOptions { HeartbeatInterval = TimeSpan.FromSeconds(1) };
        _network = NetworkProcess.Start(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rendererPath))!, "ManagedWebEngine.Network.dll"),
            allowedIdentity: _options.Sandbox?.ChannelIdentity, cookieFolder: _options.CookieFolder, userAgent: _options.UserAgent,
            cacheFolder: _options.CacheFolder, cacheMaxBytes: _options.CacheMaxBytes, linuxSandbox: _options.LinuxSandbox,
            storageFolder: _options.StorageFolder, indexedDbFolder: _options.IndexedDbFolder);
        _gpu = _options.GpuInProcess
            ? null
            : new GpuProcess(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rendererPath))!, "ManagedWebEngine.GpuProcess.dll"),
                _options.Sandbox?.ChannelIdentity, linuxSandbox: _options.LinuxSandbox);
        _media = _options.MediaInProcess
            ? null
            : new MediaProcess(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rendererPath))!, "ManagedWebEngine.MediaProcess.dll"),
                _options.Sandbox?.ChannelIdentity, fakeCaptureDevices: _options.FakeCaptureDevices);
    }

    /// <summary>The engine's GPU process: null when the options keep the GPU in the renderers' own processes.</summary>
    public GpuProcess? Gpu => _gpu;

    /// <summary>The engine's media process (#1486): null when the options keep media in the renderers' own processes.</summary>
    public MediaProcess? Media => _media;

    public IFrameBuffers Frames => this;

    /// <summary>The id of the page's renderer process, or null while it starts, after it crashed or for an unknown page.</summary>
    public int? GetProcessId(PageId page)
    {
        lock (_lock)
        {
            return _pages.TryGetValue(page, out var state) && !state.Crashed ? state.Current.Connection?.ProcessId : null;
        }
    }

    /// <summary>The ids of the renderer processes of the page's remote frames (cross-site iframes), in no particular order.</summary>
    internal int[] GetFrameProcessIds(PageId page)
    {
        lock (_lock)
        {
            return _pages.TryGetValue(page, out var state)
                ? [.. state.Frames.Values.Where(f => !f.Child.Crashed).Select(f => f.Child.Current.Connection?.ProcessId).OfType<int>()]
                : [];
        }
    }

    public ValueTask SendAsync(HostMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_lock)
        {
            if (message is CreatePage create && !_pages.ContainsKey(create.Page))
            {
                var state = new PageState(create);
                _pages.Add(create.Page, state);
                Start(state, []);
                return ValueTask.CompletedTask;
            }

            if (!_pages.TryGetValue(message.Page, out var page))
            {
                if (message is not (FrameAck or ClosePage))
                {
                    _toHost.Writer.TryWrite(new EngineFault(message.Page, $"{message.GetType().Name} for an unknown page."));
                }

                return ValueTask.CompletedTask;
            }

            // What a restart needs: the page's viewport, proxy, URL and inspector state.
            switch (message)
            {
                case Resize resize:
                    page.Create = page.Create with { Width = resize.Width, Height = resize.Height, DeviceScale = resize.DeviceScale };
                    // A new scale (zoom, another screen) also changes the device size of the page's remote frames.
                    foreach (var frame in page.Frames.Values)
                    {
                        SizeFrame(page, frame);
                    }

                    break;
                case SetProxy proxy:
                    page.Create = page.Create with { Proxy = proxy.Proxy };
                    // Its remote frames (cross-site iframes) go through the same proxy (#1481).
                    UpdateFrameProxies(page, proxy.Proxy);
                    break;
                case SetContentPolicy policy:
                    page.Create = page.Create with { Content = policy.Policy };
                    UpdateFrameContent(page);
                    break;
                case AllowRemoteContent:
                    page.RemoteContentAllowed = true;
                    UpdateFrameContent(page);
                    break;
                case SetInitScripts scripts:
                    page.InitScripts = scripts;
                    break;
                case SetUserAgentMasks masks:
                    page.Masks = masks;
                    break;
                case SetUserAgentMaskTest test:
                    page.MaskTest = test.Enabled;
                    UpdateFrameMasks(page);
                    break;
                case Navigate navigate:
                    // A navigation that ends as a download keeps the shown document: then the HTML comes back (#1458).
                    page.Shown = (page.Url, page.Html);
                    page.Url = navigate.Url;
                    page.Html = null;
                    // The host's navigation ends its release of remote content (#1457).
                    page.RemoteContentAllowed = false;
                    break;
                case LoadHtml html:
                    page.Url = "about:blank";
                    page.Html = html;
                    // So does its HTML (#1457).
                    page.RemoteContentAllowed = false;
                    break;
                case SetInspectorEnabled inspector:
                    page.InspectorEnabled = inspector.Enabled;
                    page.InspectMode &= inspector.Enabled;
                    break;
                case SetInspectMode mode:
                    page.InspectMode = mode.Enabled;
                    break;
                case SetNetworkEnabled network:
                    page.NetworkEnabled = network.Enabled;
                    break;
                case SetRequestInterception interception:
                    page.Interception = interception.Enabled;
                    break;
                case SetExtraRequestHeaders headers:
                    page.ExtraHeaders = headers;
                    break;
                case SetCacheDisabled cache:
                    page.CacheDisabled = cache.Disabled;
                    break;
                case ClosePage:
                    _pages.Remove(message.Page);
                    _fullscreenFrames.Remove(page);
                    EndFrames(page);
                    DropBuffers(page.Current);
                    page.Current.End();
                    _buffers.Where(b => b.Value.Page == message.Page).Select(b => b.Key).ToList().ForEach(index => _buffers.Remove(index));
                    return ValueTask.CompletedTask;
                case PictureInPictureFrameAck pictureAck:
                    foreach (var (index, _) in _buffers.Where(b => b.Value.Page == pictureAck.Page && b.Value.FrameId == pictureAck.FrameId
                        && b.Value.PictureInPicture).ToList())
                    {
                        _buffers.Remove(index);
                    }

                    break;
                case FrameAck ack:
                    var fromRenderer = false;
                    foreach (var (index, buffer) in _buffers.Where(b => b.Value.Page == ack.Page && b.Value.FrameId == ack.FrameId
                        && !b.Value.PictureInPicture).ToList())
                    {
                        _buffers.Remove(index);
                        fromRenderer |= buffer.Renderer is not null;
                    }

                    if (page.Composited && !fromRenderer)
                    {
                        // A composite: the manager acknowledged the renderer's frame itself; the next composite may go out
                        // now, with the pixels that arrived meanwhile.
                        page.CompositeOut = false;
                        if (page.CompositeDue)
                        {
                            page.CompositeDue = false;
                            Compose(page);
                        }

                        return ValueTask.CompletedTask;
                    }

                    break;
            }

            // The host's fullscreen answer and exit (#1507) go to the frame page that asked for fullscreen, if one did; the exit
            // goes on to the top-level page too, which may be in fullscreen itself (the window fully exits it).
            if (message is FullscreenAnswered or ExitFullscreen && _fullscreenFrames.TryGetValue(page, out var fullscreenFrame))
            {
                if (message is ExitFullscreen || message is FullscreenAnswered { Granted: false })
                {
                    _fullscreenFrames.Remove(page);
                }

                Send(fullscreenFrame, message with { Page = fullscreenFrame.Create.Page });
                if (message is FullscreenAnswered)
                {
                    return ValueTask.CompletedTask;
                }
            }

            // The host's answer to a frame page's WebAuthn request (#1426) goes to the frame's own renderer, under its own id.
            if (message is WebAuthnAnswered answered && _frameWebAuthn.TryGetValue(answered.RequestId, out var asked) && asked.Top == page)
            {
                _frameWebAuthn.Remove(answered.RequestId);
                Send(asked.Frame, answered with { Page = asked.Frame.Create.Page, RequestId = asked.RequestId });
                return ValueTask.CompletedTask;
            }

            // The host's answer to a frame page's permission request (#1504) goes to the frame's own renderer, under its own id.
            if (message is PermissionAnswered permission && _framePermissions.TryGetValue(permission.RequestId, out var askedFor)
                && askedFor.Top == page)
            {
                _framePermissions.Remove(permission.RequestId);
                if (!askedFor.Frame.Crashed)
                {
                    Send(askedFor.Frame, permission with { Page = askedFor.Frame.Create.Page, RequestId = askedFor.RequestId });
                }

                return ValueTask.CompletedTask;
            }

            // A fill for a login form of a cross-site frame (#1392) goes to the frame's own renderer, under its own names.
            if (message is FillLogin fill && FrameLoginTarget(page, fill.FormId) is { } frameFill)
            {
                if (!frameFill.Page.Crashed)
                {
                    Send(frameFill.Page, fill with { Page = frameFill.Page.Create.Page, FormId = frameFill.FormId });
                }

                return ValueTask.CompletedTask;
            }

            // The host ends the camera and microphone (#1506) of the page and of every frame of it in its own renderer.
            if (message is StopMediaCapture)
            {
                foreach (var framePage in FramePagesOf(page))
                {
                    Send(framePage, new StopMediaCapture(framePage.Create.Page, ((StopMediaCapture)message).ScreenOnly));
                }
            }

            // "Continue anyway" (#1487) goes to every frame of the page, as in process: a cross-site frame's renderer shows its
            // own warning page for the URL.
            if (message is ContinueToUnsafeUrl proceed)
            {
                foreach (var framePage in FramePagesOf(page))
                {
                    Send(framePage, proceed with { Page = framePage.Create.Page });
                }
            }

            // A page with remote frames (#1487): its figures include its frames' work, as in process, where a cross-site
            // frame's style, layout, paint and scripts are the page's own.
            if (message is GetPerformanceMetrics metrics && !page.Crashed && FramePagesOf(page) is { Count: > 0 } framePages)
            {
                var id = -++_nextMetrics;
                _metrics[id] = new MetricsGathering(page, metrics.RequestId, [page, .. framePages]);
                page.Current.Outgoing.Writer.TryWrite(metrics with { RequestId = id });
                foreach (var framePage in framePages)
                {
                    Send(framePage, new GetPerformanceMetrics(framePage.Create.Page, id));
                }

                return ValueTask.CompletedTask;
            }

            if (!page.Crashed)
            {
                page.Current.Outgoing.Writer.TryWrite(message);
                return ValueTask.CompletedTask;
            }

            switch (message)
            {
                case Reload reload:
                    // Without a URL there is nothing to load: the page comes back empty, as it was.
                    // The host's HTML (#1458) comes back as it was; it has no URL to load.
                    Start(page, page.Html is { } shown ? [shown with { Navigation = reload.Navigation }]
                        : page.Url is { } url ? [new Navigate(page.Create.Page, reload.Navigation, url)] : []);
                    break;
                case Navigate or LoadHtml:
                    Start(page, [message]);
                    break;
                case GetPageText or SerializeDocument or GetAccessibilityTree or GetDomChildren or GetNodeStyles or GetBoxModel
                    or SelectOptions or EvaluateScript or CallScriptFunction or GetRemoteProperties or EvaluateOnCallFrame
                    or GetPerformanceMetrics:
                    // A request gets an answer instead of silence; input and the rest wait for the reload.
                    _toHost.Writer.TryWrite(new EngineFault(message.Page, page.CrashMessage!));
                    break;
                case PrintToPdf print:
                    _toHost.Writer.TryWrite(new PrintFinished(print.Page, print.RequestId, 0, page.CrashMessage));
                    break;
            }
        }

        return ValueTask.CompletedTask;
    }

    public async IAsyncEnumerable<EngineMessage> ReadMessagesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var message in _toHost.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return message;
        }
    }

    public ReadOnlySpan<byte> GetPixels(FrameBufferHandle handle)
    {
        Buffer? buffer;
        lock (_lock)
        {
            if (!_buffers.TryGetValue(handle.BufferIndex, out buffer))
            {
                throw new ArgumentException($"No frame buffer {handle.BufferIndex}: it was acknowledged or its renderer is gone.", nameof(handle));
            }
        }

        return buffer.Pixels ?? buffer.Renderer!.Connection!.Frames.GetPixels(buffer.Handle);
    }

    public async ValueTask DisposeAsync()
    {
        Task[] running;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var page in _pages.Values)
            {
                page.Current.End();
            }

            _pages.Clear();
            _buffers.Clear();
            running = [.. _running];
        }

        await Task.WhenAll(running).ConfigureAwait(false);
        await _network.DisposeAsync().ConfigureAwait(false);
        if (_gpu is not null)
        {
            await _gpu.DisposeAsync().ConfigureAwait(false);
        }

        if (_media is not null)
        {
            await _media.DisposeAsync().ConfigureAwait(false);
        }
        _toHost.Writer.TryComplete();
    }

    /// <summary>The test hook of a hung renderer (the renderer must run with --test-hooks).</summary>
    internal async Task HangForTestAsync(PageId page)
    {
        IpcEngineConnection? connection;
        lock (_lock)
        {
            connection = _pages.TryGetValue(page, out var state) ? state.Current.Connection : null;
        }

        await (connection ?? throw new InvalidOperationException($"Page {page.Value} has no running renderer.")).HangForTestAsync().ConfigureAwait(false);
    }

    /// <summary>The test hook of the memory limit (the renderer must run with --test-hooks and a limit).</summary>
    internal async Task ExhaustMemoryForTestAsync(PageId page)
    {
        IpcEngineConnection? connection;
        lock (_lock)
        {
            connection = _pages.TryGetValue(page, out var state) ? state.Current.Connection : null;
        }

        await (connection ?? throw new InvalidOperationException($"Page {page.Value} has no running renderer.")).ExhaustMemoryForTestAsync()
            .ConfigureAwait(false);
    }

    // Called under _lock: a new renderer process for the page, which gets CreatePage first and then the queued messages. After
    // a crash the new engine also gets the inspector and network state of the old one; the host's inspector hears that the old document
    // (and every node id of it) is gone, so it asks again.
    private void Start(PageState page, HostMessage[] first)
    {
        var renderer = new Renderer(page.Create.Page);
        var id = page.Create.Page;
        page.Current = renderer;
        page.Crashed = false;
        page.CrashMessage = null;
        // A new engine reports the mask again once its document commits.
        page.MaskActive = false;
        HostMessage[] restore =
        [
            .. page.InspectorEnabled ? [new SetInspectorEnabled(id, true)] : Array.Empty<HostMessage>(),
            .. page.InspectMode ? [new SetInspectMode(id, true)] : Array.Empty<HostMessage>(),
            .. page.NetworkEnabled ? [new SetNetworkEnabled(id, true)] : Array.Empty<HostMessage>(),
            .. page.Interception ? [new SetRequestInterception(id, true)] : Array.Empty<HostMessage>(),
            .. page.ExtraHeaders is { } extraHeaders ? [extraHeaders] : Array.Empty<HostMessage>(),
            .. page.CacheDisabled ? [new SetCacheDisabled(id, true)] : Array.Empty<HostMessage>(),
            .. page.InitScripts is { } initScripts ? [initScripts] : Array.Empty<HostMessage>(),
            .. page.Masks is { } masks ? [masks] : Array.Empty<HostMessage>(),
            .. page.MaskTest ? [new SetUserAgentMaskTest(id, true)] : Array.Empty<HostMessage>(),
        ];
        // The release of remote content (#1457) comes after a first navigation, which would end it.
        HostMessage[] allow = page.RemoteContentAllowed ? [new AllowRemoteContent(id)] : [];
        foreach (var message in (HostMessage[])[page.Create, .. restore, .. first, .. allow])
        {
            // A remote frame's page gets its inherited Permissions Policy with every navigation (#1425), also after a restart.
            if (message is Navigate navigate && page.FramePolicy is { } framePolicy)
            {
                renderer.Outgoing.Writer.TryWrite(navigate with { FramePolicy = framePolicy });
                continue;
            }

            renderer.Outgoing.Writer.TryWrite(message);
        }

        if (page.InspectorEnabled)
        {
            _toHost.Writer.TryWrite(new DomDocumentReplaced(id));
        }

        var task = Task.Run(() => RunAsync(renderer));
        _running.Add(task);
        _ = task.ContinueWith(t =>
        {
            lock (_lock)
            {
                _running.Remove(t);
            }
        }, TaskScheduler.Default);
    }

    private async Task RunAsync(Renderer renderer)
    {
        IpcEngineConnection connection;
        try
        {
            connection = await Task.Run(() => IpcEngineConnection.Start(_rendererPath, _rendererArguments, options: _options, network: _network,
                gpu: _gpu, media: _media)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or Win32Exception or InvalidOperationException)
        {
            Crash(renderer, PageCrashReason.Exited, $"The renderer process did not start: {exception.Message}");
            return;
        }

        lock (_lock)
        {
            renderer.Connection = connection;
            connection.Broadcast = posted => PassOn(renderer, posted.Origin, new BroadcastDelivered(posted.Origin, posted.Name, posted.Data));
            connection.StorageChange = posted => PassOn(renderer, posted.Origin,
                new StorageChangeDelivered(posted.Origin, posted.Key, posted.OldValue, posted.NewValue, posted.Url));
        }

        var reading = Task.Run(() => ReadAsync(renderer, connection));
        try
        {
            // A write to a renderer that stopped reading can block: closing the page, disposing or the crash cancel it.
            await foreach (var message in renderer.Outgoing.Reader.ReadAllAsync(renderer.Stopping).ConfigureAwait(false))
            {
                await connection.SendAsync(message, renderer.Stopping).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }

        // The page was closed, the manager disposed or the renderer crashed: closing the connection ends the process.
        await connection.DisposeAsync().ConfigureAwait(false);
        await reading.ConfigureAwait(false);
    }

    // A BroadcastChannel message (#1487) or a localStorage change for the storage events (#1565) of one renderer goes to the
    // other running renderers of the engine whose page or frame page shows the origin's site, pages and frame pages alike: they
    // share the network process and so the partition and the storage; each delivers it to its channels or documents of the
    // origin. A renderer is not trusted (#1392, #1426): a message naming an origin of another site than the one its page shows
    // is dropped, and no renderer of another site gets one. Every file: document keys its storage and channels as "file://"
    // (they share that area in the network process), so that origin goes between renderers that show a file: page.
    private void PassOn(Renderer from, string origin, HostMessage delivered)
    {
        lock (_lock)
        {
            // The frame pages are in _pages too.
            if (!_pages.Values.Any(p => p.Current == from && !p.Crashed && ShowsOrigin(SiteUrlOf(p), origin)))
            {
                return;
            }

            foreach (var page in _pages.Values.Where(p => !p.Crashed && p.Current != from && ShowsOrigin(SiteUrlOf(p), origin)))
            {
                page.Current.Outgoing.Writer.TryWrite(delivered);
            }
        }
    }

    // Whether a renderer that shows url may post or get a message of origin (the origin that keys storage): of the same site,
    // or "file://" for a file: page.
    internal static bool ShowsOrigin(string? url, string origin) => origin == "file://"
        ? url?.StartsWith("file:", StringComparison.OrdinalIgnoreCase) == true
        : SameSite(url, origin);

    // The URL whose site a page's renderer shows: a frame page's is the one the manager sent it to.
    private static string? SiteUrlOf(PageState page) => page.Owner is null ? page.Url : page.FrameUrl;

    private async Task ReadAsync(Renderer renderer, IpcEngineConnection connection)
    {
        await foreach (var message in connection.ReadMessagesAsync().ConfigureAwait(false))
        {
            if (message is EngineFault fault && connection.LostReason == fault.Message)
            {
                Crash(renderer, connection.IsUnresponsive ? PageCrashReason.Unresponsive
                    : connection.IsOutOfMemory ? PageCrashReason.OutOfMemory
                    : PageCrashReason.Exited, fault.Message);
                continue;
            }

            lock (_lock)
            {
                if (!_pages.TryGetValue(renderer.Page, out var page) || page.Current != renderer || page.Crashed)
                {
                    continue;
                }

                switch (message)
                {
                    case PerformanceMetricsReported metrics when _metrics.TryGetValue(metrics.RequestId, out var gathering)
                        && gathering.Waiting.Remove(page):
                        gathering.Parts.Add(metrics);
                        MetricsGathered(metrics.RequestId, gathering);
                        continue;
                    case InlineResourceRequested inline when !inline.Url.StartsWith("cid:", StringComparison.OrdinalIgnoreCase)
                        || (page.Owner is null && page.Html is null):
                        // A renderer is not trusted (#1458): only cid: URLs of a page that shows the host's HTML reach the host's
                        // resolver; anything else has no part.
                        renderer.Outgoing.Writer.TryWrite(new InlineResourceAnswered(page.Create.Page, inline.RequestId, null, null));
                        continue;
                    case RemoteFrameChanged changed:
                        FrameChanged(page, changed);
                        continue;
                    case RemoteFrameRemoved removed:
                        if (page.Frames.Remove(removed.Frame, out var gone))
                        {
                            EndPage(gone.Child);
                            Compose(page);
                        }

                        continue;
                    case RemoteFramePointer or RemoteFrameWheel or RemoteFrameKey or RemoteFrameText or RemoteFrameComposition:
                        FrameInput(page, message);
                        continue;
                    case FrameReady frame when page.Composited || page.Owner is not null || page.Frames.Count > 0:
                        // A page with remote frames: the manager keeps its pixels, acknowledges the frame and sends the host
                        // (or the page around a frame page) the composite.
                        page.Composited = true;
                        page.Base = connection.Frames.GetPixels(frame.Buffer).ToArray();
                        page.BaseFrame = frame;
                        renderer.Outgoing.Writer.TryWrite(new FrameAck(page.Create.Page, frame.FrameId));
                        Compose(page);
                        continue;
                    case FrameReady frame:
                        var index = _nextBuffer++ & int.MaxValue;
                        _buffers[index] = new Buffer(page.Create.Page, frame.FrameId, renderer, frame.Buffer, null);
                        page.HostFrameId = frame.FrameId;
                        _toHost.Writer.TryWrite(frame with { Buffer = frame.Buffer with { BufferIndex = index } });
                        continue;
                    case PictureInPictureFrame picture when page.Owner is null:
                        // The Picture-in-Picture window's frame stream (#1508): under a buffer index of the manager, as a frame.
                        var pictureIndex = _nextBuffer++ & int.MaxValue;
                        _buffers[pictureIndex] = new Buffer(page.Create.Page, picture.FrameId, renderer, picture.Buffer, null) { PictureInPicture = true };
                        _toHost.Writer.TryWrite(picture with { Buffer = picture.Buffer with { BufferIndex = pictureIndex } });
                        continue;
                    case NavigationFailed { Error: NavigationError.Download }:
                        (page.Url, page.Html) = page.Shown;
                        break;
                    case NavigationCommitted committed:
                        page.Url = committed.Url;
                        // A document of another URL replaced the host's HTML (#1458).
                        page.Html = committed.Url == "about:blank" ? page.Html : null;
                        break;
                    case FullscreenRequested { Fullscreen: true } when page.Owner is null && _fullscreenFrames.Remove(page, out var frameBefore):
                        // The top-level page asks for fullscreen itself (#1507): the frame page that had it leaves it, and the
                        // host's answer goes to the page that asked.
                        Send(frameBefore, new ExitFullscreen(frameBefore.Create.Page));
                        break;
                    case FullscreenRequested { Fullscreen: false } when page.Owner is null && _fullscreenFrames.Remove(page, out var frameAlso):
                        // The top-level page left fullscreen (#1507): the window leaves it, so the frame page in it leaves it too.
                        Send(frameAlso, new ExitFullscreen(frameAlso.Create.Page));
                        break;
                    case UserAgentMaskActive or UserAgentMaskEnded:
                        // The page's mask goes on to its remote frames (#1274); the host hears it too.
                        page.MaskActive = message is UserAgentMaskActive;
                        UpdateFrameMasks(page);
                        break;
                }

                if (page.Owner is not null)
                {
                    FramePageMessage(page, message);
                    continue;
                }

                if (message is MediaCaptureStateChanged capture)
                {
                    page.Capture = capture;
                    CaptureChanged(page);
                    continue;
                }

                if (message is DisplayCaptureRequested display && !SameSite(page.Url, display.Origin))
                {
                    // As a permission request (#1515): a renderer that names another site's origin gets no screen.
                    Send(page, new DisplayCaptureAnswered(page.Create.Page, display.RequestId, null));
                    continue;
                }

                if (message is PermissionRequested permission && !SameSite(page.Url, permission.Origin))
                {
                    // A top-level renderer names an origin of another site than its page's (#1504): refused, so a compromised
                    // renderer cannot use another site's stored permissions either.
                    Send(page, new PermissionAnswered(page.Create.Page, permission.RequestId, Allowed: false,
                        [.. permission.Kinds.Select(_ => PermissionState.Denied)]));
                    continue;
                }

                _toHost.Writer.TryWrite(message);
            }
        }
    }

    // The page's renderer is gone: the host hears it once, the process's queue closes and the page waits for a reload.
    private void Crash(Renderer renderer, PageCrashReason reason, string message)
    {
        lock (_lock)
        {
            renderer.End();
            if (!_pages.TryGetValue(renderer.Page, out var page) || page.Current != renderer || page.Crashed)
            {
                return;
            }

            page.Crashed = true;
            page.CrashMessage = message;
            MetricsGone(page);
            DropBuffers(renderer);
            EndFrames(page);
            page.Base = null;
            // Its tracks died with it (#1506): a frame's leave the page's state; the host clears a top-level page's on the crash.
            var hadCapture = page.Capture is not null;
            page.Capture = null;
            if (page.Owner is null)
            {
                page.CaptureShown = null;
            }
            else if (hadCapture)
            {
                CaptureChanged(TopOf(page));
            }

            if (page.Owner is { } owner)
            {
                // A frame page: the page around it shows the crashed frame and keeps running; the host hears nothing but the
                // end of the WebAuthn operations it ran for the frame.
                CancelFrameWebAuthn(page);
                _pages.Remove(page.Create.Page);
                if (owner.Frames.TryGetValue(page.OwnerFrame, out var frame) && frame.Child == page)
                {
                    frame.Pixels = null;
                    Send(owner, new RemoteFrameStateChanged(owner.Create.Page, page.OwnerFrame, RemoteFrameState.Crashed));
                }

                return;
            }

            _toHost.Writer.TryWrite(new PageCrashed(renderer.Page, reason, message));
        }
    }

    // Called under _lock: a remote frame of the page appeared, moved or changed its URL. A new one gets a frame page of its
    // own, with a renderer process of its own, at the iframe's size and the page's scale and proxy.
    private void FrameChanged(PageState page, RemoteFrameChanged changed)
    {
        if (!page.Frames.TryGetValue(changed.Frame, out var frame))
        {
            var id = new PageId(-++_nextFramePage);
            var (width, height) = DeviceSize(changed, page.Create.DeviceScale);
            // The top-level page's URL partitions the frame page's HTTP cache entries (#1431), also of frames in frames.
            var top = page;
            while (top.Owner is { } owner)
            {
                top = owner;
            }

            var child = new PageState(new CreatePage(id, width, height, page.Create.DeviceScale, page.Create.Proxy, TopLevelUrl: top.Url,
                Content: page.Create.Content))
            {
                // A frame page follows its page's content policy and release of remote content (#1457).
                RemoteContentAllowed = page.RemoteContentAllowed,
                Owner = page,
                OwnerFrame = changed.Frame,
                Url = changed.Url,
                FrameUrl = changed.Url,
                FramePolicy = changed.FramePolicy,
                // A masked page's remote frame is masked for all its requests, without events of its own (#1274).
                MaskTest = page.MaskTest || page.MaskActive,
            };
            _pages.Add(id, child);
            page.Frames.Add(changed.Frame, new FrameState(child, changed));
            Start(child, [new Navigate(id, default, changed.Url)]);
            return;
        }

        var previous = frame.Place;
        frame.Place = changed;
        var framePage = frame.Child;
        // The inherited Permissions Policy (#1425) applies from the frame's next navigation on, as an iframe's allow attribute.
        framePage.FramePolicy = changed.FramePolicy;
        SizeFrame(page, frame);
        if (!framePage.Crashed && changed.Url != previous.Url)
        {
            framePage.Url = framePage.FrameUrl = changed.Url;
            Send(framePage, new Navigate(framePage.Create.Page, default, changed.Url) { FramePolicy = framePage.FramePolicy });
            if (framePage.RemoteContentAllowed)
            {
                Send(framePage, new AllowRemoteContent(framePage.Create.Page));
            }
        }

        Compose(page);
    }

    // Called under _lock: the page's remote frames, and theirs, take over a changed proxy; a restart replays it from Create.
    private static void UpdateFrameProxies(PageState page, ProxySettings? proxy)
    {
        foreach (var frame in page.Frames.Values)
        {
            var child = frame.Child;
            child.Create = child.Create with { Proxy = proxy };
            Send(child, new SetProxy(child.Create.Page, proxy));
            UpdateFrameProxies(child, proxy);
        }
    }

    // Called under _lock: the frame pages of a page follow its content policy and its release of remote content (#1457); so do theirs.
    private void UpdateFrameContent(PageState page)
    {
        foreach (var frame in page.Frames.Values)
        {
            var child = frame.Child;
            if (child.Create.Content != page.Create.Content)
            {
                child.Create = child.Create with { Content = page.Create.Content };
                if (!child.Crashed)
                {
                    Send(child, new SetContentPolicy(child.Create.Page, page.Create.Content));
                }
            }

            if (page.RemoteContentAllowed && !child.RemoteContentAllowed)
            {
                child.RemoteContentAllowed = true;
                if (!child.Crashed)
                {
                    Send(child, new AllowRemoteContent(child.Create.Page));
                }
            }

            UpdateFrameContent(child);
        }
    }

    // Called under _lock: the frame pages of a masked page (the test page, or one whose site is on the mask list) are masked
    // for all their requests (#1274), through the test flag, which sends no events; so are theirs.
    private void UpdateFrameMasks(PageState page)
    {
        var masked = page.MaskTest || page.MaskActive;
        foreach (var frame in page.Frames.Values)
        {
            var child = frame.Child;
            if (child.MaskTest != masked)
            {
                child.MaskTest = masked;
                if (!child.Crashed)
                {
                    Send(child, new SetUserAgentMaskTest(child.Create.Page, masked));
                }

                UpdateFrameMasks(child);
            }
        }
    }

    // The device size of a remote frame's frame page: its iframe's content box (CSS px) at the page's scale. The frame page
    // gets the same scale, so its viewport is the content box in CSS px, as for an iframe in the process.
    private static (int Width, int Height) DeviceSize(RemoteFrameChanged place, float scale) =>
        ((int)MathF.Ceiling(place.Width * scale), (int)MathF.Ceiling(place.Height * scale));

    // Called under _lock: the frame page follows its iframe's size and the page's scale, and so do its own remote frames.
    private static void SizeFrame(PageState page, FrameState frame)
    {
        var framePage = frame.Child;
        var scale = page.Create.DeviceScale;
        var (width, height) = DeviceSize(frame.Place, scale);
        if (framePage.Crashed || (width, height, scale) == (framePage.Create.Width, framePage.Create.Height, framePage.Create.DeviceScale))
        {
            return;
        }

        framePage.Create = framePage.Create with { Width = width, Height = height, DeviceScale = scale };
        Send(framePage, new Resize(framePage.Create.Page, width, height, scale));
        foreach (var inner in framePage.Frames.Values)
        {
            SizeFrame(framePage, inner);
        }
    }

    // Called under _lock: input the page hands to one of its remote frames goes to the frame page's renderer.
    private static void FrameInput(PageState page, EngineMessage message)
    {
        var frame = message switch
        {
            RemoteFramePointer p => p.Frame,
            RemoteFrameWheel w => w.Frame,
            RemoteFrameKey k => k.Frame,
            RemoteFrameText t => t.Frame,
            RemoteFrameComposition c => c.Frame,
            _ => throw new ArgumentException($"{message.GetType().Name} is no frame input.", nameof(message)),
        };
        if (!page.Frames.TryGetValue(frame, out var target))
        {
            return;
        }

        var id = target.Child.Create.Page;
        Send(target.Child, message switch
        {
            RemoteFramePointer p => new PointerInput(id, p.Action, p.X, p.Y, p.Button, p.Buttons, p.Modifiers, p.TimestampMs),
            RemoteFrameWheel w => new WheelInput(id, w.X, w.Y, w.DeltaX, w.DeltaY, w.Mode, w.Modifiers, w.TimestampMs, w.Smooth),
            RemoteFrameKey k => new KeyInput(id, k.Action, k.Key, k.Code, k.Modifiers, k.Repeat, k.TimestampMs),
            RemoteFrameText { Paste: true } t => new PasteText(id, t.Text, t.Html, t.Files),
            RemoteFrameText t => new TextInput(id, t.Text),
            RemoteFrameComposition { Action: CompositionAction.Update } c => new CompositionUpdate(id, c.Text, c.SelectionStart, c.SelectionEnd),
            RemoteFrameComposition { Action: CompositionAction.Commit } c => new CompositionCommit(id, c.Text),
            RemoteFrameComposition => new CompositionCancel(id),
            _ => throw new ArgumentException($"{message.GetType().Name} is no frame input.", nameof(message)),
        });
    }

    // Called under _lock: what a frame page's renderer says. Its load reaches the page around it (whose Complete waits for it);
    // a followed link or form navigates the frame in its own process; console lines and the cursor reach the host as the
    // top-level page's; the rest (its navigation, title, scroll position) is the frame's own business.
    private void FramePageMessage(PageState framePage, EngineMessage message)
    {
        var owner = framePage.Owner!;
        switch (message)
        {
            case LoadStateChanged { State: LoadState.Complete } or NavigationFailed:
                Send(owner, new RemoteFrameStateChanged(owner.Create.Page, framePage.OwnerFrame, RemoteFrameState.Loaded));
                break;
            case LinkClicked or FormSubmitted or NavigationRequested when TopOf(framePage).Create.Content == ContentPolicy.Mail:
                // Mail mode (#1457): a link, form or refresh of a frame is the host's, as the top-level page's.
                _toHost.Writer.TryWrite(message with { Page = TopOf(framePage).Create.Page });
                break;
            case LinkClicked link:
                framePage.Url = framePage.FrameUrl = link.Url;
                Send(framePage, new Navigate(framePage.Create.Page, default, link.Url) { FramePolicy = framePage.FramePolicy });
                break;
            case FormSubmitted form:
                framePage.FrameUrl = form.Url;
                Send(framePage, new Navigate(framePage.Create.Page, default, form.Url, form.Method, form.Body, form.ContentType)
                {
                    FramePolicy = framePage.FramePolicy,
                });
                break;
            case ContextMenuRequested menu:
                // The host's context menu (#1296) at the point in the top-level page: moved by each iframe's place on the way
                // out; the top-level page's URL, and no node, since the inspector shows the top-level renderer's document.
                var (x, y) = (menu.X, menu.Y);
                var outer = framePage;
                while (outer.Owner is { } around && around.Frames.TryGetValue(outer.OwnerFrame, out var place))
                {
                    x += place.Place.X * around.Create.DeviceScale;
                    y += place.Place.Y * around.Create.DeviceScale;
                    outer = around;
                }

                _toHost.Writer.TryWrite(menu with
                {
                    Page = outer.Create.Page, X = x, Y = y, PageUrl = outer.Url ?? menu.PageUrl, NodeId = null,
                });
                break;
            case WebAuthnRequested request when !SameSite(framePage.FrameUrl, request.Origin) || !RpIdOf(request.Origin, request.RpId):
                // A renderer names an origin of another site than the one the manager sent its frame to, or an RP ID that is
                // not its origin's: refused, so a compromised renderer cannot sign in to another site (#1426).
                Send(framePage, new WebAuthnAnswered(framePage.Create.Page, request.RequestId, "NotAllowedError",
                    "The request does not belong to the frame's site."));
                break;
            case WebAuthnRequested { Conditional: true }:
                // A conditional get of a frame (#1427) waits: the host offers passkeys only in the top-level page's fields.
                break;
            case WebAuthnRequested request:
                // WebAuthn in a cross-site frame the Permissions Policy allows it to (#1426): the frame's renderer has checked
                // the policy, the user activation and the RP ID and built the client data with the topOrigin; the host gets the
                // request as the top-level page's, under an id of its own, and its answer comes back to the frame.
                var asker = TopOf(framePage);
                var forwarded = -++_nextFrameWebAuthn;
                _frameWebAuthn[forwarded] = (asker, framePage, request.RequestId);
                _toHost.Writer.TryWrite(request with { Page = asker.Create.Page, RequestId = forwarded });
                break;
            case MediaCaptureStateChanged capture:
                // A frame's camera or microphone (#1506): the host hears the top-level page's state, its frames' included.
                framePage.Capture = capture;
                CaptureChanged(TopOf(framePage));
                break;
            case DisplayCaptureRequested display:
                // getDisplayMedia in a frame of its own process (#1515) is not offered: no source, NotAllowedError.
                Send(framePage, new DisplayCaptureAnswered(framePage.Create.Page, display.RequestId, null));
                break;
            case PermissionRequested request when !SameSite(framePage.FrameUrl, request.Origin):
                // A renderer names an origin of another site than the one the manager sent its frame to: refused, so a
                // compromised renderer cannot use another site's stored permissions (#1504).
                Send(framePage, new PermissionAnswered(framePage.Create.Page, request.RequestId, Allowed: false,
                    [.. request.Kinds.Select(_ => PermissionState.Denied)]));
                break;
            case PermissionRequested request:
                // A frame's permission request or query (#1504): its renderer has checked the secure context and the
                // Permissions Policy the iframe's allow attribute delegates; the host gets it as the top-level page's with the
                // frame's origin, under an id of its own, and its answer comes back to the frame.
                var permissionTop = TopOf(framePage);
                var forwardedPermission = -++_nextFramePermission;
                _framePermissions[forwardedPermission] = (permissionTop, framePage, request.RequestId);
                _toHost.Writer.TryWrite(request with { Page = permissionTop.Create.Page, RequestId = forwardedPermission });
                break;
            case WebAuthnCancelled cancelled:
                foreach (var (forwardedId, pending) in _frameWebAuthn.Where(f => f.Value.Frame == framePage && f.Value.RequestId == cancelled.RequestId).ToList())
                {
                    _frameWebAuthn.Remove(forwardedId);
                    _toHost.Writer.TryWrite(new WebAuthnCancelled(pending.Top.Create.Page, forwardedId));
                }

                break;
            case LoginFormsFound or LoginFieldFocused or LoginSubmitted
                when !SameSite(framePage.FrameUrl, message switch
                {
                    LoginFormsFound f => f.FrameOrigin,
                    LoginFieldFocused f => f.FrameOrigin,
                    _ => ((LoginSubmitted)message).FrameOrigin,
                }):
                // A renderer names an origin of another site than the one the manager sent its frame to: dropped, so a
                // compromised renderer cannot have the host fill another site's login into it (#1392).
                break;
            case LoginFormsFound or LoginFieldFocused or LoginSubmitted:
                // The password manager hooks (#1392) reach the host as the top-level page's: the frame's names get the frame
                // page's prefix (FillLogin comes back by it), its boxes move by each iframe's place on the way out.
                var (dx, dy) = (0f, 0f);
                var topPage = framePage;
                while (topPage.Owner is { } around && around.Frames.TryGetValue(topPage.OwnerFrame, out var place))
                {
                    dx += place.Place.X * around.Create.DeviceScale;
                    dy += place.Place.Y * around.Create.DeviceScale;
                    topPage = around;
                }

                var prefix = "p" + framePage.Create.Page.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/";
                LoginField Move(LoginField field) => field with
                {
                    FieldId = prefix + field.FieldId,
                    Bounds = field.Bounds with { X = field.Bounds.X + dx, Y = field.Bounds.Y + dy },
                };
                _toHost.Writer.TryWrite(message switch
                {
                    LoginFormsFound found => found with
                    {
                        Page = topPage.Create.Page, FrameId = prefix + found.FrameId,
                        Forms = [.. found.Forms.Select(f => f with
                        {
                            FormId = prefix + f.FormId, Username = f.Username is { } user ? Move(user) : null,
                            Passwords = [.. f.Passwords.Select(Move)],
                        })],
                    },
                    LoginFieldFocused focused => focused with { Page = topPage.Create.Page, FormId = prefix + focused.FormId, Field = Move(focused.Field) },
                    _ => message with { Page = topPage.Create.Page },
                });
                break;
            case InlineResourceRequested inline:
                // The host's cid: parts belong to the documents of its own pages (#1458): a cross-site frame's have none.
                Send(framePage, new InlineResourceAnswered(framePage.Create.Page, inline.RequestId, null, null));
                break;
            case UnsafeUrlBackRequested:
                // "Back to safety" on a warning page in a cross-site frame (#1487): in process the frame shows about:blank and
                // the page stays; the frame's renderer, whose document is its top-level one, would have the host leave the tab.
                framePage.Url = "about:blank";
                Send(framePage, new Navigate(framePage.Create.Page, default, "about:blank") { FramePolicy = framePage.FramePolicy });
                break;
            case FullscreenRequested request:
                // A frame page's fullscreen (#1507) is the top-level page's window's: the host's answer and its exit go back
                // to the frame's own renderer. Only the frame page that has the fullscreen can leave it for the window.
                var topOfFrame = TopOf(framePage);
                if (request.Fullscreen)
                {
                    _fullscreenFrames[topOfFrame] = framePage;
                }
                else if (_fullscreenFrames.GetValueOrDefault(topOfFrame) == framePage)
                {
                    _fullscreenFrames.Remove(topOfFrame);
                }
                else
                {
                    break;
                }

                _toHost.Writer.TryWrite(request with { Page = topOfFrame.Create.Page });
                break;
            case ConsoleMessage or CursorChanged or UnsafeUrlContinueRequested:
                // "Continue anyway" on the warning page of the host's URL check in a cross-site frame (#1487) asks the host as
                // the top-level page's would in process.
                var top = framePage;
                while (top.Owner is { } around)
                {
                    top = around;
                }

                _toHost.Writer.TryWrite(message with { Page = top.Create.Page });
                break;
        }
    }

    // Called under _lock: the camera, microphone and screen state of the top-level page and its frames (#1506, #1515) as one, to the host
    // when it changed: on while a track runs in any of them, the origin of the newest; off after the last.
    private void CaptureChanged(PageState top)
    {
        var state = Merged(top.Create.Page, new[] { top }.Concat(FramePagesOf(top)).Select(p => p.Capture));
        if (state == top.CaptureShown || (top.CaptureShown is null && !(state.Camera || state.Microphone || state.Screen)))
        {
            return;
        }

        top.CaptureShown = state;
        _toHost.Writer.TryWrite(state);
    }

    /// <summary>
    /// The capture state of page <paramref name="page"/> as one, from the states of the page and its cross-site frames'
    /// renderers: a kind runs where it runs in one of them, also the screen's system sound (#1516); the origin is that of the
    /// newest running one.
    /// </summary>
    internal static MediaCaptureStateChanged Merged(PageId page, IEnumerable<MediaCaptureStateChanged?> states)
    {
        var running = states.OfType<MediaCaptureStateChanged>().Where(c => c.Camera || c.Microphone || c.Screen).ToList();
        return new MediaCaptureStateChanged(page, running.Count > 0 ? running[^1].Origin : string.Empty, running.Any(c => c.Camera),
            running.Any(c => c.Microphone), running.Any(c => c.Screen), running.Any(c => c.ScreenAudio));
    }

    // Called under _lock: the top-level page around a frame page.
    private static PageState TopOf(PageState page)
    {
        while (page.Owner is { } around)
        {
            page = around;
        }

        return page;
    }

    // True if the RP ID is the origin's host or a domain suffix of it that is neither a public suffix nor an IP address, the
    // engine's own rule (ScriptRunner.RpId), checked again here so a compromised renderer cannot name another site's RP ID.
    internal static bool RpIdOf(string origin, string rpId)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || rpId.Length == 0)
        {
            return false;
        }

        var host = uri.Host.ToLowerInvariant();
        rpId = rpId.ToLowerInvariant();
        return rpId == host || (host.EndsWith("." + rpId, StringComparison.Ordinal) && !Net.PublicSuffixes.IsPublicSuffix(rpId)
            && !Net.PublicSuffixes.IsIpAddress(rpId));
    }

    // Called under _lock: the frame page is gone; the host stops the WebAuthn operations it still runs for it (#1426).
    private void CancelFrameWebAuthn(PageState framePage)
    {
        // The frame's waiting permission requests (#1504): the host's answer, should it come, finds no frame any more.
        foreach (var forwardedId in _framePermissions.Where(f => f.Value.Frame == framePage).Select(f => f.Key).ToList())
        {
            _framePermissions.Remove(forwardedId);
        }

        foreach (var (forwardedId, pending) in _frameWebAuthn.Where(f => f.Value.Frame == framePage).ToList())
        {
            _frameWebAuthn.Remove(forwardedId);
            _toHost.Writer.TryWrite(new WebAuthnCancelled(pending.Top.Create.Page, forwardedId));
        }
    }

    // True if the origin's host is of the same site (registrable domain, or the whole host without one) as the URL's.
    internal static bool SameSite(string? url, string origin)
    {
        static string? SiteOf(string? text) =>
            Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Host.Length > 0
                ? (Net.PublicSuffixes.RegistrableDomain(uri.Host.ToLowerInvariant().TrimEnd('.')) ?? uri.Host.ToLowerInvariant().TrimEnd('.'))
                : null;

        return SiteOf(url) is { } site && site == SiteOf(origin);
    }

    // Called under _lock: the frame page a login form name of FramePageMessage points to ("p<page>/<name>"), searched through
    // the page's remote frames, with the name in its own renderer; null for a name of the page's own renderer.
    private static (PageState Page, string FormId)? FrameLoginTarget(PageState page, string formId)
    {
        var slash = formId.IndexOf('/', StringComparison.Ordinal);
        if (!formId.StartsWith('p') || slash < 0
            || !int.TryParse(formId.AsSpan(1, slash - 1), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }

        foreach (var frame in page.Frames.Values)
        {
            if (frame.Child.Create.Page.Value == id)
            {
                return (frame.Child, formId[(slash + 1)..]);
            }

            if (FrameLoginTarget(frame.Child, formId) is { } inner)
            {
                return inner;
            }
        }

        return null;
    }

    // Called under _lock: the page's last pixels with the last pixels of its remote frames on top, each at its iframe's
    // content box and only inside the visible part of it. The composite goes to the host, or into the page around a frame page.
    private void Compose(PageState page)
    {
        if (page.Base is not { } basePixels || page.BaseFrame is not { } baseFrame)
        {
            return;
        }

        if (page.Owner is null && page.CompositeOut)
        {
            // The host has not acknowledged the last composite yet: the next one goes out with its FrameAck, with the newest
            // pixels, so a frame that animates fast does not flood the host.
            page.CompositeDue = true;
            return;
        }

        var pixels = (byte[])basePixels.Clone();
        var stride = baseFrame.Buffer.Stride;
        var scale = baseFrame.DeviceScale;
        foreach (var frame in page.Frames.Values)
        {
            if (frame.Pixels is not { } source || frame.PixelFrame is not { } sourceFrame)
            {
                continue;
            }

            var place = frame.Place;
            var boxX = (int)MathF.Round(place.X * scale);
            var boxY = (int)MathF.Round(place.Y * scale);
            var left = Math.Max(Math.Max((int)MathF.Round(place.ClipX * scale), boxX), 0);
            var top = Math.Max(Math.Max((int)MathF.Round(place.ClipY * scale), boxY), 0);
            var right = Math.Min(Math.Min((int)MathF.Round((place.ClipX + place.ClipWidth) * scale), boxX + sourceFrame.Width), baseFrame.Width);
            var bottom = Math.Min(Math.Min((int)MathF.Round((place.ClipY + place.ClipHeight) * scale), boxY + sourceFrame.Height), baseFrame.Height);
            for (var y = top; y < bottom && left < right; y++)
            {
                source.AsSpan(((y - boxY) * sourceFrame.Buffer.Stride) + ((left - boxX) * 4), (right - left) * 4)
                    .CopyTo(pixels.AsSpan((y * stride) + (left * 4)));
            }
        }

        if (page.Owner is { } owner)
        {
            if (owner.Frames.TryGetValue(page.OwnerFrame, out var frame) && frame.Child == page)
            {
                frame.Pixels = pixels;
                frame.PixelFrame = baseFrame;
                Compose(owner);
            }

            return;
        }

        page.CompositeOut = true;
        var index = _nextBuffer++ & int.MaxValue;
        var id = ++page.HostFrameId;
        var handle = new FrameBufferHandle(index, stride, pixels.Length);
        _buffers[index] = new Buffer(page.Create.Page, id, null, handle, pixels);
        _toHost.Writer.TryWrite(baseFrame with { FrameId = id, Buffer = handle });
    }

    // Called under _lock: a message to the page's current renderer, unless the page crashed.
    private static void Send(PageState page, HostMessage message)
    {
        if (!page.Crashed)
        {
            page.Current.Outgoing.Writer.TryWrite(message);
        }
    }

    // Called under _lock: ends the frame pages of the page's remote frames (and theirs).
    private void EndFrames(PageState page)
    {
        foreach (var frame in page.Frames.Values)
        {
            EndPage(frame.Child);
        }

        page.Frames.Clear();
    }

    // Called under _lock: a frame page goes away with its process.
    private void EndPage(PageState framePage)
    {
        CancelFrameWebAuthn(framePage);
        // A frame page in fullscreen goes away (#1507): the window leaves fullscreen as when the frame left it.
        foreach (var top in _fullscreenFrames.Where(entry => entry.Value == framePage).Select(entry => entry.Key).ToList())
        {
            _fullscreenFrames.Remove(top);
            _toHost.Writer.TryWrite(new FullscreenRequested(top.Create.Page, false));
        }

        MetricsGone(framePage);
        EndFrames(framePage);
        if (framePage.Capture is not null)
        {
            // Its tracks went with it (#1506).
            framePage.Capture = null;
            CaptureChanged(TopOf(framePage));
        }

        _pages.Remove(framePage.Create.Page);
        DropBuffers(framePage.Current);
        framePage.Current.End();
    }

    // Called under _lock.
    private void DropBuffers(Renderer renderer)
    {
        foreach (var (index, _) in _buffers.Where(b => b.Value.Renderer == renderer).ToList())
        {
            _buffers.Remove(index);
        }
    }

    private sealed class PageState(CreatePage create)
    {
        /// <summary>The page's CreatePage with its current viewport and proxy.</summary>
        public CreatePage Create { get; set; } = create;

        /// <summary>The last URL navigated to (committed URL after redirects).</summary>
        public string? Url { get; set; }

        /// <summary>The host's HTML the page shows (#1458), loaded again after a crash; null for a URL's document.</summary>
        public LoadHtml? Html { get; set; }

        /// <summary>The URL and HTML before the host's last Navigate, back in place when that navigation was a download (#1458).</summary>
        public (string? Url, LoadHtml? Html) Shown { get; set; }

        /// <summary>
        /// For a frame page: the URL the manager itself last sent it to (not what its renderer says), whose site the login
        /// messages of its renderer must name (#1392).
        /// </summary>
        public string? FrameUrl { get; set; }

        /// <summary>The Permissions Policy a remote frame's page inherits from its iframe (#1425); null for a top-level page.</summary>
        public string? FramePolicy { get; set; }

        public Renderer Current { get; set; } = null!;

        public bool Crashed { get; set; }

        public string? CrashMessage { get; set; }

        /// <summary>The host's inspector is on (<see cref="SetInspectorEnabled"/>), and in inspect mode (<see cref="SetInspectMode"/>).</summary>
        public bool InspectorEnabled { get; set; }

        public bool InspectMode { get; set; }

        /// <summary>The host asked for the network events (<see cref="SetNetworkEnabled"/>).</summary>
        public bool NetworkEnabled { get; set; }

        /// <summary>The host intercepts the page's requests (<see cref="SetRequestInterception"/>).</summary>
        public bool Interception { get; set; }

        /// <summary>The page's extra request headers (<see cref="SetExtraRequestHeaders"/>), null if none were set.</summary>
        public SetExtraRequestHeaders? ExtraHeaders { get; set; }

        /// <summary>The page's requests bypass the HTTP cache (<see cref="SetCacheDisabled"/>).</summary>
        public bool CacheDisabled { get; set; }

        /// <summary>The host's scripts for every new document (<see cref="SetInitScripts"/>).</summary>
        public SetInitScripts? InitScripts { get; set; }

        /// <summary>The host's mask list for the page (<see cref="SetUserAgentMasks"/>, #1274).</summary>
        public SetUserAgentMasks? Masks { get; set; }

        /// <summary>The host released the page's remote content (<see cref="AllowRemoteContent"/>, #1457) since its last navigation.</summary>
        public bool RemoteContentAllowed { get; set; }

        /// <summary>The page is masked for all its requests: the host's test page, or a frame page of a masked page.</summary>
        public bool MaskTest { get; set; }

        /// <summary>The page's renderer reported its mask active (<see cref="UserAgentMaskActive"/>) and not ended since.</summary>
        public bool MaskActive { get; set; }

        /// <summary>The page around a frame page (whose remote frame it shows); null for a page of the host.</summary>
        public PageState? Owner { get; init; }

        /// <summary>The remote frame id of a frame page in its owner.</summary>
        public int OwnerFrame { get; init; }

        /// <summary>The page's remote frames by id.</summary>
        public Dictionary<int, FrameState> Frames { get; } = [];

        /// <summary>The page's frames are composited by the manager (it has or had remote frames, or is a frame page).</summary>
        public bool Composited { get; set; }

        /// <summary>The last pixels of the page's renderer and the frame they came with; null before the first and after a crash.</summary>
        public byte[]? Base { get; set; }

        public FrameReady? BaseFrame { get; set; }

        /// <summary>A composite went to the host and waits for its FrameAck; another one is due once it arrives.</summary>
        public bool CompositeOut { get; set; }

        public bool CompositeDue { get; set; }

        /// <summary>The id of the last frame the host got for the page.</summary>
        public long HostFrameId { get; set; }

        /// <summary>The camera and microphone state the page's own renderer reported last (#1506); null before.</summary>
        public MediaCaptureStateChanged? Capture { get; set; }

        /// <summary>For a top-level page: the state with its frames' the host got last (#1506); null before.</summary>
        public MediaCaptureStateChanged? CaptureShown { get; set; }
    }

    // Called under _lock: the running frame pages of the page, down the tree.
    private static List<PageState> FramePagesOf(PageState page)
    {
        var found = new List<PageState>();
        foreach (var frame in page.Frames.Values.Where(f => !f.Child.Crashed))
        {
            found.Add(frame.Child);
            found.AddRange(FramePagesOf(frame.Child));
        }

        return found;
    }

    // Called under _lock: a page whose figures were asked for is gone. Without the top-level page there is no answer (the
    // host hears of its crash); a frame page's figures are left out.
    private void MetricsGone(PageState page)
    {
        foreach (var (id, gathering) in _metrics.Where(m => m.Value.Waiting.Contains(page)).ToList())
        {
            gathering.Waiting.Remove(page);
            if (gathering.Top == page)
            {
                _metrics.Remove(id);
                continue;
            }

            MetricsGathered(id, gathering);
        }
    }

    // Called under _lock: once every renderer answered, the host gets the top-level page's figures with its frames' work
    // added: style, layout, paint, raster, script and task time of the counters and the latest frame, the content, the restyled
    // elements and the full style recalculations per reason (#1613). The frames delivered, the long tasks (latest and longest)
    // and the process memory stay the top-level renderer's.
    private void MetricsGathered(long id, MetricsGathering gathering)
    {
        if (gathering.Waiting.Count > 0)
        {
            return;
        }

        _metrics.Remove(id);
        if (gathering.Parts.Find(p => p.Page == gathering.Top.Create.Page) is not { } top)
        {
            return;
        }

        var (counters, last, content) = (top.Counters, top.LastFrame, top.Content);
        var restyled = top.RestyledElements;
        var fullRecalcs = top.FullStyleRecalcs.ToDictionary(r => r.Reason, r => r.Count);
        foreach (var part in gathering.Parts.Where(p => p != top))
        {
            restyled += part.RestyledElements;
            foreach (var recalc in part.FullStyleRecalcs)
            {
                fullRecalcs[recalc.Reason] = fullRecalcs.GetValueOrDefault(recalc.Reason) + recalc.Count;
            }

            counters = counters with
            {
                StyleRecalcs = counters.StyleRecalcs + part.Counters.StyleRecalcs,
                StyleMs = counters.StyleMs + part.Counters.StyleMs,
                Layouts = counters.Layouts + part.Counters.Layouts,
                LayoutMs = counters.LayoutMs + part.Counters.LayoutMs,
                PaintMs = counters.PaintMs + part.Counters.PaintMs,
                RasterMs = counters.RasterMs + part.Counters.RasterMs,
                ScriptMs = counters.ScriptMs + part.Counters.ScriptMs,
                TaskMs = counters.TaskMs + part.Counters.TaskMs,
            };
            last = new FramePhaseTimings(last.StyleMs + part.LastFrame.StyleMs, last.LayoutMs + part.LastFrame.LayoutMs,
                last.PaintMs + part.LastFrame.PaintMs, last.RasterMs + part.LastFrame.RasterMs);
            content = new PageContentCounts(content.Documents + part.Content.Documents, content.DomNodes + part.Content.DomNodes,
                content.EventListeners + part.Content.EventListeners, content.Workers + part.Content.Workers,
                content.DecodedImages + part.Content.DecodedImages, content.DecodedImageBytes + part.Content.DecodedImageBytes,
                content.Canvases + part.Content.Canvases, content.CanvasBytes + part.Content.CanvasBytes);
        }

        _toHost.Writer.TryWrite(top with
        {
            RequestId = gathering.RequestId,
            Counters = counters,
            LastFrame = last,
            Content = content,
            RestyledElements = restyled,
            FullStyleRecalcs = [.. fullRecalcs.OrderBy(r => r.Key).Select(r => new FullStyleRecalcCount(r.Key, r.Value))],
        });
    }

    private sealed class MetricsGathering(PageState top, long requestId, List<PageState> waiting)
    {
        public PageState Top { get; } = top;

        /// <summary>The host's id of the request.</summary>
        public long RequestId { get; } = requestId;

        /// <summary>The pages whose renderers have not answered yet.</summary>
        public List<PageState> Waiting { get; } = waiting;

        public List<PerformanceMetricsReported> Parts { get; } = [];
    }

    /// <summary>A remote frame of a page: its frame page, its place, and the frame page's last composite.</summary>
    private sealed class FrameState(PageState child, RemoteFrameChanged place)
    {
        public PageState Child { get; } = child;

        public RemoteFrameChanged Place { get; set; } = place;

        public byte[]? Pixels { get; set; }

        public FrameReady? PixelFrame { get; set; }
    }

    /// <summary>A frame handed to the host: in a renderer's shared memory (Renderer, Handle) or composited here (Pixels).</summary>
    private sealed record Buffer(PageId Page, long FrameId, Renderer? Renderer, FrameBufferHandle Handle, byte[]? Pixels)
    {
        /// <summary>A frame of the page's Picture-in-Picture stream (#1508), acknowledged with its own message.</summary>
        public bool PictureInPicture { get; init; }
    }

    /// <summary>One renderer process of a page: its queue of host messages and, once it connected, its connection.</summary>
    private sealed class Renderer(PageId page)
    {
        public PageId Page { get; } = page;

        public Channel<HostMessage> Outgoing { get; } = Channel.CreateUnbounded<HostMessage>(new UnboundedChannelOptions { SingleReader = true });

        private readonly CancellationTokenSource _stop = new();

        public IpcEngineConnection? Connection { get; set; }

        /// <summary>Cancelled by <see cref="End"/>.</summary>
        public CancellationToken Stopping => _stop.Token;

        /// <summary>No more messages for this process; a write that waits for it stops.</summary>
        public void End()
        {
            Outgoing.Writer.TryComplete();
            _stop.Cancel();
        }
    }
}
