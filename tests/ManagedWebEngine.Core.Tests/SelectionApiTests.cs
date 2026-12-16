using ManagedWebEngine.Host;
using ManagedWebEngine.Layout.Paint;
using Session = ManagedWebEngine.Core.Tests.TextSelectionTests.Session;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The Selection and Range API for scripts (#1383) end to end with the real parser, layout, paint and Jint: a script's
/// selection is painted and copied, the user's selection is what getSelection() reports, selectionchange is coalesced,
/// selectstart cancels a user selection, and a range over wrapped text has one client rect per line.
/// </summary>
public sealed class SelectionApiTests
{
    private const string Style = "<style>body{margin:0;font:20px/30px sans-serif;color:#000;background:#fff}p{margin:0}</style>";

    private static readonly PageId Page = TextSelectionTests.Page;

    [Fact]
    public async Task A_script_selection_is_painted_and_copied()
    {
        await using var session = await Session.OpenAsync(Style + "<p id=a>Hello world</p><p>Second paragraph</p>", scripts: true);

        Assert.Equal("\"Hello\"", await EvaluateAsync(session, """
            const text = document.getElementById('a').firstChild;
            getSelection().setBaseAndExtent(text, 5, text, 0);
            getSelection().toString()
            """));

        Assert.Equal("Hello", await session.CopyAsync());
        var pixels = await session.FramePixelsAsync();
        var highlight = PaintPhase.Highlight;
        Assert.Equal((highlight.R, highlight.G, highlight.B), TextSelectionTests.Probe(pixels, 3, 4));
        Assert.Equal((255, 255, 255), TextSelectionTests.Probe(pixels, 390, 4));

        // A range added after removeAllRanges is the selection too, element boundary points mapped to its text.
        await EvaluateAsync(session, """
            getSelection().removeAllRanges();
            const range = document.createRange();
            range.selectNodeContents(document.body.children[1]);
            getSelection().addRange(range);
            """);
        Assert.Equal("Second paragraph", await session.CopyAsync());
    }

    [Fact]
    public async Task A_mouse_selection_is_reported_by_get_selection()
    {
        await using var session = await Session.OpenAsync(Style + "<p>Hello world</p><p>Second paragraph</p>", scripts: true);

        await session.SendAsync(new PointerInput(Page, PointerAction.Down, 390, 15, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1000));
        await session.SendAsync(new PointerInput(Page, PointerAction.Move, 1, 15, MouseButton.None, MouseButtons.Left, Modifiers.None, 1100));
        await session.SendAsync(new PointerInput(Page, PointerAction.Up, 1, 15, MouseButton.Left, MouseButtons.None, Modifiers.None, 1200));

        Assert.Equal("\"Hello world|11|Hello world|0|Hello world|Range|backward\"", await EvaluateAsync(session, """
            const s = getSelection();
            [s.anchorNode.data, s.anchorOffset, s.focusNode.data, s.focusOffset, s.toString(), s.type, s.direction].join('|')
            """));
    }

    [Fact]
    public async Task Selectionchange_fires_once_per_burst_and_a_canceled_selectstart_prevents_the_user_selection()
    {
        await using var session = await Session.OpenAsync(Style + "<p id=a>Hello world</p><script>"
            + "window.changes = 0; document.addEventListener('selectionchange', () => window.changes++);"
            + "document.addEventListener('selectstart', e => { window.starts = (window.starts || 0) + 1; e.preventDefault(); });"
            + "</script>", scripts: true);

        await EvaluateAsync(session, """
            const text = document.getElementById('a').firstChild;
            getSelection().collapse(text, 1);
            getSelection().extend(text, 3);
            getSelection().getRangeAt(0).setEnd(text, 4);
            """);
        await session.SyncAsync();
        Assert.Equal("1", await EvaluateAsync(session, "window.changes"));

        await session.SendAsync(new PointerInput(Page, PointerAction.Down, 1, 15, MouseButton.Left, MouseButtons.Left, Modifiers.None, 5000));
        await session.SendAsync(new PointerInput(Page, PointerAction.Move, 390, 15, MouseButton.None, MouseButtons.Left, Modifiers.None, 5100));
        await session.SendAsync(new PointerInput(Page, PointerAction.Up, 390, 15, MouseButton.Left, MouseButtons.None, Modifiers.None, 5200));

        Assert.Null(await session.CopyAsync());
        Assert.Equal("\"1 0\"", await EvaluateAsync(session, "window.starts + ' ' + getSelection().rangeCount"));
    }

    [Fact]
    public async Task A_range_over_wrapped_text_has_one_client_rect_per_line()
    {
        await using var session = await Session.OpenAsync(Style + "<p id=a style=\"width:120px\">alpha beta gamma delta</p>", scripts: true);

        Assert.Equal("\"3 3 true\"", await EvaluateAsync(session, """
            const p = document.getElementById('a');
            const range = document.createRange();
            range.selectNodeContents(p.firstChild);
            const rects = range.getClientRects();
            const box = range.getBoundingClientRect();
            [rects.length, Math.round(p.getBoundingClientRect().height / 30), box.height > 60].join(' ')
            """));
    }

    private static async Task<string?> EvaluateAsync(Session session, string script)
    {
        var id = Random.Shared.NextInt64(1000, long.MaxValue);
        await session.SendAsync(new EvaluateScript(Page, id, script, true, false, null));
        var result = await session.ReadUntilAsync<ScriptEvaluated>(m => m.RequestId == id);
        Assert.Null(result.Exception);
        return result.Result?.Json;
    }
}
