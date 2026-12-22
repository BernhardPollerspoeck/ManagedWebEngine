using System.Net.Sockets;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The network program's Unix domain sockets on Linux (#1464), made before it installs its seccomp filter, which allows it to
/// create none: its endpoint, listening for the renderers, and its one connection to the host's file socket (none without
/// one). Passed to <see cref="NetworkServer.ServeAsync"/>, which serves on them and disposes them.
/// </summary>
public sealed class NetworkSockets : IDisposable
{
    private NetworkSockets(Socket listener, Socket? hostFiles)
    {
        Listener = listener;
        HostFiles = hostFiles;
    }

    internal Socket Listener { get; }

    internal Socket? HostFiles { get; }

    /// <summary>Listens on <paramref name="endpoint"/> (a socket path) and connects to the host's file socket <paramref name="hostFiles"/>.</summary>
    public static NetworkSockets Open(string endpoint, string? hostFiles)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpoint);
        var listener = IpcTransport.Listen(endpoint);
        Socket? files = null;
        try
        {
            if (hostFiles is not null)
            {
                files = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                files.Connect(new UnixDomainSocketEndPoint(hostFiles));
            }

            return new NetworkSockets(listener, files);
        }
        catch
        {
            files?.Dispose();
            listener.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Listener.Dispose();
        HostFiles?.Dispose();
    }
}
