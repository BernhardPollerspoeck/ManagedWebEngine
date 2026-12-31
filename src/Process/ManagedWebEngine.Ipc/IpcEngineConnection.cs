using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using ManagedWebEngine.Host;
using ManagedWebEngine.Sandbox;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The host's end of the message channel to an engine in its own process (the renderer program): the same
/// <see cref="IEngineConnection"/> as in-process. Messages travel as length-prefixed JSON over a named pipe (Windows) or a
/// Unix domain socket (Linux); frames are read from shared memory. When the renderer ends unexpectedly, every page the host
/// created gets an <see cref="EngineFault"/>, and so does every later message to a page, so the host never waits forever.
/// With a heartbeat (<see cref="RendererProcessOptions.HeartbeatInterval"/>) a renderer that stops answering is ended and
/// treated the same way.
/// </summary>
public sealed class IpcEngineConnection : IEngineConnection
{
    private readonly Channel<EngineMessage> _toHost =
        Channel.CreateUnbounded<EngineMessage>(new UnboundedChannelOptions { SingleReader = true });
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Lock _lock = new();
    private readonly HashSet<PageId> _pages = [];
    private readonly Stream _stream;
    private readonly Process? _process;
    private readonly string _sessionDirectory;
    private readonly NetworkProcess? _ownedNetwork;
    private readonly SharedFrameReader _frames;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _reader;
    private readonly Task _heartbeat;
    private readonly IDisposable? _limits;
    private readonly Stream? _broker;
    private readonly Stream? _frameDescriptors;
    private readonly NetworkProcess _network;
    // The sandboxed renderer's token at the network process: the folders of the files the host opens are granted to it.
    private readonly string? _token;
    private readonly Task _brokering;

    // The renderer's way to the GPU process (#1222) and the media process (#1486): null with both in the renderer's own process.
    private readonly Stream? _processBroker;
    private readonly Task _processBrokering;

    // getUserMedia out of process (#1506): the media process opens the system's devices for this renderer only by the host's
    // grant of their kind to its capture token, given when the host allows a page of it the camera or the microphone and
    // taken back when a page of it commits a navigation or the host stops its capture; the renderer's open capture requests
    // (their kinds, by page and request id) until then.
    private readonly MediaProcess? _media;
    private readonly string _captureToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
    private readonly ConcurrentDictionary<(PageId Page, long RequestId), PermissionKind[]> _captureRequests = new();

    // The host's URL check (#1487), which the renderer asks over this connection; null when the renderer checks nothing.
    private readonly ManagedWebEngine.UrlCheck.IUrlCheck? _urlCheck;

    // The renderer's URL check questions the host's check works on (#1487), at most MaxOpenUrlChecks at once.
    private const int MaxOpenUrlChecks = 16;
    private int _openUrlChecks;
    // Whether the fallback warnings were written, per sandbox profile (the renderer's, the network's and the GPU process's).
    private static readonly int[] _warned = new int[3];
    private static readonly int[] _landlockWarned = new int[3];
    private long _lastReply = Stopwatch.GetTimestamp();
    private volatile bool _serving;
    private string? _lost;
    private bool _disposed;

    private IpcEngineConnection(Stream stream, Process? process, string sessionDirectory, RendererProcessOptions? options,
        IDisposable? limits, NetworkProcess? ownedNetwork, SandboxLevel sandbox, bool landlock, NetworkStream? broker, NetworkProcess network,
        NetworkStream? frameDescriptors, Stream? processBroker = null, GpuProcess? gpu = null, MediaProcess? media = null)
    {
        Landlock = landlock;
        _urlCheck = options?.UrlCheck;
        _processBroker = processBroker;
        _media = media;
        _processBrokering = processBroker is null || (gpu is null && media is null) ? Task.CompletedTask
            : Task.Run(() => ProcessBroker.ServeAsync(processBroker, gpu, media, _stop.Token, _captureToken));
        _network = network;
        _token = broker is null ? null : Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        _frameDescriptors = frameDescriptors;
        Sandbox = sandbox;
        _broker = broker;
        _brokering = broker is null ? Task.CompletedTask : Task.Run(() => NetworkBroker.ServeAsync(broker, network, _token!, _stop.Token));
        _stream = stream;
        _process = process;
        _sessionDirectory = sessionDirectory;
        _limits = limits;
        _ownedNetwork = ownedNetwork;
        _frames = new SharedFrameReader(sessionDirectory, frameDescriptors?.Socket);
        _reader = Task.Run(ReadLoopAsync);
        _heartbeat = options?.HeartbeatInterval is { } interval
            ? Task.Run(() => HeartbeatLoopAsync(interval, options.HeartbeatTimeout))
            : Task.CompletedTask;
    }

    /// <summary>
    /// What the renderer's BroadcastChannels post for the channels of other renderers (#1487); set by the process manager,
    /// which passes it on. Called on the connection's reading thread.
    /// </summary>
    internal Action<BroadcastPosted>? Broadcast { get; set; }

    /// <summary>
    /// What the renderer posts of its localStorage changes for the other renderers' storage events (#1565); set by the process
    /// manager, like <see cref="Broadcast"/>.
    /// </summary>
    internal Action<StorageChangePosted>? StorageChange { get; set; }

