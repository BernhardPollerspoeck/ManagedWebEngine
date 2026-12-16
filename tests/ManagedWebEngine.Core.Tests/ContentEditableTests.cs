using ManagedWebEngine.Host;
using SkiaSharp;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// contenteditable (#1385) through the engine's messages, with the real parser, style engine, layout, paint and Jint: the
/// click places the caret, typing, deleting, Enter and Shift+Enter, paste and the IME composition change the host's DOM,
/// every command fires beforeinput (cancelable, with its target range) and input, and the caret is painted.
/// </summary>
public sealed class ContentEditableTests
{
    private static readonly PageId Id = TextSelectionTests.Page;

    // Noto Sans Mono at 20 px: 12 px per character, from x 0.
    private const string Style = "<style>body{margin:0;font:20px monospace;background:#fff}#e{width:400px;outline:none}p{margin:0}</style>";

    // beforeinput as "before|inputType|data|cancelable|target range" and input as "input|inputType|data|innerHTML"; a page
    // flag cancels every beforeinput.
    private const string Logger = "<script>const e=document.getElementById('e');"
        + "e.addEventListener('beforeinput',v=>{const r=v.getTargetRanges()[0];"
        + "console.log(['before',v.inputType,v.data,v.cancelable,r?(r.startContainer.nodeName+':'+r.startOffset+'-'+r.endContainer.nodeName+':'+r.endOffset):''].join('|'));"
        + "if(window.cancel)v.preventDefault();});"
        + "e.addEventListener('input',v=>console.log(['input',v.inputType,v.data,e.innerHTML].join('|')));"
        + "for(const t of ['compositionstart','compositionupdate','compositionend'])e.addEventListener(t,v=>console.log([t,v.data].join('|')));"
        + "</script>";

    [Fact]
    public async Task A_click_places_the_caret_and_typing_deleting_and_line_breaks_edit_the_dom()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable>Hello world</div>" + Logger, scripts: true);

        // Between "Hello" and " world".
        await session.ClickAsync(5 * 12 + 2, 12, 0);
        await session.SendAsync(new TextInput(Id, "!"));
        await session.KeyAsync("Backspace", Modifiers.None);
        await session.KeyAsync("Backspace", Modifiers.Control);
        await session.KeyAsync("Delete", Modifiers.None);
        await session.KeyAsync("End", Modifiers.None);
        await session.KeyAsync("Enter", Modifiers.None);
        await session.SendAsync(new TextInput(Id, "x"));
        await session.KeyAsync("Enter", Modifiers.Shift);
        await session.SendAsync(new TextInput(Id, "y"));
        await session.KeyAsync("Home", Modifiers.None);
        await session.KeyAsync("ArrowUp", Modifiers.None);
        await session.KeyAsync("ArrowDown", Modifiers.None);
        await session.KeyAsync("Backspace", Modifiers.None);
        var log = Inputs(await session.SyncAsync());

