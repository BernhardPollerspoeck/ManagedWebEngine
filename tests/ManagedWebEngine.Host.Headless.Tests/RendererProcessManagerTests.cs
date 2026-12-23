using System.Diagnostics;
using ManagedWebEngine.Ipc;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>The process per page: two pages in two renderers, a killed or hung renderer, and the reload after it.</summary>
public sealed class RendererProcessManagerTests : IDisposable
{
    private static readonly PageId First = new(1);
    private static readonly PageId Second = new(2);
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-pm-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Page(string name, string color)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, $"<html><body style=\"margin:0;height:400px;background:{color}\"></body></html>");
        return new Uri(path).AbsoluteUri;
    }

    private static RendererProcessManager StartManager(RendererProcessOptions? options = null) =>
        new(HeadlessEngine.RendererPath, ["--no-caret-blink", "--test-hooks"],
            options ?? new RendererProcessOptions { HeartbeatInterval = TimeSpan.FromMilliseconds(200), HeartbeatTimeout = TimeSpan.FromSeconds(2) });

    [Fact]
    public async Task Pages_run_in_their_own_processes_and_a_killed_one_crashes_alone_until_its_reload()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        // The manager's own heartbeat (every second, 10 s timeout): a page busy loading under load is not taken for hung.
        await using var manager = StartManager(new RendererProcessOptions { HeartbeatInterval = TimeSpan.FromSeconds(1) });
        await using var reader = new Reader(manager, timeout.Token);
        var green = Page("green.html", "#00ff00");
        var blue = Page("blue.html", "#0000ff");
        await manager.SendAsync(new CreatePage(First, 200, 100, 1), timeout.Token);
        await manager.SendAsync(new CreatePage(Second, 200, 100, 1), timeout.Token);
        await manager.SendAsync(new Navigate(First, new NavigationId(1), green), timeout.Token);
        await manager.SendAsync(new Navigate(Second, new NavigationId(1), blue), timeout.Token);
        await reader.UntilAsync(_ => reader.Color(First) == "00FF00FF" && reader.Color(Second) == "FF0000FF");

        var firstProcess = manager.GetProcessId(First);
        var secondProcess = manager.GetProcessId(Second);
        Assert.NotNull(firstProcess);
        Assert.NotNull(secondProcess);
        Assert.NotEqual(firstProcess, secondProcess);

        // The inspector is open on the first page; it must work again after the reload.
        await manager.SendAsync(new SetInspectorEnabled(First, true), timeout.Token);
        using (var renderer = Process.GetProcessById(firstProcess.Value))
        {
            renderer.Kill();
        }

        var crash = (PageCrashed)await reader.UntilAsync(m => m is PageCrashed);
        Assert.Equal(First, crash.Page);
        Assert.Equal(PageCrashReason.Exited, crash.Reason);
        Assert.Contains("renderer", crash.Message, StringComparison.Ordinal);
        Assert.Null(manager.GetProcessId(First));

        // The other page keeps rendering: a resize gives it a new frame, still blue.
        await manager.SendAsync(new Resize(Second, 300, 150, 1), timeout.Token);
        await reader.UntilAsync(m => m is FrameReady { Width: 300 } frame && frame.Page == Second && reader.Color(Second) == "FF0000FF");
        Assert.Equal(secondProcess, manager.GetProcessId(Second));

        // A request to the crashed page gets an answer, not silence.
        await manager.SendAsync(new GetPageText(First, 5), timeout.Token);
        Assert.Equal(First, ((EngineFault)await reader.UntilAsync(m => m is EngineFault)).Page);

        // Reload starts a new process for the page and navigates to its last URL.
        reader.Clear(First);
        await manager.SendAsync(new Reload(First, new NavigationId(2)), timeout.Token);
        var committed = (NavigationCommitted)await reader.UntilAsync(m => m is NavigationCommitted c && c.Page == First);
        Assert.Equal(new NavigationId(2), committed.Navigation);
        Assert.Equal(green, committed.Url);
        await reader.UntilAsync(_ => reader.Color(First) == "00FF00FF");
        Assert.NotNull(manager.GetProcessId(First));
        Assert.NotEqual(firstProcess, manager.GetProcessId(First));
        Assert.DoesNotContain(reader.Seen, m => m is PageCrashed { Page.Value: 2 });

        // The inspector hears that the old document is gone, and the new renderer answers it.
        Assert.Contains(reader.Seen, m => m is DomDocumentReplaced { Page.Value: 1 });
        await manager.SendAsync(new GetDomChildren(First, 9, 0), timeout.Token);
        var children = (DomChildren)await reader.UntilAsync(m => m is DomChildren { RequestId: 9 });
        Assert.NotEmpty(children.Children);

        // Closing a page ends its process.
        var reloaded = manager.GetProcessId(First)!.Value;
        await manager.SendAsync(new ClosePage(First), timeout.Token);
        using var closed = Process.GetProcessById(reloaded);
        await closed.WaitForExitAsync(timeout.Token);
        Assert.Null(manager.GetProcessId(First));
    }

    [Fact]
    public async Task A_hung_renderer_is_detected_by_its_heartbeat_and_ended()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var manager = StartManager();
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(First, 200, 100, 1), timeout.Token);
        await reader.UntilAsync(m => m is PageCreated);
        var process = manager.GetProcessId(First)!.Value;

        await manager.HangForTestAsync(First);
        // The page still gets input (the pointer moving over it): far more than the connection buffers, so writes to the hung
        // renderer block. The heartbeat must notice it all the same.
        var text = new string('x', 4096);
        for (var i = 0; i < 2000; i++)
        {
            await manager.SendAsync(new TextInput(First, text), timeout.Token);
        }

        var crash = (PageCrashed)await reader.UntilAsync(m => m is PageCrashed);
        Assert.Equal(First, crash.Page);
        Assert.Equal(PageCrashReason.Unresponsive, crash.Reason);
        Assert.Contains("did not respond", crash.Message, StringComparison.Ordinal);
        try
        {
            using var hung = Process.GetProcessById(process);
            await hung.WaitForExitAsync(timeout.Token);
        }
        catch (ArgumentException)
        {
            // Already gone.
        }

        // Neither closing the page nor disposing waits for the writes that were blocked.
        await manager.SendAsync(new ClosePage(First), timeout.Token);
        await manager.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20), timeout.Token);
    }

    [Fact]
    public async Task The_memory_limit_applies_to_the_renderer_process()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The limit is read back from /proc on Linux.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var manager = StartManager(new RendererProcessOptions { MemoryLimitBytes = 2L * 1024 * 1024 * 1024 });
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(First, 200, 100, 1), timeout.Token);
        await reader.UntilAsync(m => m is PageCreated);

        var limits = await File.ReadAllLinesAsync($"/proc/{manager.GetProcessId(First)}/limits", timeout.Token);
        Assert.Contains(limits, l => l.StartsWith("Max data size", StringComparison.Ordinal) && l.Contains("2147483648", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_renderer_ended_by_its_memory_limit_crashes_its_page_as_out_of_memory()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsWindows(), "Only Linux and Windows limit the renderer's memory.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var manager = StartManager(new RendererProcessOptions { MemoryLimitBytes = 1024L * 1024 * 1024 });
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(First, 200, 100, 1), timeout.Token);
        await reader.UntilAsync(m => m is PageCreated);

        await manager.ExhaustMemoryForTestAsync(First);

        var crash = (PageCrashed)await reader.UntilAsync(m => m is PageCrashed);
        Assert.Equal(First, crash.Page);
        Assert.Equal(PageCrashReason.OutOfMemory, crash.Reason);
        Assert.Contains("out of memory", crash.Message, StringComparison.Ordinal);
        Assert.Null(manager.GetProcessId(First));
    }

    [Fact]
    public async Task A_page_over_the_recommended_memory_limit_crashes_alone_and_the_other_tab_runs_on()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsWindows(), "Only Linux and Windows limit the renderer's memory.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        await using var manager = StartManager(new RendererProcessOptions { MemoryLimitBytes = RendererProcessOptions.RecommendedMemoryLimitBytes });
        await using var reader = new Reader(manager, timeout.Token);
        var blue = Page("blue.html", "#0000ff");
        await manager.SendAsync(new CreatePage(First, 200, 100, 1), timeout.Token);
        await manager.SendAsync(new CreatePage(Second, 200, 100, 1), timeout.Token);
        await manager.SendAsync(new Navigate(Second, new NavigationId(1), blue), timeout.Token);
        await reader.UntilAsync(_ => reader.Color(Second) == "FF0000FF");
        var secondProcess = manager.GetProcessId(Second);

        await manager.ExhaustMemoryForTestAsync(First);

        var crash = (PageCrashed)await reader.UntilAsync(m => m is PageCrashed);
        Assert.Equal(First, crash.Page);
        Assert.Equal(PageCrashReason.OutOfMemory, crash.Reason);
        Assert.Null(manager.GetProcessId(First));

        // The other tab keeps rendering in its own process: a resize gives it a new frame, still blue.
        await manager.SendAsync(new Resize(Second, 300, 150, 1), timeout.Token);
        await reader.UntilAsync(m => m is FrameReady { Width: 300 } frame && frame.Page == Second && reader.Color(Second) == "FF0000FF");
        Assert.Equal(secondProcess, manager.GetProcessId(Second));
        Assert.DoesNotContain(reader.Seen, m => m is PageCrashed { Page.Value: 2 });
    }

    /// <summary>The manager's one reader: keeps every message, acknowledges frames and remembers each page's middle pixel.</summary>
    private sealed class Reader : IAsyncDisposable
    {
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private readonly RendererProcessManager _manager;
        private readonly CancellationToken _cancellationToken;
        private readonly Dictionary<PageId, string> _colors = [];

        public Reader(RendererProcessManager manager, CancellationToken cancellationToken)
        {
            _manager = manager;
            _cancellationToken = cancellationToken;
            _messages = manager.ReadMessagesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        }

        public List<EngineMessage> Seen { get; } = [];

        public string? Color(PageId page) => _colors.GetValueOrDefault(page);

        public void Clear(PageId page) => _colors.Remove(page);

        /// <summary>Reads until a message matches (checked after the message is handled) and returns it.</summary>
        public async Task<EngineMessage> UntilAsync(Func<EngineMessage, bool> done)
        {
            while (await MoveNextAsync())
            {
                var message = _messages.Current;
                Seen.Add(message);
                if (message is FrameReady frame)
                {
                    var pixels = _manager.Frames.GetPixels(frame.Buffer);
                    var middle = (frame.Height / 2 * frame.Buffer.Stride) + (frame.Width / 2 * 4);
                    _colors[frame.Page] = Convert.ToHexString(pixels.Slice(middle, 4));
                    await _manager.SendAsync(new FrameAck(frame.Page, frame.FrameId), _cancellationToken);
                }

                if (done(message))
                {
                    return message;
                }
            }

            throw new InvalidOperationException("The manager's messages ended.");
        }

        public ValueTask DisposeAsync() => _messages.DisposeAsync();

        // A timeout names what arrived, so a failure says where it stopped.
        private async Task<bool> MoveNextAsync()
        {
            try
            {
                return await _messages.MoveNextAsync();
            }
            catch (OperationCanceledException exception)
            {
                throw new TimeoutException($"Timed out after: {string.Join(", ", Seen.TakeLast(15))}; colours {string.Join(", ", _colors)}", exception);
            }
        }
    }
}
