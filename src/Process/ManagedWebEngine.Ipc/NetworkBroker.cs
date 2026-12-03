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
    /// <summary>The host's side: answers each request of the renderer with a new connection to <paramref name="network"/>, until the broker connection closes.</summary>
    /// <remarks>
    /// Each connection is bound to the renderer's <paramref name="token"/> first (its first message, written by the host), so
    /// the network process reads files for it only below the folders granted to that token, which are sent again here.
    /// </remarks>
    internal static async Task ServeAsync(NetworkStream broker, NetworkProcess network, string token, CancellationToken cancellationToken)
    {
        var request = new byte[1];
        try
        {
            while (await broker.ReadAsync(request, cancellationToken).ConfigureAwait(false) == 1)
            {
                // A plain blocking connect: the socket is never registered with this process's event loop, and it is handed
                // over whole. Disposing it normally would shut the connection down for the renderer too, so only this
                // process's descriptor is closed.
                var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    connection.Connect(new UnixDomainSocketEndPoint(network.Endpoint));
                    connection.Send(NetworkWire.Message(NetworkMessageKind.Bind, 0, w => w.Write(token)));
                    try
                    {
                        await network.ResendGrantsAsync(token, cancellationToken).ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        // Its file requests fail until the next grant; other requests work.
                    }

                    var descriptor = (int)connection.SafeHandle.DangerousGetHandle();
                    DescriptorPassing.Send(broker.Socket, descriptor);
                    connection.SafeHandle.SetHandleAsInvalid();
                    DescriptorPassing.Close(descriptor);
                }
                catch (SocketException)
                {
                    // Not listening (it is being restarted): the renderer gets none and asks again.
                    DescriptorPassing.Send(broker.Socket, -1);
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

    /// <summary>
    /// The renderer's side: a new connection to the network process from the host, over <paramref name="brokerStream"/> (the
    /// stream <see cref="IpcTransport.ConnectAsync"/> returned for the broker endpoint, a Unix domain socket).
    /// </summary>
    public static async Task<Stream> ConnectAsync(Stream brokerStream, CancellationToken cancellationToken)
    {
        var broker = (brokerStream as NetworkStream)?.Socket
            ?? throw new ArgumentException("The broker is a Unix domain socket's stream.", nameof(brokerStream));
        await broker.SendAsync(new byte[] { 1 }, cancellationToken).ConfigureAwait(false);
        var (descriptor, _) = await Task.Run(() => DescriptorPassing.Receive(broker, cancellationToken), CancellationToken.None).ConfigureAwait(false);
        if (descriptor < 0)
        {
            throw new IOException("The host has no connection to the network process.");
        }

        return new NetworkStream(new Socket(new SafeSocketHandle(descriptor, ownsHandle: true)), ownsSocket: true);
    }
}
