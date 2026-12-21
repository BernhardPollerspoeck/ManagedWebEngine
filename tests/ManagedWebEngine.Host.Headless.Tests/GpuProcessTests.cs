using System.Diagnostics;
using ManagedWebEngine.Ipc;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The engine's GPU process (#1222) end to end: a page in its renderer uses WebGPU through the GPU process; killing the GPU
/// process loses the page's device (device.lost), the page keeps running, and its next adapter starts the GPU process again.
/// </summary>
public sealed class GpuProcessTests : IDisposable
{
    private static readonly PageId Page = new(1);
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-gpu-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // The page names its state in console lines ("gpu: ..."): "ready" with a device, "lost:<reason>" once it is lost, then
    // "tick:<n>" from a timer (the page still runs), and "again" once a new adapter gave it a new, working device.
    private const string Html = """
        <!DOCTYPE html>
        <title>GPU process</title>
        <script>
          const state = (text) => console.log('gpu: ' + text);
          async function start() {
            const adapter = await navigator.gpu.requestAdapter();
            if (adapter === null) { return null; }
            const device = await adapter.requestDevice();
            const buffer = device.createBuffer({ size: 16, usage: GPUBufferUsage.COPY_DST });
            device.queue.writeBuffer(buffer, 0, new Uint8Array(16));
            return device;
          }
          start().then((device) => {
            if (device === null) { state('no-adapter'); return; }
            device.lost.then((info) => {
              state('lost:' + info.reason);
              let ticks = 0;
              const timer = setInterval(() => {
                ticks++;
                state('tick:' + ticks);
                if (ticks === 3) {
                  clearInterval(timer);
                  start().then((again) => state(again === null ? 'no-adapter-again' : 'again'))
                    .catch((error) => state('failed-again:' + error.message));
                }
              }, 20);
            });
            state('ready');
          }).catch((error) => state('failed:' + error.message));
        </script>
        """;

    [Fact]
    public async Task The_GPU_process_runs_under_its_own_seccomp_filter()
    {
        if (!ManagedWebEngine.Sandbox.Linux.SeccompFilter.IsSupported)
        {
            Assert.Skip("The seccomp filter exists for Linux on x86-64 and arm64 only.");
        }

        await using var gpu = new GpuProcess(Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.GpuProcess.dll"));
        await gpu.EnsureStartedAsync(TestContext.Current.CancellationToken);
        Assert.True(SandboxedProcess.IsFiltered(gpu.ProcessId!.Value), "The GPU program runs without its seccomp filter.");
    }

    [Fact]
    public async Task Refusing_the_fallback_starts_the_GPU_process_only_in_its_namespaces()
    {
        if (!ManagedWebEngine.Sandbox.Linux.SeccompFilter.IsSupported)
        {
            Assert.Skip("The seccomp filter exists for Linux on x86-64 and arm64 only.");
        }

        await using var gpu = new GpuProcess(Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.GpuProcess.dll"),
            linuxSandbox: new ManagedWebEngine.Sandbox.SandboxOptions { Fallback = ManagedWebEngine.Sandbox.SandboxFallback.Refuse });
        try
        {
            await gpu.EnsureStartedAsync(TestContext.Current.CancellationToken);
        }
        catch (IOException exception)
        {
            // Where the namespaces are not available (as in the agent container) it does not start, and the renderers' GPU
            // broker answers with no GPU.
            Assert.StartsWith("The GPU process's sandbox is not available", exception.Message, StringComparison.Ordinal);
            Assert.Null(gpu.ProcessId);
            Assert.Equal(0, gpu.Starts);
            return;
        }

        Assert.True(SandboxedProcess.IsFiltered(gpu.ProcessId!.Value), "The GPU program runs without its seccomp filter.");
    }

    [Fact]
    public async Task Killing_the_GPU_process_loses_the_device_on_the_page_which_keeps_running_and_gets_a_new_one()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var path = Path.Combine(_folder, "webgpu.html");
        await File.WriteAllTextAsync(path, Html, timeout.Token);
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"],
            new RendererProcessOptions { HeartbeatInterval = TimeSpan.FromSeconds(1) });
        Assert.NotNull(manager.Gpu);
        await using var states = new States(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(Page, 64, 64, 1), timeout.Token);
        await manager.SendAsync(new Navigate(Page, new NavigationId(1), new Uri(path).AbsoluteUri), timeout.Token);

