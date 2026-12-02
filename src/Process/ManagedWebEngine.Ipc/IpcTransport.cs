using System.IO.Pipes;
using System.Net.Sockets;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The message channel between the processes: a named pipe on Windows, a Unix domain socket on Linux. The host listens on an
/// endpoint (a pipe name, or the socket's path) and passes it to the renderer, which connects. Only processes of the same
/// user can connect: the pipe is created and opened with CurrentUserOnly, the socket lives in a folder only the user can enter.
/// </summary>
public static class IpcTransport
{
    /// <summary>A new endpoint; on Linux the socket file <paramref name="socketName"/> lives in <paramref name="sessionDirectory"/>.</summary>
    internal static string NewEndpoint(string sessionDirectory, string socketName = "ipc.sock") =>
        OperatingSystem.IsWindows() ? $"managedwebengine-{Guid.NewGuid():N}" : Path.Combine(sessionDirectory, socketName);

    /// <summary>Listens on <paramref name="endpoint"/> and returns the stream of the first connection.</summary>
    internal static async Task<Stream> AcceptOneAsync(string endpoint, Action listening, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeServerStream(endpoint, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                listening();
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(endpoint));
        listener.Listen(1);
        listening();
        var socket = await listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
        return new NetworkStream(socket, ownsSocket: true);
    }

    /// <summary>
    /// Listens on <paramref name="endpoint"/> and passes the stream of every connection to <paramref name="accepted"/> until
    /// <paramref name="cancellationToken"/> is cancelled (the network process: every renderer connects to it). On Linux a
    /// socket file left at the endpoint by an earlier process (one that crashed) is replaced.
    /// </summary>
    internal static async Task AcceptManyAsync(string endpoint, Action listening, Action<Stream> accepted, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            var first = true;
            while (true)
            {
                var pipe = new NamedPipeServerStream(endpoint, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    if (first)
                    {
                        listening();
                        first = false;
                    }

                    await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    throw;
                }

                accepted(pipe);
            }
        }

        File.Delete(endpoint);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(endpoint));
        listener.Listen(64);
        listening();
        while (true)
        {
            var socket = await listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
            accepted(new NetworkStream(socket, ownsSocket: true));
        }
    }

    /// <summary>Connects to the host's endpoint (the renderer's side).</summary>
    public static async Task<Stream> ConnectAsync(string endpoint, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpoint);
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.ConnectAsync(cancellationToken).ConfigureAwait(false);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