    /// <summary>Why the renderer is gone (the message of the faults it caused), or null while it runs.</summary>
    public string? LostReason
    {
        get
        {
            lock (_lock)
            {
                return _lost;
            }
        }
    }

    /// <summary>How far the renderer is sandboxed (on Linux; see <see cref="RendererProcessOptions.LinuxSandbox"/>).</summary>
    public SandboxLevel Sandbox { get; }

    /// <summary>
    /// Whether the sandboxed renderer runs under a Landlock ruleset (Linux 5.13 and later, at either sandbox level): it reads
    /// only the system folders, the runtime, its own folder, its session folder, /proc, the system's font cache and the
    /// devices null, zero, random and urandom, and writes nowhere.
    /// </summary>
    public bool Landlock { get; }

    /// <summary>The renderer was ended because it did not answer its heartbeat in time.</summary>
    public bool IsUnresponsive { get; private set; }

    /// <summary>
    /// The renderer ran out of memory and ended (#1466): its exit code is <see cref="IpcEngineServer.OutOfMemoryExitCode"/>,
    /// which the renderer program gives when an allocation fails under its memory limit (job object or RLIMIT_DATA).
    /// </summary>
    public bool IsOutOfMemory { get; private set; }

    public IFrameBuffers Frames => _frames;

    /// <summary>The renderer's process id.</summary>
    public int ProcessId => _process?.Id ?? throw new InvalidOperationException("The connection has no process.");

