using ManagedWebEngine.Host;
using ManagedWebEngine.Layout.Paint;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Editing text fields through the engine's messages (#1179), with the real parser, style engine, layout and paint: typed
/// and pasted text reach the focused field, keys edit it instead of scrolling, and the field paints its selection.
/// </summary>
public sealed class TextFieldEditingTests
{
    private static readonly PageId Id = TextSelectionTests.Page;

    private const string Style = "<style>body{margin:0;font:16px sans-serif;background:#fff}input,textarea{display:block;width:200px}</style>";

    [Fact]
    public async Task Text_input_reaches_the_clicked_field_and_select_all_copies_its_value()
    {
        await using var session = await Session.OpenAsync(Style + "<input>");

        await session.ClickAsync(10, 8, 1000);
        await session.SendAsync(new TextInput(Id, "hello"));
        await session.SendAsync(new TextInput(Id, " world"));

        Assert.Equal("hello world", await CopyAllAsync(session));
    }

    // Noto Sans Mono at 16 px advances 9.6 px per character; the text starts after the 1 px border and 2 px padding.
    private const string MonoField = "<input style=\"font:16px monospace\" value=\"abcdefghij\">";

    private static float Boundary(int index) => 3 + index * 9.6f;

    [Fact]
    public async Task The_first_click_into_a_filled_field_puts_the_caret_at_the_clicked_character()
    {
        await using var session = await Session.OpenAsync(Style + MonoField);

        await session.ClickAsync(Boundary(4), 8, 1000);
        await session.SendAsync(new TextInput(Id, "X"));

        Assert.Equal("abcdXefghij", await CopyAllAsync(session));
    }

    [Fact]
    public async Task A_later_click_moves_the_caret_and_shift_click_extends_the_selection()
    {
        await using var session = await Session.OpenAsync(Style + MonoField);

        await session.ClickAsync(Boundary(1), 8, 1000);
        await session.ClickAsync(Boundary(4), 8, 3000);
        await session.SendAsync(new PointerInput(Id, PointerAction.Down, Boundary(7), 8, MouseButton.Left, MouseButtons.Left, Modifiers.Shift, 5000));
        await session.SendAsync(new PointerInput(Id, PointerAction.Up, Boundary(7), 8, MouseButton.Left, MouseButtons.None, Modifiers.Shift, 5050));
        await session.SendAsync(Key("c", Modifiers.Control));

        Assert.Equal("efg", (await session.SyncAsync()).OfType<CopyToClipboard>().Single().Text);
    }

    [Fact]
    public async Task Text_input_without_a_focused_field_is_ignored()
    {
        await using var session = await Session.OpenAsync(Style + "<input value=start>");

        await session.SendAsync(new TextInput(Id, "lost"));
        await session.ClickAsync(10, 8, 1000);

        Assert.Equal("start", await CopyAllAsync(session));
    }

    [Fact]
    public async Task Autofocus_focuses_the_field_and_paste_inserts_without_line_breaks()
    {
        await using var session = await Session.OpenAsync(Style + "<input><input autofocus value=a>");

        await session.SendAsync(new PasteText(Id, "b\r\nc"));

        Assert.Equal("abc", await CopyAllAsync(session));
    }

    [Fact]
    public async Task Keys_edit_the_field_backspace_word_and_cut()
    {
        await using var session = await Session.OpenAsync(Style + "<input autofocus value=\"one two\">");

        await session.SendAsync(Key("Backspace", Modifiers.Control));
        await session.SendAsync(new TextInput(Id, "three"));
        await session.SendAsync(Key("Home"));
        await session.SendAsync(Key("ArrowRight", Modifiers.Control | Modifiers.Shift));
        await session.SendAsync(Key("x", Modifiers.Control));
        var cut = (await session.SyncAsync()).OfType<CopyToClipboard>().Single().Text;

        Assert.Equal("one ", cut);
        Assert.Equal("three", await CopyAllAsync(session));
    }

    [Fact]
    public async Task Enter_inserts_a_line_break_in_a_textarea()
    {
        await using var session = await Session.OpenAsync(Style + "<textarea autofocus>a</textarea>");

        await session.SendAsync(Key("Enter"));
        await session.SendAsync(new TextInput(Id, "b"));

        Assert.Equal("a\nb", await CopyAllAsync(session));
    }

    [Fact]
    public async Task Arrows_scroll_the_viewport_only_without_a_focused_field()
    {
        // Red starts about 122 px down; one arrow step (40 px) brings it above y 100.
        await using var session = await Session.OpenAsync(Style
            + "<input><div style=\"height:100px\"></div><div style=\"height:3000px;background:rgb(255,0,0)\"></div>");
        Assert.Equal((255, 255, 255), Probe(await session.FramePixelsAsync(), 300, 100));

        await session.ClickAsync(10, 8, 1000);
        await session.SendAsync(Key("ArrowDown"));
        await session.SendAsync(Key("PageDown"));
        Assert.Equal((255, 255, 255), Probe(await session.FramePixelsAsync(), 300, 100));

        // A click outside the field takes its focus; then the arrow scrolls.
        await session.ClickAsync(300, 50, 3000);
        await session.SendAsync(Key("ArrowDown"));
        Assert.Equal((255, 0, 0), Probe(await session.FramePixelsAsync(), 300, 100));
    }

    [Fact]
    public async Task The_selection_in_a_focused_field_is_painted_on_the_highlight_background()
    {
        await using var session = await Session.OpenAsync(Style + "<input autofocus value=\"MMMMMMMM\">");
        var before = await session.FramePixelsAsync();
        var highlight = (PaintPhase.Highlight.R, PaintPhase.Highlight.G, PaintPhase.Highlight.B);
        Assert.DoesNotContain(Enumerable.Range(0, 200).Select(x => Probe(before, x, 10)), pixel => pixel == highlight);

        await session.SendAsync(Key("a", Modifiers.Control));
        var after = await session.FramePixelsAsync();

        Assert.Contains(Enumerable.Range(0, 200).Select(x => Probe(after, x, 10)), pixel => pixel == highlight);
    }

    private static KeyInput Key(string key, Modifiers modifiers = Modifiers.None) =>
        new(Id, KeyAction.Down, key, key, modifiers, false, 0);

    // Ctrl+A and Ctrl+C in the focused field: its whole value, or null when nothing was copied.
    private static async Task<string?> CopyAllAsync(Session session)
    {
        await session.SendAsync(Key("a", Modifiers.Control));
        await session.SendAsync(Key("c", Modifiers.Control));
        return (await session.SyncAsync()).OfType<CopyToClipboard>().LastOrDefault()?.Text;
    }
}