        Assert.Equal(
        [
            "input|insertText|!|Hello! world",
            "input|deleteContentBackward||Hello world",
            "input|deleteWordBackward|| world",
            "input|deleteContentForward||world",
            "input|insertParagraph||world<div><br></div>",
            "input|insertText|x|world<div>x</div>",
            "input|insertLineBreak||world<div>x<br><br></div>",
            "input|insertText|y|world<div>x<br>y</div>",
            // Home went to the start of "y"'s line, Up and Down back there: Backspace removes the br before it.
            "input|deleteContentBackward||world<div>xy</div>",
        ], log);
    }

    [Fact]
    public async Task Enter_splits_a_paragraph_and_backspace_at_its_start_joins_it_again()
    {
        await using var session = await Session.OpenAsync(
            Style + "<div id=e contenteditable><p class=a>abcd</p><div>ef</div></div>" + Logger, scripts: true);

        await session.ClickAsync(2 * 12 + 2, 12, 0);
        await session.KeyAsync("Enter", Modifiers.None);
        await session.KeyAsync("Backspace", Modifiers.None);
        // Delete at the end of the paragraph joins the div after it.
        await session.KeyAsync("End", Modifiers.None);
        await session.KeyAsync("Delete", Modifiers.None);
        var log = Inputs(await session.SyncAsync());

        Assert.Equal(
        [
            "input|insertParagraph||<p class=\"a\">ab</p><p class=\"a\">cd</p><div>ef</div>",
            "input|deleteContentBackward||<p class=\"a\">abcd</p><div>ef</div>",
            "input|deleteContentForward||<p class=\"a\">abcdef</p>",
        ], log);
    }

    [Fact]
    public async Task Every_command_fires_a_cancelable_beforeinput_with_its_target_range_and_a_canceled_one_changes_nothing()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable>abc</div>" + Logger, scripts: true);

        await session.ClickAsync(1 * 12 + 2, 12, 0);
        await session.SendAsync(new TextInput(Id, "X"));
        await session.KeyAsync("Backspace", Modifiers.None);
        await session.KeyAsync("ArrowRight", Modifiers.Shift);
        await session.SendAsync(new PasteText(Id, "P"));
        var log = Lines(await session.SyncAsync());
        Assert.Equal(
        [
            "before|insertText|X|true|#text:1-#text:1",
            "input|insertText|X|aXbc",
            "before|deleteContentBackward||true|#text:1-#text:2",
            "input|deleteContentBackward||abc",
            "before|insertFromPaste|P|true|#text:1-#text:2",
            "input|insertFromPaste|P|aPc",
        ], log);

        // A page that cancels beforeinput keeps its DOM: no input follows.
        await session.SendAsync(new EvaluateScript(Id, 1, "window.cancel=true", true, false, null));
        await session.SendAsync(new TextInput(Id, "Z"));
        await session.KeyAsync("Enter", Modifiers.None);
        await session.KeyAsync("Backspace", Modifiers.None);
        var canceled = Lines(await session.SyncAsync());
        Assert.Equal(["before|insertText|Z|true|#text:2-#text:2", "before|insertParagraph||true|#text:2-#text:2",
            "before|deleteContentBackward||true|#text:1-#text:2"], canceled);
        Assert.Equal("aPc", await CopyAllAsync(session));
    }

    [Fact]
    public async Task Ctrl_a_selects_the_hosts_content_and_cut_and_paste_move_plain_text()
    {
        await using var session = await Session.OpenAsync(
            Style + "<p>before</p><div id=e contenteditable><b>bold</b> <i>it</i></div>" + Logger, scripts: true);

        await session.ClickAsync(2 * 12 + 2, 24 + 12, 0);
        Assert.Equal("bold it", await CopyAllAsync(session));

        // Shift+Left from "bo|ld" selects "o"; Ctrl+X cuts it.
        await session.ClickAsync(2 * 12 + 2, 24 + 12, 1000);
        await session.KeyAsync("ArrowLeft", Modifiers.Shift);
        await session.SendAsync(new KeyInput(Id, KeyAction.Down, "x", "KeyX", Modifiers.Control, false, 0));
        var cut = await session.SyncAsync();
        Assert.Equal("o", cut.OfType<CopyToClipboard>().Single().Text);
        Assert.Contains("input|deleteByCut||<b>bld</b> <i>it</i>", Inputs(cut));

        // Pasted lines become paragraphs.
        await session.SendAsync(new PasteText(Id, "one\ntwo"));
        Assert.Contains("input|insertFromPaste|one\ntwo|<b>bone</b><div><b>twold</b> <i>it</i></div>", Inputs(await session.SyncAsync()));
    }

    [Fact]
    public async Task Plaintext_only_inserts_line_feeds_and_never_markup()
    {
        await using var session = await Session.OpenAsync(
            Style + "<div id=e contenteditable=plaintext-only style=\"white-space:pre-wrap\">ab</div>" + Logger, scripts: true);

        await session.ClickAsync(2 * 12 + 2, 12, 0);
        await session.KeyAsync("Enter", Modifiers.None);
        await session.SendAsync(new PasteText(Id, "c\nd"));
        await session.SendAsync(new TextInput(Id, "<b>"));
        var log = Inputs(await session.SyncAsync());

        Assert.Equal(["input|insertLineBreak||ab\n", "input|insertFromPaste|c\nd|ab\nc\nd", "input|insertText|<b>|ab\nc\nd&lt;b&gt;"], log);
    }

    [Fact]
    public async Task An_ime_composition_in_the_host_fires_its_events_and_is_underlined()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable>ab</div>" + Logger, scripts: true);
        await session.ClickAsync(2 * 12 + 2, 12, 0);
        var before = await session.FramePixelsAsync();

        await session.SendAsync(new CompositionUpdate(Id, "k", 1, 1));
        await session.SendAsync(new CompositionUpdate(Id, "ka", 2, 2));
        var during = await session.FramePixelsAsync();
        await session.SendAsync(new CompositionCommit(Id, "KA"));
        await session.SyncAsync();
        // The frames in between read the messages: the whole log is in what the session received.
        var log = Lines(session.Received);

        Assert.Equal(
        [
            "compositionstart|",
            "before|insertCompositionText|k|false|#text:2-#text:2",
            "compositionupdate|k",
            "input|insertCompositionText|k|abk",
            "before|insertCompositionText|ka|false|#text:2-#text:3",
            "compositionupdate|ka",
            "input|insertCompositionText|ka|abka",
            "before|insertCompositionText|KA|false|#text:2-#text:4",
            "compositionupdate|KA",
            "input|insertCompositionText|KA|abKA",
            "compositionend|KA",
        ], log);

        // The underline below the composition ("ka", x 24 to 48), none there before.
        var underline = Enumerable.Range(18, 8).Where(y => Dark(during, 36, y)).ToList();
        Assert.NotEmpty(underline);
        Assert.False(Dark(before, 36, underline[^1]));
    }

    [Fact]
    public async Task IsContentEditable_and_contentEditable_reflect_and_false_islands_and_inert_content_are_not_editable()
    {
        await using var session = await Session.OpenAsync(Style
            + "<div id=e contenteditable>a<span id=s contenteditable=false>no</span><b id=b>b</b></div>"
            + "<div id=x contenteditable=bogus>x</div><div inert><div id=i contenteditable>inert</div></div>"
            + "<script>const r=id=>document.getElementById(id);"
            + "console.log([r('e').isContentEditable,r('e').contentEditable,r('s').isContentEditable,r('b').isContentEditable,"
            + "r('b').contentEditable,r('x').isContentEditable,r('x').contentEditable].join('|'));"
            + "r('x').contentEditable='PLAINTEXT-ONLY';console.log(r('x').getAttribute('contenteditable'),r('x').isContentEditable);"
            + "try{r('x').contentEditable='maybe'}catch(err){console.log(err.name)}"
            + "r('x').contentEditable='inherit';console.log(r('x').hasAttribute('contenteditable'));"
            + "r('i').focus();console.log(document.activeElement===r('i'),r('e').matches(':read-write'),r('s').matches(':read-write'));"
            + "</script>", scripts: true);

        Assert.Equal(
        [
            "true|true|false|true|inherit|false|inherit",
            "plaintext-only true",
            "SyntaxError",
            "false",
            "false true false",
        ], Lines(session.Received));
    }

    [Fact]
    public async Task The_caret_and_selection_are_painted_in_a_host_with_mixed_inline_formatting()
    {
        await using var session = await Session.OpenAsync(Style
            // The formatted words in Noto Sans (its bold face), so they look different from the plain text; the embedded fonts
            // have no italic face, so the italic word is coloured too.
            + "<style>#e b,#e i,#e u{font-family:sans-serif}#e i{color:#06c}</style>"
            + "<div id=e contenteditable style=\"padding:4px;border:1px solid #888\">Plain <b>bold</b> <i>italic</i> <u>under</u></div>"
            + "<div id=f contenteditable style=\"padding:4px;border:1px solid #888;margin-top:8px\">Second <span style=\"color:#c00\">red</span> host</div>");

        // The caret after "Plain " in the first host.
        await session.ClickAsync(5 + 6 * 12 + 2, 5 + 12, 0);
        var caretFrame = await session.FramePixelsAsync();
        var caretX = 5 + 6 * 12;
        Assert.Contains(Enumerable.Range(caretX - 2, 5), x => Dark(caretFrame, x, 5 + 12) && !Dark(caretFrame, x + 4, 5 + 12));
        SaveScreenshot(caretFrame, "caret.png");

        // Shift+End selects to the end of the line: "bold italic under" gets the highlight.
        await session.KeyAsync("End", Modifiers.Shift);
        var selected = await session.FramePixelsAsync();
        Assert.Equal((Highlight.R, Highlight.G, Highlight.B), Probe(selected, caretX + 5 * 12 + 6, 5 + 3));
        SaveScreenshot(selected, "caret-and-selection.png");
    }

    [Fact]
    public async Task Space_and_page_keys_do_not_scroll_the_page_and_a_command_without_a_change_fires_no_input()
    {
        await using var session = await Session.OpenAsync(
            Style + "<div id=e contenteditable>ab</div><div style=\"height:3000px\"></div>" + Logger, scripts: true);
        await session.ClickAsync(2 * 12 + 2, 12, 0);
        await session.SyncAsync();

        // The host sends the key, then the typed space.
        await session.KeyAsync(" ", Modifiers.None);
        await session.SendAsync(new TextInput(Id, " "));
        await session.KeyAsync("PageDown", Modifiers.None);
        // Delete at the end of the host's text changes nothing: beforeinput fires, input does not.
        await session.KeyAsync("End", Modifiers.None);
        await session.KeyAsync("Delete", Modifiers.None);
        var messages = await session.SyncAsync();

        Assert.DoesNotContain(messages, m => m is ScrollPositionChanged { Y: > 0 });
        Assert.Equal(["before|insertText| |true|#text:2-#text:2", "input|insertText| |ab ", "before|deleteContentForward||true|#text:3-#text:3"],
            Lines(messages));
    }

    private static readonly ManagedWebEngine.Primitives.Color Highlight = ManagedWebEngine.Layout.Paint.PaintPhase.Highlight;

    private static bool Dark(byte[] pixels, int x, int y) => Probe(pixels, x, y) is var (r, g, b) && r + g + b < 200;

    private static string[] Lines(List<EngineMessage> messages) =>
        [.. messages.OfType<ConsoleMessage>().Select(m => m.Text)];

    private static string[] Inputs(List<EngineMessage> messages) => [.. Lines(messages).Where(line => line.StartsWith("input|", StringComparison.Ordinal))];

    private static async Task<string?> CopyAllAsync(Session session)
    {
        await session.SendAsync(new KeyInput(Id, KeyAction.Down, "a", "a", Modifiers.Control, false, 0));
        await session.SendAsync(new KeyInput(Id, KeyAction.Down, "c", "c", Modifiers.Control, false, 0));
        return (await session.SyncAsync()).OfType<CopyToClipboard>().LastOrDefault()?.Text;
    }

    /// <summary>Writes the frame as PNG to <c>screenshots/contenteditable/</c> (MANAGEDWEBENGINE_SCREENSHOTS, else the output folder).</summary>
    private static void SaveScreenshot(byte[] pixels, string name)
    {
        var root = Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
        var target = Path.Combine(root, "contenteditable");
        Directory.CreateDirectory(target);
        var info = new SKImageInfo(TextSelectionTests.Width, TextSelectionTests.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var image = SKImage.FromPixelCopy(info, pixels, TextSelectionTests.Width * 4);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(target, name), png.ToArray());
    }
}
