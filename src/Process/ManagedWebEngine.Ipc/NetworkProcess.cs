using ManagedWebEngine.Host;
using ManagedWebEngine.Sandbox;
using ManagedWebEngine.Sandbox.Linux;
using System.Diagnostics;
using System.Net.Sockets;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The network process of an engine, kept by the host: started from the network program (ManagedWebEngine.Network), it serves
/// every renderer of the engine on one <see cref="Endpoint"/>, so their pages share cookies and the HTTP cache, and the
/// renderers need no network access. When it ends unexpectedly it is started again on the same endpoint; the renderers fail
/// their pending requests (a failed connection) and connect to the new one with their next request.
/// </summary>
public sealed class NetworkProcess : IAsyncDisposable
{
    private readonly string _programPath;
    private readonly string _sessionDirectory;
    private readonly TimeSpan _startTimeout;
    private readonly string? _allowedIdentity;
    private readonly string? _cookieFolder;
    private readonly string? _cacheFolder;
    private readonly long? _cacheMaxBytes;
    private readonly string? _storageFolder;
    private readonly string? _indexedDbFolder;
    private readonly UserAgentOptions _userAgent;
    private readonly SandboxOptions _linuxSandbox;
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop;
    // The host's file socket (#1464, Linux): the network program asks there for each file: request's file, which the host
    // checks against the grants it keeps (_files) and hands over opened; null on Windows, where the program reads them itself.
    private readonly string? _filesEndpoint;
    private readonly FileGrants _files;
    private readonly Task _filesServer;
    private Process _process;
    // The control connection's secret (the program's first input line) and the folders granted per renderer token (#1217);
    // kept here, so a restarted network program gets them again.
    private readonly string _secret;
    private readonly Dictionary<string, HashSet<string>> _grants = new(StringComparer.Ordinal);
    private readonly NetworkControl _control;
    private bool _disposed;

    private NetworkProcess(string programPath, string sessionDirectory, string endpoint, TimeSpan startTimeout, string? allowedIdentity,
        string? cookieFolder, string? cacheFolder, long? cacheMaxBytes, UserAgentOptions userAgent, SandboxOptions linuxSandbox,
        CancellationTokenSource stop, string? filesEndpoint, FileGrants files, Task filesServer, Process process, string secret,
        string? storageFolder, string? indexedDbFolder)
    {
        _storageFolder = storageFolder;
        _indexedDbFolder = indexedDbFolder;
        _linuxSandbox = linuxSandbox;
        _stop = stop;
        _filesEndpoint = filesEndpoint;
        _files = files;
        _filesServer = filesServer;
        _allowedIdentity = allowedIdentity;
        _cookieFolder = cookieFolder;
        _cacheFolder = cacheFolder;
        _cacheMaxBytes = cacheMaxBytes;
        _userAgent = userAgent;
        _secret = secret;
        _programPath = programPath;
        _sessionDirectory = sessionDirectory;
        Endpoint = endpoint;
        _startTimeout = startTimeout;
        _process = process;
        _control = new NetworkControl(() => Endpoint, secret, startTimeout);
        Watch(process);
    }

    /// <summary>The endpoint the renderers connect to (pass it as the renderer's <c>--network</c>).</summary>
    public string Endpoint { get; }

    /// <summary>The current network process's id.</summary>
    public int ProcessId
    {
        get
        {
            lock (_lock)
            {
                return _process.Id;
            }
        }
    }

    /// <summary>How often the network process was started again after it ended unexpectedly.</summary>
    public int Restarts { get; private set; }

    /// <summary>Raised (on a thread-pool thread) after the network process was started again.</summary>
    public event EventHandler? Restarted;

