using ManagedWebEngine.Css;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>
/// line-clamp and -webkit-line-clamp (ticket #1291) with the fixed-advance font: 8px per character, 16px lines. The text
/// "aaaa bbbb cccc dddd eeee ffff gggg" in 80px breaks into four lines of at most nine characters.
/// </summary>
public sealed class LineClampLayoutTests
{
    private const string FourLines = "aaaa bbbb cccc dddd eeee ffff gggg";

    private static readonly ComputedStyle WebkitBox = BlockStyle with
    {
        Display = new(DisplayOutside.Block, DisplayInside.FlowRoot, false, WebkitBox: true),
        WebkitBoxOrient = BoxOrient.Vertical,
        OverflowX = Overflow.Hidden,
        OverflowY = Overflow.Hidden,
        Width = Px(80),
    };

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void The_legacy_clamp_ends_the_box_after_the_nth_line(int lines)
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", WebkitBox with { WebkitLineClamp = lines });
        page.AddText(div, FourLines);

        var tree = page.Layout();

        Assert.Equal(16 * lines, tree.BoxOf(div).Height);
        var ellipsis = Assert.Single(tree.Texts(), t => FragmentQueries.TextOf(t) == "…");
        var line = tree.Lines(div)[lines - 1];
        Assert.Equal(line.Y, ellipsis.Y);
        Assert.True(ellipsis.X + ellipsis.Width <= line.X + 80);
    }

    [Fact]
    public void The_ellipsis_follows_the_last_glyph_and_takes_the_place_of_glyphs_that_do_not_fit()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", WebkitBox with { WebkitLineClamp = 1 });
        page.AddText(div, "aaaaaaaaaa bbbb");

        var texts = page.Layout().Texts();

        Assert.Equal(["aaaaaaaaa", "…"], texts.Take(2).Select(FragmentQueries.TextOf));
        Assert.Equal(72, texts[1].X);
    }

    [Fact]
    public void The_standard_line_clamp_clamps_a_block_container()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", BlockStyle with { Width = Px(80), LineClamp = 2 });
        page.AddText(div, FourLines);

        var tree = page.Layout();

        Assert.Equal(32, tree.BoxOf(div).Height);
        Assert.Single(tree.Texts(), t => FragmentQueries.TextOf(t) == "…");
    }

    [Fact]
    public void The_legacy_clamp_needs_a_vertical_webkit_box()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", WebkitBox with { WebkitBoxOrient = BoxOrient.Horizontal, WebkitLineClamp = 2 });
        page.AddText(div, FourLines);

        var tree = page.Layout();

        Assert.Equal(64, tree.BoxOf(div).Height);
        Assert.DoesNotContain(tree.Texts(), t => FragmentQueries.TextOf(t) == "…");
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("aaaa bbbb cccc dddd eeee")]
    public void Text_with_no_more_lines_than_the_clamp_is_unchanged(string text)
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", WebkitBox with { WebkitLineClamp = 3 });
        page.AddText(div, text);

        var tree = page.Layout();

        Assert.Equal(16 * tree.Lines(div).Count, tree.BoxOf(div).Height);
        Assert.DoesNotContain(tree.Texts(), t => FragmentQueries.TextOf(t) == "…");
    }

    [Fact]
    public void Lines_count_on_through_nested_blocks()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", WebkitBox with { WebkitLineClamp = 3 });
        var first = page.Add(div, "p", BlockStyle with { MarginBottom = Px(4) });
        page.AddText(first, "title");
        var second = page.Add(div, "p", BlockStyle);
        page.AddText(second, FourLines);

        var tree = page.Layout();

        // One line in the first paragraph, its 4px margin, two lines in the second.
        Assert.Equal(16 + 4 + 32, tree.BoxOf(div).Height);
        var ellipsis = Assert.Single(tree.Texts(), t => FragmentQueries.TextOf(t) == "…");
        Assert.Equal(tree.Lines(second)[1].Y, ellipsis.Y);
    }

    [Fact]
    public void The_ellipsis_of_right_to_left_text_is_at_the_left_end_of_the_line()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", WebkitBox with { Direction = Direction.Rtl, WebkitLineClamp = 1 });
        page.AddText(div, "אבגד הוזח טיכל");

        var tree = page.Layout();

        Assert.Equal(16, tree.BoxOf(div).Height);
        var line = tree.Lines(div)[0];
        var ellipsis = Assert.Single(tree.Texts(), t => FragmentQueries.TextOf(t) == "…");
        var text = tree.Texts().First(t => t.Y == line.Y && FragmentQueries.TextOf(t) != "…");
        Assert.Equal(text.X - 8, ellipsis.X);
        Assert.Equal(line.Y, ellipsis.Y);
    }

    [Fact]
    public void A_right_to_left_line_that_fills_the_box_gives_its_leftmost_glyph_to_the_ellipsis()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", WebkitBox with { Direction = Direction.Rtl, WebkitLineClamp = 1 });
        page.AddText(div, "אבגדהוזחטי כל");

        var texts = page.Layout().Texts();

        var ellipsis = Assert.Single(texts, t => FragmentQueries.TextOf(t) == "…");
        Assert.Equal(0, ellipsis.X);
        var first = texts.First(t => FragmentQueries.TextOf(t) != "…");
        Assert.Equal(8, first.X);
        Assert.Equal(9, FragmentQueries.TextOf(first).Length);
    }
}
