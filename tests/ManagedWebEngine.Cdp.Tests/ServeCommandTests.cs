using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ManagedWebEngine.Cdp.Tests;

/// <summary>The headless host's "serve" command as a process: each way of stopping it ends with exit code 0.</summary>
public sealed class ServeCommandTests
{
    private const int SigInt = 2;
    private const int SigTerm = 15;

    [Fact]
    public async Task Browser_close_ends_the_process_with_exit_code_0()
    {
        var ct = TestContext.Current.CancellationToken;
        var (process, browserUrl) = await StartServeAsync();
        using var _ = process;
        await using (var client = await CdpTestClient.ConnectAsync(browserUrl, ct))
        {
            await client.SendAsync("Browser.close");
        }

        await AssertExitsWithZeroAsync(process);
    }

    [Theory]
    [InlineData(SigInt)]
    [InlineData(SigTerm)]
    public async Task Sigint_and_sigterm_end_the_process_with_exit_code_0(int signal)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "POSIX signals are sent with kill(2), which Windows does not have.");
        var (process, _) = await StartServeAsync();
        using var started = process;

        Assert.Equal(0, Kill(process.Id, signal));

        await AssertExitsWithZeroAsync(process);
    }

    [Theory]
    [InlineData(SigInt)]
    [InlineData(SigTerm)]
    public async Task A_signal_blocked_by_the_starting_thread_still_ends_the_process_with_exit_code_0(int signal)
    {
        // A child inherits the signal mask of the thread that starts it; a thread pool thread of a test process can block
        // signals (#1440).
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The signal mask is set with Linux's pthread_sigmask.");
        var (process, _) = await StartServeAsync(blockSignals: true);
        using var started = process;

        Assert.Equal(0, Kill(process.Id, signal));

        await AssertExitsWithZeroAsync(process);
    }

    [Fact]
    public async Task Browser_get_version_reports_the_user_agent_of_the_http_requests()
    {
        var ct = TestContext.Current.CancellationToken;
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var listener = new System.Net.HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var request = listener.GetContextAsync();

        var (process, browserUrl) = await StartServeAsync();
        using var _ = process;
        await using (var client = await CdpTestClient.ConnectAsync(browserUrl, ct))
        {
            var version = await client.SendAsync("Browser.getVersion");
            await client.SendAsync("Target.createTarget", new System.Text.Json.Nodes.JsonObject { ["url"] = $"http://127.0.0.1:{port}/" });
            var context = await request.WaitAsync(TimeSpan.FromSeconds(30), ct);
            var userAgent = context.Request.UserAgent;
            context.Response.Close();

            Assert.Equal(userAgent, version["userAgent"]!.GetValue<string>());
            // The engine's own identity (#1274), not a Chrome name.
            Assert.Equal(ManagedWebEngine.Host.UserAgents.Own(new ManagedWebEngine.Host.UserAgentOptions()).UserAgent, userAgent);
            Assert.DoesNotContain("Chrome/", userAgent, StringComparison.Ordinal);
            await client.SendAsync("Browser.close");
        }

        await AssertExitsWithZeroAsync(process);
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);

    [DllImport("libc", EntryPoint = "sigemptyset")]
    private static extern int SigEmptySet(byte[] set);

    [DllImport("libc", EntryPoint = "sigaddset")]
    private static extern int SigAddSet(byte[] set, int signal);

    [DllImport("libc", EntryPoint = "pthread_sigmask")]
    private static extern int PthreadSigMask(int how, byte[] set, byte[]? oldSet);

    /// <param name="blockSignals">Starts the process from a thread that blocks SIGINT and SIGTERM.</param>
    private static async Task<(Process Process, string BrowserUrl)> StartServeAsync(bool blockSignals = false)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.Host.Headless.dll"), "serve", "--cdp-port", "0",
                     "--width", "320", "--height", "240",
                 })
        {
            start.ArgumentList.Add(argument);
        }

        Process process;
        if (blockSignals)
        {
            const int SigBlock = 0;
            Process? startedProcess = null;
            var blocked = false;
            var starter = new Thread(() =>
            {
                // sigset_t of glibc and musl: 1024 bits.
                var set = new byte[128];
                blocked = SigEmptySet(set) == 0 && SigAddSet(set, SigInt) == 0 && SigAddSet(set, SigTerm) == 0
                    && PthreadSigMask(SigBlock, set, null) == 0;
                startedProcess = blocked ? Process.Start(start) : null;
            });
            starter.Start();
            starter.Join();
            Assert.True(blocked, "Blocking SIGINT and SIGTERM failed.");
            process = startedProcess!;
        }
        else
        {
            process = Process.Start(start)!;
        }

        string? line;
        try
        {
            line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            process.Kill();
            throw;
        }

        const string Prefix = "DevTools listening on ";
        Assert.True(line?.StartsWith(Prefix, StringComparison.Ordinal) == true, $"Unexpected output: {line}");
        return (process, line![Prefix.Length..]);
    }

    private static async Task AssertExitsWithZeroAsync(Process process)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            Assert.Fail("The serve process did not end within 20 s.");
        }

        Assert.True(process.ExitCode == 0, $"Exit code {process.ExitCode}: {await process.StandardError.ReadToEndAsync()}");
    }
}
