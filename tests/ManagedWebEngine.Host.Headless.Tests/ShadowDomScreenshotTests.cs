using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Shadow DOM through the whole headless engine (tests/reference-pages/web-components/shadow-dom.html): a click on the
/// button inside the first card's shadow root reaches the document's listener retargeted to the card (its host), with the
/// button first in composedPath(); the listener turns the status box green. Writes the screenshot
/// <c>screenshots/web-components/shadow-dom-after-click.png</c>.
/// </summary>
public sealed class ShadowDomScreenshotTests
{
    private const int Width = 800;
    private const int Height = 400;
    private static readonly PageId Page = new(1);

    // The first card's button (inside its shadow tree) and the status box below the cards (light DOM).
    private const float ButtonX = 100;
    private const float ButtonY = 145;
    private const int StatusX = 60;
    private const int StatusY = 240;

    [Fact]
    public async Task A_click_inside_a_shadow_root_reaches_the_document_retargeted_to_the_host()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "web-components", "shadow-dom.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        await connection.SendAsync(new CreatePage(Page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), url), cancellation);
        await using var messages = connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);

        var complete = false;
        byte[]? before = null;
        while (before is null && await messages.MoveNextAsync())
        {
            switch (messages.Current)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case LoadStateChanged { State: LoadState.Complete }:
                    complete = true;
                    break;
                case FrameReady frame:
                    var pixels = connection.Frames.GetPixels(frame.Buffer).ToArray();
                    await connection.SendAsync(new FrameAck(Page, frame.FrameId), cancellation);
                    before = complete ? PngEncoder.Encode(pixels, frame.Width, frame.Height, frame.Buffer.Stride) : null;
                    break;
            }
        }

        Assert.NotNull(before);
        var loaded = PngReader.Read(before);
        // The first card's title bar (shadow style, not the document's red h2), and the red status box.
        loaded.AssertColor(40, 30, 0x30, 0x60, 0xc0);
        loaded.AssertColor(StatusX, StatusY, 0xcc, 0, 0);
        await connection.SendAsync(new PointerInput(Page, PointerAction.Down, ButtonX, ButtonY, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1000), cancellation);
        await connection.SendAsync(new PointerInput(Page, PointerAction.Up, ButtonX, ButtonY, MouseButton.Left, MouseButtons.None, Modifiers.None, 1050), cancellation);
        await connection.SendAsync(new CreatePage(new PageId(2), 1, 1, 1), cancellation);
        var handled = false;
        byte[]? after = null;
        while (after is null && await messages.MoveNextAsync())
        {
            switch (messages.Current)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case PageCreated { Page.Value: 2 }:
                    handled = true;
                    await connection.SendAsync(new Resize(Page, Width, Height, 1), cancellation);
                    break;
                case FrameReady frame when frame.Page == Page:
                    var pixels = connection.Frames.GetPixels(frame.Buffer).ToArray();
                    await connection.SendAsync(new FrameAck(Page, frame.FrameId), cancellation);
                    after = handled ? PngEncoder.Encode(pixels, frame.Width, frame.Height, frame.Buffer.Stride) : null;
                    break;
            }
        }

        Assert.NotNull(after);
        var folder = Path.Combine(ScreenshotFolder(), "web-components");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "shadow-dom-after-click.png"), after, cancellation);

        // CSS "green": the listener saw the host as the target and the button first in the composed path.
        PngReader.Read(after).AssertColor(StatusX, StatusY, 0, 128, 0);

        // The page text (read-page tool, MCP): the title slotted into the card's shadow <h2> counts as a heading.
        await connection.SendAsync(new GetPageText(Page, 1), cancellation);
        PageText? text = null;
        while (text is null && await messages.MoveNextAsync())
        {
            if (messages.Current is PageText { RequestId: 1 } answer)
            {
                text = answer;
            }
            else if (messages.Current is FrameReady frame)
            {
                await connection.SendAsync(new FrameAck(Page, frame.FrameId), cancellation);
            }
        }

        Assert.NotNull(text);
        Assert.Contains("## Named slot", text.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sheet_linked_from_several_shadow_roots_styles_every_one_of_them()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("mwe-shadow-link-");
        try
        {
            // Three instances of one component, each linking the same sheet: they ask for it in one pass, while it loads.
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "card.css"), ".box { width: 50px; height: 50px; background: rgb(0, 128, 0) }", cancellation);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "page.html"), """
                <!DOCTYPE html><style>body { margin: 0 } x-card { display: block; height: 60px }</style>
                <x-card></x-card><x-card></x-card><x-card></x-card>
                <script>
                for (const host of document.querySelectorAll('x-card')) {
                  host.attachShadow({ mode: 'open' }).innerHTML = '<link rel="stylesheet" href="card.css"><div class="box"></div>';
                }
                </script>
                """, cancellation);
            await using var connection = HeadlessEngine.Start();
            await connection.SendAsync(new CreatePage(Page, Width, Height, 1), cancellation);
            await connection.SendAsync(new Navigate(Page, new NavigationId(1), new Uri(Path.Combine(folder.FullName, "page.html")).AbsoluteUri), cancellation);
            await using var messages = connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);

            // Frames until every box is green (the sheet arrives after the first frames); each further frame is asked for.
            var complete = false;
            var styled = 0;
            for (var frames = 0; styled < 3 && frames < 200 && await messages.MoveNextAsync();)
            {
                switch (messages.Current)
                {
                    case EngineFault fault:
                        Assert.Fail(fault.Message);
                        break;
                    case LoadStateChanged { State: LoadState.Complete }:
                        complete = true;
                        break;
                    case FrameReady frame:
                        var pixels = connection.Frames.GetPixels(frame.Buffer).ToArray();
                        await connection.SendAsync(new FrameAck(Page, frame.FrameId), cancellation);
                        if (complete)
                        {
                            frames++;
                            styled = Enumerable.Range(0, 3).Count(i => IsGreen(pixels, frame.Buffer.Stride, 25, 25 + i * 60));
                            if (styled < 3)
                            {
                                await connection.SendAsync(new Resize(Page, Width, Height + frames % 2, 1), cancellation);
                            }
                        }

                        break;
                }
            }

            Assert.Equal(3, styled);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // BGRA8 at (x, y): CSS rgb(0, 128, 0).
    private static bool IsGreen(byte[] pixels, int stride, int x, int y)
    {
        var i = y * stride + x * 4;
        return pixels[i] < 10 && Math.Abs(pixels[i + 1] - 128) < 10 && pixels[i + 2] < 10;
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
