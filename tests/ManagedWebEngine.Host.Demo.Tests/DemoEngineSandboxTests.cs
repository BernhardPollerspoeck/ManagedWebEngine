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
