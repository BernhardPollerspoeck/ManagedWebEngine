using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace ManagedWebEngine.Sandbox.Linux;

/// <summary>
/// Passes file descriptors over a connected Unix domain socket (SCM_RIGHTS): how a sandboxed renderer, which may not create
/// sockets, gets each connection to the network process from its host, and how it hands the host its frames' shared memory
/// (memfd). Each record is five bytes: 1 with a descriptor (0 without one), then a 32-bit value the two sides agree on.
/// </summary>
public static unsafe class DescriptorPassing
{
    private const int SolSocket = 1;
    private const int ScmRights = 1;
    private const short PollIn = 1;
    private const short PollOut = 4;
    private const int RecordLength = 5;
    // CMSG_SPACE(sizeof(int)) on 64-bit Linux: a 16-byte header and the descriptor, aligned to 8.
    private const int ControlSpace = 24;
    private const int ControlLength = 20;

    /// <summary>Sends <paramref name="descriptor"/> (or none, for a value below 0) and <paramref name="value"/> over <paramref name="socket"/>.</summary>
    public static void Send(Socket socket, int descriptor, int value = 0)
    {
        ArgumentNullException.ThrowIfNull(socket);
        var data = stackalloc byte[RecordLength];
        data[0] = (byte)(descriptor >= 0 ? 1 : 0);
        *(int*)(data + 1) = value;
        var control = stackalloc byte[ControlSpace];
        new Span<byte>(control, ControlSpace).Clear();
        var iov = new Native.IoVec { Base = data, Length = RecordLength };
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
        nint sent;
        while ((sent = Native.sendmsg(handle, &message, 0x4000 /* MSG_NOSIGNAL */)) < 0)
        {
            Wait(handle, PollOut, "send", CancellationToken.None);
        }

        // A record is small enough to go out whole; a short write would only send the rest without the descriptor.
        for (var offset = (int)sent; offset < RecordLength;)
        {
            var rest = new Native.IoVec { Base = data + offset, Length = (nuint)(RecordLength - offset) };
            var more = new Native.MsgHdr { Iov = &rest, IovLength = 1 };
            var written = Native.sendmsg(handle, &more, 0x4000);
            if (written < 0)
            {
                Wait(handle, PollOut, "send", CancellationToken.None);
                continue;
            }

            offset += (int)written;
        }
    }

    /// <summary>Closes a descriptor of this process (after it was passed on).</summary>
    public static void Close(int descriptor) => Native.close(descriptor);

    /// <summary>
    /// Opens the regular file <paramref name="path"/> read-only, without blocking (a FIFO does not wait for a writer),
    /// without following a link at its end and close-on-exec: the host's open of a file it hands to the network process
    /// (#1464). Returns the descriptor, or -1 when it cannot be opened or is no regular file: a folder's descriptor would let
    /// its receiver walk up the host's file system with openat("..") past its mount view.
    /// </summary>
    public static int OpenForReading(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var native = Native.Utf8(path);
        int descriptor;
        try
        {
            // O_RDONLY | O_NONBLOCK | O_CLOEXEC (the same on both) | O_NOFOLLOW (x86-64 0x20000, arm64 0x8000).
            var noFollow = NamespaceLauncher.Architecture == System.Runtime.InteropServices.Architecture.Arm64 ? 0x8000 : 0x20000;
            descriptor = Native.open(native, 0x800 | 0x80000 | noFollow);
        }
        finally
        {
            Marshal.FreeCoTaskMem((nint)native);
        }

        if (descriptor < 0)
        {
            return -1;
        }

        // statx of the descriptor itself (AT_EMPTY_PATH, STATX_TYPE): only S_IFREG goes on.
        var status = stackalloc byte[256];
        var empty = stackalloc byte[1];
        empty[0] = 0;
        if (Native.statx(descriptor, empty, 0x1000, 1, status) != 0 || (*(ushort*)(status + 28) & 0xF000) != 0x8000)
        {
            Native.close(descriptor);
            return -1;
        }

        return descriptor;
    }

