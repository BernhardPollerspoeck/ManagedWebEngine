using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ManagedWebEngine.Host.Web.Tests;

/// <summary>The command line: --port, --bind, --system-fonts, wrong arguments, and stopping the process.</summary>
public sealed class CommandLineTests
{
    private const int SigInt = 2;
    private const int SigTerm = 15;

    [Fact]
    public void Without_arguments_it_listens_on_127_0_0_1_port_5080_with_the_embedded_fonts()
    {
        var options = WebHostOptions.Parse([], out var error);

        Assert.Null(error);
        Assert.Equal(new WebHostOptions { Address = "127.0.0.1", Port = 5080, SystemFonts = false }, options);
    }

    [Fact]
    public void Bind_port_and_system_fonts_are_taken()
    {
        var options = WebHostOptions.Parse(["--bind", "0.0.0.0", "--port", "8080", "--system-fonts"], out _);

        Assert.Equal(new WebHostOptions { Address = "0.0.0.0", Port = 8080, SystemFonts = true }, options);
    }

    [Theory]
    [InlineData("--port")]
    [InlineData("--port", "70000")]
    [InlineData("--port", "-1")]
    [InlineData("--port", "abc")]
    [InlineData("--bind", "example.org")]
    [InlineData("--bind")]
    [InlineData("--width", "100")]
    [InlineData("http://example.org")]
    public void Wrong_arguments_are_refused(params string[] args)
    {
        Assert.Null(WebHostOptions.Parse(args, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public async Task Wrong_arguments_exit_with_2()
    {
        using var process = Start("--port", "nope");

        await AssertExitsWithAsync(process, 2);
        Assert.Contains("Usage:", await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SigInt)]
    [InlineData(SigTerm)]
    public async Task It_prints_its_url_serves_the_client_and_ends_with_exit_code_0_on_sigint_and_sigterm(int signal)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "POSIX signals are sent with kill(2), which Windows does not have.");
        using var process = Start("--bind", "127.0.0.1", "--port", "0");
        string? line;
        try
        {
            line = await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }
        catch (TimeoutException)
        {
            process.Kill();
            throw;
        }

        const string Prefix = "Testbrowser listening on http://127.0.0.1:";
        Assert.True(line?.StartsWith(Prefix, StringComparison.Ordinal) == true, $"Unexpected output: {line}");
        using (var http = new HttpClient())
        {
            var html = await http.GetStringAsync(line![(Prefix.Length - "http://127.0.0.1:".Length)..], TestContext.Current.CancellationToken);
            Assert.Contains("Testbrowser", html, StringComparison.Ordinal);
        }

        Assert.Equal(0, Kill(process.Id, signal));

        await AssertExitsWithAsync(process, 0);
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);

    private static Process Start(params string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.Host.Web.dll"));
        foreach (var argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start)!;
    }

    private static async Task AssertExitsWithAsync(Process process, int exitCode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            Assert.Fail("The process did not end within 20 s.");
        }

        Assert.Equal(exitCode, process.ExitCode);
    }
}
