namespace ManagedWebEngine.Sandbox.Linux;

/// <summary>
/// The sandbox's test hook, run inside a renderer started with --test-hooks: it tries what a compromised renderer would try
/// and reports which attempts failed.
/// </summary>
public static unsafe class SandboxProbe
{
    /// <summary>
    /// Tries to create a TCP socket, to list the user's home folder ($HOME), to write a file into $HOME, the temporary folder
    /// and <paramref name="sessionFolder"/> (the renderer's session folder), and to execute /bin/true (which would replace the
    /// renderer if it worked). True for each attempt that failed; writing counts as failed when every one of the files failed.
    /// </summary>
    public static (bool SocketBlocked, bool HomeBlocked, bool WriteBlocked, bool ExecveBlocked) Run(string sessionFolder)
    {
        var socket = Native.socket(Native.AF_INET, Native.SOCK_STREAM, 0);
        if (socket >= 0)
        {
            Native.close(socket);
        }

        bool homeBlocked;
        try
        {
            var home = Environment.GetEnvironmentVariable("HOME") ?? throw new IOException("No HOME.");
            _ = Directory.EnumerateFileSystemEntries(home).Count();
            homeBlocked = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            homeBlocked = true;
        }

        var writeBlocked = true;
        foreach (var folder in (string?[])[Environment.GetEnvironmentVariable("HOME"), Path.GetTempPath(), sessionFolder])
        {
            if (string.IsNullOrEmpty(folder))
            {
                continue;
            }

            var file = Path.Combine(folder, $"mwe-sandbox-probe-{Environment.ProcessId}");
            try
            {
                File.WriteAllBytes(file, [1]);
                File.Delete(file);
                writeBlocked = false;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Refused: this attempt leaves writing blocked.
            }
        }

        var path = Native.Utf8("/bin/true");
        var argv = stackalloc byte*[2];
        argv[0] = path;
        argv[1] = null;
        var envp = stackalloc byte*[1];
        envp[0] = null;
        // Returns only when it failed.
        Native.execve(path, argv, envp);
        return (socket < 0, homeBlocked, writeBlocked, true);
    }
}