        var first = await states.UntilAsync(s => s is "ready" or "no-adapter" || s.StartsWith("failed", StringComparison.Ordinal));
        if (first == "no-adapter")
        {
            // Only where this process itself finds none: a sandboxed GPU process that loses the machine's adapter (#1464) fails.
            using var unsandboxed = new ManagedWebEngine.Gpu.WebGpu.WgpuGpu();
            using var adapter = unsandboxed.RequestAdapter(new ManagedWebEngine.Gpu.GpuRequestAdapterOptions());
            Assert.Null(adapter);
            Assert.Skip("The engine finds no WebGPU adapter on this machine (see tests/webgpu-probe.sh).");
        }

        Assert.Equal("ready", first);
        var gpu = manager.Gpu.ProcessId;
        Assert.NotNull(gpu);
        Assert.Equal(1, manager.Gpu.Starts);
        var renderer = manager.GetProcessId(Page);

        using (var process = Process.GetProcessById(gpu.Value))
        {
            process.Kill();
        }

        Assert.Equal("lost:unknown", await states.UntilAsync(s => s.StartsWith("lost:", StringComparison.Ordinal)));
        // The page keeps running: its timer ticks, in the same renderer.
        await states.UntilAsync(s => s == "tick:3");
        Assert.Equal(renderer, manager.GetProcessId(Page));

        // The next adapter starts the GPU process again and gives a working device.
        Assert.Equal("again", await states.UntilAsync(s => s is "again" or "no-adapter-again" || s.StartsWith("failed", StringComparison.Ordinal)));
        Assert.Equal(2, manager.Gpu.Starts);
        Assert.NotNull(manager.Gpu.ProcessId);
        Assert.NotEqual(gpu, manager.Gpu.ProcessId);
    }

    /// <summary>The manager's one reader: keeps every message, acknowledges frames and hands out the page's states.</summary>
    private sealed class States(RendererProcessManager manager, CancellationToken cancellationToken) : IAsyncDisposable
    {
        private const string Prefix = "gpu: ";

        private readonly IAsyncEnumerator<EngineMessage> _messages =
            manager.ReadMessagesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);

        private readonly List<EngineMessage> _seen = [];

        /// <summary>Reads until a state matches and returns it; a crash or fault of the page fails the test.</summary>
        public async Task<string> UntilAsync(Func<string, bool> done)
        {
            while (true)
            {
                try
                {
                    if (!await _messages.MoveNextAsync())
                    {
                        throw new InvalidOperationException("The manager's messages ended.");
                    }
                }
                catch (OperationCanceledException exception)
                {
                    throw new TimeoutException($"Timed out after: {string.Join(", ", _seen.TakeLast(15))}", exception);
                }

                var message = _messages.Current;
                _seen.Add(message);
                switch (message)
                {
                    case FrameReady frame:
                        await manager.SendAsync(new FrameAck(frame.Page, frame.FrameId), cancellationToken);
                        break;
                    case PageCrashed crashed:
                        Assert.Fail($"The page crashed: {crashed.Message}");
                        break;
                    case EngineFault fault:
                        Assert.Fail(fault.Message);
                        break;
                    case ConsoleMessage console when console.Text.StartsWith(Prefix, StringComparison.Ordinal)
                        && done(console.Text[Prefix.Length..]):
                        return console.Text[Prefix.Length..];
                }
            }
        }

        public ValueTask DisposeAsync() => _messages.DisposeAsync();
    }
}
