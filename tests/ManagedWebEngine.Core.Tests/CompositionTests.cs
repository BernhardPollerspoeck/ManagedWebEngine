using ManagedWebEngine.Host;
using SkiaSharp;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// IME composition in text fields (#1384) through the engine's messages, with the real parser, style engine, layout, paint
/// and Jint: the composition text stands in the field's value, the composition, beforeinput and input events follow Chrome,
/// commit and cancel end it, and the field paints it underlined with the caret inside it.
/// </summary>
public sealed class CompositionTests
{
    private static readonly PageId Id = TextSelectionTests.Page;

    private const string Style = "<style>body{margin:0;font:16px sans-serif;background:#fff}input{display:block;width:300px}</style>";

    // Every composition, input and key event of the field as one console line: type, data, inputType, isComposing, value.
    private const string Logger = Style + "<input autofocus value=ab><script>const f=document.querySelector('input');"
        + "for(const t of ['compositionstart','compositionupdate','compositionend','beforeinput','input','keydown'])"
        + "f.addEventListener(t,e=>console.log([e.type,e.data??e.key,e.inputType??e.keyCode,e.isComposing,e.cancelable,"
        + "e.constructor.name,f.value].join('|')));</script>";

    [Fact]
    public async Task Updates_show_the_composition_in_the_value_and_commit_ends_it_with_the_final_input()
    {
        await using var session = await Session.OpenAsync(Logger, scripts: true);
        await session.SyncAsync();

        await session.SendAsync(new CompositionUpdate(Id, "k", 1, 1));
        await session.SendAsync(new KeyInput(Id, KeyAction.Down, "a", "KeyA", Modifiers.None, false, 0));
        await session.SendAsync(new CompositionUpdate(Id, "ka", 2, 2));
        await session.SendAsync(new CompositionUpdate(Id, "kan", 3, 3));
        await session.SendAsync(new CompositionCommit(Id, "KAN"));
        var log = Lines(await session.SyncAsync());

        Assert.Equal(
        [
            "compositionstart||||true|CompositionEvent|ab",
            "beforeinput|k|insertCompositionText|true|false|InputEvent|ab",
            "compositionupdate|k|||false|CompositionEvent|ab",
            "input|k|insertCompositionText|true|false|InputEvent|abk",
            "keydown|Process|229|true|true|KeyboardEvent|abk",
            "beforeinput|ka|insertCompositionText|true|false|InputEvent|abk",
            "compositionupdate|ka|||false|CompositionEvent|abk",
            "input|ka|insertCompositionText|true|false|InputEvent|abka",
            "beforeinput|kan|insertCompositionText|true|false|InputEvent|abka",
            "compositionupdate|kan|||false|CompositionEvent|abka",
            "input|kan|insertCompositionText|true|false|InputEvent|abkan",
            "beforeinput|KAN|insertCompositionText|true|false|InputEvent|abkan",
            "compositionupdate|KAN|||false|CompositionEvent|abkan",
            "input|KAN|insertCompositionText|true|false|InputEvent|abKAN",
            "compositionend|KAN|||false|CompositionEvent|abKAN",
        ], log);

        // After the commit the keys edit the field again, and the caret is after the committed text.
        await session.SendAsync(new KeyInput(Id, KeyAction.Down, "Backspace", "Backspace", Modifiers.None, false, 0));
        await session.SendAsync(new TextInput(Id, "!"));
        Assert.Equal("abKA!", await CopyAllAsync(session));
    }

    [Fact]
    public async Task Cancel_restores_the_text_and_selection_from_before_the_composition()
    {
        await using var session = await Session.OpenAsync(Logger, scripts: true);
        await session.SendAsync(new KeyInput(Id, KeyAction.Down, "ArrowLeft", "ArrowLeft", Modifiers.Shift, false, 0));
        await session.SyncAsync();

        await session.SendAsync(new CompositionUpdate(Id, "xyz", 3, 3));
        await session.SendAsync(new CompositionCancel(Id));
        var log = Lines(await session.SyncAsync());

        Assert.Equal("compositionstart|b|||true|CompositionEvent|ab", log[0]);
        Assert.Equal("input|xyz|insertCompositionText|true|false|InputEvent|axyz", log[3]);
        Assert.Equal(
        [
            "beforeinput||insertCompositionText|true|false|InputEvent|axyz",
            "compositionupdate||||false|CompositionEvent|axyz",
            "input||insertCompositionText|true|false|InputEvent|ab",
            "compositionend||||false|CompositionEvent|ab",
        ], log[4..]);
        // The selection is back: typed text replaces the "b" again.
        await session.SendAsync(new TextInput(Id, "c"));
        Assert.Equal("ac", await CopyAllAsync(session));
    }

    [Fact]
    public async Task A_canceled_beforeinput_does_not_stop_the_composition()
    {
        await using var session = await Session.OpenAsync(Style + "<input autofocus><script>"
            + "document.querySelector('input').addEventListener('beforeinput',e=>e.preventDefault());</script>", scripts: true);

        await session.SendAsync(new CompositionUpdate(Id, "ni", 2, 2));
        await session.SendAsync(new CompositionCommit(Id, "NI"));

        Assert.Equal("NI", await CopyAllAsync(session));
    }

    [Fact]
    public async Task The_composition_is_underlined_with_the_caret_inside_and_its_caret_goes_to_the_host()
    {
        await using var session = await Session.OpenAsync(Style + "<input autofocus value=\"Hello \" style=\"font:20px monospace\">");
        var before = await session.FramePixelsAsync();

        await session.SendAsync(new CompositionUpdate(Id, "henkan", 3, 3));
        // The caret after "hen" (Noto Sans Mono at 20 px: 12 px per character, after the 1 px border and 2 px padding).
        var caret = await session.ReadUntilAsync<TextInputCaret>(c => c.X > 3 + 7 * 12);
        var after = await session.FramePixelsAsync();
        SaveScreenshot(after, "text-field.png");

        // The underline: dark pixels below the baseline under the composition, none there before.
        var underlineRow = Enumerable.Range(18, 6).First(y => Dark(after, 120, y));
        Assert.False(Dark(before, 120, underlineRow));
        Assert.True(caret.Editable);
        Assert.InRange(caret.X, 3 + 9 * 12 - 2, 3 + 9 * 12 + 2);
        Assert.True(caret.Height > 15);
    }

    private static bool Dark(byte[] pixels, int x, int y) => Probe(pixels, x, y) is var (r, g, b) && r + g + b < 200;

    private static string[] Lines(List<EngineMessage> messages) =>
        [.. messages.OfType<ConsoleMessage>().Select(m => m.Text)];

    private static async Task<string?> CopyAllAsync(Session session)
    {
        await session.SendAsync(new KeyInput(Id, KeyAction.Down, "a", "a", Modifiers.Control, false, 0));
        await session.SendAsync(new KeyInput(Id, KeyAction.Down, "c", "c", Modifiers.Control, false, 0));
        return (await session.SyncAsync()).OfType<CopyToClipboard>().LastOrDefault()?.Text;
    }

    /// <summary>Writes the frame as PNG to <c>screenshots/composition/</c> (MANAGEDWEBENGINE_SCREENSHOTS, else the output folder).</summary>
    private static void SaveScreenshot(byte[] pixels, string name)
    {
        var root = Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
        var target = Path.Combine(root, "composition");
        Directory.CreateDirectory(target);
        var info = new SKImageInfo(TextSelectionTests.Width, TextSelectionTests.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var image = SKImage.FromPixelCopy(info, pixels, TextSelectionTests.Width * 4);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(target, name), png.ToArray());
    }
}
