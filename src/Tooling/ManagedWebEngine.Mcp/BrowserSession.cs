using System.Globalization;
using System.Text;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;
using ModelContextProtocol;

namespace ManagedWebEngine.Mcp;

/// <summary>
/// The one page of the MCP server and its history. Talks to the engine through the host messages only: a pump reads the
/// engine's messages, keeps a copy of the latest frame and acknowledges every frame at once. Every action waits for its
/// outcome (load state Complete and the frame after it, the scroll position, the answer to a request) or the timeout,
/// and reports failures as <see cref="McpException"/>, which the MCP server returns as tool errors.
/// </summary>
internal sealed class BrowserSession : IAsyncDisposable
{
    /// <summary>The viewport in CSS px; one CSS px is one device pixel.</summary>
    public const int ViewportWidth = 1024;

    public const int ViewportHeight = 768;

    private readonly IEngineConnection _connection;
    private readonly PageId _page = new(1);
    private readonly TimeSpan _timeout;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _pump;
    private readonly List<string> _history = [];
    private int _historyIndex = -1;
    private long _nextNavigation;
    private long _nextRequest;

    // Engine state, guarded by _lock; every change completes _changed.
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private NavigationId _navigation;
    private bool _complete;
    private bool _settled;
    private string? _failure;
    private string? _fault;
    private string _title = string.Empty;
    private string _url = string.Empty;
    private int _status;
    private byte[]? _pixels;
    private int _frameWidth;
    private int _frameHeight;
    private int _frameStride;
    private long _frameId;
    private float _documentHeight;
    private float _scrollX;
    private float _scrollY;
    private long _scrollFrameId;
    private string? _clickedLink;
    private FormSubmitted? _submittedForm;
    private PageText? _pageText;

    public BrowserSession(IEngineConnection connection, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
        _timeout = timeout;
        _pump = Task.Run(PumpAsync);
        _connection.SendAsync(new CreatePage(_page, ViewportWidth, ViewportHeight, 1)).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>Opens <paramref name="url"/> (a URL or the path of a local file) as a new history entry.</summary>
    public Task<string> NavigateAsync(string url, CancellationToken cancellationToken) =>
        Serialized(() => NavigateCoreAsync(ToUrl(url), addToHistory: true, cancellationToken), cancellationToken);

    public Task<string> BackAsync(CancellationToken cancellationToken) =>
        Serialized(() =>
        {
            if (_historyIndex <= 0)
            {
                throw new McpException("There is no previous page in the history.");
            }

            _historyIndex--;
            return NavigateCoreAsync(_history[_historyIndex], addToHistory: false, cancellationToken);
        }, cancellationToken);

    public Task<string> ForwardAsync(CancellationToken cancellationToken) =>
        Serialized(() =>
        {
            if (_historyIndex >= _history.Count - 1)
            {
                throw new McpException("There is no next page in the history.");
            }

            _historyIndex++;
            return NavigateCoreAsync(_history[_historyIndex], addToHistory: false, cancellationToken);
        }, cancellationToken);

    public Task<string> ReloadAsync(CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            var navigation = StartNavigation();
            await _connection.SendAsync(new Reload(_page, navigation), cancellationToken);
            return await AwaitLoadAsync(_url, cancellationToken);
        }, cancellationToken);

