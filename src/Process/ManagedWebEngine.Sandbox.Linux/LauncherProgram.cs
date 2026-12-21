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
/// ManagedWebEngine.Sandbox.Linux.Launcher --probe [the arguments of a start]
///   does everything a start does (namespaces, user mapping, the whole mount view, the program and its runtime visible in
///   it) except executing the program, and exits with 0 when all of it worked. The host asks this before it uses the sandbox,
///   so a system that allows the namespaces but not the mounts (Ubuntu's AppArmor rule for unprivileged user namespaces, a
///   container with a masked /proc) falls back instead of failing every start.
/// ManagedWebEngine.Sandbox.Linux.Launcher [--writable folder]... [--read-only folder]... [--memory-limit bytes] [--landlock] -- program [args]...
///   runs program in the sandbox and exits with its exit code (128 + signal when it was killed).
/// --profile network|gpu (#1464), with either form: the network process keeps the host's network namespace and reads the
///   resolver's configuration; the GPU process gets /dev/dri (and NVIDIA's device files) read-write and /sys read-only. Both
///   may write their writable folders under Landlock, where a renderer writes nowhere.
/// ManagedWebEngine.Sandbox.Linux.Launcher --no-namespaces --landlock [--writable folder]... [--read-only folder]... [--memory-limit bytes] -- program [args]...
///   where the namespaces are not available (the filter-only level): no namespaces and no mount view, only the memory limit
///   and the Landlock ruleset, then it executes program in its own place (same process).
/// With --landlock the launcher applies a Landlock ruleset (see <see cref="Landlock"/>) to the thread that executes the
/// program: it may read and execute below the system folders, the read-only folders, /proc, the four devices and the
/// system's font cache (/var/cache/fontconfig), read (not write) the writable folders, and write nowhere. Without
/// namespaces that keeps the renderer away from the user's files.
/// The mount view: an empty, read-only root (tmpfs) with the system folders (/usr, /lib*, /bin, /sbin, /etc), the system's
/// font cache (/var/cache/fontconfig, where it exists) and the given folders read-only, the writable folders read-write, /proc of the new PID namespace, a private /tmp, and /dev with only null,
/// zero, random and urandom. The user's home and every other folder are not there; a folder that only exists in the view as
/// the way to a mounted one (e.g. $HOME when the app lives below it) can be passed through but not listed (mode 0111). The renderer then starts with
/// no_new_privs, without capabilities (SECBIT_NOROOT) and with SIGKILL as its parent-death signal.
/// </remarks>
public static unsafe class LauncherProgram
{
    private const ulong NamespaceFlags = Native.CLONE_NEWUSER | Native.CLONE_NEWPID | Native.CLONE_NEWNET | Native.CLONE_NEWNS | Native.CLONE_NEWIPC;
    private const int SecbitNoroot = 1;
    private const int SecbitNorootLocked = 2;
    private static readonly string[] SystemFolders = ["/usr", "/lib", "/lib64", "/lib32", "/bin", "/sbin", "/etc"];
    private static readonly string[] Devices = ["null", "zero", "random", "urandom"];
    private const string FontCache = "/var/cache/fontconfig";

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
                ["--probe", .. var rest] => Outside(rest, probe: true),
                ["--inside", "--probe", .. var rest] => Inside(Parse(rest), probe: true),
                ["--inside", .. var rest] => Inside(Parse(rest), probe: false),
                _ when Parse(args) is { NoNamespaces: true } direct => Direct(direct),
                _ => Outside(args, probe: false),
            };
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Sandbox launcher: {exception.Message}");
            return 125;
        }
    }

    private static int Outside(string[] args, bool probe)
    {
        var flags = Parse(args).Profile == SandboxProfile.Network ? NamespaceFlags & ~Native.CLONE_NEWNET : NamespaceFlags;
        string[] self = [Environment.ProcessPath!, .. IsDotnetHost() ? [System.Reflection.Assembly.GetEntryAssembly()!.Location] : Array.Empty<string>()];
        var child = Clone([.. self, "--inside", .. probe ? ["--probe"] : Array.Empty<string>(), .. args], flags);
        if (child <= 0)
        {
            throw new InvalidOperationException("The namespaces could not be created (unprivileged user namespaces are disabled).");
        }

        return Wait(child);
    }

    // Clones a child into the new namespaces, maps the user to root in it and lets it execute argv. Returns the child's id,
    // or a value below 1 when the clone failed.
    private static int Clone(string[] argv, ulong namespaces)
    {
        var path = Native.Utf8(argv[0]);
        var arguments = Strings(argv);
        var environment = Strings([.. Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(e => $"{e.Key}={e.Value}")]);

        var pipe = stackalloc int[2];
        if (Native.pipe(pipe) != 0)
        {
            throw new IOException($"No pipe for the launcher ({Native.LastError()}).");
        }

        var go = stackalloc byte[1];
        var uid = Native.getuid();
        var gid = Native.getgid();
        // Everything the child touches is prepared: its calls are bound now (the child must not resolve a symbol, which takes
        // the loader's locks another thread may have held at the clone), and no GC may be in progress when the thread is copied.
        Marshal.PrelinkAll(typeof(ChildCalls));
        GC.TryStartNoGCRegion(1 << 20);
        long pid;
        try
        {
            pid = ChildCalls.Clone(Native.CloneSyscall, namespaces | Native.SIGCHLD, 0, 0);
            if (pid == 0)
            {
                // Dies with the launcher; without the write end, a launcher that died before it wrote makes read see the end.
                ChildCalls.Prctl(Native.PR_SET_PDEATHSIG, Native.SIGKILL, 0, 0, 0);
                ChildCalls.Close(pipe[1]);
                if (ChildCalls.Read(pipe[0], go, 1) == 1 && *go == 1)
                {
                    ChildCalls.Execve(path, arguments, environment);
                }

                ChildCalls.Exit(127);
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
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static int Inside(Arguments arguments, bool probe)
    {
        var session = arguments.Writable.FirstOrDefault() ?? throw new ArgumentException("A writable folder is needed for the mount view.");
        var root = Path.Combine(session, "sandbox-root");
        Directory.CreateDirectory(root);
        Mount(null, "/", null, Native.MS_REC | Native.MS_PRIVATE);
        Mount("tmpfs", root, "tmpfs", Native.MS_NOSUID | Native.MS_NODEV, "mode=0755");
        // The private /tmp first: a session folder below /tmp (no /dev/shm) is mounted into it afterwards, not hidden by it.
        Directory.CreateDirectory(root + "/tmp");
        Mount("tmpfs", root + "/tmp", "tmpfs", Native.MS_NOSUID | Native.MS_NODEV, "mode=1777");
        var view = new View(root);
        // Parents before children: a folder inside one already mounted is visible through it.
        foreach (var folder in SystemFolders.Append(FontCache).Where(Path.Exists)
            .Concat(arguments.ReadOnly.Concat(ProfileReadOnly(arguments.Profile)).Where(Directory.Exists).Distinct().OrderBy(f => f.Length)))
        {
            Bind(view, folder, readOnly: true);
        }

        foreach (var folder in arguments.Writable)
        {
            Bind(view, folder, readOnly: false);
        }

        // Single files of the profile (the GPU process's Vulkan driver manifests and libraries outside the system folders).
        foreach (var file in ProfileReadOnly(arguments.Profile).Where(File.Exists).Distinct())
        {
            BindFile(view, file);
        }

        // The folders created only as the way to a mounted one ($HOME when the app or runtime lives below it) can be passed
        // through but not listed. Mount targets keep their mode: changing it would change the host's folder.
        foreach (var folder in view.Scaffolding.Where(f => !view.Targets.Contains(f)))
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }

        Directory.CreateDirectory(root + "/dev");
        foreach (var device in Devices)
        {
            File.WriteAllBytes($"{root}/dev/{device}", []);
            Mount($"/dev/{device}", $"{root}/dev/{device}", null, Native.MS_BIND);
        }

        // The GPU process's devices (#1464): /dev/dri read-write, as the host has it, and NVIDIA's device files.
        foreach (var device in ProfileDevices(arguments.Profile))
        {
            if (Directory.Exists(device))
            {
                Directory.CreateDirectory(root + device);
                Mount(device, root + device, null, Native.MS_BIND | Native.MS_REC);
            }
            else
            {
                File.WriteAllBytes(root + device, []);
                Mount(device, root + device, null, Native.MS_BIND);
            }
        }

        Directory.CreateDirectory(root + "/proc");
        Mount("proc", root + "/proc", "proc", Native.MS_NOSUID | Native.MS_NODEV | Native.MS_NOEXEC);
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
        // The program, its .dll and its runtime must be visible in the view.
        var program = arguments.Program[0];
        var dll = arguments.Program.Skip(1).Take(1).FirstOrDefault(a => a.EndsWith(".dll", StringComparison.Ordinal));
        var runtime = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!File.Exists(program) || (dll is not null && !File.Exists(dll)) || (runtime is { Length: > 0 } && !Directory.Exists(runtime))
            || !arguments.Writable.All(Directory.Exists))
        {
            throw new IOException($"The program, its runtime or its session folder is not visible in the sandbox's mount view ({program}).");
        }

        // The same thread executes the renderer: the ruleset and the settings below belong to it.
        if (arguments.Landlock)
        {
            RestrictThread(arguments);
        }

        if (probe)
        {
            return 0;
        }

        SetMemoryLimit(arguments);
        if (Native.prctl(Native.PR_SET_SECUREBITS, SecbitNoroot | SecbitNorootLocked, 0, 0, 0) != 0
            || Native.prctl(Native.PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) != 0
            || Native.prctl(Native.PR_SET_PDEATHSIG, Native.SIGKILL, 0, 0, 0) != 0)
        {
            throw new IOException($"The renderer's privileges could not be dropped ({Native.LastError()}).");
        }

        return Execute(arguments.Program, "TMPDIR=/tmp", "DOTNET_EnableDiagnostics=0");
    }

    // Without namespaces (the filter-only level): the memory limit and the Landlock ruleset, then the renderer takes this
    // process's place. No parent-death signal: the parent is a thread of the host, which may end before the renderer.
    private static int Direct(Arguments arguments)
    {
        if (!arguments.Landlock)
        {
            throw new ArgumentException("Without namespaces the launcher only applies Landlock (--landlock).");
        }

        SetMemoryLimit(arguments);
        // The same thread executes the renderer: the ruleset belongs to it. The runtime's diagnostics socket could not be
        // created under the ruleset anyway.
        RestrictThread(arguments);
        return Execute(arguments.Program, "DOTNET_EnableDiagnostics=0");
    }

    // Executes program on this thread with this process's environment, where each NAME=value of overrides replaces the
    // variable of that name. Returns only by throwing: on success the program replaces this process.
    private static int Execute(string[] program, params string[] overrides)
    {
        var names = overrides.Select(o => o[..o.IndexOf('=', StringComparison.Ordinal)]).ToHashSet();
        var environment = Strings([.. Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .Where(e => !names.Contains((string)e.Key))
            .Select(e => $"{e.Key}={e.Value}"), .. overrides]);
        Native.execve(Native.Utf8(program[0]), Strings(program), environment);
        throw new IOException($"The renderer could not be started ({Native.LastError()}).");
    }

    // What the renderer may read under Landlock: the system folders, the given folders (the writable ones read-only), its
    // /proc, the four devices and the system's font cache (without it fontconfig scans every font file itself, which ends the
    // renderer with SIGSEGV); inside the namespaces these are the same paths in the mount view.
    private static IEnumerable<string> Readable(Arguments arguments) =>
        [.. SystemFolders, .. arguments.ReadOnly, .. ProfileReadOnly(arguments.Profile), .. arguments.Writable, "/proc",
            .. Devices.Select(d => "/dev/" + d), FontCache];

    // The renderer writes nowhere; the network process writes its cookie, cache and session folders and the GPU process its
    // session folder, where they listen for the renderers (#1464).
    private static void RestrictThread(Arguments arguments) =>
        Landlock.RestrictThread(Readable(arguments), arguments.Profile == SandboxProfile.Renderer ? [] : arguments.Writable,
            ProfileDevices(arguments.Profile));

    // What a profile reads besides the system folders (#1464). The network process: the folder of the resolver's configuration
    // when /etc/resolv.conf links out of /etc (systemd-resolved's /run/systemd/resolve). The GPU process: /sys, where Mesa and
    // libdrm find the GPUs and their PCI ids, the Vulkan drivers' manifests named in the environment with the libraries
    // they name, and the Vulkan loaders (libvulkan.so*) in the folders of LD_LIBRARY_PATH (as tests/webgpu-probe.sh makes
    // Chromium's SwiftShader visible): only these files, not their folders. A link is given as itself (the path the
    // program opens, bound with its target's content in the mount view) and as its target (for Landlock, whose rules
    // hold for the file reached).
    private static IEnumerable<string> ProfileReadOnly(SandboxProfile profile)
    {
        switch (profile)
        {
            case SandboxProfile.Network:
                var resolver = ResolveFile("/etc/resolv.conf");
                if (resolver is not null && !SystemFolders.Any(f => resolver.StartsWith(f + "/", StringComparison.Ordinal)))
                {
                    yield return Path.GetDirectoryName(resolver)!;
                }

                break;
            case SandboxProfile.Gpu:
                yield return "/sys";
                foreach (var name in (string[])["VK_ICD_FILENAMES", "VK_DRIVER_FILES", "VK_ADD_DRIVER_FILES"])
                {
                    foreach (var manifest in (Environment.GetEnvironmentVariable(name) ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (Path.IsPathFullyQualified(manifest) && ResolveFile(manifest) is { } file)
                        {
                            yield return file;
                            if (DriverLibrary(file) is { } library)
                            {
                                yield return library;
                            }
                        }
                    }
                }

                foreach (var folder in (Environment.GetEnvironmentVariable("LD_LIBRARY_PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
                    .Where(f => Path.IsPathFullyQualified(f) && Directory.Exists(f)))
                {
                    foreach (var loader in Directory.GetFiles(folder, "libvulkan.so*").Order(StringComparer.Ordinal))
                    {
                        if (ResolveFile(loader) is { } target)
                        {
                            yield return loader;
                            yield return target;
                        }
                    }
                }

                break;
        }
    }

    // The GPU process's device files (#1464): /dev/dri (DRM render and card nodes) and NVIDIA's, where they exist.
    private static IEnumerable<string> ProfileDevices(SandboxProfile profile) => profile != SandboxProfile.Gpu
        ? []
        : [.. ((string[])["/dev/dri"]).Where(Directory.Exists),
            .. Directory.Exists("/dev") ? Directory.GetFiles("/dev", "nvidia*") : []];

    // The library a Vulkan driver manifest names (ICD.library_path) as a full path; null for a bare name, which the loader
    // finds in the system folders, or an unreadable manifest.
    private static string? DriverLibrary(string manifest)
    {
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
            if (json.RootElement.TryGetProperty("ICD", out var icd) && icd.TryGetProperty("library_path", out var value)
                && value.GetString() is { } library && library.Contains('/', StringComparison.Ordinal))
            {
                return ResolveFile(Path.GetFullPath(library, Path.GetDirectoryName(manifest)!));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
            or InvalidOperationException)
        {
            // Not readable here: the GPU process will not find the driver either.
        }

        return null;
    }

    private static string? ResolveFile(string path)
    {
        try
        {
            return File.Exists(path) ? File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void SetMemoryLimit(Arguments arguments)
    {
        if (arguments.MemoryLimit is { } bytes)
        {
            var limit = stackalloc ulong[2];
            limit[0] = limit[1] = (ulong)bytes;
            if (PrLimit(0, 2, limit, null) != 0)
            {
                throw new IOException($"The memory limit could not be set ({Native.LastError()}).");
            }
        }
    }

    // Mirrors a folder of the host at the same path in the new root; a symbolic link (/lib -> usr/lib) stays a link.
    private static void Bind(View view, string folder, bool readOnly)
    {
        var target = view.Root + folder;
        if (new DirectoryInfo(folder).LinkTarget is { } link && folder.Count(c => c == '/') == 1)
        {
            if (!Path.Exists(target))
            {
                File.CreateSymbolicLink(target, link);
            }

            return;
        }

        if (readOnly && view.Mounted.Any(m => folder.StartsWith(m + "/", StringComparison.Ordinal) || folder == m))
        {
            // Already visible through an earlier folder (the runtime inside /usr, the app inside the runtime's folder).
            return;
        }

        if (!Directory.Exists(target))
        {
            // Record the folders created only on the way to the target.
            for (var parent = Path.GetDirectoryName(target); parent is not null && parent.Length > view.Root.Length && !Directory.Exists(parent);
                parent = Path.GetDirectoryName(parent))
            {
                view.Scaffolding.Add(parent);
            }

            Directory.CreateDirectory(target);
        }

        view.Targets.Add(target);
        view.Mounted.Add(folder);
        Mount(folder, target, null, Native.MS_BIND | Native.MS_REC);
        if (readOnly)
        {
            RemountReadOnly(folder, target);
        }
    }

    // Makes the bind mount at target read-only. A remount in a user namespace must keep the flags the mount of source had
    // (they are locked); 4096 is ST_RELATIME of statvfs.
    private static void RemountReadOnly(string source, string target)
    {
        Native.StatVfs status;
        var flags = Native.MS_REMOUNT | Native.MS_BIND | Native.MS_RDONLY;
        if (Native.statvfs(Native.Utf8(source), &status) == 0)
        {
            flags |= status.Flags & (Native.MS_NOSUID | Native.MS_NODEV | Native.MS_NOEXEC | Native.MS_NOATIME | Native.MS_NODIRATIME);
            flags |= (status.Flags & 4096) != 0 ? Native.MS_RELATIME : 0;
        }

        Mount(null, target, null, flags);
    }

    // Mirrors a single file of the host read-only at the same path in the new root (unless a mounted folder shows it already).
    private static void BindFile(View view, string file)
    {
        if (view.Mounted.Any(m => file.StartsWith(m + "/", StringComparison.Ordinal)))
        {
            return;
        }

        var target = view.Root + file;
        for (var parent = Path.GetDirectoryName(target); parent is not null && parent.Length > view.Root.Length && !Directory.Exists(parent);
            parent = Path.GetDirectoryName(parent))
        {
            view.Scaffolding.Add(parent);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, []);
        view.Targets.Add(target);
        Mount(file, target, null, Native.MS_BIND);
        RemountReadOnly(file, target);
    }

    /// <summary>The mount view under construction: its root, the folders mounted into it, and the folders created on the way.</summary>
    private sealed class View(string root)
    {
        public string Root { get; } = root;

        public List<string> Mounted { get; } = [];

        public HashSet<string> Targets { get; } = [];

        public HashSet<string> Scaffolding { get; } = [];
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
                case "--landlock":
                    result.Landlock = true;
                    break;
                case "--no-namespaces":
                    result.NoNamespaces = true;
                    break;
                case "--profile" when i + 1 < args.Length && Enum.TryParse<SandboxProfile>(args[i + 1], ignoreCase: true, out var profile):
                    result.Profile = profile;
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

        public bool Landlock { get; set; }

        public bool NoNamespaces { get; set; }

        public SandboxProfile Profile { get; set; }

        public string[] Program { get; set; } = [];
    }
}