    /// <summary>
    /// Starts the renderer program with <paramref name="rendererArguments"/> and waits until it connected.
    /// <paramref name="rendererPath"/> is its .dll or its executable (apphost). The renderer's executable next to the .dll is
    /// preferred when the renderer is self-contained (a published bundle, no dotnet needed) or when this process does not run
    /// on the dotnet host; otherwise the .dll runs on this process's dotnet host. Throws <see cref="IOException"/> if the
    /// renderer ends or does not connect within <paramref name="connectTimeout"/> (default 30 s).
    /// The renderer has no network of its own: all its requests, cookies and cache go through <paramref name="network"/>, the
    /// engine's network process, which several connections (renderers) may share. Without one, the connection starts its own
    /// from the network program next to the renderer (ManagedWebEngine.Network) and ends it on dispose.
    /// </summary>
    /// <param name="options">The heartbeat and the memory limit of the renderer; none of them without.</param>
    public static IpcEngineConnection Start(string rendererPath, IEnumerable<string>? rendererArguments = null,
        TimeSpan? connectTimeout = null, RendererProcessOptions? options = null, NetworkProcess? network = null, GpuProcess? gpu = null,
        MediaProcess? media = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(rendererPath);
        var start = RendererStartInfo(rendererPath);
        var processSandbox = options?.Sandbox;
        var ownedNetwork = network is null
            ? NetworkProcess.Start(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rendererPath))!, "ManagedWebEngine.Network.dll"), connectTimeout,
                processSandbox?.ChannelIdentity, options?.CookieFolder, options?.UserAgent, options?.CacheFolder, options?.CacheMaxBytes,
                options?.LinuxSandbox, options?.StorageFolder, options?.IndexedDbFolder)
            : null;
        var sessionDirectory = CreateSessionDirectory();
        var endpoint = IpcTransport.NewEndpoint(sessionDirectory);
        // A sandboxed renderer on Windows may not open the host's pipe by name: it inherits the connected client end instead.
        NamedPipeServerStream? handedServer = null;
        NamedPipeClientStream? handedClient = null;
        if (processSandbox is not null && OperatingSystem.IsWindows())
        {
            (handedServer, handedClient) = IpcTransport.CreateInheritablePair(endpoint);
        }

        var networkEndpoint = (network ?? ownedNetwork)!.Endpoint;
        SandboxLevel sandbox;
        bool landlock;
        try
        {
            sandbox = ChooseSandbox(rendererPath, start, options?.LinuxSandbox ?? new SandboxOptions());
            landlock = sandbox != SandboxLevel.None && ChooseLandlock(rendererPath);
        }
        catch
        {
            handedClient?.Dispose();
            handedServer?.Dispose();
            ownedNetwork?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            TryDelete(sessionDirectory);
            throw;
        }

        var brokerEndpoint = sandbox == SandboxLevel.None ? null : IpcTransport.NewEndpoint(sessionDirectory, "broker.sock");
        var framesEndpoint = sandbox == SandboxLevel.None ? null : IpcTransport.NewEndpoint(sessionDirectory, "frames.sock");
        // The process broker hands out the GPU process (#1222) and the media process (#1486).
        var processBrokerEndpoint = gpu is null && media is null ? null : IpcTransport.NewEndpoint(sessionDirectory, "processes.sock");
        // Its process broker likewise: the sandboxed renderer inherits the connected client end of a pipe pair.
        NamedPipeServerStream? processBrokerHandedServer = null;
        NamedPipeClientStream? processBrokerHandedClient = null;
        if (processBrokerEndpoint is not null && handedClient is not null && OperatingSystem.IsWindows())
        {
            try
            {
                (processBrokerHandedServer, processBrokerHandedClient) = IpcTransport.CreateInheritablePair(processBrokerEndpoint);
            }
            catch
            {
                handedClient.Dispose();
                handedServer?.Dispose();
                ownedNetwork?.DisposeAsync().AsTask().GetAwaiter().GetResult();
                TryDelete(sessionDirectory);
                throw;
            }
        }

        string[] processBrokerChannel = processBrokerEndpoint is null ? []
            : processBrokerHandedClient is null ? ["--process-broker", processBrokerEndpoint]
            : ["--process-broker-handle", processBrokerHandedClient.SafePipeHandle.DangerousGetHandle().ToString(CultureInfo.InvariantCulture)];
        if (processBrokerEndpoint is not null)
        {
            processBrokerChannel = [.. processBrokerChannel, .. gpu is null ? (string[])["--gpu-in-process"] : [], .. media is null ? (string[])[] : ["--media-process"]];
        }

        string[] channel = handedClient is null
            ? ["--endpoint", endpoint]
            : ["--endpoint-handle", handedClient.SafePipeHandle.DangerousGetHandle().ToString(CultureInfo.InvariantCulture)];
        foreach (var argument in (string[])[.. channel, "--frames", sessionDirectory, "--network", networkEndpoint,
            .. brokerEndpoint is null ? [] : (string[])["--broker", brokerEndpoint, "--frames-socket", framesEndpoint!,
                "--sandbox", sandbox == SandboxLevel.Full ? "full" : "filter"],
            .. processBrokerChannel,
            "--user-agent", IpcSerializer.SerializeUserAgent(options?.UserAgent ?? new UserAgentOptions()),
            .. options?.OwnScriptEngine == true ? (string[])["--script-engine", "il"] : [],
            .. options is not null ? (string[])["--capture-id-salt", options.CaptureIdSalt] : [],
            .. options?.UrlCheck is null ? [] : (string[])["--url-check"],
            .. rendererArguments ?? []])
        {
            start.ArgumentList.Add(argument);
        }

        // The launcher starts the renderer in its namespaces, or without them only under its Landlock ruleset; it sets the
        // memory limit itself, before the renderer runs.
        var throughLauncher = sandbox == SandboxLevel.Full || landlock;
        if (throughLauncher)
        {
            var launcher = RendererStartInfo(LauncherPath(rendererPath));
            NamespaceLauncher.AddRenderer(launcher, start, [sessionDirectory], options?.MemoryLimitBytes,
                namespaces: sandbox == SandboxLevel.Full, landlock: landlock);
            foreach (var (name, value) in start.Environment.Where(e => e.Key == "DOTNET_ROOT"))
            {
                launcher.Environment[name] = value;
            }

            start = launcher;
        }

        Process? process = null;
        IDisposable? limits = null;
        Process Launch()
        {
            if (processSandbox is null)
            {
                var started = Process.Start(start) ?? throw new IOException("The renderer could not be started.");
                process = started;
                // Through the Linux launcher the launcher sets the limit for the renderer itself; here it would hit the launcher.
                if (options?.MemoryLimitBytes is { } bytes && !throughLauncher)
                {
                    limits = RendererLimits.Apply(started, bytes);
                }

                return started;
            }

            var sandboxed = processSandbox.Start(SandboxStart(start, rendererPath, sessionDirectory, handedClient, processBrokerHandedClient,
                options!.MemoryLimitBytes));
            limits = sandboxed.Confinement;
            // The renderer has its own copies of the client ends now.
            handedClient?.Dispose();
            processBrokerHandedClient?.Dispose();
            try
            {
                process = Process.GetProcessById(sandboxed.ProcessId);
            }
            catch (ArgumentException exception)
            {
                throw new IOException("The renderer ended right after it started in its sandbox.", exception);
            }

            return process;
        }

        try
        {
            using var timeout = new CancellationTokenSource(connectTimeout ?? TimeSpan.FromSeconds(30));
            // The broker listens first: the renderer connects to it right after its message endpoint.
            var brokerAccept = brokerEndpoint is null ? null : IpcTransport.AcceptOneAsync(brokerEndpoint, () => { }, timeout.Token);
            var framesAccept = framesEndpoint is null ? null : IpcTransport.AcceptOneAsync(framesEndpoint, () => { }, timeout.Token);
            var processBrokerAccept = processBrokerEndpoint is null || processBrokerHandedServer is not null ? null
                : IpcTransport.AcceptOneAsync(processBrokerEndpoint, () => { }, timeout.Token);
            Stream stream;
            if (handedServer is not null)
            {
                Launch();
                stream = handedServer;
            }
            else
            {
                stream = ConnectAsync(endpoint, Launch, timeout.Token).GetAwaiter().GetResult();
            }

            var broker = brokerAccept is null ? null : (NetworkStream)brokerAccept.GetAwaiter().GetResult();
            var frameDescriptors = framesAccept is null ? null : (NetworkStream)framesAccept.GetAwaiter().GetResult();
            var processBroker = processBrokerHandedServer ?? processBrokerAccept?.GetAwaiter().GetResult();
            return new IpcEngineConnection(stream, process, sessionDirectory, options, limits, ownedNetwork, sandbox, landlock, broker,
                (network ?? ownedNetwork)!, frameDescriptors, processBroker, gpu, media);
        }
        catch (Exception exception)
        {
            handedClient?.Dispose();
            handedServer?.Dispose();
            processBrokerHandedClient?.Dispose();
            processBrokerHandedServer?.Dispose();
            limits?.Dispose();
            ownedNetwork?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            var exited = process is { HasExited: true } ? $" (exit code {process.ExitCode})" : "";
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
            }

            process?.Dispose();
            TryDelete(sessionDirectory);
            throw exception is IOException ? exception : new IOException($"The renderer did not connect{exited}: {exception.Message}", exception);
        }
    }

    // What a sandboxed renderer gets: its program with the same arguments and environment (without the runtime's diagnostics
    // server, which would need a pipe of its own and lets a debugger in), the inherited pipe, its program folder and the
    // runtime it runs on to read, and its session folder (the frames) to write.
    private static SandboxStartInfo SandboxStart(ProcessStartInfo start, string rendererPath, string sessionDirectory,
        NamedPipeClientStream? handedClient, NamedPipeClientStream? processBrokerHandedClient, long? memoryLimitBytes)
    {
        var programFolder = Path.GetDirectoryName(Path.GetFullPath(rendererPath))!;
        var fileName = Path.IsPathRooted(start.FileName) ? start.FileName : ResolveOnPath(start.FileName);
        var readable = new List<string> { programFolder };
        if (Path.GetDirectoryName(fileName) is { } hostFolder && !string.Equals(hostFolder, programFolder, StringComparison.OrdinalIgnoreCase))
        {
            readable.Add(hostFolder);
        }

        if (start.Environment.TryGetValue("DOTNET_ROOT", out var root) && root is { Length: > 0 } && Directory.Exists(root))
        {
            readable.Add(root);
        }

        var environment = new Dictionary<string, string?>(start.Environment, StringComparer.OrdinalIgnoreCase)
        {
            ["DOTNET_EnableDiagnostics"] = "0",
        };
        return new SandboxStartInfo
        {
            FileName = fileName,
            Arguments = [.. start.ArgumentList],
            Environment = environment,
            WorkingDirectory = programFolder,
            InheritedHandles = [.. new[] { handedClient, processBrokerHandedClient }.OfType<NamedPipeClientStream>()
                .Select(client => client.SafePipeHandle.DangerousGetHandle())],
            ReadableFolders = readable,
            WritableFolders = [sessionDirectory],
            MemoryLimitBytes = memoryLimitBytes,
        };
    }

    // "dotnet" without a path: the first one on PATH, as Process.Start would find it.
    private static string ResolveOnPath(string program)
    {
        var name = OperatingSystem.IsWindows() && !program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? program + ".exe" : program;
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(folder, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"\"{program}\" was not found on the PATH.", program);
    }

    public async ValueTask SendAsync(HostMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_lock)
        {
            if (message is CreatePage)
            {
                _pages.Add(message.Page);
            }
            else if (message is ClosePage)
            {
                _pages.Remove(message.Page);
            }

            if (_lost is not null)
            {
                FaultAfterLoss(message);
                return;
            }
        }

        // The camera or microphone the host allowed (#1506) is granted at the media process before the renderer hears of it.
        if (message is StopMediaCapture { ScreenOnly: false })
        {
            _media?.RevokeCapture(_captureToken);
        }
        else if (message is StopMediaCapture)
        {
            // Only the screen sharing ends (#1515): the camera and microphone keep their grants.
            _media?.RevokeScreens(_captureToken);
        }

        // The screen the person chose (#1515) is granted at the media process before the renderer hears of it: an X11 screen
        // or window by its id; the portal's PipeWire remote, a descriptor of this process, is handed to the media process
        // itself, and the renderer's answer goes without it (its media client opens the handed-over one).
        if (message is DisplayCaptureAnswered { Source: { } screen } display)
        {
            // The system's sound the person allowed with it (#1516), granted the same way for one open.
            if (screen is { SystemAudio: true, Kind: not DisplayCaptureSourceKind.Test } && _media is not null && !OperatingSystem.IsWindows())
            {
                try
                {
                    await _media.GrantSystemAudioAsync(_captureToken, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
                {
                    // Not granted: the renderer's open is refused, the page gets the screen without sound.
                }
            }

            if (screen.Kind == DisplayCaptureSourceKind.X11 && _media is not null && !OperatingSystem.IsWindows())
            {
                // A monitor (window 0) only as its area of the screen, the source the renderer's engine opens.
                var x11 = screen.Window == 0
                    ? new Media.X11ScreenSource(screen.Display, 0) { X = screen.X, Y = screen.Y, Width = screen.Width, Height = screen.Height }
                    : new Media.X11ScreenSource(screen.Display, (ulong)screen.Window);
                try
                {
                    // Waits until the media process (started now if it was not running) took the grant.
                    await _media.GrantScreenAsync(_captureToken, x11.Id, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
                {
                    // Not granted: the renderer's open is refused, the page gets NotReadableError.
                }
            }
            else if (screen.Kind == DisplayCaptureSourceKind.PipeWire)
            {
                if (_media is not null && screen.Descriptor >= 0 && !OperatingSystem.IsWindows())
                {
                    try
                    {
                        await _media.GrantScreenRemoteAsync(_captureToken, (uint)screen.NodeId, screen.Descriptor, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
                    {
                        // Not handed over: the renderer's open is refused, the page gets NotReadableError.
                    }
                }

                message = display with { Source = screen with { Descriptor = -1 } };
            }
        }

        if (message is PermissionAnswered answer && _captureRequests.TryRemove((answer.Page, answer.RequestId), out var kinds) && answer.Allowed
            && _media is not null)
        {
            foreach (var kind in kinds)
            {
                if (kind is PermissionKind.Camera or PermissionKind.Microphone)
                {
                    _media.GrantCapture(_captureToken, kind == PermissionKind.Camera ? Media.CaptureDeviceKind.VideoInput : Media.CaptureDeviceKind.AudioInput);
                }
            }
        }

        // A sandboxed renderer reads local files only through the network process, below the folders of the files the host
        // opened: the folder is granted before the renderer hears of the navigation.
        if (_token is not null && message is Navigate { Url: var url } && url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(url, UriKind.Absolute, out var file) && Path.GetDirectoryName(file.LocalPath) is { Length: > 0 } folder)
        {
            try
            {
                await _network.GrantAsync(_token, folder, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // The network process is gone for now: the page fails to load like any other request then.
            }
        }

        // A certificate exception the person agreed to (#1300): the host adds it at the network process over its control
        // connection (a renderer may not), before the renderer hears of it and loads the page.
        if (message is ContinueWithCertificateError proceed)
        {
            try
            {
                await _network.AllowCertificateAsync(proceed.Host, proceed.Sha256Fingerprint, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // The network process is gone for now: the page shows the warning page again.
            }
        }

        // The files the user chose for a file input (#1273), or dropped onto the page (#1424): exactly these files, not their
        // folders, before the renderer reads them.
        var granted = message switch
        {
            FilesChosen { Paths: var files } => files,
            ExternalDrag { Action: ExternalDragAction.Drop, Paths: { } dropped } => dropped,
            _ => null,
        };
        if (_token is not null && granted is { } chosen)
        {
            try
            {
                foreach (var path in chosen.Select(c => c.Path).Where(Path.IsPathFullyQualified).Distinct(StringComparer.Ordinal))
                {
                    await _network.GrantAsync(_token, path, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (IOException)
            {
                // The network process is gone for now: reading the files fails like any other request then.
            }
        }

        var json = IpcSerializer.Serialize(message);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MessageFraming.WriteAsync(_stream, json, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // The renderer is gone; the read loop reports it for every page, this message gets its own fault.
            lock (_lock)
            {
                if (_lost is null)
                {
                    Lose("The connection to the renderer broke while sending.");
                }
                else
                {
                    FaultAfterLoss(message);
                }
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async IAsyncEnumerable<EngineMessage> ReadMessagesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var message in _toHost.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return message;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _stop.CancelAsync().ConfigureAwait(false);
        // Closing the stream ends the renderer: it sees the end of its stream and exits. It also ends a write that a hung
        // renderer blocks.
        await _stream.DisposeAsync().ConfigureAwait(false);
        if (_broker is not null)
        {
            await _broker.DisposeAsync().ConfigureAwait(false);
        }

        await _heartbeat.ConfigureAwait(false);
        await _reader.ConfigureAwait(false);
        await _brokering.ConfigureAwait(false);
        if (_processBroker is not null)
        {
            await _processBroker.DisposeAsync().ConfigureAwait(false);
        }

        await _processBrokering.ConfigureAwait(false);
        if (_process is not null)
        {
            using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await _process.WaitForExitAsync(exit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _process.Kill(entireProcessTree: true);
            }

            _process.Dispose();
        }

        _limits?.Dispose();
        _frames.Dispose();
        if (_frameDescriptors is not null)
        {
            await _frameDescriptors.DisposeAsync().ConfigureAwait(false);
        }

        _stop.Dispose();
        TryDelete(_sessionDirectory);
        if (_ownedNetwork is not null)
        {
            await _ownedNetwork.DisposeAsync().ConfigureAwait(false);
        }

        _toHost.Writer.TryComplete();
    }

    private async Task ReadLoopAsync()
    {
        string reason;
        try
        {
            while (await MessageFraming.ReadAsync(_stream, _stop.Token).ConfigureAwait(false) is { } json)
            {
                var message = IpcSerializer.DeserializeEngineMessage(json);
                if (!_serving)
                {
                    // Serving from now on: the heartbeat timeout counts from here, not from the start of the process.
                    Interlocked.Exchange(ref _lastReply, Stopwatch.GetTimestamp());
                    _serving = true;
                }

                if (message is SandboxProbeResult probe)
                {
                    _probe?.TrySetResult(probe);
                    continue;
                }

                if (message is SandboxProbeReply reply)
                {
                    _linuxProbe?.TrySetResult(reply);
                    continue;
                }

                if (message is HeartbeatReply)
                {
                    Interlocked.Exchange(ref _lastReply, Stopwatch.GetTimestamp());
                    continue;
                }

                if (message is UrlCheckRequest check)
                {
                    _ = Task.Run(() => AnswerUrlCheckAsync(check));
                    continue;
                }

                if (message is PermissionRequested { Devices: not null, Query: false } capture)
                {
                    _captureRequests[(capture.Page, capture.RequestId)] = capture.Kinds;
                }
                else if (message is NavigationCommitted && _media is not null)
                {
                    // A new document (maybe of another site) gets no device the old one was allowed (#1506): it asks again.
                    _media.RevokeCapture(_captureToken);
                }

                if (message is BroadcastPosted broadcast)
                {
                    // Only the process manager passes BroadcastChannel messages on to its other renderers (#1487).
                    Broadcast?.Invoke(broadcast);
                    continue;
                }

                if (message is StorageChangePosted change)
                {
                    // And so does it pass the localStorage changes on for the other renderers' storage events (#1565).
                    StorageChange?.Invoke(change);
                    continue;
                }

                _toHost.Writer.TryWrite(message);
            }

            reason = "The renderer closed the connection.";
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException
            or JsonException or InvalidDataException)
        {
            reason = $"The connection to the renderer broke: {exception.Message}";
        }

        if (_stop.IsCancellationRequested || IsUnresponsive)
        {
            return;
        }

        // A renderer that was killed has its exit code a moment later; it makes the fault's message clearer.
        if (_process is not null)
        {
            using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try
            {
                await _process.WaitForExitAsync(exit.Token).ConfigureAwait(false);
                IsOutOfMemory = _process.ExitCode == IpcEngineServer.OutOfMemoryExitCode;
                reason = IsOutOfMemory
                    ? "The renderer process ran out of memory and ended."
                    : $"The renderer process ended unexpectedly (exit code {_process.ExitCode}).";
            }
            catch (OperationCanceledException)
            {
            }
        }

        lock (_lock)
        {
            Lose(reason);
        }
    }

    private static readonly TimeSpan StartupAllowance = TimeSpan.FromSeconds(30);

    /// <summary>The test hook of a hung renderer: a renderer started with --test-hooks stops reading and answering.</summary>
    internal ValueTask HangForTestAsync(CancellationToken cancellationToken = default) => WriteControlAsync(new HangForTest(), cancellationToken);

    /// <summary>The test hook of the memory limit: a renderer started with --test-hooks allocates until the limit ends it.</summary>
    internal ValueTask ExhaustMemoryForTestAsync(CancellationToken cancellationToken = default) =>
        WriteControlAsync(new ExhaustMemoryForTest(), cancellationToken);

    private TaskCompletionSource<SandboxProbeResult>? _probe;

    /// <summary>The test hook of the sandbox (the renderer must run with --test-hooks): what the renderer can do from inside.</summary>
    internal async Task<SandboxProbeResult> ProbeSandboxForTestAsync(string userFile, int port, CancellationToken cancellationToken = default)
    {
        var probe = new TaskCompletionSource<SandboxProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _probe = probe;
        await WriteControlAsync(new ProbeSandboxForTest(userFile, port), cancellationToken).ConfigureAwait(false);
        return await probe.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private TaskCompletionSource<SandboxProbeReply>? _linuxProbe;

    /// <summary>The sandbox's test hook: the renderer (started with --test-hooks) tries a socket, $HOME and execve and reports what failed.</summary>
    internal async Task<SandboxProbeReply> ProbeSandboxForTestAsync(CancellationToken cancellationToken = default)
    {
        var probe = new TaskCompletionSource<SandboxProbeReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _linuxProbe = probe;
        await WriteControlAsync(new SandboxProbeForTest(), cancellationToken).ConfigureAwait(false);
        return await probe.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    // The renderer's question to the host's URL check (#1487): the verdict, or Unknown when the check fails (fail open, as the
    // engine treats a check that throws). The engine itself stops waiting after its time limit.
    // A renderer is not trusted: beyond MaxOpenUrlChecks questions at once it gets Unknown without the host's check being
    // asked, so it cannot flood the check (a Safe Browsing quota, for example).
    private async Task AnswerUrlCheckAsync(UrlCheckRequest check)
    {
        var verdict = ManagedWebEngine.UrlCheck.UrlVerdict.Unknown;
        try
        {
            if (_urlCheck is not null && Interlocked.Increment(ref _openUrlChecks) <= MaxOpenUrlChecks)
            {
                verdict = await _urlCheck.CheckAsync(check.Url, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A check that throws answers Unknown: the engine loads the document (fail open).
        }
        finally
        {
            if (_urlCheck is not null)
            {
                Interlocked.Decrement(ref _openUrlChecks);
            }
        }

        try
        {
            await WriteControlAsync(new UrlCheckReply(check.Id, verdict), _stop.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The renderer is gone.
        }
    }

    private async ValueTask WriteControlAsync(HostMessage message, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MessageFraming.WriteAsync(_stream, IpcSerializer.Serialize(message), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // Sends a heartbeat every interval; a renderer whose last reply is older than the timeout is ended as unresponsive. Until
    // the renderer sent its first message it is still building its engine, and gets the connect allowance (30 s) instead.
    // The check never waits for a write: a hung renderer stops reading, so a write to it (a heartbeat or the host's input) can
    // block once the pipe's buffer is full. A heartbeat is only sent when the previous one went out; ending the process
    // breaks the connection, which ends every blocked write.
    private async Task HeartbeatLoopAsync(TimeSpan interval, TimeSpan timeout)
    {
        var startup = timeout > StartupAllowance ? timeout : StartupAllowance;
        var sequence = 0L;
        var sending = Task.CompletedTask;
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
            {
                if (LostReason is not null)
                {
                    return;
                }

                if (Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastReply)) is var silent && silent > timeout && (_serving || silent > startup))
                {
                    lock (_lock)
                    {
                        IsUnresponsive = true;
                        Lose(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                            $"The renderer process did not respond for {timeout.TotalSeconds:0.#} s and was ended."));
                    }

                    try
                    {
                        _process?.Kill(entireProcessTree: true);
                    }
                    catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        // It ended on its own meanwhile.
                    }

                    return;
                }

                if (sending.IsCompleted)
                {
                    sending = SendHeartbeatAsync(++sequence);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The connection stops.
        }

        await sending.ConfigureAwait(false);
    }

    private async Task SendHeartbeatAsync(long sequence)
    {
        try
        {
            await WriteControlAsync(new Heartbeat(sequence), _stop.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // The connection stops or broke; the read loop reports a broken connection.
        }
    }

    // Called under _lock.
    private void Lose(string reason)
    {
        if (_lost is not null)
        {
            return;
        }

        _lost = reason;
        foreach (var page in _pages)
        {
            _toHost.Writer.TryWrite(new EngineFault(page, reason));
        }
    }

    // Called under _lock: a message after the renderer ended gets an answer instead of silence.
    private void FaultAfterLoss(HostMessage message)
    {
        if (message is not (FrameAck or PictureInPictureFrameAck or ClosePage))
        {
            _toHost.Writer.TryWrite(new EngineFault(message.Page, _lost!));
        }
    }

    private static async Task<Stream> ConnectAsync(string endpoint, Func<Process> launch, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Process? process = null;
        var accept = IpcTransport.AcceptOneAsync(endpoint, () => process = launch(), stop.Token);
        // The accept above starts the process once it listens; a renderer that ends before it connects fails the start.
        if (process is null)
        {
            return await accept.ConfigureAwait(false);
        }

        var exited = process.WaitForExitAsync(stop.Token);
        var first = await Task.WhenAny(accept, exited).ConfigureAwait(false);
        if (first == accept)
        {
            return await accept.ConfigureAwait(false);
        }

        await stop.CancelAsync().ConfigureAwait(false);
        await exited.ConfigureAwait(false);
        throw new IOException($"The renderer ended before it connected (exit code {process.ExitCode}).");
    }

    // The sandbox this renderer (or the network or GPU process, by profile) gets: the full one where the system allows it,
    // else the fallback the host chose.
    private static SandboxLevel ChooseSandbox(string rendererPath, ProcessStartInfo renderer, SandboxOptions options,
        SandboxProfile profile = SandboxProfile.Renderer)
    {
        if (!options.Enabled || !SeccompFilter.IsSupported)
        {
            return SandboxLevel.None;
        }

        var launcher = LauncherPath(rendererPath);
        string reason;
        if (!File.Exists(launcher))
        {
            reason = $"the sandbox launcher {NamespaceLauncher.FileName} is missing next to the {Who(profile)}";
        }
        else if (NamespaceLauncher.IsAvailable(RendererStartInfo(launcher), renderer, profile))
        {
            return SandboxLevel.Full;
        }
        else
        {
            reason = $"this system does not allow the {Who(profile)} its own user namespace and mount view (unprivileged user namespaces disabled or restricted)";
        }

        if (options.Fallback == SandboxFallback.Refuse)
        {
            throw new IOException(profile == SandboxProfile.Renderer
                ? $"The renderer's sandbox is not available ({reason}), and the host refuses to run renderers without it."
                : $"The {Who(profile)}'s sandbox is not available ({reason}), and the host refuses to run it without it.");
        }

        if (Interlocked.Exchange(ref _warned[(int)profile], 1) == 0)
        {
            Console.Error.WriteLine(profile == SandboxProfile.Renderer
                ? $"ManagedWebEngine warning: the renderer's namespace sandbox is not available ({reason}); renderers run with the seccomp filter only."
                : $"ManagedWebEngine warning: the {Who(profile)}'s namespace sandbox is not available ({reason}); it runs with the seccomp filter only.");
        }

        return SandboxLevel.FilterOnly;
    }

    // Whether the sandboxed renderer gets its Landlock ruleset: where the kernel has Landlock and the launcher, which applies
    // it, is there. Otherwise it runs as before, and the host says so once on standard error.
    private static bool ChooseLandlock(string rendererPath, SandboxProfile profile = SandboxProfile.Renderer)
    {
        string reason;
        if (ManagedWebEngine.Sandbox.Linux.Landlock.Abi < 1)
        {
            reason = "this kernel has no Landlock (Linux 5.13 or later with Landlock enabled)";
        }
        else if (!File.Exists(LauncherPath(rendererPath)))
        {
            reason = $"the sandbox launcher {NamespaceLauncher.FileName} is missing next to the {Who(profile)}";
        }
        else
        {
            return true;
        }

        if (Interlocked.Exchange(ref _landlockWarned[(int)profile], 1) == 0)
        {
            Console.Error.WriteLine(profile == SandboxProfile.Renderer
                ? $"ManagedWebEngine warning: Landlock is not available ({reason}); renderers run without restricted file access."
                : $"ManagedWebEngine warning: Landlock is not available ({reason}); the {Who(profile)} runs without restricted file access.");
        }

        return false;
    }

    private static string Who(SandboxProfile profile) => profile switch
    {
        SandboxProfile.Network => "network process",
        SandboxProfile.Gpu => "GPU process",
        _ => "renderer",
    };

    /// <summary>
    /// The start of the network or GPU program (#1464) in its Linux sandbox, chosen as the renderer's (<paramref name="options"/>,
    /// with the same fallback): the program gets <c>--sandbox full|filter</c> and installs its seccomp filter; the launcher
    /// starts it in its namespaces, or without them under its Landlock ruleset only, with <paramref name="writable"/> as the
    /// folders it may write (the first one holds its mount view). Unchanged without a sandbox (disabled, not Linux).
    /// Throws <see cref="IOException"/> where the host refuses to run it without its namespaces.
    /// </summary>
    internal static ProcessStartInfo SandboxedStart(string programPath, ProcessStartInfo start, SandboxProfile profile, SandboxOptions options,
        IReadOnlyList<string> writable)
    {
        var level = ChooseSandbox(programPath, start, options, profile);
        if (level == SandboxLevel.None)
        {
            return start;
        }

        start.ArgumentList.Add("--sandbox");
        start.ArgumentList.Add(level == SandboxLevel.Full ? "full" : "filter");
        var landlock = ChooseLandlock(programPath, profile);
        if (level != SandboxLevel.Full && !landlock)
        {
            return start;
        }

        // The ways to the user's local services it does not need: the session's D-Bus, X11 and Wayland, the ssh agent.
        foreach (var name in (string[])["DBUS_SESSION_BUS_ADDRESS", "DISPLAY", "XAUTHORITY", "WAYLAND_DISPLAY", "SSH_AUTH_SOCK"])
        {
            start.Environment.Remove(name);
        }

        var launcher = RendererStartInfo(LauncherPath(programPath));
        NamespaceLauncher.AddRenderer(launcher, start, writable, memoryLimitBytes: null, namespaces: level == SandboxLevel.Full,
            landlock: landlock, profile: profile);
        launcher.Environment.Clear();
        foreach (var (name, value) in start.Environment)
        {
            launcher.Environment[name] = value;
        }

        return launcher;
    }

    private static string LauncherPath(string rendererPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rendererPath))!, NamespaceLauncher.FileName);

    /// <summary>How to start the renderer (or the network program): its executable or its .dll on a dotnet host (see <see cref="Start"/>).</summary>
    internal static ProcessStartInfo RendererStartInfo(string rendererPath)
    {
        var isDll = rendererPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var basePath = isDll ? rendererPath[..^4] : rendererPath;
        var executable = isDll ? basePath + (OperatingSystem.IsWindows() ? ".exe" : "") : rendererPath;
        var dll = isDll ? rendererPath : basePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? basePath[..^4] + ".dll" : basePath + ".dll";
        var runtimeConfig = Path.ChangeExtension(dll, ".runtimeconfig.json");
        var selfContained = File.Exists(runtimeConfig) && File.ReadAllText(runtimeConfig).Contains("\"includedFrameworks\"", StringComparison.Ordinal);
        var dotnetHost = CurrentDotnetHost();
        var start = new ProcessStartInfo { UseShellExecute = false };
        if (File.Exists(executable) && (selfContained || dotnetHost is null || !File.Exists(dll)))
        {
            start.FileName = executable;
            // A framework-dependent renderer finds the runtime this process runs on, also when it is not installed globally.
            if (!selfContained && Environment.GetEnvironmentVariable("DOTNET_ROOT") is null or "" && CurrentDotnetRoot() is { } root)
            {
                start.Environment["DOTNET_ROOT"] = root;
            }
        }
        else if (File.Exists(dll))
        {
            start.FileName = dotnetHost
                ?? (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host) ? host : "dotnet");
            start.ArgumentList.Add(dll);
        }
        else
        {
            throw new FileNotFoundException("The renderer program was not found.", rendererPath);
        }

        return start;
    }

    /// <summary>The dotnet host running this process, or null when it runs on its own executable.</summary>
    private static string? CurrentDotnetHost() =>
        Environment.ProcessPath is { } current && Path.GetFileNameWithoutExtension(current).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? current
            : null;

    /// <summary>The installation this process's runtime belongs to (…/shared/Microsoft.NETCore.App/&lt;version&gt;), if any.</summary>
    private static string? CurrentDotnetRoot()
    {
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location);
        if (string.IsNullOrEmpty(runtime))
        {
            return null;
        }

        var root = Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."));
        return Directory.Exists(Path.Combine(root, "host", "fxr")) ? root : null;
    }

    // On Linux the session lives in /dev/shm (memory) when it exists, else in the temporary folder.
    internal static string CreateSessionDirectory()
    {
        var root = OperatingSystem.IsLinux() && Directory.Exists("/dev/shm") ? "/dev/shm" : Path.GetTempPath();
        var directory = Path.Combine(root, $"managedwebengine-{Guid.NewGuid():N}");
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            // Only this user may connect to the socket or read the frames.
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return directory;
    }

    internal static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
