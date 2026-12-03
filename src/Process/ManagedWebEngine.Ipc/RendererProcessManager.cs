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
/// Known gap until the network process exists: every renderer has its own cookie jar and HTTP cache, so pages do not share
/// cookies or cached responses, and a restarted page starts with empty ones.
/// </remarks>
public sealed class RendererProcessManager : IEngineConnection, IFrameBuffers
{
    private readonly Channel<EngineMessage> _toHost =
        Channel.CreateUnbounded<EngineMessage>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _lock = new();
    private readonly Dictionary<PageId, PageState> _pages = [];
    private readonly Dictionary<int, (Renderer Renderer, long FrameId, FrameBufferHandle Handle)> _buffers = [];
    private readonly List<Task> _running = [];
    private readonly string _rendererPath;
    private readonly string[] _rendererArguments;
    private readonly RendererProcessOptions _options;
    private readonly NetworkProcess _network;
    private int _nextBuffer;
    private bool _disposed;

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
        _rendererArguments = [.. rendererArguments ?? []];
        _options = options ?? new RendererProcessOptions { HeartbeatInterval = TimeSpan.FromSeconds(1) };
        _network = NetworkProcess.Start(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rendererPath))!, "ManagedWebEngine.Network.dll"),
            allowedIdentity: _options.Sandbox?.ChannelIdentity);
    }

    public IFrameBuffers Frames => this;

    /// <summary>The id of the page's renderer process, or null while it starts, after it crashed or for an unknown page.</summary>
    public int? GetProcessId(PageId page)
    {
        lock (_lock)
        {
            return _pages.TryGetValue(page, out var state) && !state.Crashed ? state.Current.Connection?.ProcessId : null;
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
                    break;
                case SetProxy proxy:
                    page.Create = page.Create with { Proxy = proxy.Proxy };
                    break;
                case Navigate navigate:
                    page.Url = navigate.Url;
                    break;
                case SetInspectorEnabled inspector:
                    page.InspectorEnabled = inspector.Enabled;
                    page.InspectMode &= inspector.Enabled;
                    break;
                case SetInspectMode mode:
                    page.InspectMode = mode.Enabled;
                    break;
                case ClosePage:
                    _pages.Remove(message.Page);
                    DropBuffers(page.Current);
                    page.Current.End();
                    return ValueTask.CompletedTask;
                case FrameAck ack:
                    foreach (var (index, _) in _buffers.Where(b => b.Value.Renderer.Page == ack.Page && b.Value.FrameId == ack.FrameId).ToList())
                    {
                        _buffers.Remove(index);
                    }

                    break;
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
                    Start(page, page.Url is { } url ? [new Navigate(page.Create.Page, reload.Navigation, url)] : []);
                    break;
                case Navigate navigate:
                    Start(page, [navigate]);
                    break;
                case GetPageText or SerializeDocument or GetAccessibilityTree or GetDomChildren or GetNodeStyles or GetBoxModel:
                    // A request gets an answer instead of silence; input and the rest wait for the reload.
                    _toHost.Writer.TryWrite(new EngineFault(message.Page, page.CrashMessage!));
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
        (Renderer Renderer, long FrameId, FrameBufferHandle Handle) buffer;
        lock (_lock)
        {
            if (!_buffers.TryGetValue(handle.BufferIndex, out buffer))
            {
                throw new ArgumentException($"No frame buffer {handle.BufferIndex}: it was acknowledged or its renderer is gone.", nameof(handle));
            }
        }

        return buffer.Renderer.Connection!.Frames.GetPixels(buffer.Handle);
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

    // Called under _lock: a new renderer process for the page, which gets CreatePage first and then the queued messages. After
    // a crash the new engine also gets the inspector state of the old one; the host's inspector hears that the old document
    // (and every node id of it) is gone, so it asks again.
    private void Start(PageState page, HostMessage[] first)
    {
        var renderer = new Renderer(page.Create.Page);
        var id = page.Create.Page;
        page.Current = renderer;
        page.Crashed = false;
        page.CrashMessage = null;
        HostMessage[] restore =
        [
            .. page.InspectorEnabled ? [new SetInspectorEnabled(id, true)] : Array.Empty<HostMessage>(),
            .. page.InspectMode ? [new SetInspectMode(id, true)] : Array.Empty<HostMessage>(),
        ];
        foreach (var message in (HostMessage[])[page.Create, .. restore, .. first])
        {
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
            connection = await Task.Run(() => IpcEngineConnection.Start(_rendererPath, _rendererArguments, options: _options, network: _network)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or Win32Exception or InvalidOperationException)
        {
            Crash(renderer, PageCrashReason.Exited, $"The renderer process did not start: {exception.Message}");
            return;
        }

        lock (_lock)
        {
            renderer.Connection = connection;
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

    private async Task ReadAsync(Renderer renderer, IpcEngineConnection connection)
    {
        await foreach (var message in connection.ReadMessagesAsync().ConfigureAwait(false))
        {
            if (message is EngineFault fault && connection.LostReason == fault.Message)
            {
                Crash(renderer, connection.IsUnresponsive ? PageCrashReason.Unresponsive : PageCrashReason.Exited, fault.Message);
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
                    case FrameReady frame:
                        var index = _nextBuffer++ & int.MaxValue;
                        _buffers[index] = (renderer, frame.FrameId, frame.Buffer);
                        _toHost.Writer.TryWrite(frame with { Buffer = frame.Buffer with { BufferIndex = index } });
                        continue;
                    case NavigationCommitted committed:
                        page.Url = committed.Url;
                        break;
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
            DropBuffers(renderer);
            _toHost.Writer.TryWrite(new PageCrashed(renderer.Page, reason, message));
        }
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

        public Renderer Current { get; set; } = null!;

        public bool Crashed { get; set; }

        public string? CrashMessage { get; set; }

        /// <summary>The host's inspector is on (<see cref="SetInspectorEnabled"/>), and in inspect mode (<see cref="SetInspectMode"/>).</summary>
        public bool InspectorEnabled { get; set; }

        public bool InspectMode { get; set; }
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
