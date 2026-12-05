using ManagedWebEngine.Css;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>
/// Vertical writing modes (ticket #1294) in a horizontal page: lines run top to bottom, stack right to left (vertical-rl) or
/// left to right (vertical-lr), the box's height is fit-content in the viewport's height, and the physical sides stay physical.
/// The fixed-advance font: 8px per character, lines 16px.
/// </summary>
public sealed class WritingModeLayoutTests
{
    private static readonly ComputedStyle VerticalRl = BlockStyle with { WritingMode = WritingMode.VerticalRl };
    private static readonly ComputedStyle VerticalLr = BlockStyle with { WritingMode = WritingMode.VerticalLr };

    [Fact]
    public void Vertical_rl_lines_run_top_to_bottom_and_stack_from_the_right()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", VerticalRl with { Height = Px(64) });
        page.AddText(div, "aaaa bbbb cccc");

        var tree = page.Layout();

        var box = tree.BoxOf(div);
        Assert.Equal(new Size(48, 64), box.Fragment.Size);
        var texts = tree.Texts();
        Assert.Equal(["aaaa", "bbbb", "cccc"], texts.Select(FragmentQueries.TextOf));
        Assert.Equal([32f, 16f, 0f], texts.Select(t => t.X));
        Assert.All(texts, t => Assert.Equal(0, t.Y));
        Assert.All(texts, t => Assert.Equal(new Size(16, 32), t.Fragment.Size));
        Assert.All(texts, t => Assert.True(((TextFragment)t.Fragment).IsInVerticalLine));
    }

    [Fact]
    public void Vertical_lr_lines_stack_from_the_left()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", VerticalLr with { Height = Px(64) });
        page.AddText(div, "aaaa bbbb cccc");

        var tree = page.Layout();

        Assert.Equal([0f, 16f, 32f], tree.Texts().Select(t => t.X));
    }

    [Fact]
    public void Text_align_center_centres_a_line_along_the_inline_axis()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", VerticalRl with { Height = Px(64), TextAlign = TextAlign.Center });
        page.AddText(div, "ab");

        var text = Assert.Single(page.Layout().Texts());

        Assert.Equal(24, text.Y);
    }

    [Fact]
    public void An_orthogonal_box_is_as_high_as_its_text_and_at_most_as_high_as_the_viewport()
    {
        var page = new LayoutHarness();
        var label = page.Add(page.Body, "div", VerticalRl);
        page.AddText(label, "abc");
        var column = page.Add(page.Body, "div", VerticalRl);
        page.AddText(column, string.Join(' ', Enumerable.Repeat("abcd", 30)));

        var tree = page.Layout(800, 600);

        // fit-content: the label's height is its text, the long column's the viewport's height (CSS Writing Modes 4, §7.3).
        Assert.Equal(new Size(16, 24), tree.BoxOf(label).Fragment.Size);
        var columnBox = tree.BoxOf(column);
        Assert.Equal(600, columnBox.Height);
        Assert.Equal(24, columnBox.Y);
        Assert.True(columnBox.Width > 16);
    }

    [Fact]
    public void An_orthogonal_box_takes_the_definite_height_of_its_container_even_above_the_viewport()
    {
        var page = new LayoutHarness();
        var tall = page.Add(page.Body, "div", BlockStyle with { Height = Px(1000) });
        var column = page.Add(tall, "div", VerticalRl);
        page.AddText(column, string.Join(' ', Enumerable.Repeat("abcd", 60)));

        var tree = page.Layout(800, 600);

        // 60 words of 32px and their spaces need about 1900px: the column wraps at its container's 1000px, not the viewport's 600.
        Assert.Equal(1000, tree.BoxOf(column).Height);
        Assert.Equal(48, tree.BoxOf(column).Width);
    }

    [Fact]
    public void The_lines_of_an_inline_block_in_a_vertical_lr_line_stack_from_the_left()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", VerticalLr with { Height = Px(200) });
        var inlineBlock = page.Add(div, "span", InlineBlockStyle with { WritingMode = WritingMode.VerticalLr, Height = Px(32) });
        page.AddText(inlineBlock, "aaaa bbbb");

        var texts = page.Layout().Texts();

        Assert.Equal(["aaaa", "bbbb"], texts.Select(FragmentQueries.TextOf));
        Assert.True(texts[0].X < texts[1].X, $"aaaa at {texts[0].X}, bbbb at {texts[1].X}");
    }

    [Fact]
    public void Margins_borders_and_padding_stay_on_their_physical_sides()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", VerticalRl with
        {
            Height = Px(40),
            MarginTop = Px(10),
            MarginLeft = Px(20),
            BorderRightWidth = 6,
            BorderRightStyle = BorderStyle.Solid,
            PaddingTop = new LengthPercentage(4, false),
        });
        page.AddText(div, "ab");

        var tree = page.Layout();

        var box = tree.BoxOf(div);
        var fragment = (BoxFragment)box.Fragment;
        Assert.Equal((20f, 10f), (box.X, box.Y));
        Assert.Equal(new Edges(0, 6, 0, 0), fragment.Border);
        Assert.Equal(new Edges(4, 0, 0, 0), fragment.Padding);
        Assert.Equal(new Size(22, 44), fragment.Size);
        var text = Assert.Single(tree.Texts());
        Assert.Equal((20f, 14f), (text.X, text.Y));
    }

    [Fact]
    public void A_vertical_run_is_painted_turned_and_its_cjk_characters_upright()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", VerticalRl with { Height = Px(200) });
        page.AddText(div, "ab日本");

        var tree = page.Layout();
        var list = new PaintPhase().BuildDisplayList(tree, new Rect(0, 0, 800, 600));

        // The upright characters are shaped as a run of their own (with the font's vertical forms).
        Assert.Equal(["ab", "日本"], tree.Texts().Select(FragmentQueries.TextOf));
        var items = list.Items.ToList();
        Assert.Equal(new Matrix2D(0, 1, -1, 0, 16, 0), items.OfType<PushTransform>().First().Matrix);
        var runs = items.OfType<DrawGlyphs>().ToList();
        Assert.Equal(2, runs.Count);
        Assert.Equal("ab", new string(runs[0].GlyphIds.Select(g => (char)g).ToArray()));
        Assert.True(items.IndexOf(runs[0]) < items.IndexOf(items.OfType<PopTransform>().First()));
        Assert.Equal("日本", new string(runs[1].GlyphIds.Select(g => (char)g).ToArray()));
        Assert.True(items.IndexOf(runs[1]) > items.IndexOf(items.OfType<PopTransform>().Last()));
    }

    [Theory]
    [InlineData('日', TextOrientation.Mixed, true)]
    [InlineData('あ', TextOrientation.Mixed, true)]
    [InlineData('한', TextOrientation.Mixed, true)]
    [InlineData('A', TextOrientation.Mixed, false)]
    [InlineData('1', TextOrientation.Mixed, false)]
    [InlineData('「', TextOrientation.Mixed, false)]
    [InlineData('A', TextOrientation.Upright, true)]
    [InlineData('日', TextOrientation.Sideways, false)]
    public void Text_orientation_decides_which_characters_stand_upright(char character, TextOrientation orientation, bool upright)
    {
        var style = VerticalRl with { TextOrientation = orientation };

        Assert.Equal(upright, VerticalOrientation.IsUpright(style, character.ToString(), 0));
    }

    [Fact]
    public void Sideways_writing_modes_turn_every_character()
    {
        var style = BlockStyle with { WritingMode = WritingMode.SidewaysRl };

        Assert.False(VerticalOrientation.IsUpright(style, "日", 0));
    }
}
