using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ManagedWebEngine.Sandbox.Linux;

/// <summary>
/// The host's side of the namespace sandbox: whether this system allows it, and the launcher's arguments for a renderer. The
/// launcher program (ManagedWebEngine.Sandbox.Linux.Launcher) starts the renderer in its own user, network, PID, mount and IPC namespaces with a
/// minimal mount view (see <see cref="LauncherProgram"/>).
/// </summary>
public static class NamespaceLauncher
{
    private static readonly Lock ProbeLock = new();
    private static readonly Dictionary<string, bool> Probes = [];

    /// <summary>The launcher program's file name (ManagedWebEngine.Sandbox.Linux.Launcher), next to the renderer.</summary>
    public const string FileName = "ManagedWebEngine.Sandbox.Linux.Launcher.dll";

    /// <summary>
    /// Whether the launcher <paramref name="launcher"/> can start <paramref name="renderer"/> in the sandbox here: it runs the
    /// launcher's probe, which does every step of a start (namespaces, user mapping, the whole mount view, the program and its
    /// runtime visible in it) except executing the program. False where unprivileged user namespaces are disabled (a system
    /// setting, Ubuntu's AppArmor rule, a container's seccomp profile or masked /proc) or the view cannot be built. Asked
    /// once per launcher, renderer and <paramref name="profile"/> (the network and GPU processes have their own, #1464).
    /// </summary>
    public static bool IsAvailable(ProcessStartInfo launcher, ProcessStartInfo renderer, SandboxProfile profile = SandboxProfile.Renderer)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(renderer);
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        var key = string.Join('\0', [profile.ToString(), launcher.FileName, .. launcher.ArgumentList, renderer.FileName, .. ReadOnlyFolders(renderer)]);
        lock (ProbeLock)
        {
            if (Probes.TryGetValue(key, out var available))
            {
                return available;
            }

            // Where the real sessions live (IpcEngineConnection): /dev/shm when it exists, else the temporary folder.
            var session = Path.Combine(Directory.Exists("/dev/shm") ? "/dev/shm" : Path.GetTempPath(), $"managedwebengine-probe-{Guid.NewGuid():N}");
            Directory.CreateDirectory(session, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            try
            {
                var probe = new ProcessStartInfo(launcher.FileName) { RedirectStandardError = true, RedirectStandardOutput = true };
                foreach (var argument in launcher.ArgumentList.Append("--probe"))
                {
                    probe.ArgumentList.Add(argument);
                }

                foreach (var (name, value) in launcher.Environment.Concat(renderer.Environment).Where(e => e.Key == "DOTNET_ROOT"))
                {
                    probe.Environment[name] = value;
                }

                AddRenderer(probe, renderer, [session], memoryLimitBytes: null, profile: profile);
                using var process = Process.Start(probe)!;
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                available = process.WaitForExit(TimeSpan.FromSeconds(30)) && process.ExitCode == 0;
                if (!available && !process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception exception) when (exception is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                available = false;
            }
            finally
            {
                try
                {
                    Directory.Delete(session, recursive: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }

            Probes[key] = available;
            return available;
        }
    }

    /// <summary>
    /// Adds to <paramref name="launcher"/> (the launcher's start info) what starts <paramref name="renderer"/> inside the
    /// sandbox: <paramref name="writable"/> are the folders the renderer may write (its session folder), the renderer's own
    /// folder and the runtime are visible read-only; <paramref name="memoryLimitBytes"/> is set as RLIMIT_DATA before it starts.
    /// With <paramref name="landlock"/> the launcher applies a Landlock ruleset before it executes the renderer (see
    /// <see cref="Landlock"/>): the renderer reads only the system folders, those folders, /proc, the system's font cache
    /// and four devices, and writes nowhere, not even in <paramref name="writable"/>. Without <paramref name="namespaces"/>
    /// (they are not available, see <see cref="IsAvailable"/>) the launcher only applies the memory limit and the ruleset;
    /// that needs <paramref name="landlock"/>. <paramref name="profile"/> names the process (#1464): the network and GPU
    /// processes start the same way, with their own namespaces and rules (see <see cref="SandboxProfile"/>), and may write
    /// <paramref name="writable"/> under Landlock too.
    /// </summary>
    public static void AddRenderer(ProcessStartInfo launcher, ProcessStartInfo renderer, IEnumerable<string> writable, long? memoryLimitBytes,
        bool namespaces = true, bool landlock = false, SandboxProfile profile = SandboxProfile.Renderer)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(renderer);
        if (!namespaces && !landlock)
        {
            throw new ArgumentException("Without namespaces the launcher has nothing to do but Landlock.", nameof(landlock));
        }

        var program = Path.GetFullPath(renderer.FileName);
        var readOnly = ReadOnlyFolders(renderer);
        if (!namespaces)
        {
            launcher.ArgumentList.Add("--no-namespaces");
        }

        if (landlock)
        {
            launcher.ArgumentList.Add("--landlock");
        }

        if (profile != SandboxProfile.Renderer)
        {
            launcher.ArgumentList.Add("--profile");
            launcher.ArgumentList.Add(profile.ToString().ToLowerInvariant());
        }

        foreach (var folder in writable)
        {
            launcher.ArgumentList.Add("--writable");
            launcher.ArgumentList.Add(Path.GetFullPath(folder));
        }

        foreach (var folder in readOnly)
        {
            launcher.ArgumentList.Add("--read-only");
            launcher.ArgumentList.Add(folder);
        }

        if (memoryLimitBytes is { } bytes)
        {
            launcher.ArgumentList.Add("--memory-limit");
            launcher.ArgumentList.Add(bytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        launcher.ArgumentList.Add("--");
        launcher.ArgumentList.Add(program);
        foreach (var argument in renderer.ArgumentList)
        {
            launcher.ArgumentList.Add(argument);
        }
    }

    // What the renderer needs to see read-only besides the system folders: the program's folder (and the real one behind a
    // link), the .dll's folder when it runs on the dotnet host, and the runtime: DOTNET_ROOT when set (an apphost finds its
    // runtime there) and the installation this process runs on (e.g. ~/.dotnet or /opt/dotnet, outside /usr).
    private static List<string> ReadOnlyFolders(ProcessStartInfo renderer)
    {
        var program = Path.GetFullPath(renderer.FileName);
        List<string> folders = [Path.GetDirectoryName(ResolveLinks(program))!, Path.GetDirectoryName(program)!];
        folders.AddRange(renderer.ArgumentList.Take(1).Where(a => a.EndsWith(".dll", StringComparison.Ordinal))
            .Select(a => Path.GetDirectoryName(Path.GetFullPath(a))!));
        var dotnetRoot = renderer.Environment.TryGetValue("DOTNET_ROOT", out var root) && !string.IsNullOrEmpty(root)
            ? root
            : Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrEmpty(dotnetRoot))
        {
            folders.Add(Path.GetFullPath(dotnetRoot));
        }

        // A framework-dependent host runs on …/shared/Microsoft.NETCore.App/<version>: three levels up is the installation. A
        // self-contained host has its runtime in its own folder, and nothing above that folder may be mounted.
        if (Path.GetDirectoryName(typeof(object).Assembly.Location) is { Length: > 0 } runtime
            && Path.GetDirectoryName(runtime) is { } framework && Path.GetFileName(framework) == "Microsoft.NETCore.App"
            && Path.GetDirectoryName(framework) is { } shared && Path.GetFileName(shared) == "shared"
            && Path.GetDirectoryName(shared) is { } installation && Directory.Exists(Path.Combine(installation, "host", "fxr")))
        {
            folders.Add(installation);
        }

        return [.. folders.Select(f => ResolveLinks(f.TrimEnd('/'))).Where(f => f.Length > 1).Distinct()];
    }

    private static string ResolveLinks(string path)
    {
        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        }
        catch (IOException)
        {
            return path;
        }
    }

    internal static Architecture Architecture => RuntimeInformation.ProcessArchitecture;
}