    /// <summary>
    /// Starts the network program (its .dll or executable, started like the renderer, see <see cref="IpcEngineConnection.Start"/>)
    /// and waits until it listens. Throws <see cref="IOException"/> if it ends or does not listen within
    /// <paramref name="startTimeout"/> (default 30 s), <see cref="FileNotFoundException"/> if it is missing.
    /// <paramref name="allowedIdentity"/> is the sandboxed renderers' identity (<c>IProcessSandbox.ChannelIdentity</c>), which
    /// may connect to the network process's pipe too. With <paramref name="cookieFolder"/> the network process keeps the
    /// persistent cookies in that folder (one engine per folder; a restarted network process reads them back), without it its
    /// cookie jar is in memory. <paramref name="userAgent"/> names the identity its transports send when a request names none
    /// (#1274; Core names one on every request); null takes the default options. With <paramref name="cacheFolder"/> the HTTP
    /// cache is kept on disk in that folder (#1431, one engine per folder, at most <paramref name="cacheMaxBytes"/>, 256 MB when
    /// null), without it in memory. On Linux the program runs in its sandbox (#1464, <paramref name="linuxSandbox"/>, by
    /// default on with the fallback <see cref="SandboxFallback.Warn"/>): its own seccomp list, and through the sandbox launcher
    /// its namespaces (the host's network) and Landlock, writing only its session, cookie and cache folders; it reads local
    /// files only as the host hands them over. With <see cref="SandboxFallback.Refuse"/> and no namespaces it throws
    /// <see cref="IOException"/>. With <paramref name="storageFolder"/> and <paramref name="indexedDbFolder"/> (#1565) it keeps
    /// the renderers' localStorage and IndexedDB databases in those folders (the renderers write no file themselves), without
    /// them in its memory; either way every renderer of the engine sees the same data.
    /// </summary>
    public static NetworkProcess Start(string programPath, TimeSpan? startTimeout = null, string? allowedIdentity = null,
        string? cookieFolder = null, UserAgentOptions? userAgent = null, string? cacheFolder = null, long? cacheMaxBytes = null,
        SandboxOptions? linuxSandbox = null, string? storageFolder = null, string? indexedDbFolder = null)
    {
        userAgent ??= new UserAgentOptions();
        linuxSandbox ??= new SandboxOptions();
        ArgumentException.ThrowIfNullOrEmpty(programPath);
        // Fails early for a missing program.
        IpcEngineConnection.RendererStartInfo(programPath);
        var sessionDirectory = IpcEngineConnection.CreateSessionDirectory();
        var endpoint = IpcTransport.NewEndpoint(sessionDirectory, "network.sock");
        var timeout = startTimeout ?? TimeSpan.FromSeconds(30);
        var stop = new CancellationTokenSource();
        var files = new FileGrants();
        var filesServer = Task.CompletedTask;
        try
        {
            var secret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            string? filesEndpoint = null;
            if (!OperatingSystem.IsWindows())
            {
                filesEndpoint = IpcTransport.NewEndpoint(sessionDirectory, "files.sock");
                filesServer = ServeFilesAsync(filesEndpoint, files, secret, stop.Token);
            }

            var process = StartProgram(programPath, sessionDirectory, endpoint, filesEndpoint, timeout, allowedIdentity, cookieFolder, cacheFolder,
                cacheMaxBytes, userAgent, linuxSandbox, secret, storageFolder, indexedDbFolder);
            return new NetworkProcess(programPath, sessionDirectory, endpoint, timeout, allowedIdentity, cookieFolder, cacheFolder, cacheMaxBytes,
                userAgent, linuxSandbox, stop, filesEndpoint, files, filesServer, process, secret, storageFolder, indexedDbFolder);
        }
        catch
        {
            stop.Cancel();
            filesServer.ContinueWith(_ => { }, TaskScheduler.Default).Wait();
            stop.Dispose();
            IpcEngineConnection.TryDelete(sessionDirectory);
            throw;
        }
    }