    /// <summary>The viewport, or with <paramref name="fullPage"/> the whole document (at most 16384 px tall), as PNG.</summary>
    public Task<byte[]> ScreenshotAsync(bool fullPage, CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            int target;
            lock (_lock)
            {
                target = Math.Min(HeadlessRenderer.MaxFullPageHeight, (int)MathF.Ceiling(_documentHeight));
            }

            if (!fullPage || target <= ViewportHeight)
            {
                return EncodeFrame();
            }

            float scrollX, scrollY;
            lock (_lock)
            {
                (scrollX, scrollY) = (_scrollX, _scrollY);
            }

            await _connection.SendAsync(new Resize(_page, ViewportWidth, target, 1), cancellationToken);
            await WaitOrThrowAsync(() => _frameHeight == target, "the full-page frame", cancellationToken);
            var png = EncodeFrame();
            await _connection.SendAsync(new Resize(_page, ViewportWidth, ViewportHeight, 1), cancellationToken);
            await _connection.SendAsync(new ScrollTo(_page, scrollX, scrollY), cancellationToken);
            await WaitOrThrowAsync(() => _frameHeight == ViewportHeight, "the viewport frame after the full-page screenshot",
                cancellationToken);
            return png;
        }, cancellationToken);

    /// <summary>Title, URL, the text with "[n]" link markers, and the list of links with their targets.</summary>
    public Task<string> ReadPageAsync(CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            var text = await RequestPageTextAsync(cancellationToken);
            var result = new StringBuilder();
            result.Append("Title: ").AppendLine(text.Title);
            result.Append("URL: ").AppendLine(text.Url);
            result.AppendLine(Position());
            result.AppendLine();
            result.AppendLine(text.Text);
            if (text.Links.Length > 0)
            {
                result.AppendLine();
                result.AppendLine("Links:");
                foreach (var link in text.Links)
                {
                    result.Append(CultureInfo.InvariantCulture, $"[{link.Index}] {link.Text} -> {link.Href}").AppendLine();
                }
            }

            return result.ToString().TrimEnd();
        }, cancellationToken);

    /// <summary>
    /// Clicks link <paramref name="link"/> of <see cref="ReadPageAsync"/> (scrolled into view first) or the point
    /// <paramref name="x"/>, <paramref name="y"/> of the viewport in CSS px. A click on a link opens it as a new history
    /// entry: the engine reports the link, the session navigates.
    /// </summary>
    public Task<string> ClickAsync(int? link, float? x, float? y, CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            float pointX, pointY;
            if (link is { } index)
            {
                var text = await RequestPageTextAsync(cancellationToken);
                var target = text.Links.FirstOrDefault(l => l.Index == index);
                if (target.Href is null)
                {
                    throw new McpException($"There is no link [{index}] on this page; it has {text.Links.Length} links.");
                }

                var centerX = target.X + target.Width / 2;
                var centerY = target.Y + target.Height / 2;
                float scrollX, scrollY;
                lock (_lock)
                {
                    (scrollX, scrollY) = (_scrollX, _scrollY);
                }

                if (centerY < scrollY || centerY >= scrollY + ViewportHeight)
                {
                    await ScrollToAsync(centerY - ViewportHeight / 2f, cancellationToken);
                    lock (_lock)
                    {
                        scrollY = _scrollY;
                    }
                }

                (pointX, pointY) = (centerX - scrollX, centerY - scrollY);
            }
            else if (x is { } px && y is { } py)
            {
                if (px < 0 || py < 0 || px >= ViewportWidth || py >= ViewportHeight)
                {
                    throw new McpException($"The point ({px}, {py}) is outside the {ViewportWidth}x{ViewportHeight} viewport.");
                }

                (pointX, pointY) = (px, py);
            }
            else
            {
                throw new McpException("Give either link (the number from read_page) or both x and y.");
            }

            var clicked = await ClickPointAsync(pointX, pointY, cancellationToken);
            var where = string.Create(CultureInfo.InvariantCulture, $"({pointX:0.#}, {pointY:0.#})");
            FormSubmitted? form;
            lock (_lock)
            {
                form = _submittedForm;
            }

            if (clicked is null && form is not null)
            {
                return $"Clicked at {where}: the form was submitted ({form.Method}). "
                    + await NavigateCoreAsync(form.Url, addToHistory: true, cancellationToken, form);
            }

            if (clicked is null)
            {
                return link is { } missed
                    ? throw new McpException($"Link [{missed}] could not be clicked at {where}: something else is there.")
                    : $"Clicked at {where}: there is no link, nothing happened.";
            }

            return $"Clicked the link at {where}. " + await NavigateCoreAsync(clicked, addToHistory: true, cancellationToken);
        }, cancellationToken);

    /// <summary>Scrolls the viewport by <paramref name="dy"/> CSS px (positive is down), kept inside the document.</summary>
    public Task<string> ScrollAsync(float dy, CancellationToken cancellationToken) =>
        Serialized(async () =>
        {
            RequirePage();
            float scrollY;
            lock (_lock)
            {
                scrollY = _scrollY;
            }

            await ScrollToAsync(scrollY + dy, cancellationToken);
            return Position();
        }, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _connection.DisposeAsync();
        try
        {
            await _pump;
        }
        catch (OperationCanceledException)
        {
        }

        _stop.Dispose();
        _gate.Dispose();
    }

    /// <summary>One tool call at a time: the page has one state.</summary>
    private async Task<T> Serialized<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await action();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <param name="form">A submitted form: the navigation carries its method, body and content type.</param>
    private async Task<string> NavigateCoreAsync(string url, bool addToHistory, CancellationToken cancellationToken,
        FormSubmitted? form = null)
    {
        if (addToHistory)
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            _history.Add(url);
            _historyIndex = _history.Count - 1;
        }

        var navigation = StartNavigation();
        await _connection.SendAsync(new Navigate(_page, navigation, url, form?.Method, form?.Body, form?.ContentType), cancellationToken);
        return await AwaitLoadAsync(url, cancellationToken);
    }

    private NavigationId StartNavigation()
    {
        lock (_lock)
        {
            _navigation = new NavigationId(++_nextNavigation);
            _complete = false;
            _settled = false;
            _failure = null;
            return _navigation;
        }
    }

    /// <summary>Waits for load state Complete of the current navigation and the frame that shows it.</summary>
    private async Task<string> AwaitLoadAsync(string url, CancellationToken cancellationToken)
    {
        await WaitOrThrowAsync(() => _settled, $"{url} to load", cancellationToken);
        lock (_lock)
        {
            if (_failure is { } failure)
            {
                throw new McpException($"Navigation to {url} failed: {failure} The engine's error page is shown.");
            }

            return $"Loaded {_url} (HTTP {_status}), title \"{_title}\". {PositionLocked()}";
        }
    }

    private async Task<PageText> RequestPageTextAsync(CancellationToken cancellationToken)
    {
        var request = Interlocked.Increment(ref _nextRequest);
        await _connection.SendAsync(new GetPageText(_page, request), cancellationToken);
        await WaitOrThrowAsync(() => _pageText?.RequestId == request, "the page text", cancellationToken);
        lock (_lock)
        {
            return _pageText!;
        }
    }

    /// <summary>Move, press and release the left button; returns the link the engine reported, if any.</summary>
    private async Task<string?> ClickPointAsync(float x, float y, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _clickedLink = null;
            _submittedForm = null;
        }

        var time = Environment.TickCount64;
        await _connection.SendAsync(new PointerInput(_page, PointerAction.Move, x, y, MouseButton.None, MouseButtons.None,
            Modifiers.None, time), cancellationToken);
        await _connection.SendAsync(new PointerInput(_page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left,
            Modifiers.None, time), cancellationToken);
        await _connection.SendAsync(new PointerInput(_page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None,
            Modifiers.None, time), cancellationToken);

        // The engine handles messages in order, so LinkClicked or FormSubmitted, if any, comes before this answer.
        await RequestPageTextAsync(cancellationToken);
        lock (_lock)
        {
            return _clickedLink;
        }
    }

    private async Task ScrollToAsync(float y, CancellationToken cancellationToken)
    {
        float target, x;
        lock (_lock)
        {
            target = Math.Clamp(y, 0, Math.Max(0, _documentHeight - ViewportHeight));
            x = _scrollX;
            if (Math.Abs(target - _scrollY) < 0.5f)
            {
                return;
            }
        }

        await _connection.SendAsync(new ScrollTo(_page, x, target), cancellationToken);
        await WaitOrThrowAsync(() => Math.Abs(_scrollY - target) < 0.5f && _frameId > _scrollFrameId, "the scroll", cancellationToken);
    }

    private byte[] EncodeFrame()
    {
        lock (_lock)
        {
            return PngEncoder.Encode(_pixels!, _frameWidth, _frameHeight, _frameStride);
        }
    }

    private void RequirePage()
    {
        lock (_lock)
        {
            if (_history.Count == 0 || _pixels is null)
            {
                throw new McpException("No page is open yet; call navigate first.");
            }
        }
    }

    private string Position()
    {
        lock (_lock)
        {
            return PositionLocked();
        }
    }

    private string PositionLocked() => string.Create(CultureInfo.InvariantCulture,
        $"Viewport {ViewportWidth}x{ViewportHeight} at scroll y {_scrollY:0.#} of document height {_documentHeight:0.#}.");

    /// <summary>Waits until <paramref name="condition"/> holds (read under the lock); a timeout or engine fault is a tool error.</summary>
    private async Task WaitOrThrowAsync(Func<bool> condition, string what, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (_fault is { } fault)
                {
                    _fault = null;
                    throw new McpException($"The engine failed: {fault}");
                }

                if (condition())
                {
                    return;
                }

                changed = _changed.Task;
            }

            try
            {
                await changed.WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new McpException($"Timed out after {_timeout.TotalSeconds:0} s waiting for {what}.");
            }
        }
    }

    private async Task PumpAsync()
    {
        await foreach (var message in _connection.ReadMessagesAsync(_stop.Token))
        {
            lock (_lock)
            {
                Apply(message);
                var changed = _changed;
                _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                changed.TrySetResult();
            }

            if (message is FrameReady frame)
            {
                await _connection.SendAsync(new FrameAck(_page, frame.FrameId), _stop.Token);
            }
        }
    }

    private void Apply(EngineMessage message)
    {
        switch (message)
        {
            case NavigationCommitted committed when committed.Navigation == _navigation:
                _url = committed.Url;
                _status = committed.HttpStatus;
                break;

            case NavigationFailed failed when failed.Navigation == _navigation:
                _url = failed.Url;
                _status = 0;
                _failure = $"{failed.Error}: {failed.Message}";
                break;

            case TitleChanged title:
                _title = title.Title;
                break;

            case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == _navigation:
                _complete = true;
                break;

            case FrameReady frame:
                var length = checked((int)frame.Buffer.ByteLength);
                if (_pixels?.Length != length)
                {
                    _pixels = new byte[length];
                }

                _connection.Frames.GetPixels(frame.Buffer).CopyTo(_pixels);
                (_frameWidth, _frameHeight, _frameStride, _frameId) = (frame.Width, frame.Height, frame.Buffer.Stride, frame.FrameId);
                // Complete goes out right before the frame that shows it.
                _settled |= _complete;
                break;

            case DocumentSizeChanged size:
                _documentHeight = size.Height;
                break;

            case ScrollPositionChanged scroll:
                (_scrollX, _scrollY, _scrollFrameId) = (scroll.X, scroll.Y, _frameId);
                break;

            case LinkClicked clicked:
                _clickedLink = clicked.Url;
                break;

            case FormSubmitted form:
                _submittedForm = form;
                break;

            case PageText text:
                _pageText = text;
                break;

            case EngineFault fault:
                _fault = fault.Message;
                break;
        }
    }

    // A path to an existing file becomes a file: URL; everything else is passed on as a URL (like the headless host).
    private static string ToUrl(string url) => File.Exists(url) ? new Uri(Path.GetFullPath(url)).AbsoluteUri : url;
}
