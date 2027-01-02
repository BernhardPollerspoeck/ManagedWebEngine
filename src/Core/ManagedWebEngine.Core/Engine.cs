using System.Diagnostics;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Security;

namespace ManagedWebEngine.Core;

/// <summary>
/// The engine side of the host messages: owns the engine thread and the pages, dispatches the host messages to them and
/// runs the rendering update after every task (design sections 4.8 and 5). Typed and pasted text goes to the page's focused text field.
/// </summary>
internal sealed class Engine : IAsyncDisposable
{
    private readonly InProcessConnection _connection;
    private readonly EngineThread _thread;
    private readonly Dictionary<PageId, Page> _pages = [];
    private readonly ServiceWorkers? _serviceWorkers;
    private readonly WebStorage _storage;
    private readonly BroadcastChannels _broadcasts;
    private readonly Windows _windows;

    // The known HSTS hosts, shared by every page of the engine, in memory only (#1193).
    private readonly HstsStore _hsts = new();

    // The known HTTP credentials per origin and realm, shared by every page of the engine, in memory only (#1299): the host's
    // store (out of process the network process's, shared by all renderers), or the engine's own.
    private readonly IHttpCredentialStore _httpAuth;

    // The debugger side of every page, reached from the host's thread while a page is paused (Page.Debugger.cs).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<PageId, Page.DebugHost> _debugHosts = [];

    // The script dialogs of every page, answered from the host's thread while the engine thread waits (Page.Dialogs.cs).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<PageId, Page.ScriptDialogHost> _dialogHosts = [];

    // The network logs of every page, reached from the host's thread with the answers to paused requests (NetworkLog.Resolve).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<PageId, NetworkLog> _networkLogs = [];

    public Engine(EngineServices services, InProcessConnection connection)
    {
        Services = services;
        _connection = connection;
        _storage = new WebStorage(services.Storage, services.StorageRelay);
        _broadcasts = new BroadcastChannels(services.BroadcastRelay);
        _httpAuth = services.HttpCredentials ?? new MemoryHttpCredentialStore();
        _windows = new Windows(!services.PopupsWithoutOpener);
        _serviceWorkers = services.Script is null ? null : new ServiceWorkers(services);
        _thread = new EngineThread("ManagedWebEngine engine thread", afterTask: RenderPages, onError: ReportFault);
        if (services.StorageRelay is { } storageRelay)
        {
            // Another renderer's change of the shared localStorage (#1565): its storage events, on the engine thread.
            storageRelay.Received += (origin, key, oldValue, newValue, url) =>
                _thread.Post(() => _storage.ChangedElsewhere(origin, key, oldValue, newValue, url));
        }
    }

    public EngineServices Services { get; }

    /// <summary>
    /// Queues a host message as a task of the engine thread; while the page is paused in the debugger, the debugger messages go
    /// to its paused loop instead (<see cref="Page.DebugHost.TryDeliver"/>).
    /// </summary>
    public void Enqueue(HostMessage message)
    {
        if (_debugHosts.TryGetValue(message.Page, out var debugHost) && debugHost.TryDeliver(message))
        {
            return;
        }

        if (_dialogHosts.TryGetValue(message.Page, out var dialogHost) && dialogHost.TryDeliver(message))
        {
            return;
        }

        // The answer to a paused request goes straight to its page's network log: the engine thread may wait on the load.
        if (message is ResolvePausedRequest answer)
        {
            if (_networkLogs.TryGetValue(answer.Page, out var log))
            {
                log.Resolve(answer);
            }

            return;
        }

        // The arrival of the message, the start of an input's latency (#1460): before the engine thread's queue.
        var received = Stopwatch.GetTimestamp();
        _thread.Post(() => Handle(message, received));
    }

