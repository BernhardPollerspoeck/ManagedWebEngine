using System.Runtime.InteropServices;

namespace ManagedWebEngine.Sandbox.Linux;

/// <summary>
/// The renderer's system call filter: a seccomp-bpf allow-list, assembled here as a classic BPF program, for x86-64 and arm64.
/// A listed call is allowed (some only with the arguments named in <see cref="Rules"/>); every other call fails with EPERM,
/// clone3 with ENOSYS (so the C library falls back to clone, whose flags the filter can check); a call of another
/// architecture ends the process. <see cref="Install"/> sets no_new_privs first and installs the filter for every thread of
/// the process (TSYNC), so the .NET runtime's threads are covered too. The filter can only be made stricter later, never removed.
/// </summary>
/// <remarks>
/// What the renderer needs, and so what is allowed: the .NET runtime (JIT: mmap and mprotect with exec, memfd_create for its
/// double-mapped code; threads: clone with CLONE_THREAD; futexes, signals for the GC's thread suspension to its own threads;
/// epoll and pipes of the thread pool), files for reading only (the runtime, the app, fonts: open and openat without write,
/// create, truncate or append flags, as the Landlock ruleset allows; nothing deletes, renames or creates files or folders),
/// memfds for the frames' shared memory (memfd_create, ftruncate, mmap), and its existing sockets (read, write, sendto without
/// an address, sendmsg and recvmsg, which also receive the network process's connection as a file descriptor). Every argument
/// check covers all 64 bits. Left open on purpose (contracts.md 9.38): mmap and mprotect with exec, because the JIT switches its
/// pages between writable and executable; sendmsg's target, which lies in memory. Denied, besides everything not listed: creating sockets
/// (socket, socketpair), connect, bind, listen, accept; execve and execveat; ptrace and process_vm_readv/writev; mount,
/// umount2, pivot_root, chroot, unshare, setns; new processes (clone without CLONE_THREAD, fork, vfork) and namespaces;
/// kill and signals to other processes; bpf, perf_event_open, keyctl, userfaultfd, io_uring and the module and kexec calls;
/// the landlock calls, which the launcher needs only before the renderer runs (see <see cref="Landlock"/>).
/// </remarks>
public static class SeccompFilter
{
    private const uint AuditArchX86_64 = 0xC000003E;
    private const uint AuditArchAarch64 = 0xC00000B7;
    private const uint RetKillProcess = 0x80000000;
    private const uint RetErrno = 0x00050000;
    private const uint RetAllow = 0x7FFF0000;
    private const int SeccompSetModeFilter = 1;
    private const int SeccompFilterFlagTsync = 1;

    // ioctl requests the runtime uses on its own descriptors (the same numbers on both architectures).
    private const uint Tcgets = 0x5401;
    private const uint Tiocgwinsz = 0x5413;
    private const uint Fionread = 0x541B;
    private const uint Fionbio = 0x5421;
    private const uint Fioclex = 0x5451;

    // flock operations (include/uapi/asm-generic/fcntl.h); LOCK_EX (2) is not allowed.
    private const uint LockSh = 1;
    private const uint LockNb = 4;
    private const uint LockUn = 8;

    // open flags (the same values on x86-64 and arm64): everything but reading.
    private const uint OWronly = 0x1;
    private const uint ORdwr = 0x2;
    private const uint OCreat = 0x40;
    private const uint OTrunc = 0x200;
    private const uint OAppend = 0x400;
    private const uint OTmpfile = 0x400000;

    // The ioctl types of the GPU drivers (the GPU process only): DRM and its drivers' commands, dma-buf, sync files, NVIDIA.
    private const uint DrmType = 'd';
    private const uint DmaBufType = 'b';
    private const uint SyncFileType = '>';
    private const uint NvidiaType = 'F';

    // The socket families (socket's first argument).
    private const uint AfUnix = 1;
    private const uint AfInet = 2;
    private const uint AfInet6 = 10;
    private const uint AfNetlink = 16;
    private const uint NetlinkRoute = 0;
    private const uint SockStream = 1;

