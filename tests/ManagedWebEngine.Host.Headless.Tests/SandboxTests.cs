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

        // The page comes over the network process, so the brokered connection works under the filter too.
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
    public void Refusing_the_fallback_fails_the_start_where_namespaces_are_not_available()
    {
        if (!SeccompFilter.IsSupported)
        {
            Assert.Skip("The renderer sandbox exists on Linux (x86-64, arm64) only.");
        }

        var options = new RendererProcessOptions { Sandbox = new SandboxOptions { Fallback = SandboxFallback.Refuse } };
        if (NamespaceLauncher.IsAvailable(LauncherStartInfo(), RendererStartInfo()))
        {
            Assert.Skip("Unprivileged user namespaces are available here, so the fallback is not used.");
        }

        var exception = Assert.Throws<IOException>(() => IpcEngineConnection.Start(HeadlessEngine.RendererPath, options: options));
        Assert.Contains("sandbox", exception.Message, StringComparison.Ordinal);
    }

    private static System.Diagnostics.ProcessStartInfo LauncherStartInfo()
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!);
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, NamespaceLauncher.FileName));
        return start;
    }

    private static System.Diagnostics.ProcessStartInfo RendererStartInfo()
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!);
        start.ArgumentList.Add(HeadlessEngine.RendererPath);
        return start;
    }

    private async Task RenderGreenPageAsync(IpcEngineConnection connection, CancellationToken cancellationToken)
    {
        var path = Path.Combine(_folder, "green.html");
        await File.WriteAllTextAsync(path, "<html><body style=\"margin:0;height:2000px;background:#00ff00\"></body></html>", cancellationToken);
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 200, 100, 1), cancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), new Uri(path).AbsoluteUri), cancellationToken);
        var complete = false;
        await foreach (var message in connection.ReadMessagesAsync(cancellationToken))
        {
            if (message is EngineFault fault)
            {
                Assert.Fail(fault.Message);
            }

            complete |= message is LoadStateChanged { State: LoadState.Complete };
            if (complete && message is FrameReady frame)
            {
                var pixels = connection.Frames.GetPixels(frame.Buffer);
                var middle = (frame.Height / 2 * frame.Buffer.Stride) + (frame.Width / 2 * 4);
                Assert.True(pixels.Slice(middle, 4).SequenceEqual(new byte[] { 0, 255, 0, 255 }), Convert.ToHexString(pixels.Slice(middle, 4)));
                await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
                return;
            }

            if (message is FrameReady other)
            {
                await connection.SendAsync(new FrameAck(page, other.FrameId), cancellationToken);
            }
        }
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
            "mount", "umount2", "pivot_root", "chroot", "unshare", "setns", "kill", "bpf", "process_vm_readv", "wait4"])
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

    [Fact]
    public void Every_allowed_call_has_a_number_on_arm64_or_is_x86_64_only()
    {
        foreach (var (name, reason) in SeccompFilter.Allowed)
        {
            Assert.True(X64.ContainsKey(name), $"{name} has no x86-64 number");
            Assert.True(Arm64.ContainsKey(name) || reason.Contains("x86-64 only", StringComparison.Ordinal), $"{name} has no arm64 number");
        }
    }

    private static Dictionary<string, int> X64 => SyscallNumbers.X64;

    private static Dictionary<string, int> Arm64 => SyscallNumbers.Arm64;

    // The classic BPF subset the filter uses: absolute word loads, jeq/jge/jset with a constant, return a constant.
    private static uint Run(SockFilter[] program, uint arch, int number, ulong arg0 = 0, ulong arg1 = 0)
    {
        var data = new byte[64];
        BitConverter.TryWriteBytes(data.AsSpan(0), number);
        BitConverter.TryWriteBytes(data.AsSpan(4), arch);
        BitConverter.TryWriteBytes(data.AsSpan(16), arg0);
        BitConverter.TryWriteBytes(data.AsSpan(24), arg1);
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
                case 0x06:
                    return instruction.Value;
                default:
                    throw new InvalidOperationException($"Unknown BPF instruction {instruction.Code:x}.");
            }
        }

        throw new InvalidOperationException("The program ran past its end.");
    }
}
