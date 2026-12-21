namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>Reads from /proc whether a process started through the sandbox launcher runs under its seccomp filter (#1464).</summary>
internal static class SandboxedProcess
{
    /// <summary>
    /// Whether <paramref name="processId"/> or one of its descendants (the program, when the launcher started it in its
    /// namespaces) runs under a seccomp filter ("Seccomp: 2" in its status) with no_new_privs.
    /// </summary>
    public static bool IsFiltered(int processId)
    {
        var pending = new Stack<int>([processId]);
        while (pending.TryPop(out var current))
        {
            try
            {
                var status = File.ReadAllLines($"/proc/{current}/status");
                if (status.Contains("Seccomp:\t2") && status.Contains("NoNewPrivs:\t1"))
                {
                    return true;
                }

                foreach (var task in Directory.EnumerateDirectories($"/proc/{current}/task"))
                {
                    foreach (var child in File.ReadAllText(Path.Combine(task, "children")).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        pending.Push(int.Parse(child, System.Globalization.CultureInfo.InvariantCulture));
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The process ended meanwhile.
            }
        }

        return false;
    }
}