    /// <summary>The allowed system calls, each with why the renderer needs it (reviewed one by one in #1463).</summary>
    public static IReadOnlyList<(string Name, string Reason)> Allowed { get; } =
    [
        ("read", "files opened for reading, the existing sockets and pipes"),
        ("write", "the existing sockets, pipes, eventfds and standard error (no file is open for writing, see openat)"),
        ("readv", "vectored reads of files and the existing sockets"),
        ("writev", "vectored writes to the existing sockets and standard error"),
        ("pread64", "positioned reads (assemblies, fonts)"),
        ("pwrite64", "positioned writes (the runtime's RandomAccess); only descriptors open for writing: memfds"),
        ("preadv", "positioned vectored reads"),
        ("pwritev", "positioned vectored writes; only descriptors open for writing: memfds"),
        ("open", "only for reading (x86-64 only): as openat"),
        ("openat", "only for reading (no O_WRONLY, O_RDWR, O_CREAT, O_TRUNC, O_APPEND, O_TMPFILE), as Landlock allows: the runtime, the app, fonts, /proc"),
        ("close", "closing descriptors"),
        ("close_range", "closing descriptors"),
        ("stat", "file status (x86-64 only)"),
        ("lstat", "file status (x86-64 only)"),
        ("fstat", "file status"),
        ("newfstatat", "file status"),
        ("statx", "file status"),
        ("statfs", "file system status (the runtime's cgroup and mount checks)"),
        ("fstatfs", "file system status"),
        ("lseek", "file positions"),
        ("access", "file checks (x86-64 only)"),
        ("faccessat", "file checks"),
        ("faccessat2", "file checks"),
        ("readlink", "resolving links (x86-64 only; /proc/self/exe)"),
        ("readlinkat", "resolving links"),
        ("getcwd", "the current folder (relative paths of the runtime)"),
        ("getdents64", "listing folders (probing assemblies, fontconfig); which folders: the mount view and Landlock"),
        ("ftruncate", "sizing the memfds of the frames and GPU segments"),
        ("fadvise64", "read-ahead hints of file reads"),
        ("flock", "only LOCK_SH and LOCK_UN, each also with LOCK_NB (all 64 bits): the shared locks of the runtime's FileStream on files opened for reading"),
        ("fcntl", "descriptor flags (close-on-exec, non-blocking)"),
        ("dup", "duplicating descriptors"),
        ("dup2", "duplicating descriptors (x86-64 only)"),
        ("dup3", "duplicating descriptors"),
        ("pipe", "the thread pool's wake-up pipes (x86-64 only)"),
        ("pipe2", "the thread pool's wake-up pipes"),
        ("eventfd2", "wake-up events"),
        ("epoll_create", "the socket engine's event port (x86-64 only)"),
        ("epoll_create1", "the socket engine's event port"),
        ("epoll_ctl", "the socket engine's event port"),
        ("epoll_wait", "the socket engine's event port (x86-64 only)"),
        ("epoll_pwait", "the socket engine's event port"),
        ("epoll_pwait2", "the socket engine's event port"),
        ("poll", "waiting for descriptors (x86-64 only)"),
        ("ppoll", "waiting for descriptors"),
        ("select", "waiting for descriptors (x86-64 only)"),
        ("pselect6", "waiting for descriptors"),
        ("mmap", "memory: the GC heap, the JIT's code (with exec: W^X double mapping), mapped files and the frames' memfds"),
        ("munmap", "memory"),
        ("mprotect", "memory protection: the JIT switches its pages between writable and executable (with exec)"),
        ("mremap", "memory"),
        ("madvise", "memory hints of the GC"),
        ("mincore", "memory residency checks of the runtime"),
        ("msync", "flushing mapped views (the runtime's MemoryMappedViewAccessor.Flush)"),
        ("brk", "the C heap"),
        ("memfd_create", "the runtime's double-mapped executable memory (W^X) and the frames' and GPU segments' shared memory"),
        ("membarrier", "the runtime's process-wide memory barrier (thread suspension)"),
        ("get_mempolicy", "the GC's NUMA query"),
        ("futex", "locks, waits and thread joins"),
        ("futex_waitv", "waits on several futexes"),
        ("set_robust_list", "thread start (C library)"),
        ("get_robust_list", "thread start (C library)"),
        ("set_tid_address", "thread start (C library)"),
        ("rseq", "restartable sequences (C library)"),
        ("arch_prctl", "thread-local storage (x86-64 only)"),
        ("sched_yield", "spinning locks"),
        ("sched_getaffinity", "the number of processors"),
        ("sched_getparam", "thread priorities"),
        ("sched_getscheduler", "thread priorities"),
        ("sched_get_priority_max", "thread priorities"),
        ("sched_get_priority_min", "thread priorities"),
        ("getpriority", "thread priorities"),
        ("getcpu", "the current processor (GC heap balancing)"),
        ("rt_sigaction", "signal handlers of the runtime"),
        ("rt_sigprocmask", "signal masks"),
        ("rt_sigreturn", "returning from a signal handler"),
        ("rt_sigtimedwait", "the runtime's signal handling thread"),
        ("sigaltstack", "the runtime's stack overflow handling"),
        ("restart_syscall", "restarting an interrupted call"),
        ("nanosleep", "sleeping"),
        ("clock_nanosleep", "sleeping"),
        ("clock_gettime", "clocks"),
        ("clock_getres", "clocks"),
        ("gettimeofday", "clocks"),
        ("time", "clocks (x86-64 only)"),
        ("getrandom", "random numbers (hash seeds, crypto random)"),
        ("getpid", "own process id"),
        ("getppid", "parent process id"),
        ("gettid", "own thread id"),
        ("getuid", "own user"),
        ("geteuid", "own user"),
        ("getgid", "own group"),
        ("getegid", "own group"),
        ("getresuid", "own user"),
        ("getresgid", "own group"),
        ("getgroups", "own groups"),
        ("getpgrp", "own process group (x86-64 only)"),
        ("getpgid", "own process group"),
        ("getsid", "own session"),
        ("getrlimit", "own resource limits (x86-64 only)"),
        ("getrusage", "own resource usage"),
        ("times", "own processor times"),
        ("sysinfo", "memory size (GC limits)"),
        ("uname", "system name and version"),
        ("sendto", "only without a target address (dest_addr NULL): writing to the existing connected sockets (send)"),
        ("recvfrom", "reading from the existing sockets"),
        ("sendmsg", "writing to the existing sockets and passing frame memfds; its target is in memory, which a filter cannot read: no socket can be created, so only the connected ones exist"),
        ("recvmsg", "reading from the existing sockets, and receiving the network connection's descriptor"),
        ("shutdown", "closing the existing sockets"),
        ("getsockopt", "options of the existing sockets"),
        ("setsockopt", "options of the existing sockets"),
        ("getsockname", "addresses of the existing sockets"),
        ("getpeername", "addresses of the existing sockets"),
        ("exit", "ending a thread"),
        ("exit_group", "ending the process"),
        ("clone", "only with CLONE_THREAD, without namespace flags and with the upper 32 bits clear: new threads, no processes"),
        ("ioctl", "only FIONREAD, FIONBIO, FIOCLEX, TCGETS and TIOCGWINSZ (all 64 bits): the runtime's descriptor and console queries"),
        ("prctl", "only PR_SET_NAME, PR_GET_NAME, PR_SET_VMA, PR_GET_DUMPABLE and PR_SET_DUMPABLE (all 64 bits): thread and memory names"),
        ("tgkill", "only to threads of the own process (all 64 bits): the GC suspends threads with signals"),
        ("tkill", "only to the main thread (its id is the process id; all 64 bits)"),
        ("prlimit64", "only for the own process (pid 0) and only reading (new limit NULL), all 64 bits: the runtime's resource limits"),
    ];

