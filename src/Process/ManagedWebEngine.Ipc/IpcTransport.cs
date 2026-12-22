using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The message channel between the processes: a named pipe on Windows, a Unix domain socket on Linux. The host listens on an
/// endpoint (a pipe name, or the socket's path) and passes it to the renderer, which connects. Only processes of the same
/// user can connect: the pipe is created and opened with CurrentUserOnly, the socket lives in a folder only the user can enter.
/// </summary>
public static partial class IpcTransport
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
    /// The channel of a sandboxed renderer on Windows, which may not open the host's pipe by name: a pipe on
    /// <paramref name="endpoint"/> connected in this process, the server end for the host and the client end to hand over to
    /// the renderer as a handle (its <c>--endpoint-handle</c>); the host closes its copy once the renderer started. The client
    /// end is not inheritable: the sandbox makes it inheritable only for the renderer's start, so no other process started
    /// meanwhile inherits it (which would keep the pipe open after the renderer died).
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static (NamedPipeServerStream Server, NamedPipeClientStream Client) CreateInheritablePair(string endpoint)
    {
        var server = new NamedPipeServerStream(endpoint, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            var connected = server.WaitForConnectionAsync();
            var client = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                TokenImpersonationLevel.None, HandleInheritability.None);
            try
            {
                client.Connect(TimeSpan.FromSeconds(10));
                connected.GetAwaiter().GetResult();
                return (server, client);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        catch
        {
            server.Dispose();
            throw;
        }
    }

    /// <summary>The renderer's side of <see cref="CreateInheritablePair"/>: the connected pipe whose handle it inherited (Windows).</summary>
    [SupportedOSPlatform("windows")]
    public static Stream FromInheritedHandle(nint handle) =>
        new NamedPipeClientStream(PipeDirection.InOut, isAsync: true, new SafePipeHandle(handle, ownsHandle: true));

    /// <summary>
    /// Listens on <paramref name="endpoint"/> and passes the stream of every connection to <paramref name="accepted"/> until
    /// <paramref name="cancellationToken"/> is cancelled (the network process: every renderer connects to it). On Linux a
    /// socket file left at the endpoint by an earlier process (one that crashed) is replaced. On Windows
    /// <paramref name="allowedIdentity"/> (a SID, the renderers' AppContainer) may connect too: the pipe grants it read and
    /// write and carries the low integrity label, so a sandboxed renderer can open it by name, also again after the network
    /// process was restarted.
    /// </summary>
    internal static async Task AcceptManyAsync(string endpoint, Action listening, Action<Stream> accepted, CancellationToken cancellationToken,
        string? allowedIdentity = null, Socket? listeningSocket = null)
    {
        if (OperatingSystem.IsWindows())
        {
            var first = true;
            while (true)
            {
                var pipe = allowedIdentity is null
                    ? new NamedPipeServerStream(endpoint, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly)
                    : CreateSharedPipe(endpoint, allowedIdentity);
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

        // A sandboxed network process gets its endpoint listening already (#1464): it may create no Unix domain socket itself.
        using var listener = listeningSocket ?? Listen(endpoint);
        listening();
        while (true)
        {
            var socket = await listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
            accepted(new NetworkStream(socket, ownsSocket: true));
        }
    }

    /// <summary>A Unix domain socket listening on <paramref name="endpoint"/> (a path; an old socket file there is replaced).</summary>
    internal static Socket Listen(string endpoint)
    {
        File.Delete(endpoint);
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(endpoint));
            listener.Listen(64);
            return listener;
        }
        catch
        {
            listener.Dispose();
            throw;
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

    private const uint PipeAccessDuplex = 0x3;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint PipeRejectRemoteClients = 0x8;
    private const uint PipeUnlimitedInstances = 255;

    // A pipe instance with an explicit security descriptor: the token's owner (as for .NET's own CurrentUserOnly pipes: the
    // user, or the Administrators group in an elevated process) owns it, owner and user have full access, the allowed identity
    // may read and write (FILE_GENERIC_READ | FILE_GENERIC_WRITE), and the low label lets a low integrity process write to it.
    // A client with CurrentUserOnly compares the pipe's owner with its own token's owner, so the owner must be that one.
    // The descriptor is built from SDDL with the system's own parser, not with PipeSecurity, which cannot carry the label.
    [SupportedOSPlatform("windows")]
    private static unsafe NamedPipeServerStream CreateSharedPipe(string endpoint, string allowedIdentity)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!.Value;
        var owner = identity.Owner!.Value;
        var sid = new SecurityIdentifier(allowedIdentity).Value;
        var userAce = owner == user ? "" : $"(A;;FA;;;{user})";
        var sddl = $"O:{owner}D:P(A;;FA;;;{owner}){userAce}(A;;0x12019f;;;{sid})S:(ML;;NW;;;LW)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out var descriptor, 0))
        {
            throw new IOException($"The network pipe's security descriptor could not be built (error {Marshal.GetLastPInvokeError()}).");
        }

        try
        {
            var attributes = new SecurityAttributes { Length = sizeof(SecurityAttributes), SecurityDescriptor = descriptor };
            var handle = CreateNamedPipeW(@"\\.\pipe\" + endpoint, PipeAccessDuplex | FileFlagOverlapped, PipeRejectRemoteClients,
                PipeUnlimitedInstances, 0, 0, 0, &attributes);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                throw new IOException($"The network pipe could not be created (error {error}).");
            }

            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out nint descriptor,
        nint size);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances,
        uint outBufferSize, uint inBufferSize, uint defaultTimeout, SecurityAttributes* securityAttributes);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint SecurityDescriptor;
        public int InheritHandle;
    }
}
