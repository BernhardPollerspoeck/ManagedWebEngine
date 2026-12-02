using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

namespace ManagedWebEngine.Host.Avalonia;

/// <summary>
/// Shows one page of an engine and offers navigation, the back/forward history, its events and zoom. Holds no engine: the
/// host passes an <see cref="IEngineConnection"/> in <see cref="Connection"/> before the view is shown. While the view is in
/// the visual tree it reads the connection's messages on the UI thread; every member must be used on the UI thread.
/// </summary>
public sealed class WebView : Control
{
    public const double MinZoomFactor = 0.25;

    public const double MaxZoomFactor = 5;

    public static readonly DirectProperty<WebView, string?> SourceProperty =
        AvaloniaProperty.RegisterDirect<WebView, string?>(nameof(Source), o => o.Source, (o, v) => o.Source = v);

    public static readonly DirectProperty<WebView, string> TitleProperty =
        AvaloniaProperty.RegisterDirect<WebView, string>(nameof(Title), o => o.Title);

    public static readonly DirectProperty<WebView, bool> IsLoadingProperty =
        AvaloniaProperty.RegisterDirect<WebView, bool>(nameof(IsLoading), o => o.IsLoading);

    public static readonly DirectProperty<WebView, bool> CanGoBackProperty =
        AvaloniaProperty.RegisterDirect<WebView, bool>(nameof(CanGoBack), o => o.CanGoBack);

    public static readonly DirectProperty<WebView, bool> CanGoForwardProperty =
        AvaloniaProperty.RegisterDirect<WebView, bool>(nameof(CanGoForward), o => o.CanGoForward);

    public static readonly DirectProperty<WebView, bool> IsCrashedProperty =
        AvaloniaProperty.RegisterDirect<WebView, bool>(nameof(IsCrashed), o => o.IsCrashed);

    public static readonly DirectProperty<WebView, double> ZoomFactorProperty =
        AvaloniaProperty.RegisterDirect<WebView, double>(nameof(ZoomFactor), o => o.ZoomFactor, (o, v) => o.ZoomFactor = v, 1);

