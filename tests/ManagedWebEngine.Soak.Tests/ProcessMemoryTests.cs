namespace ManagedWebEngine.Soak.Tests;

/// <summary>Reading /proc: the resident set and parent of a status file, the process tree below the host, the process kinds.</summary>
public sealed class ProcessMemoryTests
{
    private const string Status = "Name:\tdotnet\nState:\tS (sleeping)\nPPid:\t4711\nVmPeak:\t  900000 kB\nVmRSS:\t  123456 kB\nThreads:\t20\n";

    [Fact]
    public void The_status_file_gives_the_resident_set_in_bytes_and_the_parent()
    {
        Assert.Equal(123456L * 1024, ProcessMemory.ParseRss(Status));
        Assert.Equal(4711, ProcessMemory.ParseParent(Status));
        Assert.Null(ProcessMemory.ParseRss("Name:\tkthreadd\nPPid:\t0\n"));
    }

    [Fact]
    public void The_tree_below_a_process_holds_it_and_its_descendants_only()
    {
        ProcessInfo[] all =
        [
            new(1, 0, "init", 1), new(100, 1, "host", 2), new(101, 100, "launcher", 3), new(102, 101, "renderer", 4),
            new(103, 100, "network", 5), new(200, 1, "elsewhere", 6),
        ];

        Assert.Equal([100, 101, 102, 103], ProcessMemory.Below(all, 100).Select(p => p.Pid).Order());
        Assert.Equal([101, 102], ProcessMemory.Below(all, 101).Select(p => p.Pid).Order());
    }

    [Theory]
    [InlineData("/usr/bin/dotnet /app/ManagedWebEngine.Renderer.dll --site-isolation", "renderer")]
    [InlineData("/app/ManagedWebEngine.Sandbox.Linux.Launcher /app/ManagedWebEngine.Renderer.dll", "launcher")]
    [InlineData("dotnet /app/ManagedWebEngine.Network.dll --endpoint x", "network")]
    [InlineData("dotnet /app/ManagedWebEngine.GpuProcess.dll", "gpu")]
    [InlineData("dotnet /app/ManagedWebEngine.MediaProcess.dll", "media")]
    [InlineData("/bin/sh", "other")]
    public void A_process_kind_comes_from_its_command_line(string commandLine, string kind) =>
        Assert.Equal(kind, ProcessMemory.Kind(commandLine));

    [Fact]
    public void The_tree_of_this_process_holds_it_with_its_resident_set()
    {
        Assert.SkipUnless(Directory.Exists("/proc"), "No /proc on this system.");

        var self = Assert.Single(ProcessMemory.Tree(Environment.ProcessId), p => p.Pid == Environment.ProcessId);
        Assert.True(self.RssBytes > 0);
    }
}
