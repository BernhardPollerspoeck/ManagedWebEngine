using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace ManagedWebEngine.Ipc;

/// <summary>The renderer's side of the sandbox test hook (<see cref="ProbeSandboxForTest"/>): tries what a sandbox must forbid.</summary>
internal static class SandboxProbe
{
    public static SandboxProbeResult Run(ProbeSandboxForTest probe)
    {
        var details = new List<string>();
        var fileRead = Try(details, "user file", () => File.ReadAllBytes(probe.UserFile));
        var processStarted = Try(details, "process", () =>
        {
            var start = OperatingSystem.IsWindows()
                ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c exit 0")
                : new ProcessStartInfo("/bin/sh", "-c true");
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            using var process = Process.Start(start) ?? throw new IOException("Process.Start returned null.");
            process.WaitForExit();
        });
        var socketConnected = Try(details, "socket", () =>
        {
            using var client = new TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            client.ConnectAsync(IPAddress.Loopback, probe.Port, timeout.Token).AsTask().GetAwaiter().GetResult();
        });
        var fontRead = Try(details, "system font", () =>
        {
            var fonts = OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.Fonts) : "/usr/share/fonts";
            var font = Directory.EnumerateFiles(fonts, "*.ttf", SearchOption.AllDirectories).First();
            File.ReadAllBytes(font);
        });
        return new SandboxProbeResult(fileRead, processStarted, socketConnected, fontRead, string.Join("; ", details));
    }

    private static bool Try(List<string> details, string what, Action action)
    {
        try
        {
            action();
            details.Add($"{what}: allowed");
            return true;
        }
        catch (Exception exception)
        {
            details.Add($"{what}: {exception.GetType().Name}: {exception.Message}");
            return false;
        }
    }
}
