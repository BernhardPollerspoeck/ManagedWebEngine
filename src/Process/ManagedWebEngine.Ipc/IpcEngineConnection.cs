using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The host's end of the message channel to an engine in its own process (the renderer program): the same
/// <see cref="IEngineConnection"/> as in-process. Messages travel as length-prefixed JSON over a named pipe (Windows) or a
/// Unix domain socket (Linux); frames are read from shared memory. When the renderer ends unexpectedly, every page the host
/// created gets an <see cref="EngineFault"/>, and so does every later message to a page, so the host never waits forever.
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
    private readonly SharedFrameReader _frames;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _reader;
    private string? _lost;
    private bool _disposed;

    private IpcEngineConnection(Stream stream, Process? process, string sessionDirectory)
    {
        _stream = stream;
        _process = process;
        _sessionDirectory = sessionDirectory;
        _frames = new SharedFrameReader(sessionDirectory);
        _reader = Task.Run(ReadLoopAsync);
    }

    public IFrameBuffers Frames => _frames;

    /// <summary>The renderer's process id.</summary>
    public int ProcessId => _process?.Id ?? throw new InvalidOperationException("The connection has no process.");

    /// <summary>
    /// Starts the renderer program (<paramref name="rendererPath"/>: its .dll, run with the dotnet host, or its executable)
    /// with <paramref name="rendererArguments"/>, and waits until it connected. Throws <see cref="IOException"/> if it ends
    /// or does not connect within <paramref name="connectTimeout"/> (default 30 s).
    /// </summary>
    public static IpcEngineConnection Start(string rendererPath, IEnumerable<string>? rendererArguments = null,
        TimeSpan? connectTimeout = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(rendererPath);
        if (!File.Exists(rendererPath))
        {
            throw new FileNotFoundException("The renderer program was not found.", rendererPath);
        }

        var sessionDirectory = CreateSessionDirectory();
        var endpoint = IpcTransport.NewEndpoint(sessionDirectory);
        var start = new ProcessStartInfo { UseShellExecute = false };
        if (rendererPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            start.FileName = DotnetHost();
            start.ArgumentList.Add(rendererPath);
        }
        else
        {
            start.FileName = rendererPath;
        }

        foreach (var argument in (string[])["--endpoint", endpoint, "--frames", sessionDirectory, .. rendererArguments ?? []])
        {
            start.ArgumentList.Add(argument);
        }

        Process? process = null;
        try
        {
            using var timeout = new CancellationTokenSource(connectTimeout ?? TimeSpan.FromSeconds(30));
            var stream = ConnectAsync(endpoint, start, p => process = p, timeout.Token).GetAwaiter().GetResult();
            return new IpcEngineConnection(stream, process, sessionDirectory);
        }
        catch (Exception exception)
        {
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
        // Closing the stream ends the renderer: it sees the end of its stream and exits.
        await _stream.DisposeAsync().ConfigureAwait(false);
        await _reader.ConfigureAwait(false);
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

        _frames.Dispose();
        _writeLock.Dispose();
        _stop.Dispose();
        TryDelete(_sessionDirectory);
        _toHost.Writer.TryComplete();
    }

    private async Task ReadLoopAsync()
    {
        string reason;
        try
        {
            while (await MessageFraming.ReadAsync(_stream, _stop.Token).ConfigureAwait(false) is { } json)
            {
                _toHost.Writer.TryWrite(IpcSerializer.DeserializeEngineMessage(json));
            }

            reason = "The renderer closed the connection.";
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException
            or JsonException or InvalidDataException)
        {
            reason = $"The connection to the renderer broke: {exception.Message}";
        }

        if (_stop.IsCancellationRequested)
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
                reason = $"The renderer process ended unexpectedly (exit code {_process.ExitCode}).";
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
        if (message is not (FrameAck or ClosePage))
        {
            _toHost.Writer.TryWrite(new EngineFault(message.Page, _lost!));
        }
    }

    private static async Task<Stream> ConnectAsync(string endpoint, ProcessStartInfo start, Action<Process> started,
        CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Process? process = null;
        var accept = IpcTransport.AcceptOneAsync(endpoint, () =>
        {
            process = Process.Start(start) ?? throw new IOException("The renderer could not be started.");
            started(process);
        }, stop.Token);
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

    /// <summary>The dotnet host that runs this process if there is one, else the one on the PATH.</summary>
    private static string DotnetHost()
    {
        var current = Environment.ProcessPath;
        if (current is not null && Path.GetFileNameWithoutExtension(current).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return current;
        }

        return Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host) ? host : "dotnet";
    }

    // On Linux the session lives in /dev/shm (memory) when it exists, else in the temporary folder.
    private static string CreateSessionDirectory()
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

    private static void TryDelete(string directory)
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
