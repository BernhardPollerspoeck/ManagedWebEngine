using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The reference page <c>selection/selection-colors.html</c> with all its text selected (Ctrl+A) through the headless engine:
/// the default highlight, and the colours of <c>::selection</c> rules, also inherited by text inside inline elements.
/// Writes the screenshot <c>screenshots/selection/selection-colors-selected.png</c>. The reference page
/// <c>bidi/mixed.html</c> with a selection from inside a Hebrew word to inside the Hebrew paragraph (press, Shift+click):
/// the highlight covers the glyphs of the selected characters of the right-to-left runs. Writes
/// <c>screenshots/bidi/mixed-selected.png</c>. A selection a script sets on <c>selection/selection-colors.html</c> with
/// <c>getSelection().setBaseAndExtent</c> (#1383), painted like a user selection: <c>screenshots/selection/script-selection.png</c>.
/// </summary>
public sealed class SelectionScreenshotTests
{
    private const int Width = 700;

    [Fact]
    public async Task Selected_text_takes_the_colours_of_the_selection_pseudo_element()
    {
        var png = await SelectAndCaptureAsync(Path.Combine("selection", "selection-colors.html"), 380,
            page => [new KeyInput(page, KeyAction.Down, "a", "KeyA", Modifiers.Control, false, 0)]);
        await SaveAsync(png, "selection", "selection-colors-selected.png");

        // Just inside the left edge of each paragraph's highlight, above the glyphs: default, warm, cool, background only; the
        // user-select: none paragraph keeps its grey background.
        var after = PngReader.Read(png);
        after.AssertColor(26, 116, 0x00, 0x78, 0xD7);
        after.AssertColor(26, 160, 0xFF, 0xD5, 0x4F);
        after.AssertColor(26, 236, 0x1B, 0x5E, 0x20);
        after.AssertColor(26, 284, 0xFF, 0xCD, 0xD2);
        after.AssertColor(500, 337, 0xF4, 0xF4, 0xF4);
    }

    [Fact]
    public async Task A_selection_through_right_to_left_text_highlights_the_selected_glyphs()
    {
        // Press between the letters of the Hebrew word in line 1, Shift+click inside a word of the dir="rtl" paragraph.
        var png = await SelectAndCaptureAsync(Path.Combine("bidi", "mixed.html"), 300, page =>
        [
            new PointerInput(page, PointerAction.Down, PressX, 141, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1000),
            new PointerInput(page, PointerAction.Up, PressX, 141, MouseButton.Left, MouseButtons.None, Modifiers.None, 1050),
            new PointerInput(page, PointerAction.Down, ShiftX, 237, MouseButton.Left, MouseButtons.Left, Modifiers.Shift, 3000),
            new PointerInput(page, PointerAction.Up, ShiftX, 237, MouseButton.Left, MouseButtons.None, Modifiers.Shift, 3050),
        ]);
        await SaveAsync(png, "bidi", "mixed-selected.png");

        // Line 1: "The word" before the press stays grey, the text after the Hebrew word is selected. The dir="rtl" paragraph
        // reads from the right: its start up to the Shift+click is highlighted, the left part of the line is not.
        var after = PngReader.Read(png);
        after.AssertColor(22, 129, 0xF4, 0xF4, 0xF4);
        after.AssertColor(300, 129, 0x00, 0x78, 0xD7);
        after.AssertColor(560, 226, 0x00, 0x78, 0xD7);
        after.AssertColor(150, 226, 0xF4, 0xF4, 0xF4);
    }

    [Fact]
    public async Task A_selection_set_by_script_is_painted_like_a_user_selection()
    {
        // From after "Default " to just after the bold text of the warm paragraph: a text and an element boundary point (#1383).
        var png = await SelectAndCaptureAsync(Path.Combine("selection", "selection-colors.html"), 380, page =>
        [
            new EvaluateScript(page, 1, """
                const p = document.querySelectorAll('p');
                getSelection().setBaseAndExtent(p[1].firstChild, 8, p[2], 2);
                """, true, false, null),
        ]);
        await SaveAsync(png, "selection", "script-selection.png");

        // "Default " stays grey, the rest of its line is selected, the warm paragraph takes its amber, the cool one is not selected.
        var after = PngReader.Read(png);
        after.AssertColor(26, 116, 0xF4, 0xF4, 0xF4);
        after.AssertColor(300, 116, 0x00, 0x78, 0xD7);
        after.AssertColor(26, 160, 0xFF, 0xD5, 0x4F);
        after.AssertColor(26, 236, 0xF4, 0xF4, 0xF4);
    }

    private const float PressX = 130;
    private const float ShiftX = 275;

    /// <summary>Loads the reference page, sends the input once the loaded page is drawn, and returns the next frame that differs.</summary>
    private static async Task<byte[]> SelectAndCaptureAsync(string page, int height, Func<PageId, HostMessage[]> input)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", page)).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        var id = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(id, Width, height, 1), cancellation);
        await connection.SendAsync(new Navigate(id, navigation, url), cancellation);

        var complete = false;
        byte[]? before = null;
        await foreach (var message in connection.ReadMessagesAsync(cancellation))
        {
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == navigation:
                    complete = true;
                    break;
                case FrameReady frame:
                    var pixels = PngEncoder.Encode(connection.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                    await connection.SendAsync(new FrameAck(id, frame.FrameId), cancellation);
                    if (complete && before is null)
                    {
                        before = pixels;
                        foreach (var step in input(id))
                        {
                            await connection.SendAsync(step, cancellation);
                        }
                    }
                    else if (before is not null && !pixels.AsSpan().SequenceEqual(before))
                    {
                        return pixels;
                    }

                    break;
            }
        }

        throw new InvalidOperationException("The engine stopped before the selection was drawn.");
    }

    private static async Task SaveAsync(byte[] png, string feature, string name)
    {
        var folder = Path.Combine(ScreenshotFolder(), feature);
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, name), png, TestContext.Current.CancellationToken);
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

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
}