    /// <summary>
    /// What the network process (#1464) may call besides <see cref="Allowed"/>: it opens Internet connections, accepts the
    /// renderers' connections and keeps the cookie jar and the disk cache in their folders. It starts no program (no execve, no
    /// new process). Its Unix domain sockets (the renderers' endpoint, listening, and its connection to the host's file socket)
    /// exist before it installs the filter: it creates no new one, so it reaches no other local service (the session's D-Bus,
    /// X11, ssh-agent, abstract sockets), and it listens on nothing else (no listen).
    /// </summary>
    public static IReadOnlyList<(string Name, string Reason)> NetworkAllowed { get; } =
    [
        .. Allowed.Select(a => a.Name switch
        {
            "open" => ("open", "files for reading and writing (x86-64 only): as openat"),
            "openat" => ("openat", "files for reading and writing: the cookie file and the cache entries are written (Landlock allows writing only in its writable folders)"),
            "write" => ("write", "the existing sockets, pipes, eventfds and standard error, and the cookie file and cache entries"),
            "flock" => ("flock", "every operation (all 64 bits): the cookie jar and the disk cache lock their files exclusively (FileShare.None)"),
            "sendto" => ("sendto", "writing to its sockets, also to an address: the Internet sockets it creates (DNS over UDP)"),
            _ => a,
        }),
        ("socket", "only AF_INET and AF_INET6 (HTTP, WebSocket and DNS connections) and AF_NETLINK with NETLINK_ROUTE (the C library's address checks); no Unix domain socket"),
        ("connect", "connecting to web servers and the DNS resolver (only Internet sockets can be created)"),
        ("bind", "the netlink socket of the address checks (a filter cannot read the address family of bind): a TCP socket cannot serve, as listen is denied, but a UDP socket bound to a port of the host can answer datagrams"),
        ("accept", "the renderers' connections on the endpoint that listens before the filter"),
        ("accept4", "the renderers' connections on the endpoint that listens before the filter"),
        ("mkdir", "the folders of the cookie jar and the disk cache (x86-64 only)"),
        ("rename", "replacing the cookie file and cache entries (x86-64 only)"),
        ("rmdir", "removing cache folders (x86-64 only)"),
        ("mkdirat", "the folders of the cookie jar and the disk cache"),
        ("renameat", "replacing the cookie file and cache entries"),
        ("renameat2", "replacing the cookie file and cache entries"),
        ("unlink", "removing cache entries and the endpoint's old socket file (x86-64 only)"),
        ("unlinkat", "removing cache entries and folders and the endpoint's old socket file"),
        ("fsync", "flushing the cookie file and cache entries"),
        ("fdatasync", "flushing the cookie file and cache entries"),
        ("sendmmsg", "the C library's resolver sends its A and AAAA queries in one call"),
        ("recvmmsg", "receiving several datagrams of its UDP sockets"),
    ];

