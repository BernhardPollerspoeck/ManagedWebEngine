using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace ManagedWebEngine.Sandbox.Linux;

/// <summary>
/// Passes a file descriptor over a connected Unix domain socket (SCM_RIGHTS): how a sandboxed renderer, which may not create
/// sockets, gets a new connection to the network process from its host. One byte travels with it: 1 with a descriptor, 0
/// when the host had none to give.
/// </summary>
public static unsafe class DescriptorPassing
{
    private const int SolSocket = 1;
    private const int ScmRights = 1;
    private const short PollIn = 1;
    private const short PollOut = 4;
    // CMSG_SPACE(sizeof(int)) on 64-bit Linux: a 16-byte header and the descriptor, aligned to 8.
    private const int ControlSpace = 24;
    private const int ControlLength = 20;

    /// <summary>Sends <paramref name="descriptor"/> (or none, for a value below 0) over <paramref name="socket"/>.</summary>
    public static void Send(Socket socket, int descriptor)
    {
        ArgumentNullException.ThrowIfNull(socket);
        var data = (byte)(descriptor >= 0 ? 1 : 0);
        var control = stackalloc byte[ControlSpace];
        new Span<byte>(control, ControlSpace).Clear();
        var iov = new Native.IoVec { Base = &data, Length = 1 };
        var message = new Native.MsgHdr { Iov = &iov, IovLength = 1 };
        if (descriptor >= 0)
        {
            *(nuint*)control = ControlLength;
            *(int*)(control + 8) = SolSocket;
            *(int*)(control + 12) = ScmRights;
            *(int*)(control + 16) = descriptor;
            message.Control = control;
            message.ControlLength = ControlSpace;
        }

        var handle = socket.SafeHandle.DangerousGetHandle();
        while (Native.sendmsg(handle, &message, 0) < 0)
        {
            Wait(handle, PollOut, "send");
        }
    }

    /// <summary>Closes a descriptor of this process (after it was passed on).</summary>
    public static void Close(int descriptor) => Native.close(descriptor);

    /// <summary>
    /// Waits for a descriptor on <paramref name="socket"/>: the received descriptor, or -1 when the other side had none.
    /// Throws <see cref="IOException"/> when the socket closed or failed.
    /// </summary>
    public static int Receive(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        byte data = 0;
        var control = stackalloc byte[ControlSpace];
        new Span<byte>(control, ControlSpace).Clear();
        var iov = new Native.IoVec { Base = &data, Length = 1 };
        var message = new Native.MsgHdr { Iov = &iov, IovLength = 1, Control = control, ControlLength = ControlSpace };
        var handle = socket.SafeHandle.DangerousGetHandle();
        nint received;
        // MSG_CMSG_CLOEXEC: the descriptor is not inherited by anything (the renderer starts nothing anyway).
        while ((received = Native.recvmsg(handle, &message, 0x40000000)) < 0)
        {
            Wait(handle, PollIn, "receive");
        }

        if (received == 0)
        {
            throw new IOException("The host closed the descriptor channel.");
        }

        if (data == 1 && message.ControlLength >= ControlLength && *(int*)(control + 8) == SolSocket && *(int*)(control + 12) == ScmRights)
        {
            return *(int*)(control + 16);
        }

        return -1;
    }

    // The socket is non-blocking (.NET's sockets are): wait until it is ready; any other error ends the exchange.
    private static void Wait(nint handle, short events, string what)
    {
        var error = Marshal.GetLastPInvokeError();
        if (error == Native.EINTR)
        {
            return;
        }

        if (error != Native.EAGAIN)
        {
            throw new IOException($"Could not {what} a file descriptor (errno {error}).");
        }

        var poll = new Native.PollFd { Fd = (int)handle, Events = events };
        Native.poll(&poll, 1, -1);
    }
}