    public ValueTask DisposeAsync()
    {
        foreach (var debugHost in _debugHosts.Values)
        {
            debugHost.Abort();
        }

        foreach (var dialogHost in _dialogHosts.Values)
        {
            dialogHost.Abort();
        }

        _thread.Post(() =>
        {
            foreach (var page in _pages.Values)
            {
                page.Dispose();
            }

            _pages.Clear();
            _serviceWorkers?.Dispose();
        });
        _thread.Dispose();
        _thread.Join(TimeSpan.FromSeconds(5));
        return ValueTask.CompletedTask;
    }

    private void Handle(HostMessage message, long received)
    {
        if (_pages.TryGetValue(message.Page, out var target))
        {
            target.Performance.Touch();
            switch (message)
            {
                case KeyInput { Sequence: > 0 } key:
                    target.Performance.Input(InputKind.Key, key.Sequence, received);
                    break;
                case TextInput { Sequence: > 0 } text:
                    target.Performance.Input(InputKind.Key, text.Sequence, received);
                    break;
                case WheelInput { Sequence: > 0 } wheel:
                    target.Performance.Input(InputKind.Wheel, wheel.Sequence, received);
                    break;
                case PointerInput { Sequence: > 0 } pointer:
                    target.Performance.Input(InputKind.Pointer, pointer.Sequence, received);
                    break;
            }
        }

        switch (message)
        {
            case CreatePage create:
                var created = _pages[create.Page] = new Page(create.Page, create.Width, create.Height, create.DeviceScale, create.Proxy,
                    Services, _connection, _hsts, _storage, _broadcasts, _serviceWorkers, _httpAuth);
                _debugHosts[create.Page] = created.Debugging;
                created.Windows = _windows;
                created.ContentPolicy = create.Content;
                // A frame page out of process (#1431): its requests are cached in the partition of the page that embeds it.
                // Its WebAuthn client data names the top-level origin (#1426).
                var embedder = create.TopLevelUrl is { } topLevelUrl && Url.TryParse(topLevelUrl, null, out var parsed) ? parsed : null;
                created.EmbedderTopLevelSite = embedder is not null ? PublicSuffixes.Site(embedder) : null;
                created.EmbedderTopOrigin = embedder?.Origin.Serialize();
                created.Window = _windows.Attach(created, create.Opener, create.OpenerRequest);
                _dialogHosts[create.Page] = created.ScriptDialogs;
                _networkLogs[create.Page] = created.Network;
                _connection.Publish(new PageCreated(create.Page));
                break;

            case ClosePage close when _pages.Remove(close.Page, out var closed):
                _debugHosts.TryRemove(close.Page, out _);
                _windows.Detach(closed.Window);
                _dialogHosts.TryRemove(close.Page, out _);
                _networkLogs.TryRemove(close.Page, out _);
                closed.Network.Intercepting = false;
                closed.Dispose();
                break;

            case DeclineNewWindow decline:
                _windows.Decline(decline.Page, decline.RequestId);
                break;

            case Resize resize when _pages.TryGetValue(resize.Page, out var page):
                page.Resize(resize.Width, resize.Height, resize.DeviceScale);
                break;

            case SetProxy proxy when _pages.TryGetValue(proxy.Page, out var page):
                page.SetProxy(proxy.Proxy);
                break;

            // The engine's cache, not the page's (#1431): in a renderer it is the network process's.
            case ClearHttpCache clear:
                if (clear.Url is null)
                {
                    Services.HttpCache?.Clear();
                }
                else if (Url.TryParse(clear.Url, null, out var siteUrl) && siteUrl is not null)
                {
                    Services.HttpCache?.Clear(PublicSuffixes.Site(siteUrl));
                }

                break;

            case Navigate navigate when _pages.TryGetValue(navigate.Page, out var page):
                if (navigate.FramePolicy is { } framePolicy)
                {
                    page.SetFramePolicy(framePolicy);
                }

                page.Navigate(navigate.Navigation, navigate.Url,
                    navigate.Method is { } method && !method.Equals("GET", StringComparison.OrdinalIgnoreCase)
                        ? new DocumentRequest(method, navigate.Body ?? [], navigate.ContentType)
                        : null);
                break;

            case LoadHtml load when _pages.TryGetValue(load.Page, out var page):
                page.LoadHtml(load.Navigation, load.Html, load.BaseUrl);
                break;

            case InlineResourceAnswered answer when _pages.TryGetValue(answer.Page, out var page):
                page.AnswerInlineResource(answer);
                break;

            case Reload reload when _pages.TryGetValue(reload.Page, out var page):
                page.Reload(reload.Navigation);
                break;

            case RequestClose request when _pages.TryGetValue(request.Page, out var page):
                _connection.Publish(page.MayLeave() ? new CloseAllowed(request.Page) : new CloseCancelled(request.Page));
                break;

            case AuthenticationAnswered answer when _pages.TryGetValue(answer.Page, out var page):
                page.AnswerAuthentication(answer);
                break;

            case WebAuthnAnswered answer when _pages.TryGetValue(answer.Page, out var page):
                page.AnswerWebAuthn(answer);
                break;

            case ClipboardReadAnswered answer when _pages.TryGetValue(answer.Page, out var page):
                page.AnswerClipboardRead(answer);
                break;

            case PermissionAnswered answer when _pages.TryGetValue(answer.Page, out var page):
                page.AnswerPermission(answer);
                break;

            case StopMediaCapture stop when _pages.TryGetValue(stop.Page, out var page):
                page.StopMediaCapture(stop.ScreenOnly);
                break;

            case DisplayCaptureAnswered answer when _pages.TryGetValue(answer.Page, out var page):
                page.AnswerDisplayCapture(answer);
                break;

            case FullscreenAnswered answer when _pages.TryGetValue(answer.Page, out var page):
                page.AnswerFullscreen(answer);
                break;

            case ExitFullscreen exit when _pages.TryGetValue(exit.Page, out var page):
                page.HostExitedFullscreen();
                break;

            case JavaScriptDialogClosed:
                // An answer to a dialog that is no longer open.
                break;

            case Stop stop when _pages.TryGetValue(stop.Page, out var page):
                page.Stop();
                break;

            case PopState popState when _pages.TryGetValue(popState.Page, out var page):
                page.PopState(popState.Url, popState.State);
                break;

            case ContinueToUnsafeUrl proceed when _pages.TryGetValue(proceed.Page, out var page):
                page.ContinueToUnsafeUrl(proceed.Url);
                break;

            case ContinueWithCertificateError proceed when _pages.TryGetValue(proceed.Page, out var page):
                // Out of process the exception travels to the network process first; the page goes on on this thread.
                _ = page.ContinueWithCertificateErrorAsync(proceed.Url, proceed.Host, proceed.Sha256Fingerprint);
                break;

            case SetUserAgentMasks masks:
                // The list is engine-wide (the host keeps it): service workers follow it by the site of their scope.
                _serviceWorkers?.SetUserAgentMasks(masks.Sites.Select(site => site.Site));
                if (_pages.TryGetValue(masks.Page, out var masked))
                {
                    masked.SetUserAgentMasks(masks.Sites.Select(site => site.Site));
                }

                break;

            case SetContentPolicy policy when _pages.TryGetValue(policy.Page, out var page):
                page.ContentPolicy = policy.Policy;
                break;

            case AllowRemoteContent allow when _pages.TryGetValue(allow.Page, out var page):
                page.AllowRemoteContent();
                break;

            case SetUserAgentMaskTest test when _pages.TryGetValue(test.Page, out var page):
                page.SetUserAgentMaskTest(test.Enabled);
                break;

            case ShowUserAgentMaskWarning warning when _pages.TryGetValue(warning.Page, out var page):
                page.ShowUserAgentMaskWarning();
                break;

            case SetHistoryLength history when _pages.TryGetValue(history.Page, out var page):
                page.SetHistoryLength(history.Length);
                break;

            case ScrollTo scroll when _pages.TryGetValue(scroll.Page, out var page):
                page.ScrollTo(new Primitives.Point(scroll.X, scroll.Y));
                break;

            case WheelInput wheel when _pages.TryGetValue(wheel.Page, out var page):
                page.Wheel(wheel);
                page.RunMicrotasks();
                break;

            case KeyInput key when _pages.TryGetValue(key.Page, out var page):
                page.Key(key);
                page.RunMicrotasks();
                break;

            case TextInput text when _pages.TryGetValue(text.Page, out var page):
                page.TextInput(text.Text);
                page.RunMicrotasks();
                break;

            case ExternalDrag drag when _pages.TryGetValue(drag.Page, out var page):
                page.ExternalDrag(drag);
                page.RunMicrotasks();
                break;

            case PasteText paste when _pages.TryGetValue(paste.Page, out var page):
                page.Paste(paste.Text, paste.Html, paste.Files ?? []);
                page.RunMicrotasks();
                break;

            case CompositionUpdate update when _pages.TryGetValue(update.Page, out var page):
                page.CompositionUpdate(update);
                page.RunMicrotasks();
                break;

            case CompositionCommit commit when _pages.TryGetValue(commit.Page, out var page):
                page.CompositionCommit(commit.Text);
                page.RunMicrotasks();
                break;

            case CompositionCancel cancel when _pages.TryGetValue(cancel.Page, out var page):
                page.CompositionCancel();
                page.RunMicrotasks();
                break;

            case PointerInput pointer when _pages.TryGetValue(pointer.Page, out var page):
                page.Pointer(pointer);
                page.RunMicrotasks();
                break;

            case RemoteFrameStateChanged state when _pages.TryGetValue(state.Page, out var page):
                page.RemoteFrameStateChanged(state.Frame, state.State);
                break;

            case Find find when _pages.TryGetValue(find.Page, out var page):
                page.Find(find);
                break;

            case StopFind stop when _pages.TryGetValue(stop.Page, out var page):
                page.StopFind(stop);
                break;

            case GetPageText request when _pages.TryGetValue(request.Page, out var page):
                page.PublishText(request.RequestId);
                break;

            case SerializeDocument serialize when _pages.TryGetValue(serialize.Page, out var page):
                _connection.Publish(new DocumentSerialized(serialize.Page, serialize.RequestId, page.SerializeDocument()));
                break;

            case PrintToPdf print when _pages.TryGetValue(print.Page, out var page):
                page.PrintToPdf(print);
                break;

            case EndPrintPreview end when _pages.TryGetValue(end.Page, out var page):
                page.EndPrintPreview();
                break;

            case EvaluateScript evaluate when _pages.TryGetValue(evaluate.Page, out var page):
                page.Evaluate(evaluate);
                break;

            case CallScriptFunction call when _pages.TryGetValue(call.Page, out var page):
                page.CallFunction(call);
                break;

            case GetRemoteProperties request when _pages.TryGetValue(request.Page, out var page):
                page.GetRemoteProperties(request);
                break;

            case ReleaseRemoteObjects release when _pages.TryGetValue(release.Page, out var page):
                page.ReleaseRemoteObjects(release);
                break;

            case SetInitScripts scripts when _pages.TryGetValue(scripts.Page, out var page):
                page.InitScripts = [.. scripts.Scripts.Select(script => script.Source)];
                break;

            case GetAccessibilityTree request when _pages.TryGetValue(request.Page, out var page):
                page.PublishAccessibilityTree(request.RequestId);
                break;

            case PerformAccessibilityAction action when _pages.TryGetValue(action.Page, out var page):
                page.PerformAccessibilityAction(action.Node, action.Action);
                break;

            case SelectOptions select when _pages.TryGetValue(select.Page, out var page):
                page.ChooseOptions(select);
                page.RunMicrotasks();
                break;

            case FilesChosen chosen when _pages.TryGetValue(chosen.Page, out var page):
                page.FilesChosen(chosen);
                break;

            case SetNetworkEnabled network when _pages.TryGetValue(network.Page, out var page):
                page.Network.Enabled = network.Enabled;
                break;

            case SetRequestInterception interception when _pages.TryGetValue(interception.Page, out var page):
                page.Network.Intercepting = interception.Enabled;
                break;

            case SetExtraRequestHeaders headers when _pages.TryGetValue(headers.Page, out var page):
                page.Network.ExtraHeaders = headers.Headers;
                break;

            case SetCacheDisabled cache when _pages.TryGetValue(cache.Page, out var page):
                page.Network.CacheDisabled = cache.Disabled;
                break;

            case GetResponseBody request when _pages.TryGetValue(request.Page, out var page):
                _connection.Publish(page.Network.Body(request.RequestId, request.NetworkRequestId));
                break;

            case GetPerformanceMetrics request when _pages.TryGetValue(request.Page, out var page):
                _connection.Publish(page.PerformanceMetrics(request.RequestId));
                break;

            case HostMessage debug when Page.IsDebuggerMessage(debug) && _pages.TryGetValue(debug.Page, out var page):
                page.Debugging.Handle(debug);
                break;

            case SetInspectorEnabled inspector when _pages.TryGetValue(inspector.Page, out var page):
                page.SetInspectorEnabled(inspector.Enabled);
                break;

            case GetDomChildren request when _pages.TryGetValue(request.Page, out var page):
                page.PublishDomChildren(request.RequestId, request.ParentNodeId);
                break;

            case GetNodeStyles request when _pages.TryGetValue(request.Page, out var page):
                page.PublishNodeStyles(request.RequestId, request.NodeId);
                break;

            case GetBoxModel request when _pages.TryGetValue(request.Page, out var page):
                page.PublishBoxModel(request.RequestId, request.NodeId);
                break;

            case HighlightNode highlight when _pages.TryGetValue(highlight.Page, out var page):
                page.Highlight(highlight.NodeId);
                break;

            case ClearHighlight clear when _pages.TryGetValue(clear.Page, out var page):
                page.Highlight(-1);
                break;

            case SetInspectMode mode when _pages.TryGetValue(mode.Page, out var page):
                page.SetInspectMode(mode.Enabled);
                break;

            case AcceptDownload accept when _pages.TryGetValue(accept.Page, out var page):
                page.Downloads.Accept(accept.Download);
                break;

            case CancelDownload cancel when _pages.TryGetValue(cancel.Page, out var page):
                page.Downloads.Cancel(cancel.Download);
                break;

            case DownloadUrl download when _pages.TryGetValue(download.Page, out var page):
                page.DownloadUrl(download.Url);
                break;

            case InspectNode inspect when _pages.TryGetValue(inspect.Page, out var page):
                page.InspectNode(inspect.NodeId);
                break;

            case FillLogin fill when _pages.TryGetValue(fill.Page, out var page):
                page.FillLogin(fill.FormId, fill.FrameOrigin, fill.Username, fill.Password);
                break;

            case FrameAck ack when _pages.TryGetValue(ack.Page, out var page):
                page.Acknowledge(ack.FrameId);
                break;

            case FrameAck:
                break;

            case PictureInPictureFrameAck ack when _pages.TryGetValue(ack.Page, out var page):
                page.AcknowledgePictureInPicture(ack.FrameId);
                break;

            case PictureInPictureControl control when _pages.TryGetValue(control.Page, out var page):
                page.ControlPictureInPicture(control.Action);
                break;

            case PictureInPictureResized resized when _pages.TryGetValue(resized.Page, out var page):
                page.ResizePictureInPicture(resized.Width, resized.Height);
                break;

            case PictureInPictureFrameAck or PictureInPictureControl or PictureInPictureResized:
                break;

            case FramePresented presented when _pages.TryGetValue(presented.Page, out var page):
                page.Performance.Presented(presented.InputSequence, presented.HostMs);
                break;

            case FramePresented:
                break;

            case { } other when !_pages.ContainsKey(other.Page):
                _connection.Publish(new EngineFault(other.Page, $"{other.GetType().Name} for an unknown page."));
                break;
        }
    }