    /// <summary>
    /// What the GPU process (#1464) may call besides <see cref="Allowed"/>: it serves the renderers' endpoint and talks to the
    /// GPU drivers (Mesa, Vulkan, EGL) through their device files. No network socket, no connect, no program.
    /// </summary>
    public static IReadOnlyList<(string Name, string Reason)> GpuAllowed { get; } =
    [
        .. Allowed.Select(a => a.Name == "ioctl"
            ? ("ioctl", "only FIONREAD, FIONBIO, FIOCLEX, TCGETS and TIOCGWINSZ, and the GPU drivers' requests: DRM ('d'), dma-buf ('b'), sync files ('>') and NVIDIA ('F')")
            : a),
        ("socket", "only AF_UNIX with SOCK_STREAM: the renderers' endpoint (no datagram socket, which could send to /dev/log or the journal without connect)"),
        ("bind", "the renderers' endpoint"),
        ("listen", "the renderers' endpoint"),
        ("accept", "the renderers' connections"),
        ("accept4", "the renderers' connections"),
        ("unlink", "the endpoint's old socket file, replaced before bind (x86-64 only)"),
        ("unlinkat", "the endpoint's old socket file, replaced before bind"),
    ];

    /// <summary>The allowed calls of <paramref name="profile"/>, each with its reason.</summary>
    public static IReadOnlyList<(string Name, string Reason)> AllowedFor(SandboxProfile profile) => profile switch
    {
        SandboxProfile.Network => NetworkAllowed,
        SandboxProfile.Gpu => GpuAllowed,
        _ => Allowed,
    };