    private readonly NavigationHistory _history = new();
    private readonly PageSurface _surface;
    private readonly ScrollBar _scrollBar = new() { Orientation = Orientation.Vertical, Minimum = 0, Maximum = 0, AllowAutoHide = false };
    private readonly Border _crashPage;
    private readonly TextBlock _crashHeading = new() { FontSize = 22, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _crashDetails = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)) };
    private PageId _page = new(1);
    private long _nextNavigation;
    private NavigationId _currentNavigation;
    private string? _pendingUrl;
    private (int Width, int Height, float Scale) _reportedViewport;
    private float _scrollY;
    private float _documentHeight;
    private double? _pendingScrollRatio;
    private CancellationTokenSource? _reading;
    private TopLevel? _topLevel;
    private string? _source;
    private string _title = string.Empty;
    private bool _isLoading;
    private bool _canGoBack;
    private bool _canGoForward;
    private bool _isCrashed;
    private double _zoomFactor = 1;

    public WebView()
    {
        Focusable = true;
        _surface = new PageSurface(Send, () => _ = PasteFromClipboardAsync()) { Page = _page };
        DockPanel.SetDock(_scrollBar, Dock.Right);
        var panel = new DockPanel();
        panel.Children.AddRange([_scrollBar, _surface]);

        // The crash page: over the last frame while the page's renderer is gone, until Reload.
        var reload = new Button { Content = "Reload", Margin = new Thickness(0, 8, 0, 0) };
        reload.Click += (_, _) => Reload();
        var crashContent = new StackPanel
        {
            MaxWidth = 520,
            Spacing = 8,
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        crashContent.Children.AddRange([_crashHeading, _crashDetails, reload]);
        _crashPage = new Border { Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5)), Child = crashContent, IsVisible = false };

        var root = new Panel();
        root.Children.AddRange([panel, _crashPage]);
        VisualChildren.Add(root);
        LogicalChildren.Add(root);

        _surface.SizeChanged += (_, _) =>
        {
            ReportViewport();
            UpdateScrollRange();
        };
        _scrollBar.Scroll += (_, e) => Send(new ScrollTo(_page, 0, (float)e.NewValue));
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

    /// <summary>The engine reported a fault, or talking to the engine failed.</summary>
    public event EventHandler<WebViewErrorEventArgs>? Error;

    /// <summary>The page's renderer process died or stopped responding; the view shows its crash page with Reload.</summary>
    public event EventHandler<WebViewCrashedEventArgs>? Crashed;

    /// <summary>A console line of the page's scripts (console.log and the others, uncaught script errors).</summary>
    public event EventHandler<WebViewConsoleMessageEventArgs>? ConsoleMessageReceived;

    /// <summary>
    /// Every engine message of the view's page, on the UI thread, before the view handles it: the view is the connection's
    /// one reader, so a host passes the messages on to other parts that talk to the same page (the DevTools inspector).
    /// </summary>
    public event EventHandler<EngineMessage>? EngineMessageReceived;

    /// <summary>The engine's end of the channel; set it before the view is shown. The host owns and disposes it.</summary>
    public IEngineConnection? Connection { get; set; }

    /// <summary>The id of the view's page on the connection (default 1); set it before the view is shown.</summary>
    public PageId Page
    {
        get => _page;
        set
        {
            _page = value;
            _surface.Page = value;
        }
    }

    /// <summary>The current URL (the one navigated to, then the committed one); setting it navigates.</summary>
    public string? Source
    {
        get => _source;
        set
        {
            if (value is not null && value != _source)
            {
                Navigate(value);
            }
        }
    }

    public string Title
    {
        get => _title;
        private set => SetAndRaise(TitleProperty, ref _title, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetAndRaise(IsLoadingProperty, ref _isLoading, value);
    }

    public bool CanGoBack
    {
        get => _canGoBack;
        private set => SetAndRaise(CanGoBackProperty, ref _canGoBack, value);
    }

    public bool CanGoForward
    {
        get => _canGoForward;
        private set => SetAndRaise(CanGoForwardProperty, ref _canGoForward, value);
    }

    /// <summary>The page's renderer is gone (<see cref="PageCrashed"/>) and the view shows its crash page until Reload or a navigation.</summary>
    public bool IsCrashed
    {
        get => _isCrashed;
        private set => SetAndRaise(IsCrashedProperty, ref _isCrashed, value);
    }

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
            if (!SetAndRaise(ZoomFactorProperty, ref _zoomFactor, Math.Clamp(value, MinZoomFactor, MaxZoomFactor)))
            {
                return;
            }

            if (_documentHeight > 0)
            {
                _pendingScrollRatio = _scrollY / _documentHeight;
            }

            ReportViewport();
            UpdateScrollRange();
        }
    }

    /// <summary>The page exists in the engine (the view reported its first viewport).</summary>
    internal bool IsPageCreated { get; private set; }

    internal NavigationHistory History => _history;

    /// <summary>The last frame shown.</summary>
    internal FrameReady? LastFrame { get; private set; }

    /// <summary>The page surface (the view without its scrollbar): the frames have its size in device pixels.</summary>
    internal Control Surface => _surface;

    /// <summary>Navigates to an absolute URL, as it is; a new history entry. Before the page exists it waits for it.</summary>
    public void Navigate(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        _history.Push(url);
        OnHistoryChanged();
        SendNavigate(url);
    }

    public void GoBack()
    {
        if (_history.GoBack() is { } url)
        {
            OnHistoryChanged();
            SendNavigate(url);
        }
    }

    public void GoForward()
    {
        if (_history.GoForward() is { } url)
        {
            OnHistoryChanged();
            SendNavigate(url);
        }
    }

    /// <summary>Navigates to the current URL again; after a crash this starts a new renderer for the page.</summary>
    public void Reload()
    {
        if (!IsPageCreated || (_history.Current is null && !IsCrashed))
        {
            return;
        }

        HideCrashPage();
        _currentNavigation = new NavigationId(++_nextNavigation);
        // A crashed page that never navigated comes back empty: no navigation follows, so it does not load.
        IsLoading = _history.Current is not null;
        Send(new Reload(_page, _currentNavigation));
    }

    /// <summary>Cancels the running navigation and outstanding loads.</summary>
    public void Stop()
    {
        if (!IsPageCreated)
        {
            return;
        }

        Send(new Stop(_page));
        IsLoading = false;
    }

    /// <summary>Focus on the view goes to its page surface, which takes the keys.</summary>
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (e.Source == this)
        {
            _surface.Focus();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.ScalingChanged += OnScalingChanged;
        }

        if (Connection is { } connection)
        {
            _reading = new CancellationTokenSource();
            _ = ReadAsync(connection, _reading.Token);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.ScalingChanged -= OnScalingChanged;
            _topLevel = null;
        }

        _reading?.Cancel();
        _reading = null;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Handles one message of the engine (the read loop calls it on the UI thread).</summary>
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
                IsLoading = true;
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
                    IsLoading = false;
                }

                NavigationFailed?.Invoke(this, new WebViewNavigationFailedEventArgs(failed.Url, failed.Error, failed.Message));
                break;

            case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == _currentNavigation:
                IsLoading = false;
                break;

            case Host.TitleChanged title:
                Title = title.Title;
                TitleChanged?.Invoke(this, new WebViewTitleChangedEventArgs(title.Title));
                break;

            case FrameReady frame:
                await ShowFrameAsync(frame);
                break;

            case CursorChanged cursor:
                _surface.SetCursor(cursor.Cursor);
                break;

            case CopyToClipboard copy:
                // The engine owns no clipboard: the copied selection goes on the clipboard of the view's window.
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                {
                    await clipboard.SetTextAsync(copy.Text);
                }

                break;

            // Pasting goes the other way: PasteFromClipboardAsync sends the clipboard's text as PasteText.

            case ScrollPositionChanged scroll:
                _scrollY = scroll.Y;
                _scrollBar.Value = scroll.Y;
                break;

            case DocumentSizeChanged size:
                _documentHeight = size.Height;
                UpdateScrollRange();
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

            case ConsoleMessage line:
                ConsoleMessageReceived?.Invoke(this, new WebViewConsoleMessageEventArgs(line.Level, line.Text, line.Source, line.Line));
                break;

            case PageCrashed crashed:
                IsLoading = false;
                IsCrashed = true;
                _crashHeading.Text = crashed.Reason == PageCrashReason.Unresponsive ? "This page is not responding" : "This page crashed";
                _crashDetails.Text = $"{crashed.Message} Other pages keep running. Reload starts the page again.";
                _crashPage.IsVisible = true;
                Crashed?.Invoke(this, new WebViewCrashedEventArgs(crashed.Reason, crashed.Message));
                break;

            case EngineFault fault:
                IsLoading = false;
                Error?.Invoke(this, new WebViewErrorEventArgs($"The engine reported an error: {fault.Message}", null));
                break;
        }
    }

    private async Task ShowFrameAsync(FrameReady frame)
    {
        try
        {
            LastFrame = frame;
            _surface.ShowFrame(frame, Connection!.Frames.GetPixels(frame.Buffer));
        }
        finally
        {
            await Connection!.SendAsync(new FrameAck(_page, frame.FrameId));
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
                try
                {
                    await HandleAsync(message);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    RaiseError($"Handling {message.GetType().Name} failed: {exception.Message}", exception);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            RaiseError($"Reading the engine's messages failed: {exception.Message}", exception);
        }
    }

    private void OnScalingChanged(object? sender, EventArgs e) => ReportViewport();

    /// <summary>
    /// Sends the viewport (the surface's size in device pixels, the device scale times zoom) when it changed: the first one
    /// creates the page and starts a navigation that waited for it, later ones resize it.
    /// </summary>
    private void ReportViewport()
    {
        var scale = _surface.Scale;
        var width = (int)Math.Ceiling(_surface.Bounds.Width * scale);
        var height = (int)Math.Ceiling(_surface.Bounds.Height * scale);
        var viewport = (width, height, (float)(scale * _zoomFactor));
        if (Connection is null || width <= 0 || height <= 0 || viewport == _reportedViewport)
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
        if (_pendingUrl is { } pending)
        {
            _pendingUrl = null;
            SendNavigate(pending);
        }
    }

    private void SendNavigate(string url)
    {
        SetSource(url);
        if (!IsPageCreated)
        {
            _pendingUrl = url;
            return;
        }

        HideCrashPage();
        _currentNavigation = new NavigationId(++_nextNavigation);
        IsLoading = true;
        Send(new Navigate(_page, _currentNavigation, url));
    }

    private void HideCrashPage()
    {
        IsCrashed = false;
        _crashPage.IsVisible = false;
    }

    private void SetSource(string url) => SetAndRaise(SourceProperty, ref _source, url);

    private void OnHistoryChanged()
    {
        CanGoBack = _history.CanGoBack;
        CanGoForward = _history.CanGoForward;
    }

    /// <summary>The scrollbar works in CSS px: the viewport's height in CSS px is its height in DIPs divided by the zoom.</summary>
    private void UpdateScrollRange()
    {
        var viewport = _surface.Bounds.Height / _zoomFactor;
        _scrollBar.ViewportSize = viewport;
        _scrollBar.Maximum = Math.Max(0, _documentHeight - viewport);
        _scrollBar.LargeChange = viewport * 0.875;
        _scrollBar.SmallChange = 40;
    }

    /// <summary>
    /// Ctrl+V on the page: the text on the window's clipboard goes to the engine as <see cref="PasteText"/> (the engine owns no
    /// clipboard, as for <see cref="CopyToClipboard"/>); the engine inserts it into the focused text field.
    /// </summary>
    private async Task PasteFromClipboardAsync()
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard && await clipboard.TryGetTextAsync() is { Length: > 0 } text)
            {
                Send(new PasteText(_page, text));
            }
        }
        catch (Exception exception)
        {
            RaiseError($"Reading the clipboard failed: {exception.Message}", exception);
        }
    }

    private void Send(HostMessage message)
    {
        if (Connection is { } connection)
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
