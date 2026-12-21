using System.Diagnostics;
using System.Runtime.InteropServices;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Sandbox;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The Linux sandbox of the renderer (#1217): a sandboxed renderer renders a page, and the test hook proves what it cannot
/// do. The namespace part (the home folder) needs unprivileged user namespaces; where the system disables them, that test is
/// skipped with the reason, and report.md names it.
/// </summary>
public sealed class SandboxTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-sandbox-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Sandboxed_renderer_renders_a_page_and_cannot_create_a_socket_or_execute_a_program()
    {
        if (!SeccompFilter.IsSupported)
        {
            Assert.Skip("The renderer sandbox exists on Linux (x86-64, arm64) only.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, ["--no-caret-blink", "--test-hooks"]);
        Assert.NotEqual(SandboxLevel.None, connection.Sandbox);

        // A file: page, read by the renderer itself; its frames come as sealed memfds. (The brokered connection to the network
        // process is exercised by NetworkProcessTests, whose renderers run sandboxed too.)
        await RenderGreenPageAsync(connection, timeout.Token);

        var probe = await connection.ProbeSandboxForTestAsync(timeout.Token);
        Assert.True(probe.SocketBlocked, "The sandboxed renderer created a TCP socket.");
        Assert.True(probe.ExecveBlocked, "The sandboxed renderer executed a program.");
    }

    [Fact]
    public async Task Full_sandbox_hides_the_home_folder_from_the_renderer()
    {
        if (!SeccompFilter.IsSupported)
        {
            Assert.Skip("The renderer sandbox exists on Linux (x86-64, arm64) only.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, ["--no-caret-blink", "--test-hooks"]);
        if (connection.Sandbox != SandboxLevel.Full)
        {
            Assert.Skip("Unprivileged user namespaces are disabled on this system, so the renderer runs with the seccomp filter only.");
        }

        await RenderGreenPageAsync(connection, timeout.Token);
        var probe = await connection.ProbeSandboxForTestAsync(timeout.Token);
        Assert.True(probe.HomeBlocked, "The sandboxed renderer listed $HOME.");
        Assert.True(probe.SocketBlocked);
        Assert.True(probe.ExecveBlocked);
    }

    [Fact]
    public async Task Landlock_keeps_the_renderer_from_reading_home_and_writing_anywhere()
    {
        if (!SeccompFilter.IsSupported)
        {
            Assert.Skip("The renderer sandbox exists on Linux (x86-64, arm64) only.");
        }

        if (Landlock.Abi < 1)
        {
            const string Reason = "This kernel has no Landlock (Linux 5.13 or later with Landlock enabled), so the renderer runs without its file ruleset.";
            // report.md lists the reports' left-out-*.md lines under "Left out" (tests/run-autotest.sh).
            if (Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_REPORTS") is { Length: > 0 } reports)
            {
                await File.WriteAllTextAsync(Path.Combine(reports, "left-out-landlock.md"),
                    $"Left out by name: `SandboxTests.Landlock_keeps_the_renderer_from_reading_home_and_writing_anywhere` (skipped): {Reason}"
                    + $" Renderers start as before, and the host warns once on standard error.{Environment.NewLine}",
                    TestContext.Current.CancellationToken);
            }

            Assert.Skip(Reason);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        // At either level (in the agent container the filter-only one, so Landlock alone keeps $HOME out), with the system fonts.
        await using var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, ["--no-caret-blink", "--system-fonts", "--test-hooks"]);
        Assert.NotEqual(SandboxLevel.None, connection.Sandbox);
        Assert.True(connection.Landlock);

        // Rendering, fonts and frames still work: black text on green comes back through the frames' shared memory.
        var path = Path.Combine(_folder, "text.html");
        await File.WriteAllTextAsync(path, "<html><body style=\"margin:0;height:2000px;background:#00ff00;color:#000;font:40px sans-serif\">MWE</body></html>",
            timeout.Token);
        var (pixels, stride) = await RenderAsync(connection, new Uri(path).AbsoluteUri, timeout.Token);
        Assert.Equal("00FF00FF", Convert.ToHexString(pixels.AsSpan((80 * stride) + (180 * 4), 4)));
        var dark = 0;
        for (var y = 0; y < 50; y++)
        {
            for (var x = 0; x < 120; x++)
            {
                dark += pixels[(y * stride) + (x * 4) + 1] < 64 ? 1 : 0;
            }
        }

        Assert.True(dark > 50, $"The text was not drawn ({dark} dark pixels).");

        var probe = await connection.ProbeSandboxForTestAsync(timeout.Token);
        Assert.True(probe.HomeBlocked, "The renderer listed $HOME.");
        Assert.True(probe.WriteBlocked, "The renderer wrote a file.");
        Assert.True(probe.SocketBlocked);
        Assert.True(probe.ExecveBlocked);
    }

    [Fact]
    public async Task Refusing_the_fallback_runs_only_fully_sandboxed_renderers()
    {
        if (!SeccompFilter.IsSupported)
        {
            Assert.Skip("The renderer sandbox exists on Linux (x86-64, arm64) only.");
        }

        var options = new RendererProcessOptions { LinuxSandbox = new SandboxOptions { Fallback = SandboxFallback.Refuse } };
        // A network process of its own that falls back (#1464), so the renderer's refusal is the one this test sees.
        await using var network = NetworkProcess.Start(Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.Network.dll"));
        IpcEngineConnection connection;
        try
        {
            connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, options: options, network: network);
        }
        catch (IOException exception)
        {
            // Where the namespaces are not available (as in the agent container) the start fails and says why.
            Assert.StartsWith("The renderer's sandbox is not available", exception.Message, StringComparison.Ordinal);
            return;
        }

        await using (connection)
        {
            Assert.Equal(SandboxLevel.Full, connection.Sandbox);
        }
    }

    [Theory]
    [InlineData(SandboxProfile.Network)]
    [InlineData(SandboxProfile.Gpu)]
    public async Task Landlock_lets_the_network_and_gpu_profiles_write_only_their_writable_folders(SandboxProfile profile)
    {
        if (!SeccompFilter.IsSupported || Landlock.Abi < 1)
        {
            Assert.Skip("Landlock exists on Linux 5.13 or later (x86-64, arm64) with Landlock enabled only.");
        }

        // The launcher as the host starts the network or GPU process without namespaces (#1464), with a shell in its place
        // that tries what a taken-over process would: list $HOME, write into $HOME, write into its writable folder; and the
        // GPU process reads the Vulkan driver and loader the environment names (tests/webgpu-probe.sh: SwiftShader). (Its
        // messages go to standard output; /dev/null is readable only, as for the renderer.)
        var writable = Directory.CreateTempSubdirectory("mwe-landlock-network-");
        try
        {
            var shell = new ProcessStartInfo("/bin/sh");
            shell.ArgumentList.Add("-c");
            shell.ArgumentList.Add("""
                listing=$(ls "$HOME" 2>&1) && echo home-listed
                (echo x > "$HOME/mwe-landlock-probe-$$") 2>&1 && echo home-written && rm -f "$HOME/mwe-landlock-probe-$$"
                (echo x > "$MWE_WRITABLE/written") 2>&1 && echo writable-written
                if [ -n "$VK_ICD_FILENAMES" ]; then
                  folder=$(dirname "$VK_ICD_FILENAMES")
                  manifest=$(cat "$VK_ICD_FILENAMES") && driver=$(head -c 4 "$folder/libvk_swiftshader.so") && echo driver-read
                  for loader in $(echo "$LD_LIBRARY_PATH" | tr ':' ' '); do
                    [ -e "$loader/libvulkan.so.1" ] && content=$(head -c 4 "$loader/libvulkan.so.1") && echo loader-read
                  done
                fi
                true
                """);
            var launcher = IpcEngineConnection.RendererStartInfo(Path.Combine(AppContext.BaseDirectory, NamespaceLauncher.FileName));
            NamespaceLauncher.AddRenderer(launcher, shell, [writable.FullName], memoryLimitBytes: null, namespaces: false, landlock: true,
                profile: profile);
            launcher.Environment["MWE_WRITABLE"] = writable.FullName;
            launcher.RedirectStandardOutput = true;
            using var process = Process.Start(launcher)!;
            var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);

            Assert.Equal(0, process.ExitCode);
            var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Contains("writable-written", lines);
            Assert.DoesNotContain("home-listed", lines);
            Assert.DoesNotContain("home-written", lines);
            if (profile == SandboxProfile.Gpu && Environment.GetEnvironmentVariable("VK_ICD_FILENAMES") is { Length: > 0 } manifest
                && File.Exists(Path.Combine(Path.GetDirectoryName(manifest)!, "libvk_swiftshader.so")))
            {
                Assert.Contains("driver-read", lines);
                Assert.Contains("loader-read", lines);
            }
            Assert.True(File.Exists(Path.Combine(writable.FullName, "written")));
        }
        finally
        {
            writable.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Sandboxed_renderer_reads_files_only_below_the_folder_of_the_page_the_host_opened()
    {
        if (!SeccompFilter.IsSupported)
        {
            Assert.Skip("The renderer sandbox exists on Linux (x86-64, arm64) only.");
        }

        // The page's folder holds a red image, so does a folder beside it; only the first may be read.
        const string Red = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"200\" height=\"50\"><rect width=\"200\" height=\"50\" fill=\"#ff0000\"/></svg>";
        var page = Directory.CreateDirectory(Path.Combine(_folder, "page")).FullName;
        var beside = Directory.CreateDirectory(Path.Combine(_folder, "beside")).FullName;
        await File.WriteAllTextAsync(Path.Combine(page, "red.svg"), Red, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(beside, "red.svg"), Red, TestContext.Current.CancellationToken);
        var html = Path.Combine(page, "index.html");
        await File.WriteAllTextAsync(html, "<html><body style=\"margin:0;background:#00ff00\">"
            + "<img src=\"red.svg\" style=\"display:block;width:200px;height:50px\">"
            + "<img src=\"../beside/red.svg\" style=\"display:block;width:200px;height:50px\"></body></html>",
            TestContext.Current.CancellationToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        Assert.NotEqual(SandboxLevel.None, connection.Sandbox);
        var (pixels, stride) = await RenderAsync(connection, new Uri(html).AbsoluteUri, timeout.Token);

        // BGRA: the image of the page's folder is drawn, the one beside it is refused (the green background shows).
        Assert.Equal("0000FFFF", Convert.ToHexString(pixels.AsSpan((25 * stride) + (100 * 4), 4)));
        Assert.Equal("00FF00FF", Convert.ToHexString(pixels.AsSpan((75 * stride) + (100 * 4), 4)));
    }

    [Fact]
    public async Task Sandboxed_renderer_decodes_an_avif_image_with_the_bundled_dav1d()
    {
        if (!SeccompFilter.IsSupported)
        {
            Assert.Skip("The renderer sandbox exists on Linux (x86-64, arm64) only.");
        }

        // The AVIF reference page's 64x64 quadrants (#1303): red top left, yellow bottom right.
        var avif = Path.Combine(RepositoryRoot(), "tests", "reference-pages", "avif", "quadrants.avif");
        File.Copy(avif, Path.Combine(_folder, "quadrants.avif"));
        var html = Path.Combine(_folder, "avif.html");
        await File.WriteAllTextAsync(html, "<html><body style=\"margin:0;background:#00ff00\">"
            + "<img src=\"quadrants.avif\" style=\"display:block;width:64px;height:64px\"></body></html>",
            TestContext.Current.CancellationToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        Assert.NotEqual(SandboxLevel.None, connection.Sandbox);
        var (pixels, stride) = await RenderAsync(connection, new Uri(html).AbsoluteUri, timeout.Token);

        // BGRA, within the tolerance of lossy AV1: red (220, 40, 40) and yellow (230, 200, 50).
        AssertClose([40, 40, 220, 255], pixels.AsSpan((16 * stride) + (16 * 4), 4));
        AssertClose([50, 200, 230, 255], pixels.AsSpan((48 * stride) + (48 * 4), 4));
    }

    private static void AssertClose(byte[] expected, ReadOnlySpan<byte> actual)
    {
        for (var channel = 0; channel < 4; channel++)
        {
            Assert.InRange(actual[channel], expected[channel] - 12, expected[channel] + 12);
        }
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ManagedWebEngine.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }

    private async Task RenderGreenPageAsync(IpcEngineConnection connection, CancellationToken cancellationToken)
    {
        var path = Path.Combine(_folder, "green.html");
        await File.WriteAllTextAsync(path, "<html><body style=\"margin:0;height:2000px;background:#00ff00\"></body></html>", cancellationToken);
        var (pixels, stride) = await RenderAsync(connection, new Uri(path).AbsoluteUri, cancellationToken);
        var middle = (50 * stride) + (100 * 4);
        Assert.Equal("00FF00FF", Convert.ToHexString(pixels.AsSpan(middle, 4)));
    }

    // Renders url in a 200x100 page and returns the first frame after the page loaded completely.
    private static async Task<(byte[] Pixels, int Stride)> RenderAsync(IpcEngineConnection connection, string url, CancellationToken cancellationToken)
    {
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 200, 100, 1), cancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), url), cancellationToken);
        var complete = false;
        await foreach (var message in connection.ReadMessagesAsync(cancellationToken))
        {
            if (message is EngineFault fault)
            {
                Assert.Fail(fault.Message);
            }

            complete |= message is LoadStateChanged { State: LoadState.Complete };
            if (message is FrameReady frame)
            {
                var pixels = connection.Frames.GetPixels(frame.Buffer).ToArray();
                await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
                if (complete)
                {
                    return (pixels, frame.Buffer.Stride);
                }
            }
        }

        throw new InvalidOperationException("The connection ended before the page was rendered.");
    }
}

/// <summary>The seccomp program itself, run through a small BPF interpreter: which calls pass and which fail.</summary>
public sealed class SeccompFilterTests
{
    private const uint Allow = 0x7FFF0000;
    private const uint Eperm = 0x00050001;
    private const uint Enosys = 0x00050026;
    private const int Pid = 4242;

    [Theory]
    [InlineData(Architecture.X64)]
    [InlineData(Architecture.Arm64)]
    public void The_filter_allows_what_the_runtime_needs_and_denies_the_rest(Architecture architecture)
    {
        var program = SeccompFilter.Build(architecture, Pid);
        var numbers = architecture == Architecture.X64 ? X64 : Arm64;
        var arch = architecture == Architecture.X64 ? 0xC000003Eu : 0xC00000B7u;
        Assert.True(program.Length < 4096);

        foreach (var name in (string[])["read", "write", "mmap", "mprotect", "futex", "openat", "memfd_create", "recvmsg", "sendmsg"])
        {
            Assert.Equal(Allow, Run(program, arch, numbers[name]));
        }

        foreach (var name in (string[])["socket", "socketpair", "connect", "bind", "listen", "accept4", "execve", "execveat", "ptrace",
            "mount", "umount2", "pivot_root", "chroot", "unshare", "setns", "kill", "bpf", "process_vm_readv", "wait4",
            "landlock_create_ruleset", "landlock_add_rule", "landlock_restrict_self"])
        {
            Assert.Equal(Eperm, Run(program, arch, numbers[name]));
        }

        Assert.Equal(Enosys, Run(program, arch, numbers["clone3"]));
        // Threads yes, processes and namespaces no.
        const ulong thread = 0x00010000 | 0x00000100 | 0x00000800 | 0x00000200 | 0x00080000 | 0x00100000 | 0x00200000 | 0x00400000;
        Assert.Equal(Allow, Run(program, arch, numbers["clone"], thread));
        Assert.Equal(Eperm, Run(program, arch, numbers["clone"], 17));
        Assert.Equal(Eperm, Run(program, arch, numbers["clone"], thread | 0x10000000));
        // ioctl: FIONREAD yes, TIOCSTI (typing into the terminal) no.
        Assert.Equal(Allow, Run(program, arch, numbers["ioctl"], 0, 0x541B));
        Assert.Equal(Eperm, Run(program, arch, numbers["ioctl"], 0, 0x5412));
        // Signals only to the own threads; resource limits only of the own process.
        Assert.Equal(Allow, Run(program, arch, numbers["tgkill"], Pid));
        Assert.Equal(Eperm, Run(program, arch, numbers["tgkill"], Pid + 1));
        Assert.Equal(Allow, Run(program, arch, numbers["prlimit64"], 0));
        Assert.Equal(Eperm, Run(program, arch, numbers["prlimit64"], Pid + 1));
        Assert.Equal(Allow, Run(program, arch, numbers["prctl"], 15));
        Assert.Equal(Eperm, Run(program, arch, numbers["prctl"], 22));
        // Another architecture's calls end the process.
        Assert.Equal(0x80000000u, Run(program, 0x40000003, 0));
    }

    [Theory]
    [InlineData(Architecture.X64)]
    [InlineData(Architecture.Arm64)]
    public void The_filter_checks_all_64_bits_and_allows_files_only_for_reading(Architecture architecture)
    {
        var program = SeccompFilter.Build(architecture, Pid);
        var numbers = architecture == Architecture.X64 ? X64 : Arm64;
        var arch = architecture == Architecture.X64 ? 0xC000003Eu : 0xC00000B7u;
        const ulong upper = 1UL << 32;

        // A value that matches only in its lower half is denied.
        Assert.Equal(Eperm, Run(program, arch, numbers["tgkill"], upper | Pid));
        Assert.Equal(Eperm, Run(program, arch, numbers["tkill"], upper | Pid));
        Assert.Equal(Eperm, Run(program, arch, numbers["prlimit64"], upper));
        Assert.Equal(Eperm, Run(program, arch, numbers["ioctl"], 0, upper | 0x541B));
        Assert.Equal(Eperm, Run(program, arch, numbers["prctl"], upper | 15));
        Assert.Equal(Eperm, Run(program, arch, numbers["clone"], upper | 0x00010000 | 0x00000100));

        // openat (flags in argument 2): O_RDONLY, O_CLOEXEC, O_DIRECTORY and O_PATH yes; writing, creating, truncating,
        // appending and O_TMPFILE no.
        foreach (var flags in (ulong[])[0, 0x80000, 0x80000 | 0x10000, 0x200000])
        {
            Assert.Equal(Allow, Run(program, arch, numbers["openat"], unchecked((ulong)-100), 0x1000, flags));
        }

        foreach (var flags in (ulong[])[1, 2, 0x40, 0x41, 0x200, 0x400, 0x400000 | 0x10000 | 2, upper])
        {
            Assert.Equal(Eperm, Run(program, arch, numbers["openat"], unchecked((ulong)-100), 0x1000, flags));
        }

        if (architecture == Architecture.X64)
        {
            Assert.Equal(Allow, Run(program, arch, numbers["open"], 0x1000, 0x80000));
            Assert.Equal(Eperm, Run(program, arch, numbers["open"], 0x1000, 0x241));
        }

        // sendto only without a target address (send); prlimit64 only reads.
        Assert.Equal(Allow, Run(program, arch, numbers["sendto"], 5, 0x1000, 10, 0, 0, 0));
        Assert.Equal(Eperm, Run(program, arch, numbers["sendto"], 5, 0x1000, 10, 0, 0x2000, 16));
        Assert.Equal(Eperm, Run(program, arch, numbers["sendto"], 5, 0x1000, 10, 0, upper, 16));
        Assert.Equal(Allow, Run(program, arch, numbers["prlimit64"], 0, 7, 0, 0x1000));
        Assert.Equal(Eperm, Run(program, arch, numbers["prlimit64"], 0, 7, 0x1000, 0x2000));

        // flock: shared locks and unlocking, no exclusive lock.
        Assert.Equal(Allow, Run(program, arch, numbers["flock"], 5, 1 | 4));
        Assert.Equal(Allow, Run(program, arch, numbers["flock"], 5, 8));
        Assert.Equal(Eperm, Run(program, arch, numbers["flock"], 5, 2 | 4));
        Assert.Equal(Eperm, Run(program, arch, numbers["flock"], 5, upper | 1));

        // The renderer changes no file and folder, and copies none; the batch socket calls are not used.
        foreach (var name in (string[])["mkdirat", "unlinkat", "renameat", "renameat2", "fallocate", "fchmod", "utimensat",
            "copy_file_range", "sendfile", "fsync", "fdatasync", "umask", "chdir", "fchdir", "sendmmsg", "recvmmsg"])
        {
            Assert.Equal(Eperm, Run(program, arch, numbers[name]));
        }
    }

    [Fact]
    public void Every_allowed_call_has_a_reason()
    {
        Assert.All(SeccompFilter.Allowed, call => Assert.False(string.IsNullOrWhiteSpace(call.Reason), call.Name));
        Assert.Equal(SeccompFilter.Allowed.Count, SeccompFilter.Allowed.Select(call => call.Name).Distinct().Count());
    }

    [Theory]
    [InlineData(Architecture.X64)]
    [InlineData(Architecture.Arm64)]
    public void The_network_process_filter_allows_its_sockets_but_no_program(Architecture architecture)
    {
        var program = SeccompFilter.Build(architecture, Pid, SandboxProfile.Network);
        var numbers = architecture == Architecture.X64 ? X64 : Arm64;
        var arch = architecture == Architecture.X64 ? 0xC000003Eu : 0xC00000B7u;
        Assert.True(program.Length < 4096);

        // What the runtime needs, as the renderer, the connections, the renderers' endpoint (listening already) and its folders.
        foreach (var name in (string[])["read", "write", "mmap", "mprotect", "futex", "openat", "recvmsg", "sendmsg", "connect", "bind",
            "accept4", "unlinkat", "renameat"])
        {
            Assert.Equal(Allow, Run(program, arch, numbers[name]));
        }

        // No listening (no server of its own in the host's network), no program, no other process.
        foreach (var name in (string[])["listen", "execve", "execveat", "ptrace", "mount", "umount2", "pivot_root", "chroot", "unshare",
            "setns", "kill", "bpf", "process_vm_readv", "wait4", "socketpair", "landlock_create_ruleset", "landlock_restrict_self"])
        {
            Assert.Equal(Eperm, Run(program, arch, numbers[name]));
        }

        // IPv4 and IPv6 sockets and routing netlink; no Unix domain socket (the user's D-Bus, X11, ssh-agent), no other netlink
        // protocol (NETLINK_AUDIT 9, NETLINK_KOBJECT_UEVENT 15), no raw packet sockets (AF_PACKET) and no others (AF_ALG).
        Assert.Equal(Allow, Run(program, arch, numbers["socket"], 2));
        Assert.Equal(Allow, Run(program, arch, numbers["socket"], 10));
        Assert.Equal(Allow, Run(program, arch, numbers["socket"], 16));
        Assert.Equal(Eperm, Run(program, arch, numbers["socket"], 1));
        Assert.Equal(Eperm, Run(program, arch, numbers["socket"], 16, 0, 9));
        Assert.Equal(Eperm, Run(program, arch, numbers["socket"], 16, 0, 15));
        Assert.Equal(Eperm, Run(program, arch, numbers["socket"], 17));
        Assert.Equal(Eperm, Run(program, arch, numbers["socket"], 38));
        // Threads, no processes; the runtime's ioctls only.
        Assert.Equal(Eperm, Run(program, arch, numbers["clone"], 17));
        Assert.Equal(Eperm, Run(program, arch, numbers["ioctl"], 0, 0xC0106440));
        Assert.Equal(Enosys, Run(program, arch, numbers["clone3"]));
    }

    [Theory]
    [InlineData(Architecture.X64)]
    [InlineData(Architecture.Arm64)]
    public void The_gpu_process_filter_allows_the_drivers_ioctls_but_no_network(Architecture architecture)
    {
        var program = SeccompFilter.Build(architecture, Pid, SandboxProfile.Gpu);
        var numbers = architecture == Architecture.X64 ? X64 : Arm64;
        var arch = architecture == Architecture.X64 ? 0xC000003Eu : 0xC00000B7u;
        Assert.True(program.Length < 4096);

        foreach (var name in (string[])["read", "write", "mmap", "mprotect", "futex", "openat", "memfd_create", "recvmsg", "bind", "listen",
            "accept4"])
        {
            Assert.Equal(Allow, Run(program, arch, numbers[name]));
        }

        foreach (var name in (string[])["connect", "execve", "execveat", "ptrace", "mount", "unshare", "setns", "kill", "bpf",
            "process_vm_readv", "wait4", "socketpair", "landlock_create_ruleset"])
        {
            Assert.Equal(Eperm, Run(program, arch, numbers[name]));
        }

        // Only Unix domain stream sockets (also with SOCK_CLOEXEC and SOCK_NONBLOCK): the renderers' endpoint; no datagram
        // socket, which could send to /dev/log without connect, and no Internet socket.
        Assert.Equal(Allow, Run(program, arch, numbers["socket"], 1, 1));
        Assert.Equal(Allow, Run(program, arch, numbers["socket"], 1, 0x80801));
        Assert.Equal(Eperm, Run(program, arch, numbers["socket"], 1, 2));
        Assert.Equal(Eperm, Run(program, arch, numbers["socket"], 1, 5));
        Assert.Equal(Eperm, Run(program, arch, numbers["socket"], 2, 1));
        Assert.Equal(Eperm, Run(program, arch, numbers["socket"], 10, 1));
        // ioctl: the runtime's (FIONREAD), DRM (DRM_IOCTL_VERSION, an i915 GEM call), dma-buf (DMA_BUF_IOCTL_SYNC), sync files
        // (SYNC_IOC_MERGE) and NVIDIA's; not TIOCSTI (typing into the terminal) nor other devices' (a loop device's).
        foreach (var request in (ulong[])[0x541B, 0xC0406400, 0xC010646B, 0x40086200, 0xC0303E03, 0xC00446CA])
        {
            Assert.Equal(Allow, Run(program, arch, numbers["ioctl"], 0, request));
        }

        Assert.Equal(Eperm, Run(program, arch, numbers["ioctl"], 0, 0x5412));
        Assert.Equal(Eperm, Run(program, arch, numbers["ioctl"], 0, 0x4C00));
        Assert.Equal(Eperm, Run(program, arch, numbers["clone"], 17));
    }

    [Fact]
    public void The_renderer_profile_is_the_renderers_filter()
    {
        Assert.Equal(SeccompFilter.Build(Architecture.X64, Pid), SeccompFilter.Build(Architecture.X64, Pid, SandboxProfile.Renderer));
        Assert.Same(SeccompFilter.Allowed, SeccompFilter.AllowedFor(SandboxProfile.Renderer));
    }

    [Theory]
    [InlineData(SandboxProfile.Renderer)]
    [InlineData(SandboxProfile.Network)]
    [InlineData(SandboxProfile.Gpu)]
    public void Every_allowed_call_has_a_number_on_arm64_or_is_x86_64_only(SandboxProfile profile)
    {
        var allowed = SeccompFilter.AllowedFor(profile);
        Assert.Equal(allowed.Count, allowed.Select(a => a.Name).Distinct().Count());
        foreach (var (name, reason) in allowed)
        {
            Assert.True(X64.ContainsKey(name), $"{name} has no x86-64 number");
            Assert.True(Arm64.ContainsKey(name) || reason.Contains("x86-64 only", StringComparison.Ordinal), $"{name} has no arm64 number");
            Assert.False(string.IsNullOrWhiteSpace(reason), $"{name} has no reason");
        }
    }

    private static Dictionary<string, int> X64 => SyscallNumbers.X64;

    private static Dictionary<string, int> Arm64 => SyscallNumbers.Arm64;

    // The classic BPF subset the filter uses: absolute word loads, jeq/jge/jset with a constant, return a constant.
    private static uint Run(SockFilter[] program, uint arch, int number, params ulong[] arguments)
    {
        var data = new byte[64];
        BitConverter.TryWriteBytes(data.AsSpan(0), number);
        BitConverter.TryWriteBytes(data.AsSpan(4), arch);
        for (var i = 0; i < arguments.Length; i++)
        {
            BitConverter.TryWriteBytes(data.AsSpan(16 + (8 * i)), arguments[i]);
        }

        uint a = 0;
        for (var pc = 0; pc < program.Length; pc++)
        {
            var instruction = program[pc];
            switch (instruction.Code)
            {
                case 0x20:
                    a = BitConverter.ToUInt32(data, (int)instruction.Value);
                    break;
                case 0x15:
                    pc += a == instruction.Value ? instruction.JumpTrue : instruction.JumpFalse;
                    break;
                case 0x35:
                    pc += a >= instruction.Value ? instruction.JumpTrue : instruction.JumpFalse;
                    break;
                case 0x45:
                    pc += (a & instruction.Value) != 0 ? instruction.JumpTrue : instruction.JumpFalse;
                    break;
                case 0x54:
                    a &= instruction.Value;
                    break;
                case 0x06:
                    return instruction.Value;
                default:
                    throw new InvalidOperationException($"Unknown BPF instruction {instruction.Code:x}.");
            }
        }

        throw new InvalidOperationException("The program ran past its end.");
    }
}