    /// <summary>Whether this architecture has a filter (x86-64 and arm64 on Linux).</summary>
    public static bool IsSupported =>
        OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;

    /// <summary>
    /// Sets no_new_privs and installs the filter of <paramref name="profile"/> for every thread of this process. After it, the
    /// process cannot start programs, trace other processes or mount, and only the network process creates network sockets
    /// (the GPU process only Unix domain sockets, the renderer none). Throws <see cref="PlatformNotSupportedException"/> on other
    /// systems, <see cref="InvalidOperationException"/> if the kernel refuses.
    /// </summary>
    public static unsafe void Install(SandboxProfile profile = SandboxProfile.Renderer)
    {
        if (!IsSupported)
        {
            throw new PlatformNotSupportedException("The seccomp filter exists for Linux on x86-64 and arm64 only.");
        }

        var program = Build(RuntimeInformation.ProcessArchitecture, Environment.ProcessId, profile);
        if (Native.prctl(Native.PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) != 0)
        {
            throw new InvalidOperationException($"no_new_privs could not be set ({Native.LastError()}).");
        }

        fixed (SockFilter* filter = program)
        {
            var header = new SockFprog { Length = (ushort)program.Length, Filter = filter };
            var result = Native.Syscall3(Native.SeccompSyscall, SeccompSetModeFilter, SeccompFilterFlagTsync, (nint)(&header));
            if (result != 0)
            {
                throw new InvalidOperationException(result > 0
                    ? $"The seccomp filter could not be installed on thread {result}."
                    : $"The seccomp filter could not be installed ({Native.LastError()}).");
            }
        }
    }

    /// <summary>The BPF program for <paramref name="architecture"/>; <paramref name="processId"/> is the process whose threads may get signals.</summary>
    internal static SockFilter[] Build(Architecture architecture, int processId, SandboxProfile profile = SandboxProfile.Renderer)
    {
        var (audit, numbers) = architecture switch
        {
            Architecture.X64 => (AuditArchX86_64, SyscallNumbers.X64),
            Architecture.Arm64 => (AuditArchAarch64, SyscallNumbers.Arm64),
            _ => throw new PlatformNotSupportedException($"No seccomp filter for {architecture}."),
        };
        var deny = RetErrno | Native.EPERM;
        var program = new List<SockFilter>
        {
            // The architecture first: the numbers below are only valid for this one.
            Load(4),
            Jump(Bpf.Jeq, audit, 1, 0),
            Return(RetKillProcess),
            Load(0),
        };
        if (architecture == Architecture.X64)
        {
            // The x32 ABI shares the architecture value; its calls have bit 30 set.
            program.Add(Jump(Bpf.Jge, 0x40000000, 0, 1));
            program.Add(Return(deny));
        }

        // clone3 passes its flags in memory, which a filter cannot read: ENOSYS makes the C library use clone.
        if (numbers.TryGetValue("clone3", out var clone3))
        {
            program.Add(Jump(Bpf.Jeq, (uint)clone3, 0, 1));
            program.Add(Return(RetErrno | Native.ENOSYS));
        }

        foreach (var (name, _) in AllowedFor(profile))
        {
            if (!numbers.TryGetValue(name, out var number))
            {
                continue;
            }

            // A rule (an argument check) always returns; a call without one is allowed.
            SockFilter[] rule = Rules(name, processId, deny, profile) is { Length: > 0 } checks ? checks : [Return(RetAllow)];
            program.Add(Jump(Bpf.Jeq, (uint)number, 0, (byte)rule.Length));
            program.AddRange(rule);
        }

        program.Add(Return(deny));
        return [.. program];
    }

