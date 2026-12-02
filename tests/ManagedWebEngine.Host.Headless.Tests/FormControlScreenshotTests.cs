using ManagedWebEngine.Host;
using static ManagedWebEngine.Host.Headless.Tests.TextFieldScreenshotTests;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Operating the controls of the reference page <c>forms-input/controls.html</c> through the headless engine with input messages
/// (#1180): a click checks the terms checkbox, a click on "Pro" moves the radio dot, a click on the select opens its drop-down
/// list over the list box below it, and ArrowDown highlights the next option; then Escape closes the list and "Send (POST)"
/// with the required email field empty shows the validation bubble below that field instead of submitting. Writes
/// <c>screenshots/forms-input/open-dropdown.png</c> and <c>screenshots/forms-input/invalid.png</c>.
/// </summary>
public sealed class FormControlScreenshotTests
{
    // The form's padding box starts at 21 px; the controls sit at fixed positions inside it.
    private const float TermsX = 21 + 16 + 8, TermsY = 21 + 48 + 8;
    private const float ProX = 21 + 120 + 8, ProY = 21 + 80 + 8;
    private const float SelectX = 21 + 16 + 100, SelectY = 21 + 120 + 12;
    private const float EmailBottom = 21 + 140 + 22;
    private const float SendX = 21 + 240 + 60, SendY = 21 + 228 + 11;

    [Fact]
    public async Task Clicks_check_the_controls_open_the_drop_down_over_the_page_and_validation_blocks_the_submission()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "forms-input", "controls.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), url), cancellation);
        await using var messages = connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);
        await NextFrameAfterAsync(connection, messages, page, m => m is LoadStateChanged { State: LoadState.Complete });

        foreach (var (x, y) in new[] { (TermsX, TermsY), (ProX, ProY), (SelectX, SelectY) })
        {
            await connection.SendAsync(Pointer(page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left), cancellation);
            await connection.SendAsync(Pointer(page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None), cancellation);
        }

        await connection.SendAsync(new KeyInput(page, KeyAction.Down, "ArrowDown", "ArrowDown", Modifiers.None, false, 0), cancellation);
        var open = await FrameAfterSyncAsync(connection, messages, page);
        await SaveAsync("open-dropdown.png", open, cancellation);

        var image = PngReader.Read(open);
        // The highlighted option (Switzerland) of the open list below the select, and the list over the list box at 281 px.
        Assert.Contains(Enumerable.Range((int)SelectY + 14, 120), y => image.Pixel(60, y) is (30, 144, 255, _));
        Assert.Contains(Enumerable.Range(281, 20), y => image.Pixel(60, y) is (255, 255, 255, _));
        // The check mark of the terms checkbox and the dot of "Pro" are dark.
        Assert.True(image.Pixel((int)TermsX, (int)TermsY + 2).R < 128);
        Assert.True(image.Pixel((int)ProX, (int)ProY).R < 128);

        await connection.SendAsync(new KeyInput(page, KeyAction.Down, "Escape", "Escape", Modifiers.None, false, 0), cancellation);
        await connection.SendAsync(Pointer(page, PointerAction.Down, SendX, SendY, MouseButton.Left, MouseButtons.Left), cancellation);
        await connection.SendAsync(Pointer(page, PointerAction.Up, SendX, SendY, MouseButton.Left, MouseButtons.None), cancellation);
        var invalid = await FrameAfterSyncAsync(connection, messages, page);
        await SaveAsync("invalid.png", invalid, cancellation);

        // The bubble (light yellow) right below the email field, over the age label; the drop-down list is closed again.
        var bubble = PngReader.Read(invalid);
        Assert.Contains(Enumerable.Range((int)EmailBottom + 2, 24), y => bubble.Pixel(21 + 240 + 20, y) is (255, 255, 225, _));
        Assert.DoesNotContain(Enumerable.Range((int)SelectY + 14, 120), y => bubble.Pixel(60, y) is (30, 144, 255, _));
    }
}
