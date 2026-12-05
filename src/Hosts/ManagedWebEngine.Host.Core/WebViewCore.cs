namespace ManagedWebEngine.Host;

/// <summary>
/// The framework-neutral logic of a web view: drives one page of an engine connection the host passes in (creating the page,
/// reading its messages, the frames and their acks), the back/forward history, link and navigation decisions, zoom, scrolling,
/// input, the cursor, the crash state with Reload and the accessibility mirror. A wrapper in a UI framework only maps its
/// input onto the core, draws <see cref="Frame"/>, the scrollbar and the crash page, and maps <see cref="Accessibility"/>
/// onto its automation API. Holds no engine. The core raises every event on the synchronisation context it was given (the
/// wrapper's UI thread); every member must be used on that thread.
/// </summary>
public sealed class WebViewCore
{
    public const double MinZoomFactor = 0.25;

    public const double MaxZoomFactor = 5;

    private readonly NavigationHistory _history = new();
    private SynchronizationContext? _context;
    private IEngineConnection? _connection;
    private PageId _page = new(1);
    private long _nextNavigation;
    private NavigationId _currentNavigation;
    private string? _pendingUrl;
    private (int Width, int Height, float Scale) _reportedViewport;
    private (double Width, double Height, double Scale) _view = (0, 0, 1);
    private float _documentHeight;
    private double? _pendingScrollRatio;
    private CancellationTokenSource? _reading;
    private double _zoomFactor = 1;
    private bool _accessibilityEnabled;
    private long _nextAccessibilityRequest;

    // The history before the navigation that is running, restored when the page keeps its document (beforeunload, #1271).
    private (HistoryEntry[] Entries, int Index)? _historyBefore;
    private (HistoryEntry[] Entries, int Index)? _historyOfNavigation;
    private string? _sourceOfNavigation;
    private bool _navigationStarted;
    private TaskCompletionSource<bool>? _closeRequest;

    /// <param name="context">
    /// The context the core raises its events on (the wrapper's UI thread); null takes the current one when reading starts.
    /// </param>
    public WebViewCore(SynchronizationContext? context = null)
    {
        _context = context;
        Scrollbar = new WebViewScrollbar(ScrollTo);
    }

    /// <summary>A navigation of the view started.</summary>
    public event EventHandler<WebViewNavigationEventArgs>? NavigationStarted;

    /// <summary>The new document replaced the old one (the URL after redirects).</summary>
    public event EventHandler<WebViewNavigationEventArgs>? NavigationCommitted;

    /// <summary>A navigation failed; the engine shows its error page.</summary>
    public event EventHandler<WebViewNavigationFailedEventArgs>? NavigationFailed;

    public event EventHandler<WebViewTitleChangedEventArgs>? TitleChanged;

    /// <summary>A link was clicked; unless a handler sets Handled, the view navigates to it.</summary>
    public event EventHandler<WebViewLinkClickedEventArgs>? LinkClicked;

    /// <summary>
    /// "Continue anyway" was clicked on the engine's warning page for a URL the URL check flagged; unless a handler sets
    /// Handled, the view lets the person go on to it.
    /// </summary>
    public event EventHandler<WebViewUnsafeUrlContinueRequestedEventArgs>? UnsafeUrlContinueRequested;

    /// <summary>
    /// A script called alert, confirm or prompt, or the page asks whether to leave it (beforeunload): the page waits for the
    /// answer (<see cref="WebViewJavaScriptDialogEventArgs.Accept"/> or <see cref="WebViewJavaScriptDialogEventArgs.Dismiss"/>);
    /// without a handler the defaults apply (alert OK, confirm false, prompt null, beforeunload leave).
    /// </summary>
    public event EventHandler<WebViewJavaScriptDialogEventArgs>? JavaScriptDialogRequested;

    /// <summary>The engine reported a fault, or talking to the engine failed.</summary>
    public event EventHandler<WebViewErrorEventArgs>? Error;

    /// <summary>The page's renderer process died or stopped responding; the view shows its crash page with Reload.</summary>
    public event EventHandler<WebViewCrashedEventArgs>? Crashed;

    /// <summary>A console line of the page's scripts (console.log and the others, uncaught script errors).</summary>
    public event EventHandler<WebViewConsoleMessageEventArgs>? ConsoleMessageReceived;

