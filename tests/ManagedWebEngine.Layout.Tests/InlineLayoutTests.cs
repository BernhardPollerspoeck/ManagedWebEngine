using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

public sealed class InlineLayoutTests
{
    [Fact]
    public void Text_breaks_at_the_line_breakers_opportunities()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { Width = Px(80) });
        page.AddText(p, "aaaa bbbb cccc");

        var tree = page.Layout();

        var lines = tree.Lines(p);
        Assert.Equal(2, lines.Count);
        Assert.Equal(16, lines[1].Y);
        Assert.Equal(["aaaa bbbb", "cccc"], tree.Texts().Select(FragmentQueries.TextOf));
        Assert.Equal(32, tree.BoxOf(p).Height);
    }

    [Fact]
    public void A_word_longer_than_the_line_overflows_on_its_own_line()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { Width = Px(40) });
        page.AddText(p, "ab abcdefghij cd");

        var tree = page.Layout();

        Assert.Equal(["ab", "abcdefghij", "cd"], tree.Texts().Select(FragmentQueries.TextOf));
    }

    [Fact]
    public void White_space_collapses_and_preserve_keeps_it()
    {
        var page = new LayoutHarness();
        var collapsed = page.Add(page.Body, "p", BlockStyle);
        page.AddText(collapsed, "  a \n\t  b  ");
        var pre = page.Add(page.Body, "pre", BlockStyle with { WhiteSpaceCollapse = WhiteSpaceCollapse.Preserve, TextWrapMode = TextWrapMode.NoWrap });
        page.AddText(pre, " x  y\nz");

        var tree = page.Layout();

        Assert.Equal(["a b", " x  y", "z"], tree.Texts().Select(FragmentQueries.TextOf));
        Assert.Equal(2, tree.Lines(pre).Count);
    }

    [Fact]
    public void White_space_collapses_across_inline_boxes()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "a ");
        page.AddText(page.Add(p, "b", InlineStyle), " b ");
        page.AddText(p, " c");

        var texts = page.Layout().Texts().Select(FragmentQueries.TextOf);

        Assert.Equal(["a ", "b ", "c"], texts);
    }

    [Fact]
    public void Text_transform_changes_the_shaped_text()
    {
        var page = new LayoutHarness();
        var upper = page.Add(page.Body, "p", BlockStyle with { TextTransform = TextTransform.Uppercase });
        page.AddText(upper, "abc");
        var capital = page.Add(page.Body, "p", BlockStyle with { TextTransform = TextTransform.Capitalize });
        page.AddText(capital, "hello world");

        Assert.Equal(["ABC", "Hello World"], page.Layout().Texts().Select(FragmentQueries.TextOf));
    }

    [Theory]
    [InlineData(TextAlign.Left, 0)]
    [InlineData(TextAlign.Start, 0)]
    [InlineData(TextAlign.Right, 76)]
    [InlineData(TextAlign.Center, 38)]
    public void Text_align_places_the_line_content(TextAlign align, float x)
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { Width = Px(100), TextAlign = align });
        page.AddText(p, "abc");

        Assert.Equal(x, page.Layout().Texts().Single().X, 3);
    }

    [Fact]
    public void Justify_widens_the_spaces_of_every_line_but_the_last()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { Width = Px(100), TextAlign = TextAlign.Justify });
        page.AddText(p, "aa bb cc dddddddd");

        var texts = page.Layout().Texts();

        Assert.Equal(100, texts[0].Width, 3);
        Assert.Equal(8 + 18, ((TextFragment)texts[0].Fragment).Glyphs.Advances[2], 3);
        Assert.Equal(64, texts[1].Width, 3);
        Assert.Equal(0, texts[1].X, 3);
    }

    [Fact]
    public void Line_height_sets_the_line_box_height_with_half_leading()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { LineHeight = new LineHeight(LineHeightKind.Number, 2) });
        page.AddText(p, "abc");

        var tree = page.Layout();

        var line = Assert.Single(tree.Lines(p));
        Assert.Equal(32, line.Height);
        Assert.Equal(12.8f + 8, ((LineFragment)line.Fragment).Baseline, 3);
        Assert.Equal(8, tree.Texts().Single().Y, 3);
    }

    [Fact]
    public void Larger_inline_text_on_the_baseline_grows_the_line()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "a");
        page.AddText(page.Add(p, "span", InlineStyle with { FontSize = 32 }), "B");

        var tree = page.Layout();

        var line = (LineFragment)Assert.Single(tree.Lines(p)).Fragment;
        Assert.Equal(25.6f, line.Baseline, 3);
        Assert.Equal(32, line.Size.Height, 3);
        Assert.Equal(25.6f - 12.8f, tree.Texts()[0].Y, 3);
    }

    [Theory]
    [InlineData(VerticalAlignKind.Baseline, -20)]
    [InlineData(VerticalAlignKind.Sub, -20 + 3.2f)]
    [InlineData(VerticalAlignKind.Super, -20 - 16f / 3)]
    [InlineData(VerticalAlignKind.Middle, -4 - 10)]
    [InlineData(VerticalAlignKind.Top, 0)]
    [InlineData(VerticalAlignKind.Bottom, 0)]
    public void Vertical_align_positions_an_inline_image_against_the_text(VerticalAlignKind kind, float imageTopFromTextBaseline)
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "x");
        var img = page.Add(p, "img", InlineStyle with { VerticalAlign = new VerticalAlign(kind, 0), Width = Px(20), Height = Px(20) });

        var tree = page.Layout();

        var line = (LineFragment)Assert.Single(tree.Lines(p)).Fragment;
        var image = tree.BoxOf(img);
        var text = tree.Texts().Single();
        var textBaseline = text.Y + ((TextFragment)text.Fragment).Baseline;
        if (kind == VerticalAlignKind.Top)
        {
            Assert.Equal(0, image.Y, 3);
        }
        else if (kind == VerticalAlignKind.Bottom)
        {
            Assert.Equal(line.Size.Height, image.Y + 20, 3);
        }
        else
        {
            Assert.Equal(imageTopFromTextBaseline, image.Y - textBaseline, 3);
        }
    }

    [Fact]
    public void Inline_padding_borders_and_margins_take_horizontal_space()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "a");
        var span = page.Add(p, "span", InlineStyle with
        {
            MarginLeft = Px(3), BorderLeftWidth = 2, PaddingLeft = new(5, false), PaddingRight = new(5, false), PaddingTop = new(4, false),
        });
        page.AddText(span, "b");
        page.AddText(p, "c");

        var tree = page.Layout();

        var texts = tree.Texts();
        var box = tree.BoxOf(span);
        Assert.Equal(8 + 3, box.X, 3);
        Assert.Equal(2 + 5 + 8 + 5, box.Width, 3);
        Assert.Equal(-4, box.Y, 3);
        Assert.Equal(8 + 3 + 2 + 5, texts[1].X, 3);
        Assert.Equal(8 + 3 + 2 + 5 + 8 + 5, texts[2].X, 3);
        Assert.Equal(16, Assert.Single(tree.Lines(p)).Height);
    }

    [Fact]
    public void An_inline_box_split_over_lines_has_its_left_edge_only_on_the_first_line()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { Width = Px(48) });
        var span = page.Add(p, "span", InlineStyle with { PaddingLeft = new(4, false), PaddingRight = new(4, false) });
        page.AddText(span, "aaa bbb");

        var parts = page.Layout().BoxesOf(span);

        Assert.Equal(2, parts.Count);
        Assert.Equal(4, ((BoxFragment)parts[0].Fragment).Padding.Left);
        Assert.Equal(0, ((BoxFragment)parts[0].Fragment).Padding.Right);
        Assert.Equal(0, ((BoxFragment)parts[1].Fragment).Padding.Left);
        Assert.Equal(4, ((BoxFragment)parts[1].Fragment).Padding.Right);
    }

    [Fact]
    public void Line_break_element_forces_a_new_line()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "a ");
        page.Add(p, "br", InlineStyle);
        page.AddText(p, "b");

        var tree = page.Layout();

        Assert.Equal(2, tree.Lines(p).Count);
        Assert.Equal(["a", "b"], tree.Texts().Select(FragmentQueries.TextOf));
    }

    [Fact]
    public void Inline_block_shrinks_to_fit_and_sits_on_the_baseline()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "a ");
        var block = page.Add(p, "span", InlineBlockStyle with { PaddingTop = new(10, false) });
        page.AddText(block, "xyz");

        var tree = page.Layout();

        var placed = tree.BoxOf(block);
        Assert.Equal(24, placed.Width);
        Assert.Equal(26, placed.Height);
        Assert.Equal(16, placed.X, 3);
        var texts = tree.Texts();
        Assert.Equal(texts[0].Y, texts[1].Y, 3);
        Assert.Equal(26, Assert.Single(tree.Lines(p)).Height, 3);
    }

    [Fact]
    public void Inline_block_wider_than_the_line_breaks_its_own_text()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { Width = Px(60) });
        var block = page.Add(p, "span", InlineBlockStyle);
        page.AddText(block, "aaaa bbbb cccc");

        var placed = page.Layout().BoxOf(block);

        Assert.Equal(60, placed.Width);
        Assert.Equal(48, placed.Height);
    }

    [Fact]
    public void Empty_paragraph_has_no_line_and_collapses_its_margins()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", BlockStyle with { Height = Px(10), MarginBottom = Px(10) });
        var empty = page.Add(page.Body, "p", BlockStyle with { MarginTop = Px(16), MarginBottom = Px(16) });
        page.AddText(empty, "   ");
        var last = page.Add(page.Body, "div", BlockStyle with { Height = Px(10) });

        var tree = page.Layout();

        Assert.Empty(tree.Lines(empty));
        Assert.Equal(26, tree.BoxOf(last).Y);
    }

    [Fact]
    public void The_start_edge_of_an_inline_box_moves_to_the_next_line_with_its_first_word()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { Width = Px(80), TextAlign = TextAlign.Right });
        page.AddText(p, "aaaa ");
        var span = page.Add(p, "span", InlineStyle with { BorderLeftWidth = 2, PaddingLeft = new(8, false) });
        page.AddText(span, "bbbb");

        var tree = page.Layout();

        var box = tree.BoxOf(span);
        Assert.Equal(16, box.Y + 0, 3);
        Assert.Equal(10, ((BoxFragment)box.Fragment).Border.Left + ((BoxFragment)box.Fragment).Padding.Left);
        var texts = tree.Texts();
        Assert.Equal(["aaaa", "bbbb"], texts.Select(FragmentQueries.TextOf));
        Assert.Equal(80 - 32, texts[0].X, 3);
        Assert.Equal(80 - 32, texts[1].X, 3);
        Assert.Equal(80 - 42, box.X, 3);
    }

    [Fact]
    public void The_start_edge_of_an_inline_box_stays_with_a_following_image()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { Width = Px(60) });
        page.AddText(p, "aaaa ");
        var span = page.Add(p, "span", InlineStyle with { PaddingLeft = new(5, false) });
        var img = page.Add(span, "img", InlineStyle with { Width = Px(20), Height = Px(10) });

        var tree = page.Layout();

        var box = tree.BoxOf(span);
        var image = tree.BoxOf(img);
        Assert.Equal(0, box.X, 3);
        Assert.Equal(5, image.X, 3);
        Assert.True(image.Y >= 16);
    }
}
