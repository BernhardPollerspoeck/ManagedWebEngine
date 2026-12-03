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
    /// Whether the launcher at <paramref name="launcher"/> can create the namespaces here: false where unprivileged user
    /// namespaces are disabled (a system setting, an AppArmor rule or a container's seccomp profile). Asked once per launcher.
    /// </summary>
    public static bool IsAvailable(ProcessStartInfo launcher)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        var key = string.Join('\0', [launcher.FileName, .. launcher.ArgumentList]);
        lock (ProbeLock)
        {
            if (!Probes.TryGetValue(key, out var available))
            {
                var probe = new ProcessStartInfo(launcher.FileName) { RedirectStandardError = true, RedirectStandardOutput = true };
                foreach (var argument in (string[])[.. launcher.ArgumentList, "--probe"])
                {
                    probe.ArgumentList.Add(argument);
                }

                try
                {
                    using var process = Process.Start(probe)!;
                    process.StandardOutput.ReadToEnd();
                    process.StandardError.ReadToEnd();
                    available = process.WaitForExit(TimeSpan.FromSeconds(30)) && process.ExitCode == 0;
                }
                catch (Exception exception) when (exception is IOException or System.ComponentModel.Win32Exception)
                {
                    available = false;
                }

                Probes[key] = available;
            }

            return available;
        }
    }

    /// <summary>
    /// Adds to <paramref name="launcher"/> (the launcher's start info) what starts <paramref name="renderer"/> inside the
    /// sandbox: <paramref name="writable"/> are the folders the renderer may write (its session folder), the renderer's own
    /// folder and the runtime are visible read-only; <paramref name="memoryLimitBytes"/> is set as RLIMIT_DATA before it starts.
    /// </summary>
    public static void AddRenderer(ProcessStartInfo launcher, ProcessStartInfo renderer, IEnumerable<string> writable, long? memoryLimitBytes)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(renderer);
        var program = Path.GetFullPath(renderer.FileName);
        List<string> readOnly = [Path.GetDirectoryName(ResolveLinks(program))!, Path.GetDirectoryName(program)!];
        // The renderer's .dll (when it runs on the dotnet host): its folder too.
        readOnly.AddRange(renderer.ArgumentList.Take(1).Where(a => a.EndsWith(".dll", StringComparison.Ordinal)).Select(a => Path.GetDirectoryName(Path.GetFullPath(a))!));
        foreach (var folder in writable)
        {
            launcher.ArgumentList.Add("--writable");
            launcher.ArgumentList.Add(Path.GetFullPath(folder));
        }

        foreach (var folder in readOnly.Distinct())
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
