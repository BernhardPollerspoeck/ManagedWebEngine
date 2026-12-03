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
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private Process _process;
    private bool _disposed;

    private NetworkProcess(string programPath, string sessionDirectory, string endpoint, TimeSpan startTimeout, string? allowedIdentity,
        Process process)
    {
        _allowedIdentity = allowedIdentity;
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
    /// may connect to the network process's pipe too.
    /// </summary>
    public static NetworkProcess Start(string programPath, TimeSpan? startTimeout = null, string? allowedIdentity = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(programPath);
        // Fails early for a missing program.
        IpcEngineConnection.RendererStartInfo(programPath);
        var sessionDirectory = IpcEngineConnection.CreateSessionDirectory();
        var endpoint = IpcTransport.NewEndpoint(sessionDirectory, "network.sock");
        var timeout = startTimeout ?? TimeSpan.FromSeconds(30);
        try
        {
            var process = StartProgram(programPath, endpoint, timeout, allowedIdentity);
            return new NetworkProcess(programPath, sessionDirectory, endpoint, timeout, allowedIdentity, process);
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
                var next = StartProgram(_programPath, Endpoint, _startTimeout, _allowedIdentity);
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
    private static Process StartProgram(string programPath, string endpoint, TimeSpan timeout, string? allowedIdentity)
    {
        var start = IpcEngineConnection.RendererStartInfo(programPath);
        start.ArgumentList.Add("--endpoint");
        start.ArgumentList.Add(endpoint);
        if (allowedIdentity is not null)
        {
            start.ArgumentList.Add("--allow");
            start.ArgumentList.Add(allowedIdentity);
        }

        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        var process = Process.Start(start) ?? throw new IOException("The network process could not be started.");
        try
        {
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