    /// <summary>See <see cref="Page.RenderPrintedPages"/>, run on the engine thread; for the page screenshots of the tests (#1301).</summary>
    internal Task<IReadOnlyList<(byte[] Pixels, int Width, int Height)>> RenderPrintedPagesAsync(PrintToPdf request)
    {
        var done = new TaskCompletionSource<IReadOnlyList<(byte[] Pixels, int Width, int Height)>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread.Post(() =>
        {
            try
            {
                done.SetResult(_pages[request.Page].RenderPrintedPages(request));
            }
            catch (Exception exception)
            {
                done.SetException(exception);
            }
        });
        return done.Task;
    }

    /// <summary>
    /// See <see cref="Page.RequestPermissionAsync"/> for the document of <paramref name="origin"/> in the page (its top-level
    /// document or a frame's), run on the engine thread; for the tests of #1504 until a web API asks.
    /// </summary>
    internal Task<bool> RequestPermissionAsync(PageId page, string origin, IReadOnlyList<Host.PermissionKind> kinds)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread.Post(() => _ = Run());
        return done.Task;

        async Task Run()
        {
            try
            {
                var found = _pages[page];
                var context = found.Top.Descendants().First(c => c.Document?.Origin.Serialize() == origin);
                done.SetResult(await found.RequestPermissionAsync(context, context.Document!, kinds));
            }
            catch (Exception exception)
            {
                done.SetException(exception);
            }
        }
    }

    /// <summary>See <see cref="Page.AnimatesAfterLastFrame"/>; for tests.</summary>
    internal bool AnimatesAfterLastFrame(PageId page) => _pages.TryGetValue(page, out var found) && found.AnimatesAfterLastFrame;

    /// <summary>See <see cref="Page.LayoutsSkipped"/>; for tests.</summary>
    internal int LayoutsSkipped(PageId page) => _pages.TryGetValue(page, out var found) ? found.LayoutsSkipped : 0;

    /// <summary>How many layouts the page's scripts asked for between frames (#1620), for the tests.</summary>
    internal int LayoutsForScripts(PageId page) => _pages.TryGetValue(page, out var found) ? found.LayoutsForScripts : 0;

    /// <summary>The origin of the page's top-level document, for the tests of LoadHtml (#1458).</summary>
    internal Origin? TopOrigin(PageId page) => _pages.TryGetValue(page, out var found) ? found.TopOrigin : null;

    /// <summary>
    /// The rendering update after every task, and the end of the task for each page's task timing: a page that worked in the
    /// task counts it up to here, every page its own rendering update.
    /// </summary>
    private void RenderPages(long taskStart)
    {
        var callbackEnd = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var (id, page) in _pages)
        {
            var touched = page.Performance.Touched;
            var renderStart = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                page.RenderIfNeeded();
                page.UpdatePictureInPicture();
            }
            catch (Exception exception)
            {
                if (exception is OutOfMemoryException outOfMemory)
                {
                    Services.OutOfMemory?.Invoke(outOfMemory);
                }

                _connection.Publish(new EngineFault(id, $"The rendering update failed: {exception.Message}"));
            }

            // What the task blocked in mail mode (#1457), one message per task.
            page.PublishBlockedContent();

            page.Performance.EndTask(taskStart, callbackEnd, System.Diagnostics.Stopwatch.GetTimestamp() - renderStart, touched);
        }
    }

    private void ReportFault(Exception exception)
    {
        if (exception is OutOfMemoryException outOfMemory)
        {
            Services.OutOfMemory?.Invoke(outOfMemory);
        }

        _connection.Publish(new EngineFault(new PageId(0), exception.Message));
    }
}
