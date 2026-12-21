using System.Diagnostics;
using System.Net.Sockets;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The GPU process of an engine (#1222), kept by the host: started from the GPU program (ManagedWebEngine.GpuProcess) on the
/// first use of WebGPU or WebGL by any renderer, it serves every renderer of the engine. When it ended (a driver crash, or
/// someone killed it) the renderers' connections break, their devices and WebGL contexts are lost, and the next connection a
/// renderer asks for starts it again.
/// </summary>
public sealed class GpuProcess : IAsyncDisposable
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
    /// The GPU process of the program at <paramref name="programPath"/> (its .dll or executable), not started yet.
    /// <paramref name="allowedIdentity"/> is the sandboxed renderers' identity, which may connect to its pipe too (Windows).
    /// </summary>
    public GpuProcess(string programPath, string? allowedIdentity = null, TimeSpan? startTimeout = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(programPath);
        _programPath = programPath;
        _allowedIdentity = allowedIdentity;
        _startTimeout = startTimeout ?? TimeSpan.FromSeconds(30);
    }

    /// <summary>The running GPU process's id, or null before the first use and after it ended.</summary>
    public int? ProcessId => _process is { HasExited: false } process ? process.Id : null;

    /// <summary>How often the GPU process was started (the first time and after it ended).</summary>
    public int Starts { get; private set; }

    /// <summary>The endpoint of the running GPU process; starts it first when it is not running.</summary>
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
            var endpoint = IpcTransport.NewEndpoint(_sessionDirectory, $"gpu-{Starts}.sock");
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
        var process = Process.Start(start) ?? throw new IOException("The GPU process could not be started.");
        try
        {
            var line = process.StandardOutput.ReadLineAsync();
            if (!line.Wait(_startTimeout) || line.Result != "listening")
            {
                throw new IOException(process.HasExited
                    ? $"The GPU process ended before it listened (exit code {process.ExitCode})."
                    : "The GPU process did not listen in time.");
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
                    // Closing its standard input ends the GPU program.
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

/// <summary>
/// How a renderer reaches the GPU process (#1222) and the media process (#1486): it asks its host over its GPU broker
/// connection (one byte: <see cref="GpuRequest"/> or <see cref="MediaRequest"/>), the host starts that process if it is not
/// running and answers on Linux with a connected socket passed as a file descriptor (SCM_RIGHTS; a sandboxed renderer may not
/// create sockets), on Windows with the process's pipe name. The renderer asks again after the process ended, which starts it
/// again. The answer is "none" for a process the host does not keep.
/// </summary>
public static class GpuBroker
{
    /// <summary>The request byte for a connection to the GPU process.</summary>
    internal const byte GpuRequest = 1;

    /// <summary>The request byte for a connection to the media process.</summary>
    internal const byte MediaRequest = 2;

    /// <summary>The host's side: answers each request of the renderer until the broker connection closes.</summary>
    internal static async Task ServeAsync(Stream broker, GpuProcess? gpu, MediaProcess? media, CancellationToken cancellationToken)
    {
        var request = new byte[1];
        try
        {
            while (await broker.ReadAsync(request, cancellationToken).ConfigureAwait(false) == 1)
            {
                string? endpoint;
                try
                {
                    endpoint = request[0] switch
                    {
                        GpuRequest when gpu is not null => await gpu.EnsureStartedAsync(cancellationToken).ConfigureAwait(false),
                        MediaRequest when media is not null => await media.EnsureStartedAsync(cancellationToken).ConfigureAwait(false),
                        _ => null,
                    };
                }
                catch (IOException)
                {
                    endpoint = null;
                }

                if (OperatingSystem.IsWindows())
                {
                    await broker.WriteAsync(NetworkWire.Message(NetworkMessageKind.Reply, 0, w => w.Write(endpoint ?? "")), cancellationToken)
                        .ConfigureAwait(false);
                    continue;
                }

                var socket = ((NetworkStream)broker).Socket;
                if (endpoint is null)
                {
                    DescriptorPassing.Send(socket, -1);
                    continue;
                }

                // As the network broker: a plain blocking connect, handed over whole; only this process's descriptor is closed.
                var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    connection.Connect(new UnixDomainSocketEndPoint(endpoint));
                    var descriptor = (int)connection.SafeHandle.DangerousGetHandle();
                    DescriptorPassing.Send(socket, descriptor);
                    connection.SafeHandle.SetHandleAsInvalid();
                    DescriptorPassing.Close(descriptor);
                }
                catch (SocketException)
                {
                    DescriptorPassing.Send(socket, -1);
                }
                finally
                {
                    connection.Dispose();
                }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException or SocketException)
        {
            // The renderer is gone or the connection ends.
        }
    }

    /// <summary>The renderer's side: a new connection to the GPU process over <paramref name="brokerStream"/>.</summary>
    public static Stream Connect(Stream brokerStream) => Connect(brokerStream, GpuRequest);

    /// <summary>The renderer's side: a new connection to the media process over <paramref name="brokerStream"/> (#1486).</summary>
    public static Stream ConnectMedia(Stream brokerStream) => Connect(brokerStream, MediaRequest);

    // The GPU client and the media client share the broker connection: one request and its answer at a time.
    private static Stream Connect(Stream brokerStream, byte request)
    {
        lock (brokerStream)
        {
            return ConnectLocked(brokerStream, request);
        }
    }

    private static Stream ConnectLocked(Stream brokerStream, byte request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        brokerStream.Write([request]);
        brokerStream.Flush();
        if (OperatingSystem.IsWindows())
        {
            var reply = NetworkWire.ReadAsync(brokerStream, timeout.Token).AsTask().GetAwaiter().GetResult()
                ?? throw new IOException("The host closed the GPU broker.");
            var endpoint = NetworkWire.Reader(reply.Payload).ReadString();
            return endpoint.Length == 0
                ? throw new IOException("The host has no such process.")
                : IpcTransport.ConnectAsync(endpoint, timeout.Token).GetAwaiter().GetResult();
        }

        var socket = (brokerStream as NetworkStream)?.Socket
            ?? throw new ArgumentException("The GPU broker is a Unix domain socket's stream.", nameof(brokerStream));
        var (descriptor, _) = DescriptorPassing.Receive(socket, timeout.Token);
        return descriptor < 0
            ? throw new IOException("The host has no such process.")
            : new NetworkStream(new Socket(new SafeSocketHandle(descriptor, ownsHandle: true)), ownsSocket: true);
    }
}
