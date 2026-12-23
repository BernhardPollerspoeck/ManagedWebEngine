using ManagedWebEngine.Ipc;
using ManagedWebEngine.Sandbox;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Host.Demo.Tests;

/// <summary>--no-sandbox of the demo (#1463): it turns off the Windows and the Linux sandbox of the renderers alike.</summary>
public sealed class DemoEngineSandboxTests
{
    [Fact]
    public void No_sandbox_turns_off_the_linux_sandbox_too()
    {
        Assert.True(DemoEngine.OutOfProcessOptions(sandbox: true).LinuxSandbox.Enabled);
        var options = DemoEngine.OutOfProcessOptions(sandbox: false);
        Assert.False(options.LinuxSandbox.Enabled);
        Assert.Null(options.Sandbox);
    }

    [Fact]
    public void The_renderers_have_the_recommended_memory_limit_with_and_without_the_sandbox()
    {
        Assert.Equal(RendererProcessOptions.RecommendedMemoryLimitBytes, DemoEngine.OutOfProcessOptions(sandbox: true).MemoryLimitBytes);
        Assert.Equal(RendererProcessOptions.RecommendedMemoryLimitBytes, DemoEngine.OutOfProcessOptions(sandbox: false).MemoryLimitBytes);
    }

    [Fact]
    public async Task The_window_starts_with_renderer_processes_and_only_in_process_on_request()
    {
        await using (var standard = DemoEngine.StartForWindow(["page.html"], out var startError))
        {
            Assert.IsType<RendererProcessManager>(standard);
            Assert.Null(startError);
        }

        await using var inProcess = DemoEngine.StartForWindow(["--in-process", "page.html"], out var inProcessError);
        Assert.IsNotType<RendererProcessManager>(inProcess);
        Assert.Null(inProcessError);
    }

    [Fact]
    public async Task Without_the_renderer_program_the_window_runs_the_engine_in_process_and_says_why()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"mwe-missing-{Guid.NewGuid():N}", "ManagedWebEngine.Renderer.dll");
        await using var connection = DemoEngine.StartForWindow([], out var startError, missing);

        Assert.IsNotType<RendererProcessManager>(connection);
        Assert.NotNull(startError);
        Assert.StartsWith("The renderer process did not start (", startError, StringComparison.Ordinal);
        Assert.Contains("the engine runs in this process", startError, StringComparison.Ordinal);
    }

    [Fact]
    public void The_start_url_is_the_first_argument_that_is_no_option()
    {
        Assert.Equal("page.html", DemoEngine.StartUrl(["--in-process", "--no-sandbox", "page.html"], "start"));
        Assert.Equal("page.html", DemoEngine.StartUrl(["--out-of-process", "page.html"], "start"));
        Assert.Equal("start", DemoEngine.StartUrl(["--no-sandbox", ""], "start"));
    }

    [Fact]
    public async Task No_sandbox_writes_its_line_to_the_log()
    {
        // The log goes to standard error and mwe-demo.log; standard error is the part a test can read without the user's file.
        var original = Console.Error;
        var error = new StringWriter();
        Console.SetError(TextWriter.Synchronized(error));
        try
        {
            await using (DemoEngine.StartOutOfProcess(sandbox: true))
            {
            }

            Assert.DoesNotContain(DemoEngine.NoSandboxLine, error.ToString(), StringComparison.Ordinal);
            await using (DemoEngine.StartOutOfProcess(sandbox: false))
            {
            }
        }
        finally
        {
            Console.SetError(original);
        }

        Assert.Contains(DemoEngine.NoSandboxLine, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_renderer_started_with_no_sandbox_runs_without_one_on_linux()
    {
        if (!SeccompFilter.IsSupported)
        {
            Assert.Skip("The renderer sandbox exists on Linux (x86-64, arm64) only.");
        }

        var renderer = Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.Renderer.dll");
        await using (var sandboxed = IpcEngineConnection.Start(renderer, ["--no-caret-blink"], options: DemoEngine.OutOfProcessOptions(sandbox: true)))
        {
            Assert.NotEqual(SandboxLevel.None, sandboxed.Sandbox);
        }

        await using var unsandboxed = IpcEngineConnection.Start(renderer, ["--no-caret-blink"], options: DemoEngine.OutOfProcessOptions(sandbox: false));
        Assert.Equal(SandboxLevel.None, unsandboxed.Sandbox);
        Assert.False(unsandboxed.Landlock);
    }
}
