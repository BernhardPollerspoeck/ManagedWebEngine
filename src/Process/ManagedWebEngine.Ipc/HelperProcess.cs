using System.Diagnostics;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// A helper process of an engine kept by the host, the GPU process (#1222) and the media process (#1486): started from its
/// program on the first connection any renderer asks for, it serves every renderer of the engine. When it ended (a crash, or
/// someone killed it) the renderers' connections break, and the next connection a renderer asks for starts it again. The
/// program takes <c>--endpoint</c> (and <c>--allow</c>), prints "listening" and ends when its standard input closes.
/// </summary>
public abstract class HelperProcess : IAsyncDisposable
{
    private readonly string _name;
    private readonly string? _allowedIdentity;
    private readonly TimeSpan _startTimeout;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _sessionDirectory;
    private Process? _process;
    private string? _endpoint;
    private bool _disposed;
    // Guards the writes to the process's standard input (the media process's capture grants, #1506).
    private readonly Lock _input = new();

    /// <summary>
    /// The <paramref name="name"/> process (its endpoint's prefix and the name in its errors) of the program at
    /// <paramref name="programPath"/> (its .dll or executable), not started yet. <paramref name="allowedIdentity"/> is the
    /// sandboxed renderers' identity, which may connect to its pipe too (Windows).
    /// </summary>
    protected HelperProcess(string name, string programPath, string? allowedIdentity, TimeSpan? startTimeout)
    {
        ArgumentException.ThrowIfNullOrEmpty(programPath);
        _name = name;
        ProgramPath = programPath;
        _allowedIdentity = allowedIdentity;
        _startTimeout = startTimeout ?? TimeSpan.FromSeconds(30);
    }

    /// <summary>The program (its .dll or executable).</summary>
    protected string ProgramPath { get; }

    /// <summary>The running process's id, or null before the first use and after it ended.</summary>
    public int? ProcessId => _process is { HasExited: false } process ? process.Id : null;

    /// <summary>How often the process was started (the first time and after it ended).</summary>
    public int Starts { get; private set; }

    /// <summary>The endpoint of the running process; starts it first when it is not running.</summary>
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
            var endpoint = IpcTransport.NewEndpoint(_sessionDirectory, $"{_name}-{Starts}.sock");
            var process = Start(endpoint, _sessionDirectory);
            lock (_input)
            {
                _process = process;
                Started();
            }

            _endpoint = endpoint;
            Starts++;
            return endpoint;
        }
        finally
        {
            _lock.Release();
        }
    }

    private Process Start(string endpoint, string sessionDirectory)
    {
        var start = IpcEngineConnection.RendererStartInfo(ProgramPath);
        start.ArgumentList.Add("--endpoint");
        start.ArgumentList.Add(endpoint);
        if (_allowedIdentity is not null)
        {
            start.ArgumentList.Add("--allow");
            start.ArgumentList.Add(_allowedIdentity);
        }

        foreach (var argument in Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start = Confine(start, sessionDirectory);
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        var process = Process.Start(start) ?? throw new IOException($"The {_name} process could not be started.");
        try
        {
            var line = process.StandardOutput.ReadLineAsync();
            if (!line.Wait(_startTimeout) || line.Result != "listening")
            {
                throw new IOException(process.HasExited
                    ? $"The {_name} process ended before it listened (exit code {process.ExitCode})."
                    : $"The {_name} process did not listen in time.");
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

    /// <summary>
    /// A line to the running program's standard input (the media process's capture grants, #1506); nothing when it does not
    /// run (it gets what it needs again in <see cref="Started"/>).
    /// </summary>
    protected void WriteInput(string line)
    {
        lock (_input)
        {
            if (_process is not { HasExited: false } process)
            {
                return;
            }

            try
            {
                process.StandardInput.WriteLine(line);
                process.StandardInput.Flush();
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or ObjectDisposedException)
            {
                // It ended meanwhile; a new one gets the line in Started.
            }
        }
    }

    /// <summary>The program was (re)started and listens; called with the input guarded, so <see cref="WriteInput"/> may be used.</summary>
    protected virtual void Started()
    {
    }

    /// <summary>The program's own arguments after the endpoint's.</summary>
    protected virtual IEnumerable<string> Arguments => [];

    /// <summary>
    /// How the program starts confined: <paramref name="start"/> itself without a sandbox, else the start of the sandbox launcher
    /// around it; <paramref name="sessionDirectory"/> holds the endpoint, the one folder it may write.
    /// </summary>
    protected virtual ProcessStartInfo Confine(ProcessStartInfo start, string sessionDirectory) => start;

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
                    // Closing its standard input ends the program.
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