    // The argument checks of the calls that are allowed only in part; each block ends in a return. Every check covers all 64
    // bits of its argument: the upper half must be 0, then the lower half is checked.
    private static SockFilter[] Rules(string name, int processId, uint deny, SandboxProfile profile) => name switch
    {
        "socket" when profile == SandboxProfile.Network => NetworkSocket(deny),
        "socket" => UnixStreamSocket(deny),
        "ioctl" when profile == SandboxProfile.Gpu => OneOf(1, [Fionread, Fionbio, Fioclex, Tcgets, Tiocgwinsz], deny, [DrmType, DmaBufType, SyncFileType, NvidiaType]),
        "clone" =>
        [
            .. UpperHalfZero(0, deny),
            LoadArgument(0),
            Jump(Bpf.Jset, (uint)(Native.CLONE_NEWNS | Native.CLONE_NEWCGROUP | Native.CLONE_NEWUTS | Native.CLONE_NEWIPC
                | Native.CLONE_NEWUSER | Native.CLONE_NEWPID | Native.CLONE_NEWNET), 2, 0),
            Jump(Bpf.Jset, (uint)Native.CLONE_THREAD, 0, 1),
            Return(RetAllow),
            Return(deny),
        ],
        // The network process writes its cookie file and cache entries; Landlock limits where.
        "open" when profile == SandboxProfile.Network => [.. UpperHalfZero(1, deny), Return(RetAllow)],
        "openat" when profile == SandboxProfile.Network => [.. UpperHalfZero(2, deny), Return(RetAllow)],
        "flock" when profile == SandboxProfile.Network => [.. UpperHalfZero(1, deny), Return(RetAllow)],
        "sendto" when profile == SandboxProfile.Network => [],
        "open" => ReadOnly(1, deny),
        "openat" => ReadOnly(2, deny),
        // send() is sendto without an address; an address would only matter for an unconnected socket, which the renderer cannot create.
        "sendto" => [.. Zero(4, deny), Return(RetAllow)],
        "ioctl" => OneOf(1, [Fionread, Fionbio, Fioclex, Tcgets, Tiocgwinsz], deny),
        "prctl" => OneOf(0, [Native.PR_SET_NAME, Native.PR_GET_NAME, Native.PR_SET_VMA, Native.PR_GET_DUMPABLE, Native.PR_SET_DUMPABLE], deny),
        "flock" => OneOf(1, [LockSh, LockSh | LockNb, LockUn, LockUn | LockNb], deny),
        "tgkill" => OneOf(0, [(uint)processId], deny),
        "prlimit64" => [.. Zero(0, deny), .. Zero(2, deny), Return(RetAllow)],
        "tkill" => OneOf(0, [(uint)processId], deny),
        _ => [],
    };

    // Allowed when the open flags (argument index) ask for nothing but reading: no write access, no new, truncated or
    // appended file, no unnamed temporary file. This matches the Landlock ruleset, which allows reading only.
    private static SockFilter[] ReadOnly(int argument, uint deny) =>
    [
        .. UpperHalfZero(argument, deny),
        LoadArgument(argument),
        Jump(Bpf.Jset, OWronly | ORdwr | OCreat | OTrunc | OAppend | OTmpfile, 1, 0),
        Return(RetAllow),
        Return(deny),
    ];

    // The network process's sockets: Internet ones of any type, and netlink only for routing information (protocol 0).
    private static SockFilter[] NetworkSocket(uint deny) =>
    [
        LoadArgument(0),
        Jump(Bpf.Jeq, AfInet, 5, 0),
        Jump(Bpf.Jeq, AfInet6, 4, 0),
        Jump(Bpf.Jeq, AfNetlink, 0, 2),
        LoadArgument(2),
        Jump(Bpf.Jeq, NetlinkRoute, 1, 0),
        Return(deny),
        Return(RetAllow),
    ];

