using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>
/// Sizing keywords, aspect-ratio, object-position and text-overflow (ticket #1143). The text "aa bbbb" is 32px at
/// min-content ("bbbb") and 56px at max-content with the fixed-advance font.
/// </summary>
public sealed class SizingLayoutTests
{
    private const string Words = "aa bbbb";
    private static readonly ComputedStyle Flex = BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.Flex, false) };
    private static readonly ComputedStyle Table = BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.Table, false) };
    private static readonly ComputedStyle Row = BlockStyle with { Display = new(DisplayOutside.TableRow, DisplayInside.Flow, false) };
    private static readonly ComputedStyle Cell = BlockStyle with { Display = new(DisplayOutside.TableCell, DisplayInside.Flow, false) };

    private static LengthPercentageAuto Kind(LengthKind kind, float value = 0) => new(value, kind);

    // A block with the words inside a block of the given width.
    private static float BlockWidth(ComputedStyle style, float containerWidth = 800)
    {
        var page = new LayoutHarness();
        var container = page.Add(page.Body, "div", BlockStyle with { Width = Px(containerWidth) });
        var div = page.Add(container, "div", style);
        page.AddText(div, Words);
        return page.Layout().BoxOf(div).Width;
    }

    [Theory]
    [InlineData(LengthKind.MinContent, 0f, 800f, 32f)]
    [InlineData(LengthKind.MaxContent, 0f, 800f, 56f)]
    [InlineData(LengthKind.MaxContent, 0f, 40f, 56f)]
    [InlineData(LengthKind.FitContent, 0f, 800f, 56f)]
    [InlineData(LengthKind.FitContent, 0f, 40f, 40f)]
    [InlineData(LengthKind.FitContent, 0f, 20f, 32f)]
    [InlineData(LengthKind.FitContentLength, 48f, 800f, 48f)]
    [InlineData(LengthKind.FitContentLength, 10f, 800f, 32f)]
    [InlineData(LengthKind.FitContentLength, 100f, 800f, 56f)]
    public void Width_keywords_in_block_flow(LengthKind kind, float value, float containerWidth, float expected)
    {
        Assert.Equal(expected, BlockWidth(BlockStyle with { Width = Kind(kind, value) }, containerWidth));
    }

    [Fact]
    public void Width_keyword_adds_padding_and_border_and_respects_border_box()
    {
        var style = BlockStyle with
        {
            Width = Kind(LengthKind.MinContent),
            PaddingLeft = new LengthPercentage(5, false),
            BorderRightWidth = 3,
            BorderRightStyle = BorderStyle.Solid,
        };

        Assert.Equal(40, BlockWidth(style));
        Assert.Equal(40, BlockWidth(style with { BoxSizing = BoxSizing.BorderBox }));
    }

    [Fact]
    public void Min_and_max_width_keywords_clamp()
    {
        Assert.Equal(32, BlockWidth(BlockStyle with { MaxWidth = new MaxSize(0, LengthKind.MinContent) }));
        Assert.Equal(56, BlockWidth(BlockStyle with { Width = Px(10), MinWidth = Kind(LengthKind.MaxContent) }));
        Assert.Equal(56, BlockWidth(BlockStyle with { Width = Px(500), MaxWidth = new MaxSize(0, LengthKind.FitContent) }));
    }

    [Fact]
    public void Inline_block_with_min_content_width()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        var span = page.Add(p, "span", InlineBlockStyle with { Width = Kind(LengthKind.MinContent) });
        page.AddText(span, Words);

        Assert.Equal(32, page.Layout().BoxOf(span).Width);
    }

    [Theory]
    [InlineData(LengthKind.MinContent, 32f)]
    [InlineData(LengthKind.MaxContent, 56f)]
    [InlineData(LengthKind.FitContent, 56f)]
    public void Width_keywords_of_flex_items(LengthKind kind, float expected)
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex);
        var item = page.Add(flex, "div", BlockStyle with { Width = Kind(kind) });
        page.AddText(item, Words);
        var other = page.Add(flex, "div", BlockStyle with { FlexGrow = 1 });
        page.AddText(other, "x");

        var tree = page.Layout();

        Assert.Equal(expected, tree.BoxOf(item).Width);
        Assert.Equal(800 - expected, tree.BoxOf(other).Width);
    }

    [Fact]
    public void Min_content_width_of_a_column_flex_item_does_not_stretch()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { FlexDirection = FlexDirection.Column });
        var item = page.Add(flex, "div", BlockStyle with { Width = Kind(LengthKind.MinContent) });
        page.AddText(item, Words);

        Assert.Equal(32, page.Layout().BoxOf(item).Width);
    }

    [Fact]
    public void Min_content_width_of_a_table_cell_narrows_its_column()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        var row = page.Add(table, "tr", Row);
        var cell = page.Add(row, "td", Cell with { Width = Kind(LengthKind.MinContent) });
        page.AddText(cell, Words);

        Assert.Equal(32, page.Layout().BoxOf(cell).Width);
    }

    [Theory]
    [InlineData(LengthKind.MinContent, 32f)]
    [InlineData(LengthKind.MaxContent, 56f)]
    [InlineData(LengthKind.FitContent, 40f)]
    public void Width_keywords_of_a_table(LengthKind kind, float expected)
    {
        var page = new LayoutHarness();
        var container = page.Add(page.Body, "div", BlockStyle with { Width = Px(40) });
        var table = page.Add(container, "table", Table with { Width = Kind(kind) });
        var row = page.Add(table, "tr", Row);
        var cell = page.Add(row, "td", Cell);
        page.AddText(cell, Words);

        var tree = page.Layout();

        Assert.Equal(expected, tree.BoxesOf(table).Max(p => p.Width));
    }

    [Fact]
    public void Aspect_ratio_with_a_fixed_width()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", BlockStyle with { Width = Px(320), AspectRatio = new AspectRatio(16f / 9, false) });

        Assert.Equal(new Size(320, 180), page.Layout().BoxOf(div).Fragment.Size);
    }

    [Fact]
    public void Aspect_ratio_of_an_auto_width_block_follows_the_containing_block()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", BlockStyle with { AspectRatio = new AspectRatio(2, false) });

        Assert.Equal(new Size(800, 400), page.Layout().BoxOf(div).Fragment.Size);
    }

    [Fact]
    public void Aspect_ratio_with_a_fixed_height_gives_the_width()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", BlockStyle with { Height = Px(50), AspectRatio = new AspectRatio(2, false) });

        Assert.Equal(new Size(100, 50), page.Layout().BoxOf(div).Fragment.Size);
    }

    [Fact]
    public void Aspect_ratio_with_min_and_max()
    {
        var page = new LayoutHarness();
        var capped = page.Add(page.Body, "div", BlockStyle with { Width = Px(200), AspectRatio = new AspectRatio(2, false), MaxHeight = new MaxSize(80, LengthKind.Length) });
        var raised = page.Add(page.Body, "div", BlockStyle with { Width = Px(200), AspectRatio = new AspectRatio(2, false), MinHeight = Px(120) });
        var narrowed = page.Add(page.Body, "div", BlockStyle with { Height = Px(50), AspectRatio = new AspectRatio(4, false), MaxWidth = new MaxSize(150, LengthKind.Length) });

        var tree = page.Layout();

        Assert.Equal(80, tree.BoxOf(capped).Height);
        Assert.Equal(120, tree.BoxOf(raised).Height);
        Assert.Equal(new Size(150, 50), tree.BoxOf(narrowed).Fragment.Size);
    }

    [Fact]
    public void Aspect_ratio_box_grows_with_its_content_unless_it_scrolls()
    {
        var page = new LayoutHarness();
        var grows = page.Add(page.Body, "div", BlockStyle with { Width = Px(40), AspectRatio = new AspectRatio(8, false) });
        page.AddText(grows, "aaaa");
        var clips = page.Add(page.Body, "div", BlockStyle with { Width = Px(40), AspectRatio = new AspectRatio(8, false), OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden });
        page.AddText(clips, "aaaa");

        var tree = page.Layout();

        Assert.Equal(16, tree.BoxOf(grows).Height);
        Assert.Equal(5, tree.BoxOf(clips).Height);
    }

    [Fact]
    public void Aspect_ratio_of_a_flex_item()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { AlignItems = AlignItems.FlexStart });
        var item = page.Add(flex, "div", BlockStyle with { Width = Px(160), AspectRatio = new AspectRatio(16f / 9, false) });

        Assert.Equal(new Size(160, 90), page.Layout().BoxOf(item).Fragment.Size);
    }

    [Fact]
    public void Aspect_ratio_replaces_the_natural_ratio_of_an_image()
    {
        var page = new LayoutHarness();
        var img = page.Add(page.Body, "img", BlockStyle with { Width = Px(100), AspectRatio = new AspectRatio(1, false) });
        page.Images.MapElement(img, page.Images.Add(200, 100, new Color(0, 0, 255, 255)));

        Assert.Equal(new Size(100, 100), page.Layout().BoxOf(img).Fragment.Size);
    }

    [Fact]
    public void Auto_ratio_keeps_the_natural_ratio_and_stands_in_without_one()
    {
        var page = new LayoutHarness();
        var withImage = page.Add(page.Body, "img", BlockStyle with { Width = Px(100), AspectRatio = new AspectRatio(1, true) });
        page.Images.MapElement(withImage, page.Images.Add(200, 100, new Color(0, 0, 255, 255)));
        var placeholder = page.Add(page.Body, "img", BlockStyle with { Width = Px(160), AspectRatio = new AspectRatio(16f / 9, true) });

        var tree = page.Layout();

        Assert.Equal(new Size(100, 50), tree.BoxOf(withImage).Fragment.Size);
        Assert.Equal(new Size(160, 90), tree.BoxOf(placeholder).Fragment.Size);
    }

    // A 100×100 image box showing a 200×100 image.
    private static Rect ImageRect(ObjectFit fit, LengthPercentage x, LengthPercentage y)
    {
        var page = new LayoutHarness();
        var img = page.Add(page.Body, "img", BlockStyle with { Width = Px(100), Height = Px(100), ObjectFit = fit, ObjectPositionX = x, ObjectPositionY = y });
        page.Images.MapElement(img, page.Images.Add(200, 100, new Color(0, 0, 255, 255)));
        var fragment = (BoxFragment)page.Layout().BoxOf(img).Fragment;
        return Assert.IsType<ImageFragment>(Assert.Single(fragment.Children)).ContentRect;
    }

    [Theory]
    [InlineData(ObjectFit.Fill, 0f, 0f, 0f, 0f, 100f, 100f)]
    [InlineData(ObjectFit.Fill, 100f, 100f, 0f, 0f, 100f, 100f)]
    [InlineData(ObjectFit.Contain, 0f, 0f, 0f, 0f, 100f, 50f)]
    [InlineData(ObjectFit.Contain, 100f, 100f, 0f, 50f, 100f, 50f)]
    [InlineData(ObjectFit.Contain, 50f, 50f, 0f, 25f, 100f, 50f)]
    [InlineData(ObjectFit.Cover, 0f, 0f, 0f, 0f, 200f, 100f)]
    [InlineData(ObjectFit.Cover, 100f, 0f, -100f, 0f, 200f, 100f)]
    [InlineData(ObjectFit.Cover, 50f, 50f, -50f, 0f, 200f, 100f)]
    [InlineData(ObjectFit.None, 100f, 100f, -100f, 0f, 200f, 100f)]
    [InlineData(ObjectFit.ScaleDown, 0f, 100f, 0f, 50f, 100f, 50f)]
    public void Object_position_places_the_fitted_image(ObjectFit fit, float xPercent, float yPercent, float x, float y, float width, float height)
    {
        Assert.Equal(new Rect(x, y, width, height), ImageRect(fit, new LengthPercentage(xPercent, true), new LengthPercentage(yPercent, true)));
    }

    [Fact]
    public void Object_position_lengths_offset_from_the_left_and_top()
    {
        Assert.Equal(new Rect(10, 20, 100, 50), ImageRect(ObjectFit.Contain, new LengthPercentage(10, false), new LengthPercentage(20, false)));
    }

    // A nowrap line "abcdefghijklmnop" (128px) in an 80px box.
    private static List<Placed> TruncatedTexts(TextOverflow textOverflow, Overflow overflow)
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", BlockStyle with
        {
            Width = Px(80),
            TextWrapMode = TextWrapMode.NoWrap,
            OverflowX = overflow,
            OverflowY = overflow,
            TextOverflow = textOverflow,
        });
        page.AddText(div, "abcdefghijklmnop");
        return page.Layout().Texts();
    }

    [Fact]
    public void Ellipsis_ends_the_overflowing_line_with_the_glyphs_that_fit()
    {
        var texts = TruncatedTexts(TextOverflow.Ellipsis, Overflow.Hidden);

        Assert.Equal(["abcdefghi", "…"], texts.Select(FragmentQueries.TextOf));
        Assert.Equal(72, texts[1].X);
        Assert.Equal(texts[0].Y, texts[1].Y);
        Assert.Equal(80, texts[1].X + texts[1].Width);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(24, 13)]
    [InlineData(48, 16)]
    public void Ellipsis_of_a_scrolled_container_sits_at_the_end_of_its_visible_part(float scrollX, int glyphs)
    {
        // #1607: the box scrolls over the whole line; scrolled by 24px the ellipsis comes after "abcdefghijkl", scrolled to
        // the end there is none (9, 12 or all 16 letters, plus the "…" where it is cut).
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", BlockStyle with
        {
            Width = Px(80),
            TextWrapMode = TextWrapMode.NoWrap,
            OverflowX = Overflow.Hidden,
            OverflowY = Overflow.Hidden,
            TextOverflow = TextOverflow.Ellipsis,
        });
        page.AddText(div, "abcdefghijklmnop");
        var tree = page.Layout();

        var list = new PaintPhase().BuildDisplayList(tree, new Rect(0, 0, 800, 600), null,
            new Dictionary<Dom.Node, Point> { [div] = new Point(scrollX, 0) });

        Assert.Equal(new Point(48, 0), ((BoxFragment)tree.BoxOf(div).Fragment).MaxScrollOffset);
        Assert.Equal(glyphs, list.Items.OfType<DrawGlyphs>().Sum(g => g.GlyphIds.Length));
    }

    [Fact]
    public void Ellipsis_follows_the_last_glyph_of_an_inline_box()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", BlockStyle with
        {
            Width = Px(84),
            TextWrapMode = TextWrapMode.NoWrap,
            OverflowX = Overflow.Hidden,
            OverflowY = Overflow.Hidden,
            TextOverflow = TextOverflow.Ellipsis,
        });
        page.AddText(div, "ab ");
        var span = page.Add(div, "span", InlineStyle with { TextWrapMode = TextWrapMode.NoWrap });
        page.AddText(span, "cdefghijkl");

        var texts = page.Layout().Texts();

        Assert.Equal(["ab ", "cdefgh", "…"], texts.Select(FragmentQueries.TextOf));
        Assert.Equal(72, texts[2].X);
    }

    [Fact]
    public void No_ellipsis_with_clip_or_visible_overflow()
    {
        Assert.Equal(["abcdefghijklmnop"], TruncatedTexts(TextOverflow.Clip, Overflow.Hidden).Select(FragmentQueries.TextOf));
        Assert.Equal(["abcdefghijklmnop"], TruncatedTexts(TextOverflow.Ellipsis, Overflow.Visible).Select(FragmentQueries.TextOf));
    }

    [Fact]
    public void No_ellipsis_when_the_line_fits()
    {
        var page = new LayoutHarness();
        var div = page.Add(page.Body, "div", BlockStyle with
        {
            Width = Px(80),
            OverflowX = Overflow.Hidden,
            OverflowY = Overflow.Hidden,
            TextOverflow = TextOverflow.Ellipsis,
        });
        page.AddText(div, "abc");

        Assert.Equal(["abc"], page.Layout().Texts().Select(FragmentQueries.TextOf));
    }
}
