using System.Collections;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;

namespace ManagedWebEngine.Sandbox.Linux;

/// <summary>
/// The launcher: starts a renderer in its own user, network, PID, mount and IPC namespaces. A .NET process always has several
/// threads, and only a single-threaded process may unshare a user namespace, so the launcher clones a child into the new
/// namespaces instead (clone allows that from any process). The child is a copy of the launcher's main thread: it only waits
/// for its user mapping and executes the launcher again (no managed allocation, no runtime call in between, and no GC can be
/// pending, as the launcher holds a no-GC region around the clone). That second launcher, PID 1 of the new PID namespace and
/// root of the new user namespace (mapped to the user, no privilege outside), builds the mount view and executes the renderer.
/// </summary>
/// <remarks>
/// ManagedWebEngine.Sandbox.Linux.Launcher --probe
///   exits with 0 when the namespaces can be created here, 3 when not.
/// ManagedWebEngine.Sandbox.Linux.Launcher [--writable folder]... [--read-only folder]... [--memory-limit bytes] -- program [args]...
///   runs program in the sandbox and exits with its exit code (128 + signal when it was killed).
/// The mount view: an empty, read-only root (tmpfs) with the system folders (/usr, /lib*, /bin, /sbin, /etc) and the given
/// folders read-only, the writable folders read-write, /proc of the new PID namespace, a private /tmp, and /dev with only null,
/// zero, random and urandom. The user's home and every other folder are not there. The renderer then starts with
/// no_new_privs, without capabilities (SECBIT_NOROOT) and with SIGKILL as its parent-death signal.
/// </remarks>
public static unsafe class LauncherProgram
{
    private const ulong NamespaceFlags = Native.CLONE_NEWUSER | Native.CLONE_NEWPID | Native.CLONE_NEWNET | Native.CLONE_NEWNS | Native.CLONE_NEWIPC;
    private const int SecbitNoroot = 1;
    private const int SecbitNorootLocked = 2;
    private static readonly string[] SystemFolders = ["/usr", "/lib", "/lib64", "/lib32", "/bin", "/sbin", "/etc"];
    private static readonly string[] Devices = ["null", "zero", "random", "urandom"];

