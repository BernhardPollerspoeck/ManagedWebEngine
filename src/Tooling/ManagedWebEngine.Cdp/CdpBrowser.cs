using System.Net.WebSockets;
using System.Text.Json.Nodes;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Cdp;

/// <summary>
/// The browser behind the server: the targets (one engine page each), the connected clients and the pump that routes the
/// engine's messages to the targets. Its state is guarded by one lock; clients send through their own queues.
/// </summary>
internal sealed class CdpBrowser : IAsyncDisposable
{
    public const string Product = "ManagedWebEngine/0.1";
    public const string ProtocolVersion = "1.3";

    private readonly Dictionary<string, CdpTarget> _targets = [];
    private readonly Dictionary<PageId, CdpTarget> _pages = [];
    private readonly List<CdpClient> _clients = [];
    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int _width;
    private readonly int _height;
    private int _nextPage;
    private long _nextId;
    private Task _pump = Task.CompletedTask;

    public CdpBrowser(IEngineConnection engine, int width, int height, string userAgent)
    {
        Engine = engine;
        UserAgent = userAgent;
        _width = width;
        _height = height;
    }

    public IEngineConnection Engine { get; }

    /// <summary>The user agent Browser.getVersion and /json/version report (<see cref="CdpServerOptions.UserAgent"/>).</summary>
    public string UserAgent { get; }

    public string Id { get; } = NewId();

    public Lock Gate { get; } = new();

    public Task Closed => _closed.Task;

    public static string NewId() => Guid.NewGuid().ToString("N").ToUpperInvariant();

    public long NextId() => Interlocked.Increment(ref _nextId);

    /// <summary>
    /// Browser.setDownloadBehavior (#1272): "allow" saves a download under its suggested name, "allowAndName" under its guid
    /// (as Playwright asks), both into the folder; anything else, and no call, refuses downloads. The client that set it gets
    /// Browser.downloadWillBegin and Browser.downloadProgress.
    /// </summary>
    public (string Behavior, string? Path, CdpClient Client)? DownloadBehavior { get; set; }

    /// <summary>Sends a Browser domain event of a download to the client that set the download behavior.</summary>
    public void EmitDownloadEvent(string method, JsonObject parameters)
    {
        lock (Gate)
        {
            DownloadBehavior?.Client.SendEvent(method, parameters, sessionId: null);
        }
    }

    public void Start() => _pump = PumpAsync(_stopping.Token);

    public void Close() => _closed.TrySetResult();

    public CdpTarget? FindTarget(string id)
    {
        lock (Gate)
        {
            return _targets.GetValueOrDefault(id);
        }
    }

    public List<CdpTarget> Targets()
    {
        lock (Gate)
        {
            return [.. _targets.Values];
        }
    }

    public async Task<CdpTarget> CreateTargetAsync(string url, int? width, int? height)
    {
        CdpTarget target;
        lock (Gate)
        {
            target = new CdpTarget(this, new PageId(++_nextPage), width is > 0 ? width.Value : _width, height is > 0 ? height.Value : _height);
            _targets[target.Id] = target;
            _pages[target.Page] = target;
        }

        await Engine.SendAsync(new CreatePage(target.Page, target.DeviceWidth, target.DeviceHeight, 1)).ConfigureAwait(false);
        BroadcastToDiscovering("Target.targetCreated", new JsonObject { ["targetInfo"] = target.InfoJson() });
        List<CdpClient> attaching;
        lock (Gate)
        {
            attaching = [.. _clients.Where(c => c.AutoAttaches)];
        }

        attaching.ForEach(client => client.AttachSession(target));
        await target.StartNavigationAsync(url).ConfigureAwait(false);
        return target;
    }

    public async Task<bool> CloseTargetAsync(string id)
    {
        CdpTarget? target;
        List<CdpClient> clients;
        lock (Gate)
        {
            if (!_targets.Remove(id, out target))
            {
                return false;
            }

            _pages.Remove(target.Page);
            clients = [.. _clients];
        }

        target.Close();
        await Engine.SendAsync(new ClosePage(target.Page)).ConfigureAwait(false);
        foreach (var client in clients)
        {
            client.Detach(target);
        }

        BroadcastToDiscovering("Target.targetDestroyed", new JsonObject { ["targetId"] = id });
        return true;
    }

    /// <summary>Sends an event to every client that asked for target discovery.</summary>
    public void BroadcastToDiscovering(string method, JsonObject parameters)
    {
        lock (Gate)
        {
            foreach (var client in _clients.Where(c => c.DiscoversTargets))
            {
                client.SendEvent(method, (JsonObject)parameters.DeepClone(), sessionId: null);
            }
        }
    }

    /// <summary>Sends a Page domain event to every session attached to the target that enabled the Page domain.</summary>
    public void EmitPageEvent(CdpTarget target, string method, JsonObject parameters)
    {
        lock (Gate)
        {
            foreach (var client in _clients)
            {
                client.EmitPageEvent(target, method, parameters);
            }
        }
    }

    public async Task RunClientAsync(WebSocket socket, CdpTarget? pageTarget, CancellationToken cancellationToken)
    {
        var client = new CdpClient(this, socket, pageTarget);
        lock (Gate)
        {
            _clients.Add(client);
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopping.Token);
            await client.RunAsync(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (Gate)
            {
                _clients.Remove(client);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        try
        {
            await _pump.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        _stopping.Dispose();
    }

    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        await foreach (var message in Engine.ReadMessagesAsync(cancellationToken).ConfigureAwait(false))
        {
            CdpTarget? target;
            lock (Gate)
            {
                target = _pages.GetValueOrDefault(message.Page);
            }

            if (target is not null)
            {
                await target.HandleAsync(message).ConfigureAwait(false);
            }
            else if (message is FrameReady frame)
            {
                // A frame of a page that is being closed: give its buffer back.
                await Engine.SendAsync(new FrameAck(frame.Page, frame.FrameId), cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
