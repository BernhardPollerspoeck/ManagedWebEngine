using ManagedWebEngine.Host;
using System.Diagnostics;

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
    private readonly UserAgentOptions _userAgent;
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private Process _process;
    // The control connection's secret (the program's first input line) and the folders granted per renderer token (#1217);
    // kept here, so a restarted network program gets them again.
    private readonly string _secret;
    private readonly Dictionary<string, HashSet<string>> _grants = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _controlLock = new(1, 1);
    private Stream? _control;
    private int _nextControlId;
    private bool _disposed;

    private NetworkProcess(string programPath, string sessionDirectory, string endpoint, TimeSpan startTimeout, string? allowedIdentity,
        string? cookieFolder, UserAgentOptions userAgent, Process process, string secret)
    {
        _allowedIdentity = allowedIdentity;
        _cookieFolder = cookieFolder;
        _userAgent = userAgent;
        _secret = secret;
        _programPath = programPath;
        _sessionDirectory = sessionDirectory;
        Endpoint = endpoint;
        _startTimeout = startTimeout;
        _process = process;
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
    /// (#1274; Core names one on every request); null takes the default options.
    /// </summary>
    public static NetworkProcess Start(string programPath, TimeSpan? startTimeout = null, string? allowedIdentity = null,
        string? cookieFolder = null, UserAgentOptions? userAgent = null)
    {
        userAgent ??= new UserAgentOptions();
        ArgumentException.ThrowIfNullOrEmpty(programPath);
        // Fails early for a missing program.
        IpcEngineConnection.RendererStartInfo(programPath);
        var sessionDirectory = IpcEngineConnection.CreateSessionDirectory();
        var endpoint = IpcTransport.NewEndpoint(sessionDirectory, "network.sock");
        var timeout = startTimeout ?? TimeSpan.FromSeconds(30);
        try
        {
            var secret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            var process = StartProgram(programPath, endpoint, timeout, allowedIdentity, cookieFolder, userAgent, secret);
            return new NetworkProcess(programPath, sessionDirectory, endpoint, timeout, allowedIdentity, cookieFolder, userAgent, process, secret);
        }
        catch
        {
            IpcEngineConnection.TryDelete(sessionDirectory);
            throw;
        }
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
                var next = StartProgram(_programPath, Endpoint, _startTimeout, _allowedIdentity, _cookieFolder, _userAgent, _secret);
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

    // Over the host's own control connection; a broken one (the program was restarted) is connected again once.
    private async Task SendGrantsAsync(string token, string[] folders, CancellationToken cancellationToken)
    {
        await _controlLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (_control is null)
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        timeout.CancelAfter(_startTimeout);
                        _control = await IpcTransport.ConnectAsync(Endpoint, timeout.Token).ConfigureAwait(false);
                        await _control.WriteAsync(NetworkWire.Message(NetworkMessageKind.Control, 0, w => w.Write(_secret)), cancellationToken)
                            .ConfigureAwait(false);
                    }

                    foreach (var folder in folders)
                    {
                        var id = ++_nextControlId;
                        await _control.WriteAsync(NetworkWire.Message(NetworkMessageKind.Grant, id, w =>
                        {
                            w.Write(token);
                            w.Write(folder);
                        }), cancellationToken).ConfigureAwait(false);
                        if (await NetworkWire.ReadAsync(_control, cancellationToken).ConfigureAwait(false) is not (NetworkMessageKind.Reply, _, _))
                        {
                            throw new IOException("The network process refused the grant.");
                        }
                    }

                    return;
                }
                catch (Exception exception) when (exception is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
                    or InvalidDataException)
                {
                    if (_control is not null)
                    {
                        await _control.DisposeAsync().ConfigureAwait(false);
                        _control = null;
                    }

                    if (attempt > 0)
                    {
                        throw new IOException($"The folder could not be granted: {exception.Message}", exception);
                    }
                }
            }
        }
        finally
        {
            _controlLock.Release();
        }
    }

    private static Process StartProgram(string programPath, string endpoint, TimeSpan timeout, string? allowedIdentity, string? cookieFolder,
        UserAgentOptions userAgent, string secret)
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
