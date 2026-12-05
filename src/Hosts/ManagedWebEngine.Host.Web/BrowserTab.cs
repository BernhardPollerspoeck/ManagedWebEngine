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
/// </summary>
internal sealed class BrowserTab
{
    public const double MinZoom = 0.25;
    public const double MaxZoom = 5;

    private readonly IEngineConnection _engine;
    private readonly PageId _page;
    private readonly WebSocket _socket;
    private readonly string _startPage;
    private readonly Channel<object> _inbox = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true });
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();

    // Guarded by _lock.
    // Every entry knows its document's number: entries a document added (pushState, fragments) share it, so going between
    // them is a popstate, not a load.
    private readonly List<HistoryEntry> _history = [];
    private int _historyIndex = -1;
    private int _lastDocument;
    private long _navigation;
    private string _url = string.Empty;
    private bool _created;
    private int _width;
    private int _height;
    private float _scale;
    private long _nextRequest;

    // The page's open request for files (#1273): its id and the secret of its upload URL; the uploads of the tab's choices.
    private (long Request, string Token)? _filePicker;
    private string? _uploadFolder;

    public BrowserTab(IEngineConnection engine, PageId page, WebSocket socket, string startPage)
    {
        _engine = engine;
        _page = page;
        _socket = socket;
        _startPage = startPage;
    }

    /// <summary>A message of the engine for this page, or its <see cref="RenderTimings"/>; kept in order for the tab.</summary>
    public void Post(object message)
    {
        if (!_inbox.Writer.TryWrite(message) && message is FrameReady frame)
        {
            _ = _engine.SendAsync(new FrameAck(_page, frame.FrameId)).AsTask();
        }
    }

    /// <summary>Runs until the client closes the socket or the connection breaks.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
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

    /// <summary>Closes the page: frames still queued are released first.</summary>
    public async Task CloseAsync()
    {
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
                await _engine.SendAsync(new FrameAck(_page, frame.FrameId)).ConfigureAwait(false);
            }
        }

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
                    await HandleCommandAsync(command, cancellationToken).ConfigureAwait(false);
                }
            }

            message.SetLength(0);
        }
    }

    /// <summary>
    /// The files the client uploaded for the open request with <paramref name="token"/> (#1273): written to a temporary folder
    /// of the tab (deleted with it) and passed to the engine as their paths. False when no request has that token.
    /// </summary>
    public async Task<bool> UploadAsync(string token, Microsoft.AspNetCore.Http.IFormFileCollection files, CancellationToken cancellationToken)
    {
        long request;
        string folder;
        lock (_lock)
        {
            if (_filePicker is not { } open || open.Token != token)
            {
                return false;
            }

            request = open.Request;
            _filePicker = null;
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

        await _engine.SendAsync(new FilesChosen(_page, request, [.. chosen]), cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task HandleCommandAsync(JsonObject command, CancellationToken cancellationToken)
    {
        var time = Environment.TickCount64;
        switch (Text(command, "type"))
        {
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

            case "pointer" when IsCreated():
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
                await _engine.SendAsync(new PointerInput(_page, action, (float)Number(command, "x"), (float)Number(command, "y"), button,
                    (MouseButtons)((int)Number(command, "buttons") & 31), ModifiersOf(command), time), cancellationToken).ConfigureAwait(false);
                break;

            case "wheel" when IsCreated():
                await _engine.SendAsync(new WheelInput(_page, (float)Number(command, "x"), (float)Number(command, "y"),
                    (float)Number(command, "dx"), (float)Number(command, "dy"), (WheelDeltaMode)Math.Clamp((int)Number(command, "mode"), 0, 2),
                    ModifiersOf(command), time), cancellationToken).ConfigureAwait(false);
                break;

            case "key" when IsCreated():
                await _engine.SendAsync(new KeyInput(_page, Text(command, "action") == "up" ? KeyAction.Up : KeyAction.Down,
                    Text(command, "key") ?? string.Empty, Text(command, "code") ?? string.Empty, ModifiersOf(command),
                    Flag(command, "repeat"), time), cancellationToken).ConfigureAwait(false);
                break;

            case "text" when IsCreated() && Text(command, "text") is { Length: > 0 } text:
                await _engine.SendAsync(new TextInput(_page, text), cancellationToken).ConfigureAwait(false);
                break;

            case "source" when IsCreated():
                await _engine.SendAsync(new SerializeDocument(_page, Interlocked.Increment(ref _nextRequest)), cancellationToken)
                    .ConfigureAwait(false);
                break;

            case "fullshot" when IsCreated():
                _ = Task.Run(() => SendFullPageScreenshotAsync(_stop.Token), CancellationToken.None);
                break;
        }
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
        if (!(width >= 1 && height >= 1 && dpr > 0 && double.IsFinite(width * height * dpr)))
        {
            return;
        }

        var deviceWidth = Math.Clamp((int)Math.Round(width * dpr), 1, 8192);
        var deviceHeight = Math.Clamp((int)Math.Round(height * dpr), 1, 8192);
        var scale = (float)(dpr * Math.Clamp(double.IsFinite(zoom) ? zoom : 1, MinZoom, MaxZoom));
        HostMessage message;
        lock (_lock)
        {
            if (_created && (deviceWidth, deviceHeight, scale) == (_width, _height, _scale))
            {
                return;
            }

            message = _created
                ? new Resize(_page, deviceWidth, deviceHeight, scale)
                : new CreatePage(_page, deviceWidth, deviceHeight, scale);
            (_created, _width, _height, _scale) = (true, deviceWidth, deviceHeight, scale);
        }

        await _engine.SendAsync(message, cancellationToken).ConfigureAwait(false);
    }

    /// <param name="form">A submitted form: the navigation carries its method, body and content type.</param>
    private async Task NavigateAsync(string url, bool addToHistory, CancellationToken cancellationToken, FormSubmitted? form = null)
    {
        NavigationId navigation;
        lock (_lock)
        {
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
                        await SendWithBinaryAsync(new JsonObject
                        {
                            ["type"] = "frame",
                            ["id"] = frame.FrameId,
                            ["width"] = frame.Width,
                            ["height"] = frame.Height,
                            ["scale"] = frame.DeviceScale,
                        }, png, cancellationToken).ConfigureAwait(false);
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
                    await SendAsync(new JsonObject { ["type"] = "title", ["title"] = title.Title }, cancellationToken).ConfigureAwait(false);
                    break;

                case CursorChanged cursor:
                    await SendAsync(new JsonObject { ["type"] = "cursor", ["cursor"] = CssCursor(cursor.Cursor) }, cancellationToken)
                        .ConfigureAwait(false);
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

    private async Task SendAsync(JsonObject message, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>A header and the binary message it describes, with nothing in between.</summary>
    private async Task SendWithBinaryAsync(JsonObject header, byte[] data, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(header.ToJsonString());
        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
            await _socket.SendAsync(data, WebSocketMessageType.Binary, true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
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

    /// <summary>The client sends the modifier bits of <see cref="Modifiers"/> (shift 1, control 2, alt 4, meta 8).</summary>
    private static Modifiers ModifiersOf(JsonObject command) => (Modifiers)((int)Number(command, "modifiers") & 15);
}

/// <summary>An entry of a tab's history: its URL, the state its document gave it (JSON, null for none) and the document's number.</summary>
internal sealed record HistoryEntry(string Url, string? State, int Document);