    /// <summary>
    /// Waits for a record on <paramref name="socket"/>: the received descriptor (-1 when the other side sent none) and its
    /// value. Throws <see cref="IOException"/> when the socket closed or failed, <see cref="OperationCanceledException"/> when
    /// <paramref name="cancellationToken"/> is cancelled while it waits.
    /// </summary>
    public static (int Descriptor, int Value) Receive(Socket socket, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(socket);
        var data = stackalloc byte[RecordLength];
        var control = stackalloc byte[ControlSpace];
        new Span<byte>(control, ControlSpace).Clear();
        var handle = socket.SafeHandle.DangerousGetHandle();
        var descriptor = -1;
        for (var offset = 0; offset < RecordLength;)
        {
            var iov = new Native.IoVec { Base = data + offset, Length = (nuint)(RecordLength - offset) };
            var message = new Native.MsgHdr { Iov = &iov, IovLength = 1, Control = control, ControlLength = ControlSpace };
            // MSG_CMSG_CLOEXEC: the descriptor is inherited by nothing.
            var received = Native.recvmsg(handle, &message, 0x40000000);
            if (received < 0)
            {
                Wait(handle, PollIn, "receive", cancellationToken);
                continue;
            }

            if (received == 0)
            {
                throw new IOException("The other side closed the descriptor channel.");
            }

            if (message.ControlLength >= ControlLength && *(int*)(control + 8) == SolSocket && *(int*)(control + 12) == ScmRights)
            {
                descriptor = *(int*)(control + 16);
                new Span<byte>(control, ControlSpace).Clear();
            }

            offset += (int)received;
        }

        if (data[0] != 1 && descriptor >= 0)
        {
            Native.close(descriptor);
            descriptor = -1;
        }

        return (descriptor, *(int*)(data + 1));
    }

    private const int FAddSeals = 1033;
    private const int FGetSeals = 1034;
    private const int FSealSeal = 1;
    private const int FSealShrink = 2;
    private const int FSealGrow = 4;

    /// <summary>
    /// Whether <paramref name="descriptor"/> is a shared memory file whose size can no longer change (sealed against shrinking
    /// and growing): only then may the host map it, as a renderer that shrank a mapped file would crash the host (SIGBUS).
    /// </summary>
    public static bool IsSealed(int descriptor)
    {
        var seals = Native.fcntl(descriptor, FGetSeals, 0);
        return seals >= 0 && (seals & (FSealShrink | FSealGrow)) == (FSealShrink | FSealGrow);
    }

    /// <summary>
    /// A new anonymous shared memory file (memfd) of <paramref name="length"/> bytes, sealed so its size cannot change any more
    /// (see <see cref="IsSealed"/>): its descriptor.
    /// </summary>
    public static int CreateSharedMemory(long length)
    {
        var name = "managedwebengine-frame"u8;
        var terminated = stackalloc byte[name.Length + 1];
        name.CopyTo(new Span<byte>(terminated, name.Length));
        terminated[name.Length] = 0;
        var descriptor = Native.memfd_create(terminated, 1 /* MFD_CLOEXEC */ | 2 /* MFD_ALLOW_SEALING */);

        if (descriptor < 0)
        {
            throw new IOException($"No shared memory for a frame ({Native.LastError()}).");
        }

        if (Native.ftruncate(descriptor, length) != 0)
        {
            var error = Native.LastError();
            Native.close(descriptor);
            throw new IOException($"The frame's shared memory could not be sized ({error}).");
        }

        if (Native.fcntl(descriptor, FAddSeals, FSealShrink | FSealGrow | FSealSeal) != 0)
        {
            var error = Native.LastError();
            Native.close(descriptor);
            throw new IOException($"The frame's shared memory could not be sealed ({error}).");
        }

        return descriptor;
    }

    // The socket is non-blocking (.NET's sockets are): wait until it is ready, in short steps so a cancellation is seen; any
    // other error ends the exchange.
    private static void Wait(nint handle, short events, string what, CancellationToken cancellationToken)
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
        while (Native.poll(&poll, 1, 250) == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
    }
}
