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
    private readonly List<(Func<CdpFrame, bool> Match, TaskCompletionSource<CdpFrame> Waiter)> _frameWaiters = [];
    private long _currentNavigation;
    private string _url = "about:blank";
    private string _title = string.Empty;
    private string _loaderId = CdpBrowser.NewId();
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
    }

    public string Id { get; } = CdpBrowser.NewId();

    public PageId Page { get; }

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
        return new JsonObject
        {
            ["targetId"] = Id,
            ["type"] = "page",
            ["title"] = title,
            ["url"] = url,
            ["attached"] = false,
            ["canAccessOpener"] = false,
            ["browserContextId"] = _browser.Id,
        };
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

    /// <summary>Handles one engine message of this page; runs on the browser's pump.</summary>
    public async Task HandleAsync(EngineMessage message)
    {
        switch (message)
        {
            case NavigationCommitted committed:
                bool superseded;
                lock (_browser.Gate)
                {
                    superseded = committed.Navigation.Value != _currentNavigation;
                    if (!superseded)
                    {
                        _url = committed.Url;
                        _loaderId = _loaders.GetValueOrDefault(committed.Navigation.Value) ?? CdpBrowser.NewId();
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

                _browser.EmitPageEvent(this, "Page.frameNavigated", new JsonObject { ["frame"] = FrameJson(), ["type"] = "Navigation" });
                EmitLifecycle("init");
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
        string loaderId;
        lock (_browser.Gate)
        {
            loaderId = _loaderId;
        }

        _browser.EmitPageEvent(this, "Page.lifecycleEvent",
            new JsonObject { ["frameId"] = Id, ["loaderId"] = loaderId, ["name"] = name, ["timestamp"] = Timestamp() });
    }

    private static double Timestamp() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private static string Origin(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.GetLeftPart(UriPartial.Authority)
            : "://";

    private static string ErrorText(NavigationError error) => error switch
    {
        NavigationError.NameResolution => "net::ERR_NAME_NOT_RESOLVED",
        NavigationError.ConnectionFailed => "net::ERR_CONNECTION_REFUSED",
        NavigationError.Timeout => "net::ERR_TIMED_OUT",
        NavigationError.Tls => "net::ERR_SSL_PROTOCOL_ERROR",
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