    /// <summary>
    /// Every engine message of the view's page, before the core handles it: the core is the connection's one reader, so a host
    /// passes the messages on to other parts that talk to the same page (the DevTools inspector).
    /// </summary>
    public event EventHandler<EngineMessage>? EngineMessageReceived;

    /// <summary>
    /// A state property changed (<see cref="Source"/>, <see cref="Title"/>, <see cref="IsLoading"/>, <see cref="CanGoBack"/>,
    /// <see cref="CanGoForward"/>, <see cref="IsCrashed"/>, <see cref="ZoomFactor"/>, the scrollbar's range): the wrapper
    /// updates its own properties and controls.
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>A new <see cref="Frame"/> arrived: the wrapper copies it into its bitmap and redraws.</summary>
    public event EventHandler? FrameReceived;

    /// <summary>The page scrolled (<see cref="ScrollX"/>, <see cref="ScrollY"/>, the scrollbar's value).</summary>
    public event EventHandler? ScrollChanged;

    /// <summary>The page asks for another cursor (<see cref="Cursor"/>).</summary>
    public event EventHandler? CursorChanged;

    /// <summary>A copy in the page: the wrapper puts the text on its window's clipboard (the engine owns no clipboard).</summary>
    public event EventHandler<WebViewClipboardEventArgs>? CopyRequested;

    /// <summary>Ctrl+V on the page: the wrapper reads its window's clipboard and passes the text to <see cref="Paste"/>.</summary>
    public event EventHandler? PasteRequested;

    /// <summary>The engine's end of the channel; set it before reading starts. The host owns and disposes it.</summary>
    public IEngineConnection? Connection
    {
        get => _connection;
        set => _connection = value;
    }

    /// <summary>The id of the view's page on the connection (default 1); set it before the page is created.</summary>
    public PageId Page
    {
        get => _page;
        set => _page = value;
    }

