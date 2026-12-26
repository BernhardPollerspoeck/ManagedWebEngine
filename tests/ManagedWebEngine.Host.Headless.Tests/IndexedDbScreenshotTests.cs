using ManagedWebEngine.Host;
using ManagedWebEngine.Ipc;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// IndexedDB in the headless host (#1196, tests/reference-pages/web-apis/indexeddb.html): the page counts a visit on load
/// (with #run), and after a reload the record of the first load is still there, so the box shows two visits. The frame after
/// the reload is the screenshot <c>web-apis/indexeddb-after-reload.png</c>. With renderer processes (#1565) the network process
/// keeps the databases in the host's folder, so after a restart of the process manager the page counts on:
/// <c>web-apis/indexeddb-after-restart.png</c>.
/// </summary>
public sealed class IndexedDbScreenshotTests
{
    [Fact]
    public async Task Records_survive_a_reload_and_the_page_shows_two_visits()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "web-apis", "indexeddb.html")).AbsoluteUri + "#run";
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 640, 300, 1), cancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), url), cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var messages = connection.ReadMessagesAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);

        var counted = new List<string>();
        var reloaded = false;
        while (await messages.MoveNextAsync())
        {
            switch (messages.Current)
            {
                case ConsoleMessage { Text: var text } when text.StartsWith("indexeddb visits ", StringComparison.Ordinal):
                    counted.Add(text);
                    if (!reloaded)
                    {
                        reloaded = true;
                        await connection.SendAsync(new Reload(page, new NavigationId(2)), cancellationToken);
                    }

                    break;

                case FrameReady frame:
                    var pixels = connection.Frames.GetPixels(frame.Buffer);
                    // The status box (20..280 × 20..100) is green once the visit is counted; the frame after the reload's count is the one.
                    var offset = 30 * frame.Buffer.Stride + 30 * 4;
                    var green = pixels[offset + 2] == 0 && pixels[offset + 1] == 128 && pixels[offset] == 0;
                    if (counted.Count == 2 && green)
                    {
                        var png = PngEncoder.Encode(pixels, frame.Width, frame.Height, frame.Buffer.Stride);
                        await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
                        var folder = Path.Combine(ScreenshotFolder(), "web-apis");
                        Directory.CreateDirectory(folder);
                        await File.WriteAllBytesAsync(Path.Combine(folder, "indexeddb-after-reload.png"), png, cancellationToken);
                        Assert.Equal(["indexeddb visits 1", "indexeddb visits 2"], counted);
                        return;
                    }

                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
                    break;
            }
        }

        Assert.Fail("The engine closed the connection.");
    }

    [Fact]
    public async Task With_renderer_processes_records_survive_a_restart_and_the_page_counts_on()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "web-apis", "indexeddb.html")).AbsoluteUri + "#run";
        var folder = Directory.CreateTempSubdirectory("mwe-indexeddb-").FullName;
        try
        {
            var options = new RendererProcessOptions { HeartbeatInterval = TimeSpan.FromSeconds(1), IndexedDbFolder = Path.Combine(folder, "indexeddb") };
            var page = new PageId(1);
            for (var run = 1; run <= 2; run++)
            {
                // A new manager, so a new network process: the second run reads the first one's record from the folder.
                await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"], options);
                await manager.SendAsync(new CreatePage(page, 640, 300, 1), timeout.Token);
                await manager.SendAsync(new Navigate(page, new NavigationId(1), url), timeout.Token);
                string? counted = null;
                byte[]? png = null;
                await foreach (var message in manager.ReadMessagesAsync(timeout.Token))
                {
                    if (message is ConsoleMessage { Text: var text } && text.StartsWith("indexeddb visits ", StringComparison.Ordinal))
                    {
                        counted = text;
                    }

                    if (message is FrameReady frame)
                    {
                        var pixels = manager.Frames.GetPixels(frame.Buffer).ToArray();
                        await manager.SendAsync(new FrameAck(page, frame.FrameId), timeout.Token);
                        // The status box is green once the visit is counted (as in the test above).
                        var offset = 30 * frame.Buffer.Stride + 30 * 4;
                        if (counted is not null && pixels[offset + 2] == 0 && pixels[offset + 1] == 128 && pixels[offset] == 0)
                        {
                            png = PngEncoder.Encode(pixels, frame.Width, frame.Height, frame.Buffer.Stride);
                            break;
                        }
                    }
                }

                Assert.Equal($"indexeddb visits {run}", counted);
                if (run == 2)
                {
                    var screenshots = Path.Combine(ScreenshotFolder(), "web-apis");
                    Directory.CreateDirectory(screenshots);
                    await File.WriteAllBytesAsync(Path.Combine(screenshots, "indexeddb-after-restart.png"), png!, timeout.Token);
                }
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");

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
}