    // The GPU process's sockets: Unix domain stream sockets only (the type in the low four bits; above them the flags
    // SOCK_NONBLOCK and SOCK_CLOEXEC).
    private static SockFilter[] UnixStreamSocket(uint deny) =>
    [
        LoadArgument(0),
        Jump(Bpf.Jeq, AfUnix, 0, 3),
        LoadArgument(1),
        new SockFilter(Bpf.Alu | Bpf.And | Bpf.K, 0, 0, 0xF),
        Jump(Bpf.Jeq, SockStream, 1, 0),
        Return(deny),
        Return(RetAllow),
    ];

    // Allowed when the argument (all 64 bits) is one of the values, or (an ioctl request) of one of the types: the
    // request's type byte (bits 8 to 15), whatever its number, direction and size.
    private static SockFilter[] OneOf(int argument, uint[] values, uint deny, uint[]? types = null)
    {
        types ??= [];
        var block = new List<SockFilter>(UpperHalfZero(argument, deny)) { LoadArgument(argument) };
        var afterValues = types.Length > 0 ? types.Length + 1 : 0;
        for (var i = 0; i < values.Length; i++)
        {
            // Jump to the allow at the end: past the remaining checks and the deny.
            block.Add(Jump(Bpf.Jeq, values[i], (byte)(values.Length - i + afterValues), 0));
        }

        if (types.Length > 0)
        {
            block.Add(new SockFilter(Bpf.Alu | Bpf.And | Bpf.K, 0, 0, 0xFF00));
            for (var i = 0; i < types.Length; i++)
            {
                block.Add(Jump(Bpf.Jeq, types[i] << 8, (byte)(types.Length - i), 0));
            }
        }

        block.Add(Return(deny));
        block.Add(Return(RetAllow));
        return [.. block];
    }

    // Falls through when the argument is 0 (all 64 bits), denies otherwise.
    private static SockFilter[] Zero(int argument, uint deny) =>
    [
        LoadArgument(argument),
        Jump(Bpf.Jeq, 0, 1, 0),
        Return(deny),
        .. UpperHalfZero(argument, deny),
    ];

    // Falls through when the upper 32 bits of the argument are 0, denies otherwise.
    private static SockFilter[] UpperHalfZero(int argument, uint deny) =>
    [
        LoadArgumentUpperHalf(argument),
        Jump(Bpf.Jeq, 0, 1, 0),
        Return(deny),
    ];

    private static SockFilter Load(uint offset) => new(Bpf.Ld | Bpf.W | Bpf.Abs, 0, 0, offset);

    // seccomp_data: nr (0), arch (4), instruction pointer (8), args at 16 + 8 * i; the low half first (little endian).
    private static SockFilter LoadArgument(int index) => Load((uint)(16 + (8 * index)));

    private static SockFilter LoadArgumentUpperHalf(int index) => Load((uint)(20 + (8 * index)));

    private static SockFilter Jump(ushort operation, uint value, byte ifTrue, byte ifFalse) =>
        new((ushort)(Bpf.Jmp | operation | Bpf.K), ifTrue, ifFalse, value);

    private static SockFilter Return(uint value) => new(Bpf.Ret | Bpf.K, 0, 0, value);

    private static class Bpf
    {
        public const ushort Ld = 0x00;
        public const ushort Alu = 0x04;
        public const ushort And = 0x50;
        public const ushort W = 0x00;
        public const ushort Abs = 0x20;
        public const ushort Jmp = 0x05;
        public const ushort Jeq = 0x10;
        public const ushort Jge = 0x30;
        public const ushort Jset = 0x40;
        public const ushort K = 0x00;
        public const ushort Ret = 0x06;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct SockFprog
    {
        public ushort Length;
        public SockFilter* Filter;
    }
}

/// <summary>One classic BPF instruction (struct sock_filter).</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SockFilter(ushort Code, byte JumpTrue, byte JumpFalse, uint Value);