    /// <summary>The launcher program's whole work (ManagedWebEngine.Sandbox.Linux.Launcher): returns its exit code.</summary>
    public static int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("The namespace sandbox exists on Linux only.");
            return 2;
        }

        try
        {
            return args switch
            {
                ["--probe"] => Clone(null) is > 0 and var child ? Wait(child) : 3,
                ["--inside", .. var rest] => Inside(Parse(rest)),
                _ => Outside(args),
            };
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Sandbox launcher: {exception.Message}");
            return 125;
        }
    }

    private static int Outside(string[] args)
    {
        _ = Parse(args);
        string[] self = [Environment.ProcessPath!, .. IsDotnetHost() ? [System.Reflection.Assembly.GetEntryAssembly()!.Location] : Array.Empty<string>()];
        var child = Clone([.. self, "--inside", .. args]);
        if (child <= 0)
        {
            throw new InvalidOperationException("The namespaces could not be created (unprivileged user namespaces are disabled).");
        }

        return Wait(child);
    }

    // Clones a child into the new namespaces, maps the user to root in it and lets it go on. With argv the child executes it,
    // without (the probe) it exits at once. Returns the child's id, or a value below 1 when the clone failed.
    private static int Clone(string[]? argv)
    {
        byte** arguments = null;
        byte** environment = null;
        byte* path = null;
        if (argv is not null)
        {
            path = Native.Utf8(argv[0]);
            arguments = Strings(argv);
            environment = Strings([.. Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(e => $"{e.Key}={e.Value}")]);
        }

        var pipe = stackalloc int[2];
        if (Native.pipe(pipe) != 0)
        {
            throw new IOException($"No pipe for the launcher ({Native.LastError()}).");
        }

        var go = stackalloc byte[1];
        var uid = Native.getuid();
        var gid = Native.getgid();
        // Everything the child touches is prepared; no GC may be in progress when the thread is copied.
        GC.TryStartNoGCRegion(1 << 20);
        long pid;
        try
        {
            pid = ChildCalls.Clone(Native.CloneSyscall, NamespaceFlags | Native.SIGCHLD, 0, 0);
            if (pid == 0)
            {
                ChildCalls.Read(pipe[0], go, 1);
                ChildCalls.Prctl(Native.PR_SET_PDEATHSIG, Native.SIGKILL, 0, 0, 0);
                if (path != null && *go == 1)
                {
                    ChildCalls.Execve(path, arguments, environment);
                }

                ChildCalls.Exit(*go == 1 && path != null ? 127 : 0);
            }
        }
        finally
        {
            if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion)
            {
                GC.EndNoGCRegion();
            }
        }

        Native.close(pipe[0]);
        if (pid < 0)
        {
            Native.close(pipe[1]);
            return -1;
        }

        // The user and group become root of the new user namespace, and nothing else is mapped.
        var mapped = 1;
        try
        {
            File.WriteAllText($"/proc/{pid}/setgroups", "deny");
            File.WriteAllText($"/proc/{pid}/uid_map", string.Create(CultureInfo.InvariantCulture, $"0 {uid} 1"));
            File.WriteAllText($"/proc/{pid}/gid_map", string.Create(CultureInfo.InvariantCulture, $"0 {gid} 1"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Sandbox launcher: the user mapping failed: {exception.Message}");
            mapped = 0;
        }

        *go = (byte)mapped;
        Native.write(pipe[1], go, 1);
        Native.close(pipe[1]);
        if (mapped == 0)
        {
            Wait((int)pid);
            return -1;
        }

        return (int)pid;
    }

    private static int Wait(int child)
    {
        int status;
        while (Native.waitpid(child, &status, 0) < 0)
        {
            if (Marshal.GetLastPInvokeError() != Native.EINTR)
            {
                return 125;
            }
        }

        // WIFEXITED: the exit code; else killed by a signal.
        return (status & 0x7F) == 0 ? (status >> 8) & 0xFF : 128 + (status & 0x7F);
    }

    // Root of the new namespaces: builds the mount view, drops what the renderer must not have and executes it.
    private static int Inside(Arguments arguments)
    {
        var session = arguments.Writable.FirstOrDefault() ?? throw new ArgumentException("A writable folder is needed for the mount view.");
        var root = Path.Combine(session, "sandbox-root");
        Directory.CreateDirectory(root);
        Mount(null, "/", null, Native.MS_REC | Native.MS_PRIVATE);
        Mount("tmpfs", root, "tmpfs", Native.MS_NOSUID | Native.MS_NODEV, "mode=0755");
        foreach (var folder in SystemFolders.Where(Path.Exists))
        {
            Bind(root, folder, readOnly: true);
        }

        foreach (var folder in arguments.ReadOnly)
        {
            Bind(root, folder, readOnly: true);
        }

        foreach (var folder in arguments.Writable)
        {
            Bind(root, folder, readOnly: false);
        }

        Directory.CreateDirectory(root + "/dev");
        foreach (var device in Devices)
        {
            File.WriteAllBytes($"{root}/dev/{device}", []);
            Mount($"/dev/{device}", $"{root}/dev/{device}", null, Native.MS_BIND);
        }

        Directory.CreateDirectory(root + "/proc");
        Mount("proc", root + "/proc", "proc", Native.MS_NOSUID | Native.MS_NODEV | Native.MS_NOEXEC);
        Directory.CreateDirectory(root + "/tmp");
        Mount("tmpfs", root + "/tmp", "tmpfs", Native.MS_NOSUID | Native.MS_NODEV, "mode=1777");
        Directory.CreateDirectory(root + "/.old");
        var pivot = NamespaceLauncher.Architecture == Architecture.Arm64 ? 41 : 155;
        var newRoot = Native.Utf8(root);
        var oldRoot = Native.Utf8(root + "/.old");
        if (Native.Syscall3(pivot, (nint)newRoot, (nint)oldRoot, 0) != 0)
        {
            throw new IOException($"pivot_root failed ({Native.LastError()}).");
        }

        var slash = Native.Utf8("/");
        Native.chdir(slash);
        if (Native.umount2(Native.Utf8("/.old"), Native.MNT_DETACH) != 0)
        {
            throw new IOException($"The old root could not be detached ({Native.LastError()}).");
        }

        Directory.Delete("/.old");
        Mount(null, "/", null, Native.MS_REMOUNT | Native.MS_BIND | Native.MS_RDONLY | Native.MS_NOSUID | Native.MS_NODEV);

        if (arguments.MemoryLimit is { } bytes)
        {
            var limit = stackalloc ulong[2];
            limit[0] = limit[1] = (ulong)bytes;
            if (PrLimit(0, 2, limit, null) != 0)
            {
                throw new IOException($"The memory limit could not be set ({Native.LastError()}).");
            }
        }

        // The same thread executes the renderer: these settings belong to it.
        var program = Native.Utf8(arguments.Program[0]);
        var argv = Strings(arguments.Program);
        var environment = Strings([.. Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .Where(e => (string)e.Key is not ("TMPDIR" or "DOTNET_EnableDiagnostics"))
            .Select(e => $"{e.Key}={e.Value}"), "TMPDIR=/tmp", "DOTNET_EnableDiagnostics=0"]);
        if (Native.prctl(Native.PR_SET_SECUREBITS, SecbitNoroot | SecbitNorootLocked, 0, 0, 0) != 0
            || Native.prctl(Native.PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) != 0
            || Native.prctl(Native.PR_SET_PDEATHSIG, Native.SIGKILL, 0, 0, 0) != 0)
        {
            throw new IOException($"The renderer's privileges could not be dropped ({Native.LastError()}).");
        }

        Native.execve(program, argv, environment);
        throw new IOException($"The renderer could not be started ({Native.LastError()}).");
    }

    // Mirrors a folder of the host at the same path in the new root; a symbolic link (/lib -> usr/lib) stays a link.
    private static void Bind(string root, string folder, bool readOnly)
    {
        var target = root + folder;
        if (new DirectoryInfo(folder).LinkTarget is { } link && folder.Count(c => c == '/') == 1)
        {
            if (!Path.Exists(target))
            {
                File.CreateSymbolicLink(target, link);
            }

            return;
        }

        if (Path.Exists(target) && Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            // Already visible through an earlier folder (the runtime inside /usr).
            if (!readOnly)
            {
                Mount(folder, target, null, Native.MS_BIND | Native.MS_REC);
            }

            return;
        }

        Directory.CreateDirectory(target);
        Mount(folder, target, null, Native.MS_BIND | Native.MS_REC);
        if (readOnly)
        {
            // A remount in a user namespace must keep the flags the mount had (they are locked).
            Native.StatVfs status;
            var flags = Native.MS_REMOUNT | Native.MS_BIND | Native.MS_RDONLY;
            if (Native.statvfs(Native.Utf8(folder), &status) == 0)
            {
                flags |= status.Flags & (Native.MS_NOSUID | Native.MS_NODEV | Native.MS_NOEXEC | Native.MS_NOATIME | Native.MS_NODIRATIME);
                flags |= (status.Flags & 4096) != 0 ? Native.MS_RELATIME : 0;
            }

            Mount(null, target, null, flags);
        }
    }

    private static void Mount(string? source, string target, string? type, ulong flags, string? data = null)
    {
        if (Native.mount(source is null ? null : Native.Utf8(source), Native.Utf8(target), type is null ? null : Native.Utf8(type), flags,
                data is null ? null : Native.Utf8(data)) != 0)
        {
            throw new IOException($"Mounting {source ?? "(remount)"} on {target} failed ({Native.LastError()}).");
        }
    }

    private static byte** Strings(IReadOnlyList<string> values)
    {
        var array = (byte**)NativeMemory.AllocZeroed((nuint)(values.Count + 1), (nuint)sizeof(byte*));
        for (var i = 0; i < values.Count; i++)
        {
            array[i] = Native.Utf8(values[i]);
        }

        return array;
    }

    private static bool IsDotnetHost() =>
        Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet";

    private static Arguments Parse(string[] args)
    {
        var result = new Arguments();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--writable" when i + 1 < args.Length:
                    result.Writable.Add(args[++i]);
                    break;
                case "--read-only" when i + 1 < args.Length:
                    result.ReadOnly.Add(args[++i]);
                    break;
                case "--memory-limit" when i + 1 < args.Length && long.TryParse(args[i + 1], CultureInfo.InvariantCulture, out var bytes):
                    result.MemoryLimit = bytes;
                    i++;
                    break;
                case "--" when i + 1 < args.Length:
                    result.Program = args[(i + 1)..];
                    return result;
                default:
                    throw new ArgumentException($"Invalid argument \"{args[i]}\".");
            }
        }

        throw new ArgumentException("No program to start (-- program [args]).");
    }

    [DllImport("libc", EntryPoint = "prlimit", SetLastError = true)]
    private static extern int PrLimit(int pid, int resource, ulong* limit, ulong* old);

    private sealed class Arguments
    {
        public List<string> Writable { get; } = [];

        public List<string> ReadOnly { get; } = [];

        public long? MemoryLimit { get; set; }

        public string[] Program { get; set; } = [];
    }
}
