using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The existing re-render path after DOM changes from script (tests/reference-pages/script-dom/re-render.html): a classic
/// script, a microtask and a timer each change the DOM through the bindings, and the frames show it, checked by probe
/// pixels. No render trigger of its own: the engine thread renders after every task. The same for innerHTML, outerHTML,
/// insertAdjacentHTML, element.style and dataset (tests/reference-pages/script-dom/markup-and-style.html).
/// </summary>
public sealed class ScriptDomFrameTests
{
    private static readonly (int R, int G, int B) Red = (255, 0, 0);
    private static readonly (int R, int G, int B) Green = (0, 128, 0);

    [Fact]
    public async Task Dom_changes_from_a_script_a_microtask_and_a_timer_show_in_the_next_frames()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "script-dom", "re-render.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 400, 300, 1), cancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), url), cancellationToken);
        await using var messages = connection.ReadMessagesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);

        // Probes near the top left corner of each box (away from its text): the boxes are 100 px wide at x = 20, 140, 260, y = 20.
        var probes = new[] { (25, 25), (145, 25), (265, 25) };
        var complete = false;
        (int R, int G, int B)[]? first = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (await messages.MoveNextAsync())
        {
            if (messages.Current is LoadStateChanged { State: LoadState.Complete })
            {
                complete = true;
                continue;
            }

            if (messages.Current is not FrameReady frame)
            {
                continue;
            }

            var colors = probes.Select(p => PixelAt(connection, frame, p.Item1, p.Item2)).ToArray();
            await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
            if (!complete)
            {
                continue;
            }

            first ??= colors;
            if (colors[2] == Green)
            {
                // The script's and the microtask's changes are in the first frame after the scripts ran; the timer's in a
                // frame of its own task (the first one, or a later one if it fired after that frame was drawn).
                Assert.Equal([Green, Green], first.Take(2));
                Assert.Equal([Green, Green, Green], colors);
                return;
            }

            Assert.Equal(Red, colors[2]);
            Assert.False(timeout.IsCancellationRequested, "The timer's change never reached a frame.");
        }

        Assert.Fail("The engine closed the connection.");
    }

    [Fact]
    public async Task Markup_style_and_dataset_changes_from_a_script_show_in_the_frame()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "script-dom", "markup-and-style.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 640, 300, 1), cancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), url), cancellationToken);
        await using var messages = connection.ReadMessagesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);

        // Probes in the five boxes (x = 20, 140, 260, 380, 500; y = 20, 100 px each) away from their text, and one in the
        // page below them: not red, as the script inserted with innerHTML did not run.
        var probes = new[] { (90, 90), (210, 90), (330, 90), (450, 90), (570, 90), (300, 250) };
        var complete = false;
        while (await messages.MoveNextAsync())
        {
            if (messages.Current is LoadStateChanged { State: LoadState.Complete })
            {
                complete = true;
                continue;
            }

            if (messages.Current is not FrameReady frame)
            {
                continue;
            }

            var colors = probes.Select(p => PixelAt(connection, frame, p.Item1, p.Item2)).ToArray();
            await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
            if (complete)
            {
                Assert.Equal([Green, Green, Green, Green, Green], colors.Take(5));
                Assert.NotEqual(Red, colors[5]);
                return;
            }
        }

        Assert.Fail("The engine closed the connection.");
    }

    // The frame is BGRA8 premultiplied; the tested pixels are opaque.
    private static (int R, int G, int B) PixelAt(IEngineConnection connection, FrameReady frame, int x, int y)
    {
        var pixels = connection.Frames.GetPixels(frame.Buffer);
        var offset = y * frame.Buffer.Stride + x * 4;
        return (pixels[offset + 2], pixels[offset + 1], pixels[offset]);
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
}
