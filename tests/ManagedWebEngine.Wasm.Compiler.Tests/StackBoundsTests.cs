namespace ManagedWebEngine.Wasm.Compiler.Tests;

/// <summary>The stack bottom the compiled code's stack check measures against.</summary>
public sealed class StackBoundsTests
{
    [Fact]
    public unsafe void The_stack_bottom_of_a_thread_is_known_on_linux_and_windows_and_below_its_frames()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsWindows(), "The stack bounds are asked only on Linux and Windows.");
        nuint low = 0;
        nuint here = 0;

        var thread = new Thread(() =>
        {
            byte probe;
            here = (nuint)(&probe);
            low = StackBounds.QueryLowestAddress();
        }, 1024 * 1024);
        thread.Start();
        thread.Join();

        Assert.NotEqual(0u, low);
        Assert.True(here > low && here - low <= 1024 * 1024 + 64 * 1024, $"{here:x} is not just above {low:x}");
    }
}