    // The host's file socket (#1464): each network program connects once (before its filter) and asks there for one file
    // after another, each answered with the opened file or none. Listens before it returns, so the program can connect as
    // soon as it runs.
    private static Task ServeFilesAsync(string endpoint, FileGrants files, string secret, CancellationToken cancellationToken)
    {
        var listening = new TaskCompletionSource();
        var serve = IpcTransport.AcceptManyAsync(endpoint, listening.SetResult, stream => _ = Task.Run(async () =>
        {
            await using (stream.ConfigureAwait(false))
            {
                try
                {
                    await files.ServeOpenAsync((NetworkStream)stream, secret, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException
                    or OperationCanceledException or EndOfStreamException)
                {
                    // The network program went away or sent nothing readable.
                }
            }
        }, CancellationToken.None), cancellationToken);
        Task.WhenAny(listening.Task, serve).GetAwaiter().GetResult();
        if (!listening.Task.IsCompleted)
        {
            serve.GetAwaiter().GetResult();
            throw new IOException("The host's file socket for the network process could not be opened.");
        }

        return serve.ContinueWith(_ => { }, TaskScheduler.Default);
    }

    public async ValueTask DisposeAsync()
    {
        Process process;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            process = _process;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        try
        {
            // Closing its standard input ends the network program.
            process.StandardInput.Close();
            using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(exit.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or InvalidOperationException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }

        process.Dispose();
        await _control.DisposeAsync().ConfigureAwait(false);
        await _filesServer.ConfigureAwait(false);
        _stop.Dispose();
        IpcEngineConnection.TryDelete(_sessionDirectory);
    }

    private void Watch(Process process) => _ = Task.Run(async () =>
    {
        try
        {
            await process.WaitForExitAsync(_stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // Ended without being asked to: start it again, until the engine is disposed.
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var next = StartProgram(_programPath, _sessionDirectory, Endpoint, _filesEndpoint, _startTimeout, _allowedIdentity, _cookieFolder,
                    _cacheFolder, _cacheMaxBytes, _userAgent, _linuxSandbox, _secret, _storageFolder, _indexedDbFolder);
                lock (_lock)
                {
                    if (_disposed)
                    {
                        next.Kill(entireProcessTree: true);
                        next.Dispose();
                        return;
                    }

                    _process = next;
                    Restarts++;
                }

                process.Dispose();
                Watch(next);
                Restarted?.Invoke(this, EventArgs.Empty);
                return;
            }
            catch (IOException)
            {
                // It did not come up: try again a moment later.
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), _stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    });

    // The program says "listening" on its standard output once it accepts connections; its standard input stays open until
    // the host disposes it (or ends), so the network program never outlives the host.
    /// <summary>
    /// Lets the sandboxed renderer of <paramref name="token"/> read files below <paramref name="folder"/> through this network
    /// process (the folder of a file the host opened). Waits until the network program has it.
    /// </summary>
    internal async Task GrantAsync(string token, string folder, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (!_grants.TryGetValue(token, out var folders))
            {
                _grants[token] = folders = new HashSet<string>(StringComparer.Ordinal);
            }

            folders.Add(folder);
        }

        _files.Grant(token, folder);
        await SendGrantsAsync(token, [folder], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends every folder granted to <paramref name="token"/> again (to a network program that was restarted).</summary>
    internal async Task ResendGrantsAsync(string token, CancellationToken cancellationToken)
    {
        string[] folders;
        lock (_lock)
        {
            folders = _grants.TryGetValue(token, out var granted) ? [.. granted] : [];
        }

        if (folders.Length > 0)
        {
            await SendGrantsAsync(token, folders, cancellationToken).ConfigureAwait(false);
        }
    }

    // Over the host's own control connection.
    private Task SendGrantsAsync(string token, string[] folders, CancellationToken cancellationToken) =>
        _control.SendAsync([.. folders.Select(folder => (NetworkMessageKind.Grant, (Action<BinaryWriter>)(w =>
        {
            w.Write(token);
            w.Write(folder);
        })))], cancellationToken);

    /// <summary>
    /// Adds a certificate exception the person agreed to (#1300): the transports of the network process accept exactly the
    /// certificate with this SHA-256 fingerprint for this host. Only the host can add one, over its control connection; a
    /// renderer cannot. Waits until the network program has it.
    /// </summary>
    internal Task AllowCertificateAsync(string host, string sha256Fingerprint, CancellationToken cancellationToken) =>
        _control.SendAsync([(NetworkMessageKind.AllowCertificate, w =>
        {
            w.Write(host);
            w.Write(sha256Fingerprint);
        })], cancellationToken);

    private static Process StartProgram(string programPath, string sessionDirectory, string endpoint, string? filesEndpoint, TimeSpan timeout,
        string? allowedIdentity, string? cookieFolder, string? cacheFolder, long? cacheMaxBytes, UserAgentOptions userAgent,
        SandboxOptions linuxSandbox, string secret, string? storageFolder, string? indexedDbFolder)
    {
        var start = IpcEngineConnection.RendererStartInfo(programPath);
        start.ArgumentList.Add("--endpoint");
        start.ArgumentList.Add(endpoint);
        start.ArgumentList.Add("--user-agent");
        start.ArgumentList.Add(IpcSerializer.SerializeUserAgent(userAgent));
        if (allowedIdentity is not null)
        {
            start.ArgumentList.Add("--allow");
            start.ArgumentList.Add(allowedIdentity);
        }

        if (cookieFolder is not null)
        {
            start.ArgumentList.Add("--cookies");
            start.ArgumentList.Add(Path.GetFullPath(cookieFolder));
        }

        if (cacheFolder is not null)
        {
            start.ArgumentList.Add("--cache");
            start.ArgumentList.Add(Path.GetFullPath(cacheFolder));
            if (cacheMaxBytes is { } maxBytes)
            {
                start.ArgumentList.Add("--cache-size");
                start.ArgumentList.Add(maxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        if (storageFolder is not null)
        {
            start.ArgumentList.Add("--storage");
            start.ArgumentList.Add(Path.GetFullPath(storageFolder));
        }

        if (indexedDbFolder is not null)
        {
            start.ArgumentList.Add("--indexeddb");
            start.ArgumentList.Add(Path.GetFullPath(indexedDbFolder));
        }

        if (filesEndpoint is not null)
        {
            start.ArgumentList.Add("--files");
            start.ArgumentList.Add(filesEndpoint);
        }

        // Its sandbox (#1464): it writes its session folder (its endpoint), the cookie, cache, storage and IndexedDB folders
        // (#1565), which must exist to be part of its mount view and its Landlock rules.
        List<string> writable = [sessionDirectory];
        foreach (var folder in (string?[])[cookieFolder, cacheFolder, storageFolder, indexedDbFolder])
        {
            if (folder is not null)
            {
                writable.Add(Directory.CreateDirectory(Path.GetFullPath(folder)).FullName);
            }
        }

        start = IpcEngineConnection.SandboxedStart(programPath, start, SandboxProfile.Network, linuxSandbox, writable);
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        var process = Process.Start(start) ?? throw new IOException("The network process could not be started.");
        try
        {
            process.StandardInput.WriteLine(secret);
            process.StandardInput.Flush();
            var line = process.StandardOutput.ReadLineAsync();
            if (!line.Wait(timeout) || line.Result != "listening")
            {
                throw new IOException(process.HasExited
                    ? $"The network process ended before it listened (exit code {process.ExitCode})."
                    : "The network process did not listen in time.");
            }

            return process;
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            process.Dispose();
            throw;
        }
    }
}
