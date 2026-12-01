using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ManagedWebEngine.Host.Demo;

/// <summary>Receives a frame's pixels (BGRA8 premultiplied); the buffer is valid only during the call.</summary>
internal delegate void FrameHandler(FrameReady frame, ReadOnlySpan<byte> pixels);

/// <summary>
/// The window's state and navigation logic, without any Avalonia type: the address bar, the back/forward history, the
/// loading state and the title. Talks to the engine through the host messages only. Every member runs on one thread
/// (the UI thread); <see cref="RunAsync"/> reads the engine's messages there. <paramref name="setClipboardText"/> puts
/// copied text on the system clipboard (the engine's <see cref="CopyToClipboard"/>); without it copying does nothing.
/// </summary>
internal sealed class BrowserViewModel(IEngineConnection connection, Func<string, Task>? setClipboardText = null)
    : INotifyPropertyChanged
{
    public const string ProductName = "ManagedWebEngine Demo";

    private readonly NavigationHistory _history = new();
    private long _nextNavigation;
    private NavigationId _currentNavigation;
    private string? _pendingUrl;
    private string _address = string.Empty;
    private string _title = string.Empty;
    private bool _isLoading;
    private string? _error;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>A frame arrived; it is acknowledged right after the handler returns.</summary>
    public event FrameHandler? FrameArrived;

    public event Action<CursorKind>? CursorChanged;

    /// <summary>The scroll position in CSS px.</summary>
    public event Action<float, float>? ScrollChanged;

    /// <summary>The document's scrollable size in CSS px.</summary>
    public event Action<float, float>? DocumentSizeChanged;

    public PageId Page { get; } = new(1);

    public IEngineConnection Connection => connection;

    public bool IsPageCreated { get; private set; }

    public string Address
    {
        get => _address;
        set => Set(ref _address, value);
    }

    public string Title
    {
        get => _title;
        private set
        {
            if (Set(ref _title, value))
            {
                OnPropertyChanged(nameof(WindowTitle));
            }
        }
    }

    public string WindowTitle => string.IsNullOrWhiteSpace(_title) ? ProductName : $"{_title.Trim()} - {ProductName}";

    public bool IsLoading
    {
        get => _isLoading;
        private set => Set(ref _isLoading, value);
    }

    /// <summary>A message for the person about an unexpected error, or null.</summary>
    public string? Error
    {
        get => _error;
        set => Set(ref _error, value);
    }

    public bool CanGoBack => _history.CanGoBack;

    public bool CanGoForward => _history.CanGoForward;

    internal NavigationHistory History => _history;

    /// <summary>
    /// The page view's size in device pixels and its scale: the first call creates the page and starts the first
    /// navigation (<paramref name="startUrl"/>), later calls resize it.
    /// </summary>
    public async Task SetViewportAsync(int width, int height, float scale, string? startUrl)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (IsPageCreated)
        {
            await connection.SendAsync(new Resize(Page, width, height, scale));
            return;
        }

        IsPageCreated = true;
        await connection.SendAsync(new CreatePage(Page, width, height, scale));
        if (_pendingUrl is { } pending)
        {
            _pendingUrl = null;
            await SendNavigateAsync(pending);
        }
        else if (startUrl is not null)
        {
            await NavigateAsync(startUrl);
        }
    }

    /// <summary>Navigates to what was typed (normalised); false if there is nothing to navigate to.</summary>
    public async Task<bool> NavigateAsync(string input)
    {
        if (AddressNormalizer.Normalize(input) is not { } url)
        {
            return false;
        }

        _history.Push(url);
        OnHistoryChanged();
        await SendNavigateAsync(url);
        return true;
    }

    public async Task GoBackAsync()
    {
        if (_history.GoBack() is { } url)
        {
            OnHistoryChanged();
            await SendNavigateAsync(url);
        }
    }

    public async Task GoForwardAsync()
    {
        if (_history.GoForward() is { } url)
        {
            OnHistoryChanged();
            await SendNavigateAsync(url);
        }
    }

    public async Task ReloadAsync()
    {
        if (!IsPageCreated || _history.Current is null)
        {
            return;
        }

        _currentNavigation = new NavigationId(++_nextNavigation);
        IsLoading = true;
        await connection.SendAsync(new Reload(Page, _currentNavigation));
    }

    /// <summary>Reads the engine's messages until the connection ends or <paramref name="cancellationToken"/> fires.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await foreach (var message in connection.ReadMessagesAsync(cancellationToken))
        {
            try
            {
                await HandleAsync(message);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DemoLog.Error($"Handling {message.GetType().Name} failed.", exception);
                Error = $"Unexpected error: {exception.Message}";
            }
        }
    }

    internal async Task HandleAsync(EngineMessage message)
    {
        switch (message)
        {
            case NavigationStarted started when started.Navigation == _currentNavigation:
                IsLoading = true;
                break;

            case NavigationCommitted committed when committed.Navigation == _currentNavigation:
                _history.ReplaceCurrent(committed.Url);
                Address = committed.Url;
                break;

            case NavigationFailed failed when failed.Navigation == _currentNavigation:
                // The engine shows its error page; Complete for it ends the loading state.
                if (failed.Error == NavigationError.Cancelled)
                {
                    IsLoading = false;
                }

                break;

            case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == _currentNavigation:
                IsLoading = false;
                break;

            case TitleChanged title:
                Title = title.Title;
                break;

            case FrameReady frame:
                try
                {
                    FrameArrived?.Invoke(frame, connection.Frames.GetPixels(frame.Buffer));
                }
                finally
                {
                    await connection.SendAsync(new FrameAck(Page, frame.FrameId));
                }

                break;

            case Host.CursorChanged cursor:
                CursorChanged?.Invoke(cursor.Cursor);
                break;

            case ScrollPositionChanged scroll:
                ScrollChanged?.Invoke(scroll.X, scroll.Y);
                break;

            case Host.DocumentSizeChanged size:
                DocumentSizeChanged?.Invoke(size.Width, size.Height);
                break;

            case LinkClicked link:
                // Already an absolute URL (resolved by the engine): no address-bar normalisation.
                _history.Push(link.Url);
                OnHistoryChanged();
                await SendNavigateAsync(link.Url);
                break;

            case CopyToClipboard copy when setClipboardText is not null:
                await setClipboardText(copy.Text);
                break;

            case EngineFault fault:
                DemoLog.Error($"Engine fault: {fault.Message}");
                Error = $"The engine reported an error: {fault.Message}";
                IsLoading = false;
                break;
        }
    }

    private async Task SendNavigateAsync(string url)
    {
        Address = url;
        Error = null;
        if (!IsPageCreated)
        {
            _pendingUrl = url;
            return;
        }

        _currentNavigation = new NavigationId(++_nextNavigation);
        IsLoading = true;
        await connection.SendAsync(new Navigate(Page, _currentNavigation, url));
    }

    private void OnHistoryChanged()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
