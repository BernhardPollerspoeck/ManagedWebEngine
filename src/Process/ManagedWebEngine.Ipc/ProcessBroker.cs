using System.Net.Sockets;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// How a renderer reaches the GPU process (#1222) and the media process (#1486): it asks its host over its process broker
/// connection (one byte: <see cref="GpuRequest"/> or <see cref="MediaRequest"/>), the host starts that process if it is not
/// running and answers on Linux with a connected socket passed as a file descriptor (SCM_RIGHTS; a sandboxed renderer may not
/// create sockets), on Windows with the process's pipe name. The renderer asks again after the process ended, which starts it
/// again. The answer is "none" for a process the host does not keep.
/// </summary>
public static class ProcessBroker
{
    /// <summary>The request byte for a connection to the GPU process.</summary>
    internal const byte GpuRequest = 1;

    /// <summary>The request byte for a connection to the media process.</summary>
    internal const byte MediaRequest = 2;

    /// <summary>The host's side: answers each request of the renderer until the broker connection closes.</summary>
    /// <remarks>
    /// On Linux a media connection starts with the host's <see cref="MediaMessageKind.Identify"/> with the renderer's
    /// <paramref name="captureToken"/> (#1506), written before the renderer gets the connection, so the media process knows
    /// which grants of the host apply to it.
    /// </remarks>
    internal static async Task ServeAsync(Stream broker, GpuProcess? gpu, MediaProcess? media, CancellationToken cancellationToken,
        string? captureToken = null)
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
                    if (request[0] == MediaRequest && captureToken is not null)
                    {
                        connection.Send(MediaWire.Message(MediaMessageKind.Identify, 0, w => w.Write(captureToken)));
                    }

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
    public static Stream ConnectGpu(Stream brokerStream) => Connect(brokerStream, GpuRequest);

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
                ?? throw new IOException("The host closed the process broker.");
            var endpoint = NetworkWire.Reader(reply.Payload).ReadString();
            return endpoint.Length == 0
                ? throw new IOException("The host has no such process.")
                : IpcTransport.ConnectAsync(endpoint, timeout.Token).GetAwaiter().GetResult();
        }

        var socket = (brokerStream as NetworkStream)?.Socket
            ?? throw new ArgumentException("The process broker is a Unix domain socket's stream.", nameof(brokerStream));
        var (descriptor, _) = DescriptorPassing.Receive(socket, timeout.Token);
        return descriptor < 0
            ? throw new IOException("The host has no such process.")
            : new NetworkStream(new Socket(new SafeSocketHandle(descriptor, ownsHandle: true)), ownsSocket: true);
    }
}
