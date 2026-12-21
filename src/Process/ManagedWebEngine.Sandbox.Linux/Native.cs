using System.Runtime.InteropServices;

namespace ManagedWebEngine.Sandbox.Linux;

/// <summary>The libc calls of the Linux sandbox (64-bit Linux only: x86-64 and arm64).</summary>
internal static unsafe partial class Native
{
    public const int EPERM = 1;
    public const int EINTR = 4;
    public const int EAGAIN = 11;
    public const int ENOSYS = 38;

    public const int PR_SET_PDEATHSIG = 1;
    public const int PR_GET_DUMPABLE = 3;
    public const int PR_SET_DUMPABLE = 4;
    public const int PR_SET_NAME = 15;
    public const int PR_GET_NAME = 16;
    public const int PR_SET_SECUREBITS = 28;
    public const int PR_SET_NO_NEW_PRIVS = 38;
    public const int PR_SET_VMA = 0x53564d41;

    public const int SIGKILL = 9;
    public const int SIGCHLD = 17;

    public const ulong CLONE_NEWNS = 0x00020000;
    public const ulong CLONE_NEWCGROUP = 0x02000000;
    public const ulong CLONE_NEWUTS = 0x04000000;
    public const ulong CLONE_NEWIPC = 0x08000000;
    public const ulong CLONE_NEWUSER = 0x10000000;
    public const ulong CLONE_NEWPID = 0x20000000;
    public const ulong CLONE_NEWNET = 0x40000000;
    public const ulong CLONE_THREAD = 0x00010000;

    public const ulong MS_RDONLY = 1;
    public const ulong MS_NOSUID = 2;
    public const ulong MS_NODEV = 4;
    public const ulong MS_NOEXEC = 8;
    public const ulong MS_REMOUNT = 32;
    public const ulong MS_NOATIME = 1024;
    public const ulong MS_NODIRATIME = 2048;
    public const ulong MS_BIND = 4096;
    public const ulong MS_REC = 16384;
    public const ulong MS_PRIVATE = 1 << 18;
    public const ulong MS_RELATIME = 1 << 21;
    public const int MNT_DETACH = 2;

    public const int AF_INET = 2;
    public const int SOCK_STREAM = 1;

    /// <summary>The number of the seccomp system call on this architecture.</summary>
    public static long SeccompSyscall => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 277 : 317;

    /// <summary>The number of clone on this architecture.</summary>
    public static long CloneSyscall => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 220 : 56;

    [LibraryImport("libc", SetLastError = true)]
    public static partial int prctl(int option, nuint arg2, nuint arg3, nuint arg4, nuint arg5);

    [LibraryImport("libc", EntryPoint = "syscall", SetLastError = true)]
    public static partial long Syscall3(long number, nint arg1, nint arg2, nint arg3);

    [LibraryImport("libc", EntryPoint = "syscall", SetLastError = true)]
    public static partial long Syscall4(long number, nint arg1, nint arg2, nint arg3, nint arg4);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int open(byte* path, int flags);

    // struct statx has the same layout on every architecture (stx_mode, a u16, at offset 28; 256 bytes in all).
    [LibraryImport("libc", SetLastError = true)]
    public static partial int statx(int dirfd, byte* path, int flags, uint mask, byte* buffer);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int socket(int domain, int type, int protocol);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int close(int fd);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int memfd_create(byte* name, uint flags);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int ftruncate(int fd, long length);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int fcntl(int fd, int command, int argument);

    [LibraryImport("libc", SetLastError = true)]
    public static partial nint sendmsg(nint socket, MsgHdr* message, int flags);

    [LibraryImport("libc", SetLastError = true)]
    public static partial nint recvmsg(nint socket, MsgHdr* message, int flags);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int poll(PollFd* fds, nuint count, int timeout);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int execve(byte* path, byte** argv, byte** envp);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int mount(byte* source, byte* target, byte* type, ulong flags, byte* data);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int umount2(byte* target, int flags);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int statvfs(byte* path, StatVfs* buffer);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int chdir(byte* path);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int waitpid(int pid, int* status, int options);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int pipe(int* fds);

    [LibraryImport("libc", SetLastError = true)]
    public static partial nint write(int fd, byte* buffer, nuint count);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int getuid();

    [LibraryImport("libc", SetLastError = true)]
    public static partial int getgid();

    [StructLayout(LayoutKind.Sequential)]
    public struct MsgHdr
    {
        public void* Name;
        public uint NameLength;
        public void* Iov;
        public nuint IovLength;
        public void* Control;
        public nuint ControlLength;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IoVec
    {
        public void* Base;
        public nuint Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    /// <summary>struct statvfs of glibc on 64-bit Linux.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct StatVfs
    {
        public ulong BlockSize;
        public ulong FragmentSize;
        public ulong Blocks;
        public ulong BlocksFree;
        public ulong BlocksAvailable;
        public ulong Files;
        public ulong FilesFree;
        public ulong FilesAvailable;
        public ulong FileSystemId;
        public ulong Flags;
        public ulong NameMax;
        public fixed int Spare[6];
    }

    /// <summary>The error of the last call as text, e.g. "errno 1".</summary>
    public static string LastError() => $"errno {Marshal.GetLastPInvokeError()}";

    /// <summary>A null-terminated UTF-8 copy of <paramref name="text"/> in unmanaged memory (freed by the caller, or never in the launcher).</summary>
    public static byte* Utf8(string text) => (byte*)Marshal.StringToCoTaskMemUTF8(text);
}

/// <summary>
/// The calls the launcher's child makes between clone and execve. They run without the runtime's GC transition and are bound before the clone (Marshal.PrelinkAll): the child is a
/// copy of one thread of a .NET process, so it must not meet the runtime (no allocation, no GC poll) until execve replaces it.
/// </summary>
internal static unsafe class ChildCalls
{
    [DllImport("libc", EntryPoint = "syscall")]
    [SuppressGCTransition]
    public static extern long Clone(long number, ulong flags, nint stack, nint parentTid);

    [DllImport("libc", EntryPoint = "close")]
    [SuppressGCTransition]
    public static extern int Close(int fd);

    [DllImport("libc", EntryPoint = "read")]
    [SuppressGCTransition]
    public static extern nint Read(int fd, byte* buffer, nuint count);

    [DllImport("libc", EntryPoint = "prctl")]
    [SuppressGCTransition]
    public static extern int Prctl(int option, nuint arg2, nuint arg3, nuint arg4, nuint arg5);

    [DllImport("libc", EntryPoint = "execve")]
    [SuppressGCTransition]
    public static extern int Execve(byte* path, byte** argv, byte** envp);

    [DllImport("libc", EntryPoint = "_exit")]
    [SuppressGCTransition]
    public static extern void Exit(int status);
}
