using ManagedWebEngine.Host;
using ManagedWebEngine.Layout.Paint;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Find in page (#1297) end to end through the engine's messages, with the real parser, style engine, layout and paint
/// (embedded fonts): matches across inline elements, hidden text, the case option, wrapping around, the highlights and the
/// active match scrolled into view inside a scroll container, iframes in document order and the selection on stop.
/// </summary>
public sealed class FindInPageTests
{
    private const string Style = "<style>body{margin:0;font:20px/30px sans-serif;color:#000;background:#fff}p{margin:0}</style>";

    private static readonly (byte, byte, byte) Yellow = (PaintPhase.FindHighlight.R, PaintPhase.FindHighlight.G, PaintPhase.FindHighlight.B);
    private static readonly (byte, byte, byte) Orange =
        (PaintPhase.ActiveFindHighlight.R, PaintPhase.ActiveFindHighlight.G, PaintPhase.ActiveFindHighlight.B);

    [Fact]
    public async Task A_match_spans_inline_elements_and_all_matches_are_painted_the_active_one_in_orange()
    {
        await using var session = await OpenAsync("<p>foo<b>bar</b> and foobar</p>");

        Assert.Equal((2, 1), await FindAsync(session, "FooBar"));

        var pixels = await session.FramePixelsAsync();
        Assert.Contains(Orange, Pixels(pixels, 0, 30));
        Assert.Contains(Yellow, Pixels(pixels, 0, 30));
        // Below the line nothing is highlighted.
        Assert.DoesNotContain(Orange, Pixels(pixels, 31, 200));
    }

    [Fact]
    public async Task Text_that_is_not_rendered_not_visible_or_inert_is_not_found()
    {
        await using var session = await OpenAsync("<p>alpha</p><p style=\"display:none\">alpha</p>"
            + "<p style=\"visibility:hidden\">alpha</p><p inert>alpha</p><p>al  pha <span>al</span>pha</p>");

        // The first paragraph and the last one's "al" + "pha" across its span.
        Assert.Equal((2, 1), await FindAsync(session, "alpha"));
        // White space is matched as rendered: two spaces in the page and in the search text are one.
        Assert.Equal((1, 1), await FindAsync(session, "al   pha"));
    }

    [Fact]
    public async Task The_search_ignores_case_unless_match_case_is_on()
    {
        await using var session = await OpenAsync("<p>hello Hello HELLO</p>");

        Assert.Equal((3, 1), await FindAsync(session, "hello"));
        Assert.Equal((1, 1), await FindAsync(session, "Hello", matchCase: true));
        Assert.Equal((0, 0), await FindAsync(session, "hELLO", matchCase: true));
    }

    [Fact]
    public async Task Find_next_wraps_around_at_both_ends_and_the_same_search_again_stays_on_its_match()
    {
        await using var session = await OpenAsync("<p>one</p><p>one</p><p>one</p>");

        Assert.Equal((3, 1), await FindAsync(session, "one"));
        Assert.Equal((3, 2), await FindAsync(session, "one", findNext: true));
        Assert.Equal((3, 3), await FindAsync(session, "one", findNext: true));
        Assert.Equal((3, 1), await FindAsync(session, "one", findNext: true));
        Assert.Equal((3, 3), await FindAsync(session, "one", forward: false, findNext: true));
        Assert.Equal((3, 3), await FindAsync(session, "one"));

        // An empty text ends the search.
        Assert.Equal((0, 0), await FindAsync(session, ""));
    }

    [Fact]
    public async Task The_active_match_is_scrolled_into_view_inside_a_scroll_container()
    {
        var lines = string.Concat(Enumerable.Range(1, 12).Select(i => $"<p>line {i}</p>"));
        await using var session = await OpenAsync($"<div style=\"height:90px;overflow:auto\">{lines}<p>target</p></div>");
        var before = await session.FramePixelsAsync();

        Assert.Equal((1, 1), await FindAsync(session, "target"));

        var after = await session.FramePixelsAsync();
        Assert.DoesNotContain(Orange, Pixels(before, 0, 200));
        // The container scrolled: the match shows inside its 90 px, centred.
        Assert.Contains(Orange, Pixels(after, 0, 90));
    }

    [Fact]
    public async Task Matches_in_a_same_process_iframe_count_in_document_order()
    {
        await using var session = await OpenAsync(
            "<p>one</p><iframe style=\"display:block;border:0;width:300px;height:60px\" srcdoc=\"<body style='margin:0'><p style='margin:0;font:20px sans-serif'>one</p>\"></iframe><p>one</p>");
        await session.FramePixelsAsync();

        Assert.Equal((3, 1), await FindAsync(session, "one"));
        var first = await session.FramePixelsAsync();
        Assert.Contains(Orange, Pixels(first, 0, 30));

        // The second match is the iframe's, between the two paragraphs around it.
        Assert.Equal((3, 2), await FindAsync(session, "one", findNext: true));
        var second = await session.FramePixelsAsync();
        Assert.DoesNotContain(Orange, Pixels(second, 0, 30));
        Assert.Contains(Orange, Pixels(second, 30, 90));
        Assert.Contains(Yellow, Pixels(second, 90, 120));
    }

    [Fact]
    public async Task Stop_find_with_keep_selection_selects_the_active_match_and_clears_the_highlights()
    {
        await using var session = await OpenAsync("<p>Hello world, hello moon</p>");

        Assert.Equal((2, 1), await FindAsync(session, "hello"));
        Assert.Equal((2, 2), await FindAsync(session, "hello", findNext: true));
        await session.SendAsync(new StopFind(TextSelectionTests.Page, KeepSelection: true));

        Assert.Equal("hello", await session.CopyAsync());
        var pixels = await session.FramePixelsAsync();
        Assert.DoesNotContain(Orange, Pixels(pixels, 0, 200));
        Assert.DoesNotContain(Yellow, Pixels(pixels, 0, 200));
    }

    [Fact]
    public async Task A_new_document_ends_the_search_and_its_highlights()
    {
        await using var session = await OpenAsync("<p>one one</p>");
        Assert.Equal((2, 1), await FindAsync(session, "one"));

        await session.SendAsync(new Navigate(TextSelectionTests.Page, new NavigationId(2), "data:text/html," + Uri.EscapeDataString(Style + "<p>one</p>")));
        var ended = await session.ReadUntilAsync<FindResult>();

        Assert.Equal((0, 0), (ended.Matches, ended.ActiveMatchOrdinal));
        var pixels = await session.FramePixelsAsync();
        Assert.DoesNotContain(Yellow, Pixels(pixels, 0, 200));
    }

    private static async Task<Session> OpenAsync(string body)
    {
        var session = await Session.OpenAsync(Style + body);
        // A frame first: the search reads the laid-out text.
        await session.FramePixelsAsync();
        return session;
    }

    private static async Task<(int Matches, int Active)> FindAsync(Session session, string text, bool forward = true,
        bool matchCase = false, bool findNext = false)
    {
        await session.SendAsync(new Find(TextSelectionTests.Page, text, forward, matchCase, findNext));
        var result = (await session.SyncAsync()).OfType<FindResult>().Last();
        Assert.True(result.Final);
        return (result.Matches, result.ActiveMatchOrdinal);
    }

    private static IEnumerable<(byte, byte, byte)> Pixels(byte[] pixels, int fromY, int toY) =>
        from y in Enumerable.Range(fromY, Math.Min(toY, 200) - fromY)
        from x in Enumerable.Range(0, 400)
        select Probe(pixels, x, y);
}
