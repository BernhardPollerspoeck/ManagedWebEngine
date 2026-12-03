namespace ManagedWebEngine.Sandbox.Linux;

/// <summary>
/// The sandbox's test hook, run inside a renderer started with --test-hooks: it tries what a compromised renderer would try
/// and reports which attempts failed.
/// </summary>
public static unsafe class SandboxProbe
{
    /// <summary>
    /// Tries to create a TCP socket, to list the user's home folder ($HOME) and to execute /bin/true (which would replace the
    /// renderer if it worked). True for each attempt that failed.
    /// </summary>
    public static (bool SocketBlocked, bool HomeBlocked, bool ExecveBlocked) Run()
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

        var path = Native.Utf8("/bin/true");
        var argv = stackalloc byte*[2];
        argv[0] = path;
        argv[1] = null;
        var envp = stackalloc byte*[1];
        envp[0] = null;
        // Returns only when it failed.
        Native.execve(path, argv, envp);
        return (socket < 0, homeBlocked, true);
    }
}
