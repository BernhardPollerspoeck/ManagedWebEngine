using System.Globalization;

namespace ManagedWebEngine.Soak;

/// <summary>A process of the run as <c>/proc</c> shows it: its id, its parent's, its command line and its resident set.</summary>
internal sealed record ProcessInfo(int Pid, int ParentPid, string CommandLine, long RssBytes);

/// <summary>
/// The memory of the run's processes on Linux, from <c>/proc/&lt;pid&gt;/status</c> (VmRSS) and <c>/proc/&lt;pid&gt;/cmdline</c>:
/// the host itself and every process below it (renderers, the sandbox launcher, the network, GPU and media programs).
/// </summary>
internal static class ProcessMemory
{
    /// <summary>The resident set in bytes of a status file's text (its <c>VmRSS: &lt;n&gt; kB</c> line), or null without one.</summary>
    public static long? ParseRss(string status)
    {
        foreach (var line in status.Split('\n'))
        {
            if (line.StartsWith("VmRSS:", StringComparison.Ordinal))
            {
                var parts = line["VmRSS:".Length..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                return long.Parse(parts[0], CultureInfo.InvariantCulture) * 1024;
            }
        }

        return null;
    }

    /// <summary>The parent's id of a status file's text (its <c>PPid:</c> line), or null without one.</summary>
    public static int? ParseParent(string status)
    {
        foreach (var line in status.Split('\n'))
        {
            if (line.StartsWith("PPid:", StringComparison.Ordinal))
            {
                return int.Parse(line["PPid:".Length..].Trim(), CultureInfo.InvariantCulture);
            }
        }

        return null;
    }

    /// <summary>The processes of <c>/proc</c> at <paramref name="root"/> and below it; empty where there is no <c>/proc</c>.</summary>
    public static IReadOnlyList<ProcessInfo> Tree(int root)
    {
        var all = new List<ProcessInfo>();
        if (!Directory.Exists("/proc"))
        {
            return all;
        }

        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            {
                continue;
            }

            try
            {
                var status = File.ReadAllText(Path.Combine(directory, "status"));
                var commandLine = File.ReadAllText(Path.Combine(directory, "cmdline")).Replace('\0', ' ').Trim();
                all.Add(new ProcessInfo(pid, ParseParent(status) ?? 0, commandLine, ParseRss(status) ?? 0));
            }
            catch (IOException)
            {
                // The process ended while it was read.
            }
            catch (UnauthorizedAccessException)
            {
                // A process of another user: never one below the host.
            }
        }

        return Below(all, root);
    }

    /// <summary>The processes of <paramref name="all"/> that are <paramref name="root"/> or descend from it.</summary>
    public static IReadOnlyList<ProcessInfo> Below(IReadOnlyList<ProcessInfo> all, int root)
    {
        var children = all.ToLookup(process => process.ParentPid);
        var result = new List<ProcessInfo>();
        var queue = new Queue<int>([root]);
        var seen = new HashSet<int>();
        while (queue.TryDequeue(out var pid))
        {
            if (!seen.Add(pid))
            {
                continue;
            }

            if (all.FirstOrDefault(process => process.Pid == pid) is { } self)
            {
                result.Add(self);
            }

            foreach (var child in children[pid])
            {
                queue.Enqueue(child.Pid);
            }
        }

        return result;
    }

    /// <summary>
    /// The kind of a process below the host by its command line: renderer, network, gpu, media, launcher (the Linux sandbox's
    /// launcher, which only starts a renderer) or other.
    /// </summary>
    public static string Kind(string commandLine) => commandLine switch
    {
        // First: the launcher's command line names the renderer it starts.
        _ when commandLine.Contains("ManagedWebEngine.Sandbox.Linux.Launcher", StringComparison.Ordinal) => "launcher",
        _ when commandLine.Contains("ManagedWebEngine.Renderer", StringComparison.Ordinal) => "renderer",
        _ when commandLine.Contains("ManagedWebEngine.Network", StringComparison.Ordinal) => "network",
        _ when commandLine.Contains("ManagedWebEngine.GpuProcess", StringComparison.Ordinal) => "gpu",
        _ when commandLine.Contains("ManagedWebEngine.MediaProcess", StringComparison.Ordinal) => "media",
        _ => "other",
    };
}
