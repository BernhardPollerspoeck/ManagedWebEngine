using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using ManagedWebEngine.Core;
using ManagedWebEngine.Host.Demo;
using ManagedWebEngine.Host.Headless;

namespace ManagedWebEngine.Host.Web;

/// <summary>
/// One browser tab of the test browser: its WebSocket and its engine page. Commands of the client (JSON text messages) become
/// host messages; the engine's messages of the page become JSON text messages, and every frame a PNG binary message right
/// after its "frame" header. A frame is acknowledged only after it was sent, so the engine waits for a slow client.
/// The engine never navigates on its own: on a clicked link the tab navigates and keeps the history.
/// The split view (#1276) adds a second page of the same engine, the mask test page: it loads the current URL with the masked
/// (Firefox) identity, takes input like the tab's own page and streams its frames with <c>"side": "test"</c>. The tab sends the
/// server's mask list to its page, asks the server to add a site on "Continue as Firefox" and reports the mask to the client.
/// </summary>
internal sealed class BrowserTab
{
    public const double MinZoom = 0.25;
    public const double MaxZoom = 5;

    private readonly WebHostServer _server;
    private readonly IEngineConnection _engine;
    private readonly PageId _page;
    private readonly WebSocket _socket;
    private readonly string _startPage;
    private readonly Channel<object> _inbox = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true });
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();
    // Sends the mask list to the page one at a time, so the last list sent is the newest.
    private readonly SemaphoreSlim _masksGate = new(1, 1);

    // Guarded by _lock.
    // Every entry knows its document's number: entries a document added (pushState, fragments) share it, so going between
    // them is a popstate, not a load.
    private readonly List<HistoryEntry> _history = [];
    private int _historyIndex = -1;

    // The history before the last navigation that added an entry: back to it when the URL is a download (#1272).
    private (long Navigation, HistoryEntry[] Entries, int Index, string Url)? _beforeNavigation;

    // The downloads being collected (#1272): the server takes every download and hands it whole to the person's browser.
    private readonly Dictionary<DownloadId, (DownloadStarted Started, MemoryStream Bytes)> _downloads = [];
    private int _lastDocument;
    private long _navigation;
    private string _url = string.Empty;
    private bool _created;
    private int _width;
    private int _height;
    private float _scale;
    private long _nextRequest;
    private string _title = string.Empty;
    private (JsonObject Header, byte[] Png)? _lastFrame;

    // Popups (#1270): every page of the session is a tab object on the session's socket; the first one (the root) reads the
    // socket, keeps the list of pages and which one the client shows. Only the shown page talks to the client; a page that is
    // switched to resends its address, history, title and last frame.
    private readonly BrowserTab _root;
    private readonly (PageId Page, long Request)? _opener;
    private readonly List<BrowserTab> _pages = [];
    private BrowserTab? _shown;
    private (double Width, double Height, double Dpr, double Zoom)? _viewport;
    private CancellationToken _running;

    // The page's open request for files (#1273): its id and the secret of its upload URL; the uploads of the tab's choices.
    private (long Request, string Token)? _filePicker;
    // A drop of files from the client's computer (#1424) whose upload to /upload/<Token> is awaited: the drop without its paths.
    private (string Token, ExternalDrag Drop)? _pendingDrop;
    private string? _uploadFolder;
    // The split view's mask test page while it is open, with its viewport and its last navigation.
    private PageId? _testPage;
    private (int Width, int Height, float Scale) _testViewport;
    private long _testNavigation;

    public BrowserTab(WebHostServer server, IEngineConnection engine, PageId page, WebSocket socket, string startPage)
    {
        _server = server;
        _engine = engine;
        _page = page;
        _socket = socket;
        _startPage = startPage;
        _root = this;
        _pages.Add(this);
        _shown = this;
    }

    private BrowserTab(BrowserTab root, PageId page, (PageId Page, long Request) opener)
        : this(root._server, root._engine, page, root._socket, root._startPage)
    {
        _root = root;
        _opener = opener;
        _pages.Clear();
        _shown = null;
    }

    /// <summary>The page ids of the server for popups; the server registers each popup's page so its messages reach it.</summary>
    public Func<PageId>? NextPage { get; init; }

    public Action<PageId, BrowserTab>? Register { get; init; }

    public Action<PageId>? Unregister { get; init; }

    public PageId Page => _page;

    /// <summary>The ids of the session's pages (the first one and its popups), in the order they opened.</summary>
    public IReadOnlyList<PageId> Pages
    {
        get
        {
            lock (_root._lock)
            {
                return [.. _root._pages.Select(tab => tab._page)];
            }
        }
    }

    private bool IsShown
    {
        get
        {
            lock (_root._lock)
            {
                return _root._shown == this;
            }
        }
    }

    /// <summary>A message of the engine for this page, or its <see cref="RenderTimings"/>; kept in order for the tab.</summary>
    public void Post(object message)
    {
        if (!_inbox.Writer.TryWrite(message) && message is FrameReady frame)
        {
            _ = _engine.SendAsync(new FrameAck(frame.Page, frame.FrameId)).AsTask();
        }
    }

    /// <summary>Runs until the client closes the socket or the connection breaks.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        _running = linked.Token;
        var output = Task.Run(() => DeliverAsync(linked.Token), CancellationToken.None);
        try
        {
            await ReceiveAsync(linked.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
        }
        finally
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            try
            {
                await output.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>Closes the page and the split view's test page, and the session's popups with the root: frames still queued are
    /// released first.</summary>
    public async Task CloseAsync()
    {
        if (_root == this)
        {
            BrowserTab[] popups;
            lock (_lock)
            {
                popups = [.. _pages.Where(tab => tab != this)];
                _pages.RemoveAll(tab => tab != this);
            }

            foreach (var popup in popups)
            {
                await popup.CloseAsync().ConfigureAwait(false);
                Unregister?.Invoke(popup._page);
            }
        }

        _inbox.Writer.TryComplete();
        string? uploads;
        lock (_lock)
        {
            uploads = _uploadFolder;
        }

        if (uploads is not null)
        {
            try
            {
                Directory.Delete(uploads, recursive: true);
            }
            catch (IOException)
            {
                // A file still open: the system's temporary folder cleans it up later.
            }
        }

        while (_inbox.Reader.TryRead(out var message))
        {
            if (message is FrameReady frame)
            {
                await _engine.SendAsync(new FrameAck(frame.Page, frame.FrameId)).ConfigureAwait(false);
            }
        }

        await CloseTestPageAsync(CancellationToken.None).ConfigureAwait(false);

        bool created;
        lock (_lock)
        {
            created = _created;
        }

        if (created)
        {
            await _engine.SendAsync(new ClosePage(_page)).ConfigureAwait(false);
        }
    }

    private async Task ReceiveAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cancellationToken).ConfigureAwait(false);
                return;
            }

            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
            {
                continue;
            }

            if (result.MessageType == WebSocketMessageType.Text)
            {
                JsonObject? command = null;
                try
                {
                    command = JsonNode.Parse(message.GetBuffer().AsSpan(0, (int)message.Length)) as JsonObject;
                }
                catch (JsonException)
                {
                }

                if (command is not null)
                {
                    await DispatchCommandAsync(command, cancellationToken).ConfigureAwait(false);
                }
            }

            message.SetLength(0);
        }
    }

    /// <summary>
    /// The root's commands: the viewport goes to every page of the session, "switch" shows another page, everything else goes
    /// to the shown page.
    /// </summary>
    private async Task DispatchCommandAsync(JsonObject command, CancellationToken cancellationToken)
    {
        switch (Text(command, "type"))
        {
            case "viewport" when Text(command, "side") != "test":
                // The split view's test side (#1276) has a viewport of its own: it goes to the shown page below.
                _viewport = (Number(command, "width"), Number(command, "height"), Number(command, "dpr", 1), Number(command, "zoom", 1));
                foreach (var tab in PagesOfSession())
                {
                    await tab.HandleCommandAsync(command, cancellationToken).ConfigureAwait(false);
                }

                break;

            case "switch":
                var page = (int)Number(command, "page");
                BrowserTab? target;
                lock (_lock)
                {
                    target = _pages.FirstOrDefault(tab => tab._page.Value == page);
                    if (target is not null)
                    {
                        _shown = target;
                    }
                }

                if (target is not null)
                {
                    await target.ShowAsync(cancellationToken).ConfigureAwait(false);
                }

                break;

            default:
                BrowserTab shown;
                lock (_lock)
                {
                    shown = _shown ?? this;
                }

                await shown.HandleCommandAsync(command, cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private BrowserTab[] PagesOfSession()
    {
        lock (_root._lock)
        {
            return [.. _root._pages];
        }
    }

    /// <summary>The client shows this page now: the list of pages, its address, history, title and last frame.</summary>
    private async Task ShowAsync(CancellationToken cancellationToken)
    {
        await _root.SendPagesAsync(cancellationToken).ConfigureAwait(false);
        await SendHistoryAsync(cancellationToken).ConfigureAwait(false);
        string title;
        (JsonObject Header, byte[] Png)? frame;
        lock (_lock)
        {
            title = _title;
            frame = _lastFrame;
        }

        await SendAsync(new JsonObject { ["type"] = "title", ["title"] = title }, cancellationToken).ConfigureAwait(false);
        if (frame is { } last)
        {
            await SendWithBinaryAsync((JsonObject)last.Header.DeepClone(), last.Png, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The session's pages for the client's page switcher, and the shown one (root only).</summary>
    private Task SendPagesAsync(CancellationToken cancellationToken)
    {
        JsonArray pages;
        int shown;
        lock (_lock)
        {
            pages = [.. _pages.Select(tab =>
            {
                lock (tab._lock)
                {
                    return (JsonNode)new JsonObject { ["page"] = tab._page.Value, ["title"] = tab._title, ["url"] = tab._url };
                }
            })];
            shown = (_shown ?? this)._page.Value;
        }

        return SendToClientAsync(new JsonObject { ["type"] = "pages", ["pages"] = pages, ["shown"] = shown }, cancellationToken);
    }

    /// <summary>
    /// A page of the session asks for a new window (#1270): a new page of the session, created with its opener, shown at once
    /// and navigated to the URL (with a form's method and body).
    /// </summary>
    private async Task OpenPopupAsync(NewWindowRequested request, CancellationToken cancellationToken)
    {
        var root = _root;
        if (root.NextPage is not { } next)
        {
            await _engine.SendAsync(new DeclineNewWindow(_page, request.RequestId), cancellationToken).ConfigureAwait(false);
            return;
        }

        var popup = new BrowserTab(root, next(), (_page, request.RequestId));
        root.Register?.Invoke(popup._page, popup);
        lock (root._lock)
        {
            root._pages.Add(popup);
            root._shown = popup;
        }

        _ = Task.Run(() => popup.DeliverAsync(root._running), CancellationToken.None);
        if (root._viewport is { } viewport)
        {
            await popup.SetViewportAsync(viewport.Width, viewport.Height, viewport.Dpr, viewport.Zoom, cancellationToken).ConfigureAwait(false);
        }

        await root.SendPagesAsync(cancellationToken).ConfigureAwait(false);
        await popup.NavigateAsync(request.Url, addToHistory: true, cancellationToken,
            request.Method is null ? null : new FormSubmitted(popup._page, request.Url, request.Method, request.Body, request.ContentType))
            .ConfigureAwait(false);
    }

    /// <summary>A popup closed itself (window.close): its page closes, the client shows the root's page again.</summary>
    private async Task ClosePopupAsync(CancellationToken cancellationToken)
    {
        var root = _root;
        if (root == this)
        {
            // The session's first page stays: the client's tab is its window.
            return;
        }

        bool wasShown;
        lock (root._lock)
        {
            root._pages.Remove(this);
            wasShown = root._shown == this;
            if (wasShown)
            {
                root._shown = root;
            }
        }

        await CloseAsync().ConfigureAwait(false);
        root.Unregister?.Invoke(_page);
        if (wasShown)
        {
            await root.ShowAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await root.SendPagesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The files the client uploaded for the open request with <paramref name="token"/> (#1273), or for its drop of files from
    /// the computer (#1424): written to a temporary folder of the tab (deleted with it) and passed to the engine as their paths.
    /// False when no request or drop has that token.
    /// </summary>
    public async Task<bool> UploadAsync(string token, Microsoft.AspNetCore.Http.IFormFileCollection files, CancellationToken cancellationToken)
    {
        long request = 0;
        ExternalDrag? drop = null;
        string folder;
        lock (_lock)
        {
            if (_pendingDrop is { } pending && pending.Token == token)
            {
                drop = pending.Drop;
                _pendingDrop = null;
            }
            else if (_filePicker is { } open && open.Token == token)
            {
                request = open.Request;
                _filePicker = null;
            }
            else
            {
                return false;
            }

            _uploadFolder ??= Directory.CreateTempSubdirectory("mwe-testbrowser-uploads-").FullName;
            folder = Path.Combine(_uploadFolder, token);
        }

        var chosen = new List<ChosenFile>();
        for (var index = 0; index < files.Count; index++)
        {
            // Each file in a folder of its own, so two files of the same name keep their names.
            var name = Path.GetFileName(files[index].FileName);
            var target = Path.Combine(folder, index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                name.Length > 0 ? name : "file");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using (var stream = File.Create(target))
            {
                await files[index].CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
            }

            chosen.Add(new ChosenFile(target, files[index].FileName.Contains('/') ? files[index].FileName : string.Empty));
        }

        await _engine.SendAsync(drop is not null ? drop with { Paths = chosen.Count > 0 ? [.. chosen] : null } : new FilesChosen(_page, request, [.. chosen]),
            cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Sends the server's mask list of now to the page, once it exists.</summary>
    public async Task SendMasksAsync(CancellationToken cancellationToken)
    {
        await _masksGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsCreated())
            {
                await _engine.SendAsync(new SetUserAgentMasks(_page, _server.MaskSites), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _masksGate.Release();
        }
    }

    private async Task HandleCommandAsync(JsonObject command, CancellationToken cancellationToken)
    {
        var time = Environment.TickCount64;
        // Input and viewport commands with "side": "test" go to the split view's test page while it is open.
        var target = Text(command, "side") == "test" ? TestPage() : _page;
        switch (Text(command, "type"))
        {
            case "dialog" when IsCreated():
                // The answer of the client's dialog (#1271): OK or Leave (accept), Cancel or Stay, and a prompt's text.
                await _engine.SendAsync(new JavaScriptDialogClosed(_page, (long)Number(command, "id"),
                    command["accept"]?.GetValue<bool>() == true, command["text"]?.GetValue<string>()), cancellationToken).ConfigureAwait(false);
                break;

            case "files-cancel" when IsCreated():
                long? cancelled = null;
                lock (_lock)
                {
                    if (_filePicker is { } open)
                    {
                        cancelled = open.Request;
                        _filePicker = null;
                    }
                }

                if (cancelled is { } cancelRequest)
                {
                    await _engine.SendAsync(new FilesChosen(_page, cancelRequest, []), cancellationToken).ConfigureAwait(false);
                }

                break;

            case "viewport" when Text(command, "side") == "test":
                await SetTestViewportAsync(Number(command, "width"), Number(command, "height"), Number(command, "dpr", 1),
                    Number(command, "zoom", 1), cancellationToken).ConfigureAwait(false);
                break;

            case "viewport":
                await SetViewportAsync(Number(command, "width"), Number(command, "height"), Number(command, "dpr", 1),
                    Number(command, "zoom", 1), cancellationToken).ConfigureAwait(false);
                break;

            case "home" when IsCreated():
                await NavigateAsync(_startPage, addToHistory: true, cancellationToken).ConfigureAwait(false);
                break;

            case "navigate" when IsCreated() && AddressNormalizer.Normalize(Text(command, "url")) is { } url:
                await NavigateAsync(url, addToHistory: true, cancellationToken).ConfigureAwait(false);
                break;

            case "back" when IsCreated():
                await GoAsync(-1, cancellationToken).ConfigureAwait(false);
                break;

            case "forward" when IsCreated():
                await GoAsync(1, cancellationToken).ConfigureAwait(false);
                break;

            case "reload" when IsCreated():
                await ReloadAsync(cancellationToken).ConfigureAwait(false);
                break;

            case "stop" when IsCreated():
                await _engine.SendAsync(new Stop(_page), cancellationToken).ConfigureAwait(false);
                break;

            case "pointer" when IsCreated() && target is { } pointerPage:
                var action = Text(command, "action") switch
                {
                    "down" => PointerAction.Down,
                    "up" => PointerAction.Up,
                    "leave" => PointerAction.Leave,
                    _ => PointerAction.Move,
                };
                // DOM MouseEvent.button: 0 left, 1 middle, 2 right, 3 back, 4 forward; buttons has the same bits as MouseButtons.
                var button = action is PointerAction.Down or PointerAction.Up
                    ? (int)Number(command, "button") switch
                    {
                        0 => MouseButton.Left,
                        1 => MouseButton.Middle,
                        2 => MouseButton.Right,
                        3 => MouseButton.Back,
                        4 => MouseButton.Forward,
                        _ => MouseButton.None,
                    }
                    : MouseButton.None;
                await _engine.SendAsync(new PointerInput(pointerPage, action, (float)Number(command, "x"), (float)Number(command, "y"), button,
                    (MouseButtons)((int)Number(command, "buttons") & 31), ModifiersOf(command), time), cancellationToken).ConfigureAwait(false);
                break;

            // A drag from the person's computer onto the page (#1424). While it moves one entry without a path per file (the
            // browser names no files before the drop). A drop with files waits for their upload to /upload/<token> (multipart over
            // HTTP, as the file picker's), then goes to the engine with their paths; "drop-failed" (the upload failed) ends the
            // drag with a leave.
            case "drag" when IsCreated() && target is { } dragPage:
                var dragAction = Text(command, "action") switch
                {
                    "enter" => ExternalDragAction.Enter,
                    "leave" or "drop-failed" => ExternalDragAction.Leave,
                    "drop" => ExternalDragAction.Drop,
                    _ => ExternalDragAction.Over,
                };
                var fileCount = command["files"] is JsonArray list ? list.Count : 0;
                var drag = new ExternalDrag(dragPage, dragAction, (float)Number(command, "x"), (float)Number(command, "y"),
                    (DragEffects)((int)Number(command, "allowed") & 7), ModifiersOf(command), Text(command, "text") ?? string.Empty,
                    dragAction != ExternalDragAction.Drop && fileCount > 0 ? [.. Enumerable.Repeat(new ChosenFile(string.Empty), fileCount)] : null);
                if (dragAction == ExternalDragAction.Drop && fileCount > 0)
                {
                    var dropToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
                    lock (_lock)
                    {
                        _pendingDrop = (dropToken, drag);
                    }

                    await SendAsync(new JsonObject { ["type"] = "drop-upload", ["upload"] = "/upload/" + dropToken }, cancellationToken)
                        .ConfigureAwait(false);
                    break;
                }

                if (Text(command, "action") == "drop-failed")
                {
                    lock (_lock)
                    {
                        _pendingDrop = null;
                    }
                }

                await _engine.SendAsync(drag, cancellationToken).ConfigureAwait(false);
                break;

            case "wheel" when IsCreated() && target is { } wheelPage:
                await _engine.SendAsync(new WheelInput(wheelPage, (float)Number(command, "x"), (float)Number(command, "y"),
                    (float)Number(command, "dx"), (float)Number(command, "dy"), (WheelDeltaMode)Math.Clamp((int)Number(command, "mode"), 0, 2),
                    ModifiersOf(command), time), cancellationToken).ConfigureAwait(false);
                break;

            case "key" when IsCreated() && target is { } keyPage:
                await _engine.SendAsync(new KeyInput(keyPage, Text(command, "action") == "up" ? KeyAction.Up : KeyAction.Down,
                    Text(command, "key") ?? string.Empty, Text(command, "code") ?? string.Empty, ModifiersOf(command),
                    Flag(command, "repeat"), time), cancellationToken).ConfigureAwait(false);
                break;

            case "text" when IsCreated() && target is { } textPage && Text(command, "text") is { Length: > 0 } text:
                await _engine.SendAsync(new TextInput(textPage, text), cancellationToken).ConfigureAwait(false);
                break;

            // The IME composition of the client's hidden textarea (#1384): its text and caret, then commit or cancel.
            case "composition" when IsCreated() && target is { } compositionPage:
                await _engine.SendAsync(new CompositionUpdate(compositionPage, Text(command, "text") ?? string.Empty,
                    (int)Number(command, "start"), (int)Number(command, "end")), cancellationToken).ConfigureAwait(false);
                break;

            case "commit" when IsCreated() && target is { } commitPage:
                await _engine.SendAsync(new CompositionCommit(commitPage, Text(command, "text") ?? string.Empty), cancellationToken)
                    .ConfigureAwait(false);
                break;

            case "cancel" when IsCreated() && target is { } cancelPage:
                await _engine.SendAsync(new CompositionCancel(cancelPage), cancellationToken).ConfigureAwait(false);
                break;

            case "source" when IsCreated():
                await _engine.SendAsync(new SerializeDocument(_page, Interlocked.Increment(ref _nextRequest)), cancellationToken)
                    .ConfigureAwait(false);
                break;

            case "fullshot" when IsCreated():
                _ = Task.Run(() => SendFullPageScreenshotAsync(_stop.Token), CancellationToken.None);
                break;

            case "split-open" when IsCreated():
                await OpenTestPageAsync(Number(command, "width"), Number(command, "height"), Number(command, "dpr", 1),
                    Number(command, "zoom", 1), cancellationToken).ConfigureAwait(false);
                break;

            case "split-close":
                await CloseTestPageAsync(cancellationToken).ConfigureAwait(false);
                break;

            case "mask-warning" when IsCreated():
                await _engine.SendAsync(new ShowUserAgentMaskWarning(_page), cancellationToken).ConfigureAwait(false);
                break;

            case "unmask" when IsCreated() && Text(command, "site") is { Length: > 0 } site:
                // Off the list (every tab's page ends its mask), then this page loads again with the own identity.
                await _server.SetMaskedAsync(site, masked: false).ConfigureAwait(false);
                await ReloadAsync(cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private PageId? TestPage()
    {
        lock (_lock)
        {
            return _testPage;
        }
    }

    /// <summary>
    /// Opens the split view's test page: a second page of the same engine, marked as mask test page before its first
    /// navigation, so it loads the current URL with the masked identity. An open test page loads the current URL again.
    /// </summary>
    private async Task OpenTestPageAsync(double width, double height, double dpr, double zoom, CancellationToken cancellationToken)
    {
        if (DeviceViewport(width, height, dpr, zoom) is not { } viewport)
        {
            return;
        }

        PageId? created = null;
        PageId page;
        NavigationId navigation;
        string url;
        lock (_lock)
        {
            if (_testPage is null)
            {
                _testPage = created = _server.OpenTestPage(this);
                _testViewport = viewport;
            }

            page = _testPage.Value;
            navigation = new NavigationId(++_testNavigation);
            url = _url;
        }

        if (created is not null)
        {
            await _engine.SendAsync(new CreatePage(page, viewport.Width, viewport.Height, viewport.Scale), cancellationToken).ConfigureAwait(false);
            await _engine.SendAsync(new SetUserAgentMaskTest(page, true), cancellationToken).ConfigureAwait(false);
        }

        await _engine.SendAsync(new Navigate(page, navigation, url), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Navigates the test page (a link, form or script of its document); the tab's history stays as it is.</summary>
    private async Task NavigateTestPageAsync(string url, FormSubmitted? form, CancellationToken cancellationToken)
    {
        PageId page;
        NavigationId navigation;
        lock (_lock)
        {
            if (_testPage is not { } open)
            {
                return;
            }

            page = open;
            navigation = new NavigationId(++_testNavigation);
        }

        await _engine.SendAsync(new Navigate(page, navigation, url, form?.Method, form?.Body, form?.ContentType), cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task SetTestViewportAsync(double width, double height, double dpr, double zoom, CancellationToken cancellationToken)
    {
        PageId page;
        lock (_lock)
        {
            if (_testPage is not { } open || DeviceViewport(width, height, dpr, zoom) is not { } viewport || viewport == _testViewport)
            {
                return;
            }

            page = open;
            _testViewport = viewport;
        }

        await _engine.SendAsync(new Resize(page, _testViewport.Width, _testViewport.Height, _testViewport.Scale), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Closes the split view's test page, if one is open.</summary>
    private async Task CloseTestPageAsync(CancellationToken cancellationToken)
    {
        PageId page;
        lock (_lock)
        {
            if (_testPage is not { } open)
            {
                return;
            }

            page = open;
            _testPage = null;
        }

        _server.CloseTestPage(page);
        await _engine.SendAsync(new ClosePage(page), cancellationToken).ConfigureAwait(false);
    }

    private bool IsCreated()
    {
        lock (_lock)
        {
            return _created;
        }
    }

    /// <summary>
    /// The client area in CSS px of the client and its device pixel ratio; zoom scales the device scale sent to the engine
    /// (like the Avalonia web view), so the frame keeps its device size and the page's CSS viewport shrinks or grows.
    /// </summary>
    private async Task SetViewportAsync(double width, double height, double dpr, double zoom, CancellationToken cancellationToken)
    {
        if (DeviceViewport(width, height, dpr, zoom) is not { } viewport)
        {
            return;
        }

        var (deviceWidth, deviceHeight, scale) = viewport;

        HostMessage message;
        lock (_lock)
        {
            if (_created && (deviceWidth, deviceHeight, scale) == (_width, _height, _scale))
            {
                return;
            }

            message = _created
                ? new Resize(_page, deviceWidth, deviceHeight, scale)
                : new CreatePage(_page, deviceWidth, deviceHeight, scale, null, _opener?.Page, _opener?.Request);
            (_created, _width, _height, _scale) = (true, deviceWidth, deviceHeight, scale);
        }

        await _engine.SendAsync(message, cancellationToken).ConfigureAwait(false);
        if (message is CreatePage)
        {
            // The server's mask list, before the page's first navigation.
            await SendMasksAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A client area in CSS px, device pixel ratio and zoom as the engine's viewport; null for an invalid one.</summary>
    private static (int Width, int Height, float Scale)? DeviceViewport(double width, double height, double dpr, double zoom)
    {
        if (!(width >= 1 && height >= 1 && dpr > 0 && double.IsFinite(width * height * dpr)))
        {
            return null;
        }

        return (Math.Clamp((int)Math.Round(width * dpr), 1, 8192), Math.Clamp((int)Math.Round(height * dpr), 1, 8192),
            (float)(dpr * Math.Clamp(double.IsFinite(zoom) ? zoom : 1, MinZoom, MaxZoom)));
    }

    /// <param name="form">A submitted form: the navigation carries its method, body and content type.</param>
    private async Task NavigateAsync(string url, bool addToHistory, CancellationToken cancellationToken, FormSubmitted? form = null)
    {
        NavigationId navigation;
        lock (_lock)
        {
            _beforeNavigation = addToHistory ? (_navigation + 1, [.. _history], _historyIndex, _url) : null;
            if (addToHistory)
            {
                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
                _history.Add(new HistoryEntry(url, null, ++_lastDocument));
                _historyIndex = _history.Count - 1;
            }

            navigation = new NavigationId(++_navigation);
            _url = url;
        }

        await SendHistoryLengthAsync(cancellationToken).ConfigureAwait(false);

        await _engine.SendAsync(new Navigate(_page, navigation, url, form?.Method, form?.Body, form?.ContentType), cancellationToken)
            .ConfigureAwait(false);
        await SendNavigationAsync(navigation, url, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Back, forward, history.go: an entry of the shown document gets PopState (nothing loads), any other loads.</summary>
    private async Task GoAsync(int step, CancellationToken cancellationToken)
    {
        HistoryEntry target;
        bool sameDocument;
        lock (_lock)
        {
            var index = _historyIndex + step;
            if (step == 0 || index < 0 || index >= _history.Count)
            {
                return;
            }

            sameDocument = _history[index].Document == _history[_historyIndex].Document;
            _historyIndex = index;
            target = _history[index];
            if (sameDocument)
            {
                _url = target.Url;
            }
        }

        if (!sameDocument)
        {
            await NavigateAsync(target.Url, addToHistory: false, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _engine.SendAsync(new PopState(_page, target.Url, target.State), cancellationToken).ConfigureAwait(false);
        await SendHistoryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The shown document added (pushState, a fragment) or replaced an entry: the history and the address bar follow, the
    /// console and timings stay.
    /// </summary>
    private async Task ChangeEntryAsync(HistoryEntryChanged entry, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_historyIndex < 0)
            {
                return;
            }

            var document = _history[_historyIndex].Document;
            if (entry.Replace)
            {
                _history[_historyIndex] = new HistoryEntry(entry.Url, entry.State, document);
            }
            else
            {
                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
                _history.Add(new HistoryEntry(entry.Url, entry.State, document));
                _historyIndex = _history.Count - 1;
            }

            _url = entry.Url;
        }

        await SendHistoryLengthAsync(cancellationToken).ConfigureAwait(false);
        await SendHistoryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A script asked to load a document: a new entry, or with Replace the current entry replaced.</summary>
    private async Task FollowNavigationRequestAsync(NavigationRequested requested, CancellationToken cancellationToken)
    {
        bool replaced;
        lock (_lock)
        {
            replaced = requested.Replace && _historyIndex >= 0;
            if (replaced)
            {
                _history[_historyIndex] = new HistoryEntry(requested.Url, null, ++_lastDocument);
            }
        }

        await NavigateAsync(requested.Url, addToHistory: !replaced, cancellationToken).ConfigureAwait(false);
    }

    private Task SendHistoryLengthAsync(CancellationToken cancellationToken)
    {
        int count;
        lock (_lock)
        {
            count = _history.Count;
        }

        return _engine.SendAsync(new SetHistoryLength(_page, Math.Max(1, count)), cancellationToken).AsTask();
    }

    /// <summary>The address and back/forward after a move inside the document (the client keeps its console and timings).</summary>
    private Task SendHistoryAsync(CancellationToken cancellationToken)
    {
        string url;
        bool canBack, canForward;
        lock (_lock)
        {
            url = _url;
            canBack = _historyIndex > 0;
            canForward = _historyIndex < _history.Count - 1;
        }

        return SendAsync(new JsonObject { ["type"] = "history", ["url"] = url, ["canBack"] = canBack, ["canForward"] = canForward },
            cancellationToken);
    }

    private async Task ReloadAsync(CancellationToken cancellationToken)
    {
        NavigationId navigation;
        string url;
        lock (_lock)
        {
            navigation = new NavigationId(++_navigation);
            url = _url;
        }

        await _engine.SendAsync(new Reload(_page, navigation), cancellationToken).ConfigureAwait(false);
        await SendNavigationAsync(navigation, url, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A new navigation: the client clears its console, adds a timings row and updates back/forward.</summary>
    private Task SendNavigationAsync(NavigationId navigation, string url, CancellationToken cancellationToken)
    {
        bool canBack, canForward;
        lock (_lock)
        {
            canBack = _historyIndex > 0;
            canForward = _historyIndex < _history.Count - 1;
        }

        return SendAsync(new JsonObject
        {
            ["type"] = "navigation",
            ["id"] = navigation.Value,
            ["url"] = url,
            ["canBack"] = canBack,
            ["canForward"] = canForward,
        }, cancellationToken);
    }

    /// <summary>Renders the current URL anew with the headless renderer, full page, at the current viewport width and scale.</summary>
    private async Task SendFullPageScreenshotAsync(CancellationToken cancellationToken)
    {
        string url;
        int width, height;
        float scale;
        lock (_lock)
        {
            url = _url;
            scale = _scale;
            width = Math.Max(1, (int)Math.Round(_width / _scale));
            height = Math.Max(1, (int)Math.Round(_height / _scale));
        }

        var path = Path.Combine(Path.GetTempPath(), $"mwe-web-{Guid.NewGuid():N}.png");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var result = await HeadlessRenderer.RenderToPngAsync(url, width, height, scale, fullPage: true, path, timeout.Token)
                .ConfigureAwait(false);
            if (result.PngWritten)
            {
                var png = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                await SendWithBinaryAsync(new JsonObject { ["type"] = "fullshot", ["url"] = url }, png, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await SendAsync(new JsonObject { ["type"] = "fullshot-failed", ["message"] = result.Error }, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await SendAsync(new JsonObject { ["type"] = "fullshot-failed", ["message"] = "No frame within 60 seconds." }, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Turns the engine's messages of the page into messages for the client, in order.</summary>
    private async Task DeliverAsync(CancellationToken cancellationToken)
    {
        await foreach (var item in _inbox.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            if (item is EngineMessage message && message.Page != _page)
            {
                await DeliverTestAsync(message, cancellationToken).ConfigureAwait(false);
                continue;
            }

            long current;
            lock (_lock)
            {
                current = _navigation;
            }

            switch (item)
            {
                case FrameReady frame:
                    try
                    {
                        var png = PngEncoder.Encode(_engine.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                        var header = new JsonObject
                        {
                            ["type"] = "frame",
                            ["id"] = frame.FrameId,
                            ["width"] = frame.Width,
                            ["height"] = frame.Height,
                            ["scale"] = frame.DeviceScale,
                        };
                        lock (_lock)
                        {
                            _lastFrame = ((JsonObject)header.DeepClone(), png);
                        }

                        await SendWithBinaryAsync(header, png, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        await _engine.SendAsync(new FrameAck(_page, frame.FrameId), CancellationToken.None).ConfigureAwait(false);
                    }

                    break;

                case RenderTimings timings:
                    await SendAsync(new JsonObject
                    {
                        ["type"] = "timings",
                        ["navigation"] = current,
                        ["parse"] = timings.Parse.TotalMilliseconds,
                        ["style"] = timings.Style.TotalMilliseconds,
                        ["layout"] = timings.Layout.TotalMilliseconds,
                        ["paint"] = timings.Paint.TotalMilliseconds,
                        ["raster"] = timings.Raster.TotalMilliseconds,
                        ["total"] = timings.Total.TotalMilliseconds,
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case NavigationCommitted committed when committed.Navigation.Value == current:
                    lock (_lock)
                    {
                        _url = committed.Url;
                    }

                    await SendAsync(new JsonObject { ["type"] = "committed", ["url"] = committed.Url, ["status"] = committed.HttpStatus },
                        cancellationToken).ConfigureAwait(false);
                    break;

                case DownloadStarted started:
                    _downloads[started.Download] = (started, new MemoryStream());
                    await _engine.SendAsync(new AcceptDownload(_page, started.Download), cancellationToken).ConfigureAwait(false);
                    await SendAsync(new JsonObject { ["type"] = "download-started", ["name"] = started.SuggestedFileName },
                        cancellationToken).ConfigureAwait(false);
                    break;

                case DownloadData data when _downloads.TryGetValue(data.Download, out var collecting):
                    collecting.Bytes.Write(data.Chunk);
                    break;

                case DownloadFinished finished when _downloads.Remove(finished.Download, out var collected):
                    if (finished.Failed)
                    {
                        await SendAsync(new JsonObject
                        {
                            ["type"] = "download-failed", ["name"] = collected.Started.SuggestedFileName, ["message"] = finished.Reason,
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        // The person's browser saves it as a normal download.
                        await SendWithBinaryAsync(new JsonObject
                        {
                            ["type"] = "download", ["name"] = collected.Started.SuggestedFileName, ["mime"] = collected.Started.MimeType,
                        }, collected.Bytes.ToArray(), cancellationToken).ConfigureAwait(false);
                    }

                    break;

                case NavigationFailed { Error: NavigationError.Download } download when download.Navigation.Value == current:
                    // The page and the history stay as they were.
                    lock (_lock)
                    {
                        if (_beforeNavigation is { } before && before.Navigation == current)
                        {
                            _history.Clear();
                            _history.AddRange(before.Entries);
                            _historyIndex = before.Index;
                            _url = before.Url;
                        }

                        _beforeNavigation = null;
                    }

                    await SendHistoryLengthAsync(cancellationToken).ConfigureAwait(false);
                    await SendHistoryAsync(cancellationToken).ConfigureAwait(false);
                    await SendAsync(new JsonObject { ["type"] = "load", ["state"] = "complete" }, cancellationToken).ConfigureAwait(false);
                    break;

                case NavigationFailed failed when failed.Navigation.Value == current:
                    await SendAsync(new JsonObject
                    {
                        ["type"] = "failed",
                        ["url"] = failed.Url,
                        ["error"] = failed.Error.ToString(),
                        ["message"] = failed.Message,
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case LoadStateChanged state when state.Navigation.Value == current:
                    await SendAsync(new JsonObject { ["type"] = "load", ["state"] = state.State.ToString().ToLowerInvariant() },
                        cancellationToken).ConfigureAwait(false);
                    break;

                case TitleChanged title:
                    lock (_lock)
                    {
                        _title = title.Title;
                    }

                    await SendAsync(new JsonObject { ["type"] = "title", ["title"] = title.Title }, cancellationToken).ConfigureAwait(false);
                    await _root.SendPagesAsync(cancellationToken).ConfigureAwait(false);
                    break;

                case NewWindowRequested request:
                    await OpenPopupAsync(request, cancellationToken).ConfigureAwait(false);
                    break;

                case WindowCloseRequested:
                    await ClosePopupAsync(cancellationToken).ConfigureAwait(false);
                    break;

                case CursorChanged cursor:
                    await SendAsync(new JsonObject { ["type"] = "cursor", ["cursor"] = CssCursor(cursor.Cursor) }, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case DropEffectChanged drop:
                    await SendAsync(new JsonObject { ["type"] = "dropeffect", ["effect"] = (int)drop.Effect }, cancellationToken).ConfigureAwait(false);
                    break;

                case LinkClicked clicked:
                    await NavigateAsync(clicked.Url, addToHistory: true, cancellationToken).ConfigureAwait(false);
                    break;

                case FormSubmitted form:
                    await NavigateAsync(form.Url, addToHistory: true, cancellationToken, form).ConfigureAwait(false);
                    break;

                case NavigationRequested requested:
                    await FollowNavigationRequestAsync(requested, cancellationToken).ConfigureAwait(false);
                    break;

                case HistoryEntryChanged entry:
                    await ChangeEntryAsync(entry, cancellationToken).ConfigureAwait(false);
                    break;

                case HistoryTraversalRequested { Delta: 0 }:
                    await ReloadAsync(cancellationToken).ConfigureAwait(false);
                    break;

                case HistoryTraversalRequested traversal:
                    await GoAsync(traversal.Delta, cancellationToken).ConfigureAwait(false);
                    break;

                case FilePickerRequested picker:
                    // The client shows a file field; its choice is uploaded to /upload/<token> (or cancelled over the socket).
                    var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
                    lock (_lock)
                    {
                        _filePicker = (picker.RequestId, token);
                    }

                    await SendAsync(new JsonObject
                    {
                        ["type"] = "filepicker",
                        ["upload"] = "/upload/" + token,
                        ["accept"] = string.Join(',', picker.Accept.Select(a => a.Value)),
                        ["multiple"] = picker.Multiple,
                        ["directory"] = picker.Directory,
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case CopyToClipboard copy:
                    await SendAsync(new JsonObject { ["type"] = "copy", ["text"] = copy.Text }, cancellationToken).ConfigureAwait(false);
                    break;

                case TextInputCaret caret:
                    await SendAsync(CaretMessage(caret, "main"), cancellationToken).ConfigureAwait(false);
                    break;

                case PermissionRequested permission:
                    // The test browser has no permission question (#1504): refused, prompt, so a page's query does not wait forever.
                    await _engine.SendAsync(new PermissionAnswered(_page, permission.RequestId, Allowed: false), cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case DisplayCaptureRequested display:
                    // Nor a screen to choose (#1515): no source, the page gets NotAllowedError.
                    await _engine.SendAsync(new DisplayCaptureAnswered(_page, display.RequestId, null), cancellationToken).ConfigureAwait(false);
                    break;

                case AuthenticationRequested login:
                    // The test browser has no login dialog (#1299): cancelled, the server's 401 page is shown.
                    await _engine.SendAsync(new AuthenticationAnswered(_page, login.RequestId, Cancelled: true), cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case WebAuthnRequested webAuthn:
                    // The test browser has no authenticator (#1386): NotAllowedError.
                    await _engine.SendAsync(new WebAuthnAnswered(_page, webAuthn.RequestId, "NotAllowedError", "No authenticator is available."),
                        cancellationToken).ConfigureAwait(false);
                    break;

                case JavaScriptDialogRequested dialog:
                    // The page waits until the client answers with a "dialog" command of the same id.
                    await SendAsync(new JsonObject
                    {
                        ["type"] = "dialog",
                        ["id"] = dialog.RequestId,
                        ["kind"] = dialog.Kind.ToString().ToLowerInvariant(),
                        ["message"] = dialog.Message,
                        ["defaultText"] = dialog.DefaultText,
                        ["origin"] = dialog.Origin,
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case ConsoleMessage line:
                    await SendAsync(new JsonObject
                    {
                        ["type"] = "console",
                        ["level"] = line.Level.ToString().ToLowerInvariant(),
                        ["text"] = line.Text,
                        ["source"] = line.Source,
                        ["line"] = line.Line,
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case DocumentSerialized document:
                    await SendAsync(new JsonObject { ["type"] = "source", ["html"] = document.Html }, cancellationToken).ConfigureAwait(false);
                    break;

                case EngineFault fault:
                    await SendAsync(new JsonObject { ["type"] = "fault", ["message"] = fault.Message }, cancellationToken).ConfigureAwait(false);
                    break;

                case UserAgentMaskRequested requested:
                    // "Continue as Firefox" on the warning page: the site goes on the server's list, so the page loads it masked.
                    await _server.SetMaskedAsync(requested.Site, masked: true).ConfigureAwait(false);
                    break;

                case UserAgentMaskActive active:
                    await SendAsync(new JsonObject { ["type"] = "mask-active", ["site"] = active.Site, ["userAgent"] = active.MaskUserAgent },
                        cancellationToken).ConfigureAwait(false);
                    break;

                case UserAgentMaskEnded ended:
                    await SendAsync(new JsonObject { ["type"] = "mask-ended", ["site"] = ended.Site }, cancellationToken).ConfigureAwait(false);
                    break;

                case PageCrashed crashed:
                    // Only an engine with a renderer process per page sends it; the client shows its crash page with Reload.
                    await SendAsync(new JsonObject
                    {
                        ["type"] = "crashed",
                        ["reason"] = crashed.Reason.ToString().ToLowerInvariant(),
                        ["message"] = crashed.Message,
                    }, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    /// <summary>
    /// The messages of the split view's test page: its frames and cursor, a failed load, a fault and a crash (with
    /// <c>"side": "test"</c>, so the person sees why the test side shows nothing), and its own navigations (links, forms,
    /// scripts) without touching the tab's history. Messages of a test page closed meanwhile are dropped.
    /// </summary>
    private async Task DeliverTestAsync(EngineMessage message, CancellationToken cancellationToken)
    {
        bool open;
        long navigation;
        lock (_lock)
        {
            open = _testPage == message.Page;
            navigation = _testNavigation;
        }

        switch (message)
        {
            case FrameReady frame when open:
                try
                {
                    var png = PngEncoder.Encode(_engine.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                    await SendWithBinaryAsync(new JsonObject
                    {
                        ["type"] = "frame",
                        ["side"] = "test",
                        ["id"] = frame.FrameId,
                        ["width"] = frame.Width,
                        ["height"] = frame.Height,
                        ["scale"] = frame.DeviceScale,
                    }, png, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    await _engine.SendAsync(new FrameAck(frame.Page, frame.FrameId), CancellationToken.None).ConfigureAwait(false);
                }

                break;

            case FrameReady frame:
                await _engine.SendAsync(new FrameAck(frame.Page, frame.FrameId), CancellationToken.None).ConfigureAwait(false);
                break;

            case CursorChanged cursor when open:
                await SendAsync(new JsonObject { ["type"] = "cursor", ["side"] = "test", ["cursor"] = CssCursor(cursor.Cursor) },
                    cancellationToken).ConfigureAwait(false);
                break;

            case LinkClicked clicked when open:
                await NavigateTestPageAsync(clicked.Url, null, cancellationToken).ConfigureAwait(false);
                break;

            case FormSubmitted form when open:
                await NavigateTestPageAsync(form.Url, form, cancellationToken).ConfigureAwait(false);
                break;

            case NavigationRequested requested when open:
                await NavigateTestPageAsync(requested.Url, null, cancellationToken).ConfigureAwait(false);
                break;

            case NavigationFailed failed when open && failed.Navigation.Value == navigation:
                await SendAsync(new JsonObject
                {
                    ["type"] = "failed",
                    ["side"] = "test",
                    ["url"] = failed.Url,
                    ["error"] = failed.Error.ToString(),
                    ["message"] = failed.Message,
                }, cancellationToken).ConfigureAwait(false);
                break;

            case EngineFault fault when open:
                await SendAsync(new JsonObject { ["type"] = "fault", ["side"] = "test", ["message"] = fault.Message }, cancellationToken)
                    .ConfigureAwait(false);
                break;

            case PageCrashed crashed when open:
                await SendAsync(new JsonObject
                {
                    ["type"] = "crashed",
                    ["side"] = "test",
                    ["reason"] = crashed.Reason.ToString().ToLowerInvariant(),
                    ["message"] = crashed.Message,
                }, cancellationToken).ConfigureAwait(false);
                break;

            case CopyToClipboard copy when open:
                await SendAsync(new JsonObject { ["type"] = "copy", ["text"] = copy.Text }, cancellationToken).ConfigureAwait(false);
                break;

            case TextInputCaret caret when open:
                await SendAsync(CaretMessage(caret, "test"), cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>A message of this page for the client: sent only while the client shows the page.</summary>
    private Task SendAsync(JsonObject message, CancellationToken cancellationToken) =>
        IsShown ? SendToClientAsync(message, cancellationToken) : Task.CompletedTask;

    private async Task SendToClientAsync(JsonObject message, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        var gate = _root._sendGate;
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>A header and the binary message it describes, with nothing in between; only while the client shows the page.</summary>
    private async Task SendWithBinaryAsync(JsonObject header, byte[] data, CancellationToken cancellationToken)
    {
        if (!IsShown)
        {
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(header.ToJsonString());
        var gate = _root._sendGate;
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
            await _socket.SendAsync(data, WebSocketMessageType.Binary, true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The CSS keyword of a cursor: NotAllowed becomes not-allowed, NeswResize nesw-resize.</summary>
    internal static string CssCursor(CursorKind cursor)
    {
        var name = cursor.ToString();
        var css = new StringBuilder(name.Length + 4);
        foreach (var character in name)
        {
            if (char.IsUpper(character) && css.Length > 0)
            {
                css.Append('-');
            }

            css.Append(char.ToLowerInvariant(character));
        }

        return css.ToString();
    }

    private static string? Text(JsonObject command, string name) =>
        command[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool Flag(JsonObject command, string name) =>
        command[name] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    private static double Number(JsonObject command, string name, double fallback = 0) =>
        command[name] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) ? number : fallback;

    // The caret of the page's focused text field in device px of its frame: the client puts its textarea there, so the
    // browser's IME window opens at it (#1384).
    private static JsonObject CaretMessage(TextInputCaret caret, string side) => new()
    {
        ["type"] = "caret", ["side"] = side, ["editable"] = caret.Editable,
        ["x"] = caret.X, ["y"] = caret.Y, ["width"] = caret.Width, ["height"] = caret.Height,
    };

    /// <summary>The client sends the modifier bits of <see cref="Modifiers"/> (shift 1, control 2, alt 4, meta 8).</summary>
    private static Modifiers ModifiersOf(JsonObject command) => (Modifiers)((int)Number(command, "modifiers") & 15);
}

/// <summary>An entry of a tab's history: its URL, the state its document gave it (JSON, null for none) and the document's number.</summary>
internal sealed record HistoryEntry(string Url, string? State, int Document);