    /// <summary>The current URL (the one navigated to, then the committed one).</summary>
    public string? Source { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public bool IsLoading { get; private set; }

    public bool CanGoBack { get; private set; }

    public bool CanGoForward { get; private set; }

    /// <summary>The page's renderer is gone (<see cref="PageCrashed"/>) and the view shows its crash page until Reload or a navigation.</summary>
    public bool IsCrashed { get; private set; }

    /// <summary>Why the page's renderer is gone, while <see cref="IsCrashed"/>.</summary>
    public PageCrashReason CrashReason { get; private set; }

    /// <summary>The crash page's heading, while <see cref="IsCrashed"/>.</summary>
    public string CrashHeading { get; private set; } = string.Empty;

    /// <summary>The crash page's text below the heading, while <see cref="IsCrashed"/>; its button calls <see cref="Reload"/>.</summary>
    public string CrashDetails { get; private set; } = string.Empty;

    /// <summary>The cursor the page asks for over the pointer's position.</summary>
    public CursorKind Cursor { get; private set; }

    /// <summary>The page's scroll offset in CSS px.</summary>
    public float ScrollX { get; private set; }

    /// <summary>The page's scroll offset in CSS px.</summary>
    public float ScrollY { get; private set; }

    /// <summary>The document's size in CSS px.</summary>
    public float DocumentWidth { get; private set; }

    /// <summary>The document's size in CSS px.</summary>
    public float DocumentHeight => _documentHeight;

    /// <summary>The vertical scrollbar: its range in CSS px, and its geometry, hit testing and dragging for drawn scrollbars.</summary>
    public WebViewScrollbar Scrollbar { get; }

    /// <summary>The page's accessibility tree, filled after <see cref="EnableAccessibility"/>.</summary>
    public AccessibilityMirror Accessibility { get; } = new();

    /// <summary>The latest frame (null before the first one).</summary>
    public WebViewFrame? Frame { get; private set; }

    /// <summary>The view's page area in view units (device-independent pixels), as the wrapper reported it.</summary>
    public double ViewportWidth => _view.Width;

    /// <summary>The view's page area in view units (device-independent pixels), as the wrapper reported it.</summary>
    public double ViewportHeight => _view.Height;

    /// <summary>Device pixels per view unit of the view's window (without zoom).</summary>
    public double Scale => _view.Scale;

    /// <summary>
    /// The page zoom (1 is 100 %), clamped to <see cref="MinZoomFactor"/> to <see cref="MaxZoomFactor"/>. It multiplies the
    /// device scale sent to the engine, so the viewport in CSS px shrinks or grows by it; the scroll position is kept
    /// proportionally.
    /// </summary>
    public double ZoomFactor
    {
        get => _zoomFactor;
        set
        {
            var zoom = Math.Clamp(value, MinZoomFactor, MaxZoomFactor);
            if (zoom == _zoomFactor)
            {
                return;
            }

            _zoomFactor = zoom;
            if (_documentHeight > 0)
            {
                _pendingScrollRatio = ScrollY / _documentHeight;
            }

            ReportViewport();
            UpdateScrollRange();
            OnStateChanged();
        }
    }

    /// <summary>The page exists in the engine (the core reported its first viewport).</summary>
    public bool IsPageCreated { get; private set; }

    internal NavigationHistory History => _history;

    /// <summary>The last frame message shown.</summary>
    internal FrameReady? LastFrame { get; private set; }

    /// <summary>Starts reading the connection's messages (the wrapper calls it when the view is shown).</summary>
    public void StartReading()
    {
        _context ??= SynchronizationContext.Current;
        if (_reading is null && _connection is { } connection)
        {
            _reading = new CancellationTokenSource();
            _ = ReadAsync(connection, _reading.Token);
        }
    }

    /// <summary>Stops reading the connection's messages (the wrapper calls it when the view is hidden or closed).</summary>
    public void StopReading()
    {
        _reading?.Cancel();
        _reading = null;
    }

    /// <summary>
    /// The size of the view's page area in view units and the window's device pixels per view unit. The first size creates
    /// the page and starts a navigation that waited for it, later ones resize it.
    /// </summary>
    public void SetViewport(double width, double height, double scale)
    {
        _view = (width, height, scale);
        ReportViewport();
        UpdateScrollRange();
        OnStateChanged();
    }

    /// <summary>Navigates to an absolute URL, as it is; a new history entry. Before the page exists it waits for it.</summary>
    public void Navigate(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        RememberHistory();
        _history.Push(url);
        OnHistoryChanged();
        SendNavigate(url);
    }

    public void GoBack() => Go(-1);

    public void GoForward() => Go(1);

    /// <summary>Navigates to the current URL again; after a crash this starts a new renderer for the page.</summary>
    public void Reload()
    {
        if (!IsPageCreated || (_history.Current is null && !IsCrashed))
        {
            return;
        }

        var crashed = IsCrashed;
        HideCrashPage();
        _currentNavigation = new NavigationId(++_nextNavigation);
        _navigationStarted = false;
        _historyOfNavigation = null;
        // A crashed page that never navigated comes back empty: no navigation follows, so it does not load.
        SetLoading(_history.Current is not null);
        Send(new Reload(_page, _currentNavigation));
        if (crashed)
        {
            // The reload starts a new renderer whose page knows no history yet.
            SendHistoryLength();
        }
    }

    /// <summary>Cancels the running navigation and outstanding loads.</summary>
    public void Stop()
    {
        if (!IsPageCreated)
        {
            return;
        }

        Send(new Stop(_page));
        SetLoading(false);
    }

    /// <summary>
    /// Asks the page whether it may be closed (#1271): its beforeunload may ask the person (<see cref="JavaScriptDialogRequested"/>).
    /// True: close it (the wrapper disposes the view or the connection); false: the person chose to stay. A page that does
    /// not exist yet, or crashed, may always be closed.
    /// </summary>
    public Task<bool> RequestCloseAsync()
    {
        if (!IsPageCreated || IsCrashed || _connection is null)
        {
            return Task.FromResult(true);
        }

        if (_closeRequest is { } running)
        {
            return running.Task;
        }

        var request = _closeRequest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Send(new RequestClose(_page));
        return request.Task;
    }

    /// <summary>Scrolls the page to a vertical offset in CSS px (the person moved the scrollbar).</summary>
    public void ScrollTo(double y) => Send(new ScrollTo(_page, 0, (float)y));

    /// <summary>A mouse or pen event of the view.</summary>
    public void SendPointer(WebViewPointerInput input) =>
        Send(new PointerInput(_page, input.Action, ToDevice(input.X), ToDevice(input.Y), input.Button, input.Buttons, input.Modifiers,
            input.TimestampMs));

    /// <summary>A wheel or touchpad scroll of the view.</summary>
    public void SendWheel(WebViewWheelInput input) =>
        Send(new WheelInput(_page, ToDevice(input.X), ToDevice(input.Y), (float)input.DeltaX, (float)input.DeltaY, input.Mode,
            input.Modifiers, input.TimestampMs));

    /// <summary>A key of the view; Ctrl+V also raises <see cref="PasteRequested"/>.</summary>
    public void SendKey(WebViewKeyInput input)
    {
        Send(new KeyInput(_page, input.Action, input.Key, input.Code, input.Modifiers, input.Repeat, input.TimestampMs));
        if (input is { Action: KeyAction.Down, Key: "v" } && input.Modifiers.HasFlag(Modifiers.Control))
        {
            PasteRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Committed text (typing, and the result of an IME composition) for the page's focused text field. The composition itself
    /// stays in the framework's IME: the host messages carry only committed text.
    /// </summary>
    public void SendText(string text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            Send(new TextInput(_page, text));
        }
    }

    /// <summary>The text of the window's clipboard after <see cref="PasteRequested"/>: the engine inserts it into the focused field.</summary>
    public void Paste(string text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            Send(new PasteText(_page, text));
        }
    }

    /// <summary>
    /// A screen reader reached the view: the core asks the engine for the accessibility tree and its updates and keeps
    /// <see cref="Accessibility"/> filled from now on.
    /// </summary>
    public void EnableAccessibility()
    {
        _accessibilityEnabled = true;
        if (IsPageCreated)
        {
            RequestAccessibilityTree();
        }
    }

    /// <summary>A screen reader acts on a node (focus, click, scroll into view).</summary>
    public void PerformAccessibilityAction(int node, AccessibilityAction action) =>
        Send(new Host.PerformAccessibilityAction(_page, node, action));

    /// <summary>A node's bounds (document CSS px) in the view's coordinates: scrolled and zoomed.</summary>
    public WebViewRect NodeBounds(AccessibilityNode node)
    {
        var zoom = _zoomFactor;
        return new WebViewRect((node.X - ScrollX) * zoom, (node.Y - ScrollY) * zoom, Math.Max(0, node.Width * zoom),
            Math.Max(0, node.Height * zoom));
    }

    /// <summary>Handles one message of the engine (the read loop calls it on the core's synchronisation context).</summary>
    internal async Task HandleAsync(EngineMessage message)
    {
        if (message.Page != _page)
        {
            return;
        }

        EngineMessageReceived?.Invoke(this, message);
        switch (message)
        {
            case Host.NavigationStarted started when started.Navigation == _currentNavigation:
                _navigationStarted = true;
                SetLoading(true);
                NavigationStarted?.Invoke(this, new WebViewNavigationEventArgs(started.Url));
                break;

            case Host.NavigationCommitted committed when committed.Navigation == _currentNavigation:
                _history.ReplaceCurrent(committed.Url);
                SetSource(committed.Url);
                NavigationCommitted?.Invoke(this, new WebViewNavigationEventArgs(committed.Url));
                break;

            case Host.NavigationFailed failed when failed.Navigation == _currentNavigation:
                // The engine shows its error page; Complete for it ends the loading state.
                if (failed.Error == NavigationError.Cancelled)
                {
                    SetLoading(false);
                    if (!_navigationStarted)
                    {
                        // Cancelled before it started: the page kept its document (beforeunload), so the history and the
                        // address go back to it.
                        KeepDocument();
                    }
                }

                NavigationFailed?.Invoke(this, new WebViewNavigationFailedEventArgs(failed.Url, failed.Error, failed.Message));
                break;

            case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == _currentNavigation:
                SetLoading(false);
                break;

            case Host.TitleChanged title:
                Title = title.Title;
                OnStateChanged();
                TitleChanged?.Invoke(this, new WebViewTitleChangedEventArgs(title.Title));
                break;

            case FrameReady frame:
                await ShowFrameAsync(frame);
                break;

            case Host.CursorChanged cursor:
                Cursor = cursor.Cursor;
                CursorChanged?.Invoke(this, EventArgs.Empty);
                break;

            case CopyToClipboard copy:
                CopyRequested?.Invoke(this, new WebViewClipboardEventArgs(copy.Text));
                break;

            // Pasting goes the other way: the wrapper answers PasteRequested with Paste, which sends PasteText.

            case ScrollPositionChanged scroll:
                ScrollX = scroll.X;
                ScrollY = scroll.Y;
                Scrollbar.Value = scroll.Y;
                ScrollChanged?.Invoke(this, EventArgs.Empty);
                break;

            case DocumentSizeChanged size:
                DocumentWidth = size.Width;
                _documentHeight = size.Height;
                UpdateScrollRange();
                OnStateChanged();
                break;

            case Host.LinkClicked link:
                var args = new WebViewLinkClickedEventArgs(link.Url);
                LinkClicked?.Invoke(this, args);
                if (!args.Handled)
                {
                    // Already an absolute URL (resolved by the engine).
                    Navigate(link.Url);
                }

                break;

            case Host.UnsafeUrlContinueRequested proceed:
                var proceedArgs = new WebViewUnsafeUrlContinueRequestedEventArgs(proceed.Url, proceed.Threat);
                UnsafeUrlContinueRequested?.Invoke(this, proceedArgs);
                if (!proceedArgs.Handled)
                {
                    // The warning page already holds the URL's history entry: the engine loads the document in its place.
                    Send(new ContinueToUnsafeUrl(_page, proceed.Url));
                }

                break;

            case UnsafeUrlBackRequested:
                // "Back to safety": the previous entry, or about:blank in place of the flagged one when there is none.
                if (CanGoBack)
                {
                    GoBack();
                }
                else
                {
                    _history.Replace("about:blank");
                    OnHistoryChanged();
                    SendNavigate("about:blank");
                }

                break;

            case NavigationRequested requested:
                RememberHistory();
                // A script set location: a new entry, or with Replace the current one replaced (location.replace, reload).
                if (requested.Replace)
                {
                    _history.Replace(requested.Url);
                }
                else
                {
                    _history.Push(requested.Url);
                }

                OnHistoryChanged();
                SendNavigate(requested.Url);
                break;

            case HistoryEntryChanged entry:
                // pushState, replaceState or a fragment navigation: the history and the address follow, nothing loads.
                _history.PushSameDocument(entry.Url, entry.State, entry.Replace);
                OnHistoryChanged();
                SetSource(entry.Url);
                break;

            case HistoryTraversalRequested traversal when traversal.Delta == 0:
                Reload();
                break;

            case HistoryTraversalRequested traversal:
                Go(traversal.Delta);
                break;

            case FormSubmitted form:
                RememberHistory();
                // A submitted form: a new history entry, loaded with the form's method and body (the engine resends a POST on reload).
                _history.Push(form.Url);
                OnHistoryChanged();
                SendNavigate(form.Url, form.Method, form.Body, form.ContentType);
                break;

            case AccessibilityTree tree when _accessibilityEnabled && tree.RequestId == _nextAccessibilityRequest:
                Accessibility.Apply(tree.Nodes, [], replace: true);
                break;

            case AccessibilityTreeChanged changed when _accessibilityEnabled:
                Accessibility.Apply(changed.Changed, changed.Removed, replace: false);
                break;

            case Host.JavaScriptDialogRequested dialog:
                var request = dialog.RequestId;
                var dialogArgs = new WebViewJavaScriptDialogEventArgs(dialog.Kind, dialog.Message, dialog.DefaultText, dialog.Origin,
                    (accepted, text) => Send(new JavaScriptDialogClosed(_page, request, accepted, text)));
                JavaScriptDialogRequested?.Invoke(this, dialogArgs);
                if (!dialogArgs.Handled)
                {
                    dialogArgs.AnswerDefault();
                }

                break;

            case CloseAllowed or CloseCancelled:
                var close = _closeRequest;
                _closeRequest = null;
                close?.TrySetResult(message is CloseAllowed);
                break;

            case ConsoleMessage line:
                ConsoleMessageReceived?.Invoke(this, new WebViewConsoleMessageEventArgs(line.Level, line.Text, line.Source, line.Line));
                break;

            case PageCrashed crashed:
                // A crashed page asks nothing any more: a waiting close may go on.
                CompleteCloseRequest();
                IsLoading = false;
                IsCrashed = true;
                CrashReason = crashed.Reason;
                CrashHeading = crashed.Reason == PageCrashReason.Unresponsive ? "This page is not responding" : "This page crashed";
                CrashDetails = $"{crashed.Message} Other pages keep running. Reload starts the page again.";
                OnStateChanged();
                Crashed?.Invoke(this, new WebViewCrashedEventArgs(crashed.Reason, crashed.Message));
                break;

            case EngineFault fault:
                SetLoading(false);
                Error?.Invoke(this, new WebViewErrorEventArgs($"The engine reported an error: {fault.Message}", null));
                break;
        }
    }

    /// <summary>
    /// Moves through the history: to an entry of the shown document with <see cref="PopState"/> (no load), to any other with a
    /// navigation. Nothing happens beyond the ends of the history.
    /// </summary>
    private void Go(int delta)
    {
        var before = _history.Save();
        if (_history.Go(delta) is not { } target)
        {
            return;
        }

        OnHistoryChanged();
        if (target.SameDocument && IsPageCreated && !IsCrashed)
        {
            SetSource(target.Entry.Url);
            Send(new PopState(_page, target.Entry.Url, target.Entry.State));
            return;
        }

        _historyBefore = before;
        SendNavigate(target.Entry.Url);
    }

    /// <summary>Copies the frame out of the engine's buffer, lets the wrapper show it and acks it.</summary>
    private async Task ShowFrameAsync(FrameReady frame)
    {
        var connection = _connection!;
        try
        {
            var pixels = connection.Frames.GetPixels(frame.Buffer);
            var rowBytes = frame.Width * 4;
            var target = Frame is { } last && last.Pixels.Length == rowBytes * frame.Height ? last.Pixels : new byte[rowBytes * frame.Height];
            for (var y = 0; y < frame.Height; y++)
            {
                pixels.Slice(y * frame.Buffer.Stride, rowBytes).CopyTo(target.AsSpan(y * rowBytes, rowBytes));
            }

            LastFrame = frame;
            Frame = new WebViewFrame(frame.FrameId, frame.Width, frame.Height, frame.DeviceScale, target);
            FrameReceived?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            await connection.SendAsync(new FrameAck(_page, frame.FrameId));
        }

        // The first frame laid out at the new zoom: its document size is known (sent before the frame), so the scroll
        // position goes back to the same share of the document.
        if (_pendingScrollRatio is { } ratio && frame.DeviceScale == _reportedViewport.Scale)
        {
            _pendingScrollRatio = null;
            Send(new ScrollTo(_page, 0, (float)(ratio * _documentHeight)));
        }
    }

    private async Task ReadAsync(IEngineConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in connection.ReadMessagesAsync(cancellationToken))
            {
                await OnContextAsync(async () =>
                {
                    try
                    {
                        await HandleAsync(message);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        RaiseError($"Handling {message.GetType().Name} failed: {exception.Message}", exception);
                    }
                });
            }

            // The connection ended: no answer to a waiting close can come any more.
            await OnContextAsync(() =>
            {
                CompleteCloseRequest();
                return Task.CompletedTask;
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            await OnContextAsync(() =>
            {
                CompleteCloseRequest();
                RaiseError($"Reading the engine's messages failed: {exception.Message}", exception);
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>Runs the work on the core's synchronisation context (directly when already there) and waits for it.</summary>
    private Task OnContextAsync(Func<Task> work)
    {
        if (_context is null || SynchronizationContext.Current == _context)
        {
            return work();
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Post(async _ =>
        {
            try
            {
                await work();
                done.SetResult();
            }
            catch (Exception exception)
            {
                done.SetException(exception);
            }
        }, null);
        return done.Task;
    }

    /// <summary>
    /// Sends the viewport (the page area's size in device pixels, the device scale times zoom) when it changed: the first one
    /// creates the page and starts a navigation that waited for it, later ones resize it.
    /// </summary>
    private void ReportViewport()
    {
        var scale = _view.Scale;
        var width = (int)Math.Ceiling(_view.Width * scale);
        var height = (int)Math.Ceiling(_view.Height * scale);
        var viewport = (width, height, (float)(scale * _zoomFactor));
        if (_connection is null || width <= 0 || height <= 0 || viewport == _reportedViewport)
        {
            return;
        }

        _reportedViewport = viewport;
        if (IsPageCreated)
        {
            Send(new Resize(_page, width, height, viewport.Item3));
            return;
        }

        IsPageCreated = true;
        Send(new CreatePage(_page, width, height, viewport.Item3));
        SendHistoryLength();
        if (_accessibilityEnabled)
        {
            RequestAccessibilityTree();
        }

        if (_pendingUrl is { } pending)
        {
            _pendingUrl = null;
            SendNavigate(pending);
        }
    }

    private void SendNavigate(string url, string? method = null, byte[]? body = null, string? contentType = null)
    {
        SetSource(url);
        if (!IsPageCreated)
        {
            _pendingUrl = url;
            return;
        }

        var crashed = IsCrashed;
        HideCrashPage();
        _currentNavigation = new NavigationId(++_nextNavigation);
        _navigationStarted = false;
        _historyOfNavigation = _historyBefore;
        _sourceOfNavigation = _historyBefore is { } saved && saved.Index >= 0 ? saved.Entries[saved.Index].Url : null;
        _historyBefore = null;
        SetLoading(true);
        Send(new Navigate(_page, _currentNavigation, url, method, body, contentType));
        if (crashed)
        {
            // The navigation starts a new renderer whose page knows no history yet.
            SendHistoryLength();
        }
    }

    /// <summary>Ends a waiting <see cref="RequestCloseAsync"/> with "close it": no answer of the page can come any more.</summary>
    private void CompleteCloseRequest()
    {
        var close = _closeRequest;
        _closeRequest = null;
        close?.TrySetResult(true);
    }

    /// <summary>Notes the history before a navigation changes it.</summary>
    private void RememberHistory() => _historyBefore = _history.Save();

    /// <summary>The page kept its document: the history and the address of before the navigation come back.</summary>
    private void KeepDocument()
    {
        if (_historyOfNavigation is not { } saved)
        {
            return;
        }

        _historyOfNavigation = null;
        _history.Restore(saved);
        OnHistoryChanged();
        if (_sourceOfNavigation is { } source)
        {
            SetSource(source);
        }
    }

    private void RequestAccessibilityTree() => Send(new GetAccessibilityTree(_page, ++_nextAccessibilityRequest));

    private void HideCrashPage()
    {
        if (IsCrashed)
        {
            IsCrashed = false;
            OnStateChanged();
        }
    }

    private void SetSource(string url)
    {
        if (Source != url)
        {
            Source = url;
            OnStateChanged();
        }
    }

    private void SetLoading(bool loading)
    {
        if (IsLoading != loading)
        {
            IsLoading = loading;
            OnStateChanged();
        }
    }

    private void OnHistoryChanged()
    {
        CanGoBack = _history.CanGoBack;
        CanGoForward = _history.CanGoForward;
        OnStateChanged();
        SendHistoryLength();
    }

    /// <summary>
    /// Tells the engine the history's length (history.length) after every change of the history (the engine counts a pushed
    /// entry on top until then, which is wrong after going back), and to a page the engine created anew (first or after a crash).
    /// </summary>
    private void SendHistoryLength()
    {
        if (IsPageCreated)
        {
            Send(new SetHistoryLength(_page, Math.Max(1, _history.Count)));
        }
    }

    /// <summary>The scrollbar works in CSS px: the viewport's height in CSS px is its height in view units divided by the zoom.</summary>
    private void UpdateScrollRange()
    {
        var viewport = _view.Height / _zoomFactor;
        Scrollbar.ViewportSize = viewport;
        Scrollbar.Maximum = Math.Max(0, _documentHeight - viewport);
        Scrollbar.LargeChange = viewport * 0.875;
        Scrollbar.SmallChange = 40;
    }

    /// <summary>View units to device pixels: the window's scale, without zoom (the engine divides by the device scale it got).</summary>
    private float ToDevice(double value) => (float)(value * _view.Scale);

    private void OnStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private void Send(HostMessage message)
    {
        if (_connection is { } connection)
        {
            _ = SendAsync(connection, message);
        }
    }

    private async Task SendAsync(IEngineConnection connection, HostMessage message)
    {
        try
        {
            await connection.SendAsync(message);
        }
        catch (Exception exception)
        {
            RaiseError($"Sending {message.GetType().Name} failed: {exception.Message}", exception);
        }
    }

    private void RaiseError(string message, Exception? exception) => Error?.Invoke(this, new WebViewErrorEventArgs(message, exception));
}
