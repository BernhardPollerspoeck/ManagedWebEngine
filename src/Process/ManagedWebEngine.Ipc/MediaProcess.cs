using System.Diagnostics;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The media process of an engine (#1486), kept by the host: started from the media program (ManagedWebEngine.MediaProcess) on
/// the first use of a media element by any renderer, it serves every renderer of the engine with the system's media backend.
/// When it ended (a codec crash, or someone killed it) the renderers' connections break, their media elements report an
/// error, and the next connection a renderer asks for starts it again.
/// </summary>
public sealed class MediaProcess : IAsyncDisposable
{
    private readonly string _programPath;
    private readonly string? _allowedIdentity;
    private readonly TimeSpan _startTimeout;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _sessionDirectory;
    private Process? _process;
    private string? _endpoint;
    private bool _disposed;

    /// <summary>
    /// The media process of the program at <paramref name="programPath"/> (its .dll or executable), not started yet.
    /// <paramref name="allowedIdentity"/> is the sandboxed renderers' identity, which may connect to its pipe too (Windows).
    /// </summary>
    public MediaProcess(string programPath, string? allowedIdentity = null, TimeSpan? startTimeout = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(programPath);
        _programPath = programPath;
        _allowedIdentity = allowedIdentity;
        _startTimeout = startTimeout ?? TimeSpan.FromSeconds(30);
    }

    /// <summary>The running media process's id, or null before the first use and after it ended.</summary>
    public int? ProcessId => _process is { HasExited: false } process ? process.Id : null;

    /// <summary>How often the media process was started (the first time and after it ended).</summary>
    public int Starts { get; private set; }

    /// <summary>The endpoint of the running media process; starts it first when it is not running.</summary>
    public async Task<string> EnsureStartedAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_process is { HasExited: false } && _endpoint is not null)
            {
                return _endpoint;
            }

            _process?.Dispose();
            _process = null;
            _sessionDirectory ??= IpcEngineConnection.CreateSessionDirectory();
            var endpoint = IpcTransport.NewEndpoint(_sessionDirectory, $"media-{Starts}.sock");
            _process = Start(endpoint);
            _endpoint = endpoint;
            Starts++;
            return endpoint;
        }
        finally
        {
            _lock.Release();
        }
    }

    private Process Start(string endpoint)
    {
        var start = IpcEngineConnection.RendererStartInfo(_programPath);
        start.ArgumentList.Add("--endpoint");
        start.ArgumentList.Add(endpoint);
        if (_allowedIdentity is not null)
        {
            start.ArgumentList.Add("--allow");
            start.ArgumentList.Add(_allowedIdentity);
        }

        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        var process = Process.Start(start) ?? throw new IOException("The media process could not be started.");
        try
        {
            var line = process.StandardOutput.ReadLineAsync();
            if (!line.Wait(_startTimeout) || line.Result != "listening")
            {
                throw new IOException(process.HasExited
                    ? $"The media process ended before it listened (exit code {process.ExitCode})."
                    : "The media process did not listen in time.");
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

    public async ValueTask DisposeAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_process is { } process)
            {
                try
                {
                    // Closing its standard input ends the media program.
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
            }

            if (_sessionDirectory is not null)
            {
                IpcEngineConnection.TryDelete(_sessionDirectory);
            }
        }
        finally
        {
            _lock.Release();
        }
    }
}
