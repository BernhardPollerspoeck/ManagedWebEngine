using System.Diagnostics;
using ManagedWebEngine.Ipc;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>The end-to-end tests again, with the engine in the renderer process (the out-of-process test run variant).</summary>
public sealed class OutOfProcessEndToEndTests : EndToEndTests
{
    protected override bool OutOfProcess => true;
}

/// <summary>The process boundary itself: frames through shared memory, and a renderer that dies.</summary>
public sealed class OutOfProcessTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-oop-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string GreenPage()
    {
        var path = Path.Combine(_folder, "green.html");
        File.WriteAllText(path, "<html><body style=\"margin:0;height:2000px;background:#00ff00\"></body></html>");
        return new Uri(path).AbsoluteUri;
    }

    [Fact]
    public async Task Frames_arrive_through_shared_memory_also_after_the_page_grows()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = HeadlessEngine.StartOutOfProcess();
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 320, 240, 1), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), GreenPage()), timeout.Token);

        var sizes = new List<(int Width, int Height)>();
        var complete = false;
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            if (message is EngineFault fault)
            {
                Assert.Fail(fault.Message);
            }

            complete |= message is LoadStateChanged { State: LoadState.Complete };
            if (message is not FrameReady frame)
            {
                continue;
            }

            var pixels = connection.Frames.GetPixels(frame.Buffer);
            Assert.Equal(frame.Buffer.Stride * frame.Height, pixels.Length);
            if (complete)
            {
                // BGRA: the green background in the middle of the frame.
                var middle = (frame.Height / 2 * frame.Buffer.Stride) + (frame.Width / 2 * 4);
                Assert.True(pixels.Slice(middle, 4).SequenceEqual(new byte[] { 0, 255, 0, 255 }),
                    $"Frame {frame.FrameId} of {frame.Width}x{frame.Height}: {Convert.ToHexString(pixels.Slice(middle, 4))}");
                sizes.Add((frame.Width, frame.Height));
            }

            await connection.SendAsync(new FrameAck(page, frame.FrameId), timeout.Token);
            if (complete && sizes.Count == 1)
            {
                // Larger than the first frame's shared memory: the slot moves on to a new, larger segment.
                await connection.SendAsync(new Resize(page, 1280, 800, 1), timeout.Token);
            }

            if (sizes.Contains((1280, 800)))
            {
                break;
            }
        }

        Assert.Equal((320, 240), sizes[0]);
        Assert.Equal((1280, 800), sizes[^1]);
    }

    [Fact]
    public async Task Killing_the_renderer_gives_every_page_an_engine_fault_and_later_messages_one_too()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = (IpcEngineConnection)HeadlessEngine.StartOutOfProcess();
        await connection.SendAsync(new CreatePage(new PageId(1), 200, 100, 1), timeout.Token);
        await connection.SendAsync(new CreatePage(new PageId(2), 200, 100, 1), timeout.Token);
        await using var messages = connection.ReadMessagesAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        var created = new HashSet<PageId>();
        while (created.Count < 2 && await messages.MoveNextAsync())
        {
            if (messages.Current is PageCreated page)
            {
                created.Add(page.Page);
            }
        }

        using (var renderer = Process.GetProcessById(connection.ProcessId))
        {
            renderer.Kill();
        }

        var faulted = new HashSet<PageId>();
        while (faulted.Count < 2 && await messages.MoveNextAsync())
        {
            if (messages.Current is EngineFault fault)
            {
                Assert.Contains("renderer", fault.Message, StringComparison.Ordinal);
                faulted.Add(fault.Page);
            }
        }

        Assert.Equal([1, 2], faulted.Select(p => p.Value).Order());

        await connection.SendAsync(new Navigate(new PageId(1), new NavigationId(1), GreenPage()), timeout.Token);
        Assert.True(await messages.MoveNextAsync());
        Assert.Equal(new PageId(1), Assert.IsType<EngineFault>(messages.Current).Page);
    }

    [Fact]
    public async Task The_renderer_also_starts_from_its_own_executable()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var executable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "ManagedWebEngine.Renderer.exe" : "ManagedWebEngine.Renderer");
        await using var connection = IpcEngineConnection.Start(executable);
        await connection.SendAsync(new CreatePage(new PageId(7), 200, 100, 1), timeout.Token);

        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.IsNotType<EngineFault>(message);
            if (message is PageCreated created)
            {
                Assert.Equal(new PageId(7), created.Page);
                break;
            }
        }
    }

    [Fact]
    public void A_self_contained_renderer_starts_from_its_executable_without_a_dotnet_host()
    {
        var executable = Path.Combine(_folder, OperatingSystem.IsWindows() ? "ManagedWebEngine.Renderer.exe" : "ManagedWebEngine.Renderer");
        File.WriteAllText(executable, "");
        File.WriteAllText(Path.Combine(_folder, "ManagedWebEngine.Renderer.dll"), "");
        File.WriteAllText(Path.Combine(_folder, "ManagedWebEngine.Renderer.runtimeconfig.json"),
            """{ "runtimeOptions": { "tfm": "net11.0", "includedFrameworks": [ { "name": "Microsoft.NETCore.App", "version": "11.0.0" } ] } }""");

        var start = IpcEngineConnection.RendererStartInfo(Path.Combine(_folder, "ManagedWebEngine.Renderer.dll"));

        Assert.Equal(executable, start.FileName);
        Assert.Empty(start.ArgumentList);
        Assert.False(start.Environment.ContainsKey("DOTNET_ROOT") && Environment.GetEnvironmentVariable("DOTNET_ROOT") is null);
    }

    [Fact]
    public void A_missing_renderer_is_a_file_not_found_error()
    {
        Assert.Throws<FileNotFoundException>(() => IpcEngineConnection.Start(Path.Combine(_folder, "ManagedWebEngine.Renderer.dll")));
    }
}

