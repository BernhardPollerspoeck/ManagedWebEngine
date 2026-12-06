using ManagedWebEngine.Css;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>Pagination for print (#1301): page tops of fragments laid out at the page width.</summary>
public sealed class PaginationTests
{
    private static ComputedStyle Height(float px) => BlockStyle with { Height = Px(px) };

    private static IReadOnlyList<float> Paginate(LayoutHarness page, float pageHeight, float width = 800) =>
        new LayoutEngine(page.Services()).Paginate(page.Layout(width, pageHeight), _ => pageHeight);

    [Fact]
    public void A_long_article_takes_as_many_pages_as_its_lines_need()
    {
        var page = new LayoutHarness();
        var article = page.Add(page.Body, "p", BlockStyle);
        page.AddText(article, string.Join(' ', Enumerable.Repeat("word", 100)));

        // 100 words of 4 glyphs at 8px in 80px: two words per line, 50 lines of 16px = 800px; a page holds 6 whole lines.
        var tops = Paginate(page, 100, 80);

        Assert.Equal(9, tops.Count);
        Assert.All(tops, top => Assert.Equal(0, top % 16));
        Assert.Equal(96, tops[1]);
    }

    [Fact]
    public void Lines_are_not_split_across_pages()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "aaaa bbbb cccc dddd");

        var tops = Paginate(page, 40, 40);

        Assert.Equal([0f, 32f], tops);
    }

    [Fact]
    public void Break_before_page_starts_a_new_page()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(50));
        page.Add(page.Body, "div", Height(50) with { BreakBefore = BreakBetween.Page });
        page.Add(page.Body, "div", Height(50) with { BreakAfter = BreakBetween.Page });
        page.Add(page.Body, "div", Height(50));

        Assert.Equal([0f, 50f, 150f], Paginate(page, 500));
    }

    [Fact]
    public void Column_breaks_do_not_break_pages()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(50));
        page.Add(page.Body, "div", Height(50) with { BreakBefore = BreakBetween.Column });

        Assert.Equal([0f], Paginate(page, 500));
    }

    [Fact]
    public void Break_inside_avoid_moves_the_whole_box_to_the_next_page()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(60));
        var figure = page.Add(page.Body, "div", BlockStyle with { BreakInside = BreakInside.Avoid });
        page.Add(figure, "div", Height(30));
        page.Add(figure, "div", Height(30));

        Assert.Equal([0f, 60f], Paginate(page, 100));
    }

    [Fact]
    public void Break_after_avoid_keeps_a_heading_with_what_follows()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(40));
        page.Add(page.Body, "div", Height(20) with { BreakAfter = BreakBetween.AvoidPage });
        page.Add(page.Body, "div", Height(60));

        Assert.Equal([0f, 40f], Paginate(page, 100));
    }

    [Fact]
    public void A_box_taller_than_a_page_is_cut_at_the_page_end()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(250));

        Assert.Equal([0f, 100f, 200f], Paginate(page, 100));
    }

    [Fact]
    public void Pages_may_have_their_own_heights()
    {
        var page = new LayoutHarness();
        for (var i = 0; i < 6; i++)
        {
            page.Add(page.Body, "div", Height(50));
        }

        var engine = new LayoutEngine(page.Services());
        var tops = engine.Paginate(page.Layout(800, 100), index => index == 0 ? 50 : 100);

        Assert.Equal([0f, 50f, 150f, 250f], tops);
    }

    [Fact]
    public void A_box_taller_than_a_shorter_first_page_leaves_every_page_within_its_own_height()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(120));
        page.Add(page.Body, "div", Height(60));
        page.Add(page.Body, "div", Height(60));
        static float PageHeight(int index) => index == 0 ? 50 : 100;

        var tops = new LayoutEngine(page.Services()).Paginate(page.Layout(800, 100), PageHeight);

        Assert.Equal([0f, 50f, 120f, 180f], tops);
        for (var i = 0; i + 1 < tops.Count; i++)
        {
            Assert.True(tops[i + 1] - tops[i] <= PageHeight(i), $"page {i + 1} is {tops[i + 1] - tops[i]}px high");
        }
    }
}
