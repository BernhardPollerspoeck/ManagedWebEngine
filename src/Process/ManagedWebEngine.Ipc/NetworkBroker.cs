using System.Net.Sockets;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// How a sandboxed renderer reaches the network process: it may not create sockets, so it asks its host over its broker
/// connection (one byte), and the host connects to the network process and passes the connected socket back as a file
/// descriptor (SCM_RIGHTS). The renderer asks again after the network process was restarted, so it reconnects as before (Linux only).
/// </summary>
public static class NetworkBroker
{
    /// <summary>The host's side: answers each request of the renderer with a new connection to <paramref name="networkEndpoint"/>, until the broker connection closes.</summary>
    internal static async Task ServeAsync(NetworkStream broker, string networkEndpoint, CancellationToken cancellationToken)
    {
        var request = new byte[1];
        try
        {
            while (await broker.ReadAsync(request, cancellationToken).ConfigureAwait(false) == 1)
            {
                NetworkStream? connection = null;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(2));
                    connection = (NetworkStream)await IpcTransport.ConnectAsync(networkEndpoint, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    // Not listening (it is being restarted): the renderer gets none and asks again.
                }

                // The renderer gets its own copy of the descriptor; the host's copy closes with the stream.
                DescriptorPassing.Send(broker.Socket, connection is null ? -1 : (int)connection.Socket.SafeHandle.DangerousGetHandle());
                if (connection is not null)
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException or SocketException)
        {
            // The renderer is gone or the connection ends.
        }
    }

    /// <summary>The renderer's side: a new connection to the network process from the host, over <paramref name="broker"/>.</summary>
    public static async Task<Stream> ConnectAsync(Socket broker, CancellationToken cancellationToken)
    {
        await broker.SendAsync(new byte[] { 1 }, cancellationToken).ConfigureAwait(false);
        var descriptor = await Task.Run(() => DescriptorPassing.Receive(broker), CancellationToken.None).ConfigureAwait(false);
        if (descriptor < 0)
        {
            throw new IOException("The host has no connection to the network process.");
        }

        return new NetworkStream(new Socket(new SafeSocketHandle(descriptor, ownsHandle: true)), ownsSocket: true);
    }
}
