using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>Absolute and fixed positioning: containing blocks, static positions, CSS 2.2 §10.3.7/§10.3.8/§10.6.4/§10.6.5, hit testing.</summary>
public sealed class PositionedLayoutTests
{
    private static ComputedStyle Block(float? width = null, float? height = null) => BlockStyle with
    {
        Width = width is { } w ? Px(w) : Auto,
        Height = height is { } h ? Px(h) : Auto,
    };

    private static ComputedStyle Absolute(float? width = null, float? height = null) => Block(width, height) with { Position = Position.Absolute };

    private static LayoutHarness Page()
    {
        var page = new LayoutHarness();
        page.Body.StyleData = new ElementStyle(BlockStyle with { MarginTop = Px(8), MarginLeft = Px(8), MarginRight = Px(8), MarginBottom = Px(8) });
        return page;
    }

    [Fact]
    public void Containing_block_is_the_padding_box_of_the_nearest_positioned_ancestor()
    {
        var page = Page();
        var relative = page.Add(page.Body, "div", Block(300, 200) with
        {
            Position = Position.Relative,
            MarginTop = Px(20),
            BorderTopWidth = 5, BorderLeftWidth = 5, BorderTopStyle = BorderStyle.Solid, BorderLeftStyle = BorderStyle.Solid,
            PaddingTop = new(10, false), PaddingLeft = new(10, false),
        });
        var middle = page.Add(relative, "div", Block(100, 50));
        var box = page.Add(middle, "div", Absolute(40, 30) with { Top = Px(0), Left = Px(0) });
        var corner = page.Add(relative, "div", Absolute(10, 10) with { Right = Px(0), Bottom = Px(0) });

        var tree = page.Layout();
        var container = tree.BoxOf(relative);

        var placed = tree.BoxOf(box);
        Assert.Equal((container.X + 5, container.Y + 5), (placed.X, placed.Y));
        var bottomRight = tree.BoxOf(corner);
        // The padding box ends at the outer edge here: the right and bottom borders are zero.
        Assert.Equal((container.X + container.Width - 10, container.Y + container.Height - 10), (bottomRight.X, bottomRight.Y));
    }

    [Fact]
    public void Without_a_positioned_ancestor_the_initial_containing_block_is_used()
    {
        var page = Page();
        var wrapper = page.Add(page.Body, "div", Block() with { MarginTop = Px(50), MarginLeft = Px(30) });
        var box = page.Add(wrapper, "div", Absolute(40, 30) with { Top = Px(10), Left = Px(20) });
        var bottom = page.Add(wrapper, "div", Absolute(40, 30) with { Bottom = Px(0), Right = Px(0) });

        var tree = page.Layout(800, 600);

        Assert.Equal((20f, 10f), (tree.BoxOf(box).X, tree.BoxOf(box).Y));
        Assert.Equal((760f, 570f), (tree.BoxOf(bottom).X, tree.BoxOf(bottom).Y));
    }

    [Fact]
    public void An_inline_positioned_ancestor_is_the_containing_block()
    {
        var page = Page();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "abc ");
        var span = page.Add(p, "span", InlineStyle with { Position = Position.Relative, PaddingLeft = new(4, false) });
        page.AddText(span, "de");
        var dot = page.Add(span, "i", Absolute(6, 6) with { Top = Px(0), Left = Percent(100) });

        var tree = page.Layout();
        var host = tree.BoxOf(span);

        var placed = tree.BoxOf(dot);
        Assert.Equal(host.X + host.Width, placed.X);
        Assert.Equal(host.Y, placed.Y);
    }

    [Fact]
    public void Fixed_boxes_use_the_viewport_and_do_not_add_to_the_scrollable_size()
    {
        var page = Page();
        var relative = page.Add(page.Body, "div", Block(200, 100) with { Position = Position.Relative, MarginTop = Px(40) });
        var header = page.Add(relative, "div", Block(height: 30) with { Position = Position.Fixed, Top = Px(0), Left = Px(0), Right = Px(0) });
        page.Add(page.Body, "div", Block() with { Position = Position.Fixed, Top = Px(5000), Width = Px(10), Height = Px(10) });

        var tree = page.Layout(800, 600);

        var placed = tree.BoxOf(header);
        Assert.Equal((0f, 0f, 800f), (placed.X, placed.Y, placed.Width));
        Assert.Equal(new Size(800, 600), tree.DocumentSize);
    }

    [Fact]
    public void Absolute_boxes_add_to_the_scrollable_size()
    {
        var page = Page();
        page.Add(page.Body, "div", Absolute(10, 10) with { Top = Px(2000), Left = Px(1000) });

        var tree = page.Layout(800, 600);

        Assert.Equal(new Size(1010, 2010), tree.DocumentSize);
    }

    [Fact]
    public void Static_position_in_a_block_parent_is_where_the_box_would_be_in_flow()
    {
        var page = Page();
        page.Add(page.Body, "div", Block(height: 30));
        var box = page.Add(page.Body, "div", Absolute(50, 50));
        var after = page.Add(page.Body, "div", Block(height: 20));

        var tree = page.Layout();

        Assert.Equal((8f, 38f), (tree.BoxOf(box).X, tree.BoxOf(box).Y));
        // Out of flow: the next sibling ignores it.
        Assert.Equal(38f, tree.BoxOf(after).Y);
    }

    [Fact]
    public void Static_position_in_an_inline_parent_is_the_pen_position_on_the_line()
    {
        var page = Page();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "abcd");
        var box = page.Add(p, "span", Absolute(10, 10));
        page.AddText(p, "ef");

        var tree = page.Layout();
        var line = Assert.Single(tree.Lines(p));

        Assert.Equal((8f + 32, line.Y), (tree.BoxOf(box).X, tree.BoxOf(box).Y));
        Assert.Equal("abcdef", string.Concat(tree.Texts().Select(FragmentQueries.TextOf)));
    }

    [Fact]
    public void Static_position_in_a_flex_parent_is_the_content_box_start_and_it_is_no_flex_item()
    {
        var page = Page();
        var flex = page.Add(page.Body, "div", BlockStyle with
        {
            Display = new(DisplayOutside.Block, DisplayInside.Flex, false),
            PaddingTop = new(6, false), PaddingLeft = new(4, false),
        });
        var item = page.Add(flex, "div", Block(30, 20));
        var box = page.Add(flex, "div", Absolute(10, 10));
        var second = page.Add(flex, "div", Block(30, 20));

        var tree = page.Layout();
        var container = tree.BoxOf(flex);

        Assert.Equal((container.X + 4, container.Y + 6), (tree.BoxOf(box).X, tree.BoxOf(box).Y));
        Assert.Equal(tree.BoxOf(item).X + 30, tree.BoxOf(second).X);
    }

    [Fact]
    public void Static_position_in_a_table_cell()
    {
        var page = Page();
        var table = page.Add(page.Body, "table", BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.Table, false) });
        var row = page.Add(table, "tr", BlockStyle with { Display = new(DisplayOutside.TableRow, DisplayInside.Flow, false) });
        var cell = page.Add(row, "td", BlockStyle with { Display = new(DisplayOutside.TableCell, DisplayInside.Flow, false) });
        page.Add(cell, "div", Block(40, 25));
        var box = page.Add(cell, "div", Absolute(10, 10));

        var tree = page.Layout();
        var cellBox = tree.BoxOf(cell);

        Assert.Equal(cellBox.X, tree.BoxOf(box).X);
        Assert.Equal(cellBox.Y + 25, tree.BoxOf(box).Y);
    }

    [Fact]
    public void Auto_width_with_one_offset_shrinks_to_fit()
    {
        var page = Page();
        var narrow = page.Add(page.Body, "div", Absolute() with { Left = Px(0), Top = Px(0) });
        page.AddText(narrow, "abc");
        var wrapped = page.Add(page.Body, "div", Absolute() with { Right = Px(0), Top = Px(100) });
        page.AddText(wrapped, "aaaa bbbb cccc");

        var tree = page.Layout(100, 600);

        Assert.Equal(24f, tree.BoxOf(narrow).Width);
        // max-content (112) does not fit into 100: the available width is used and the text wraps.
        var box = tree.BoxOf(wrapped);
        Assert.Equal((0f, 100f), (box.X, box.Width));
        Assert.Equal(2, tree.Lines(wrapped).Count);
    }

    [Fact]
    public void Auto_width_between_two_offsets_fills_the_containing_block()
    {
        var page = Page();
        var box = page.Add(page.Body, "div", Absolute(height: 10) with { Left = Px(20), Right = Px(30), MarginLeft = Px(5) });

        var tree = page.Layout(800, 600);

        Assert.Equal((25f, 745f), (tree.BoxOf(box).X, tree.BoxOf(box).Width));
    }

    [Fact]
    public void Right_and_bottom_place_a_box_with_a_width_and_height()
    {
        var page = Page();
        var box = page.Add(page.Body, "div", Absolute(50, 40) with { Right = Px(10), Bottom = Px(20), MarginRight = Px(5) });

        var tree = page.Layout(800, 600);

        Assert.Equal((735f, 540f), (tree.BoxOf(box).X, tree.BoxOf(box).Y));
    }

    [Fact]
    public void Auto_margins_centre_the_box_when_both_offsets_are_set()
    {
        var page = Page();
        var modal = page.Add(page.Body, "div", Absolute(100, 60) with
        {
            Top = Px(0), Right = Px(0), Bottom = Px(0), Left = Px(0),
            MarginTop = Auto, MarginRight = Auto, MarginBottom = Auto, MarginLeft = Auto,
        });

        var tree = page.Layout(800, 600);

        Assert.Equal((350f, 270f), (tree.BoxOf(modal).X, tree.BoxOf(modal).Y));
    }

    [Fact]
    public void Over_constrained_horizontal_values_ignore_right()
    {
        var page = Page();
        var box = page.Add(page.Body, "div", Absolute(100, 10) with { Left = Px(10), Right = Px(10) });

        var tree = page.Layout(800, 600);

        Assert.Equal((10f, 100f), (tree.BoxOf(box).X, tree.BoxOf(box).Width));
    }

    [Fact]
    public void Auto_height_between_top_and_bottom_fills_the_containing_block()
    {
        var page = Page();
        var box = page.Add(page.Body, "div", Absolute(10) with { Top = Px(10), Bottom = Px(20) });
        var limited = page.Add(page.Body, "div", Absolute(10) with { Top = Px(10), Bottom = Px(20), Left = Px(50), MaxHeight = new MaxSize(100, LengthKind.Length) });

        var tree = page.Layout(800, 600);

        Assert.Equal((10f, 570f), (tree.BoxOf(box).Y, tree.BoxOf(box).Height));
        Assert.Equal(100f, tree.BoxOf(limited).Height);
    }

    [Fact]
    public void Auto_height_takes_the_content_height_and_bottom_places_it()
    {
        var page = Page();
        var box = page.Add(page.Body, "div", Absolute(80) with { Bottom = Px(0), Left = Px(0) });
        page.Add(box, "div", Block(height: 45));

        var tree = page.Layout(800, 600);

        Assert.Equal((555f, 45f), (tree.BoxOf(box).Y, tree.BoxOf(box).Height));
    }

    [Fact]
    public void Percentages_resolve_against_the_containing_block()
    {
        var page = Page();
        var relative = page.Add(page.Body, "div", Block(400, 200) with { Position = Position.Relative });
        var box = page.Add(relative, "div", Absolute() with { Top = Percent(100), Left = Percent(25), Width = Percent(50), Height = Percent(10) });

        var tree = page.Layout();
        var container = tree.BoxOf(relative);
        var placed = tree.BoxOf(box);

        Assert.Equal((container.X + 100, container.Y + 200, 200f, 20f), (placed.X, placed.Y, placed.Width, placed.Height));
    }

    [Fact]
    public void Replaced_elements_keep_their_natural_size_and_centre_with_auto_margins()
    {
        var page = Page();
        var img = page.Add(page.Body, "img", Absolute() with
        {
            Top = Px(0), Right = Px(0), Bottom = Px(0), Left = Px(0),
            MarginTop = Auto, MarginRight = Auto, MarginBottom = Auto, MarginLeft = Auto,
        });
        page.Images.MapElement(img, page.Images.Add(40, 30, new Color(0, 0, 255, 255)));
        var scaled = page.Add(page.Body, "img", Absolute() with { Top = Px(0), Left = Px(0), Height = Px(60) });
        page.Images.MapElement(scaled, page.Images.Add(40, 30, new Color(0, 0, 255, 255)));

        var tree = page.Layout(800, 600);

        var centred = tree.BoxOf(img);
        Assert.Equal((380f, 285f, 40f, 30f), (centred.X, centred.Y, centred.Width, centred.Height));
        Assert.Equal((80f, 60f), (tree.BoxOf(scaled).Width, tree.BoxOf(scaled).Height));
    }

    [Fact]
    public void Nested_absolute_boxes_use_the_outer_absolute_box_as_containing_block()
    {
        var page = Page();
        var outer = page.Add(page.Body, "div", Absolute(200, 100) with { Top = Px(50), Left = Px(60), PaddingTop = new(7, false) });
        var inner = page.Add(outer, "div", Absolute(20, 20) with { Right = Px(0), Bottom = Px(0) });
        var staticInner = page.Add(outer, "div", Absolute(20, 20));

        var tree = page.Layout(800, 600);

        Assert.Equal((240f, 137f), (tree.BoxOf(inner).X, tree.BoxOf(inner).Y));
        Assert.Equal((60f, 57f), (tree.BoxOf(staticInner).X, tree.BoxOf(staticInner).Y));
    }

    [Fact]
    public void An_absolute_box_does_not_split_an_inline_box_or_make_its_siblings_block_level()
    {
        var page = Page();
        var p = page.Add(page.Body, "p", BlockStyle);
        var span = page.Add(p, "span", InlineStyle);
        page.AddText(span, "ab");
        page.Add(span, "div", Absolute(10, 10));
        page.AddText(span, "cd");

        var boxes = page.BuildBoxes();
        var tree = page.Layout();

        Assert.Single(tree.BoxesOf(span));
        Assert.Single(tree.Lines(p));
        Assert.NotNull(boxes);
    }

    [Fact]
    public void Hit_testing_finds_positioned_boxes_above_later_in_flow_content()
    {
        var page = Page();
        var menu = page.Add(page.Body, "div", Block(height: 20) with { Position = Position.Relative });
        var panel = page.Add(menu, "div", Absolute(100, 100) with { Top = Percent(100), Left = Px(0) });
        var paragraph = page.Add(page.Body, "div", Block(height: 200));

        var tree = page.Layout();
        var engine = new LayoutEngine(page.Services());

        Assert.Same(panel, engine.HitTest(tree, new Point(20, 50)));
        Assert.Same(paragraph, engine.HitTest(tree, new Point(200, 50)));
    }

    [Fact]
    public void Hit_testing_moves_fixed_boxes_with_the_scroll_position()
    {
        var page = Page();
        var header = page.Add(page.Body, "div", Block(height: 30) with { Position = Position.Fixed, Top = Px(0), Left = Px(0), Right = Px(0) });
        var content = page.Add(page.Body, "div", Block(height: 3000));

        var tree = page.Layout(800, 600);
        var engine = new LayoutEngine(page.Services());

        Assert.Same(header, engine.HitTest(tree, new Point(100, 1010), new Point(0, 1000)));
        Assert.Same(content, engine.HitTest(tree, new Point(100, 10), new Point(0, 1000)));
    }

    [Fact]
    public void Absolute_boxes_escape_the_clip_of_a_non_positioned_ancestor_for_hit_testing_and_the_scrollable_size()
    {
        var page = Page();
        var relative = page.Add(page.Body, "div", Block(height: 50) with { Position = Position.Relative });
        var clipper = page.Add(relative, "div", Block(100, 20) with { OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden });
        var escaping = page.Add(clipper, "div", Absolute(100, 100) with { Top = Px(1000), Left = Px(0) });
        var clippedRelative = page.Add(clipper, "div", Block(100, 20) with { Position = Position.Relative, Top = Px(40) });

        var tree = page.Layout(800, 600);
        var engine = new LayoutEngine(page.Services());

        // The containing block (the relative div) does not clip, the overflow box between them does not apply.
        Assert.Same(escaping, engine.HitTest(tree, new Point(20, 1050)));
        Assert.Equal(8 + 1000 + 100, tree.DocumentSize.Height);
        // A relative box is in flow: the overflow box clips it away.
        Assert.NotSame(clippedRelative, engine.HitTest(tree, new Point(20, 8 + 40 + 30)));
    }

    [Fact]
    public void Absolute_boxes_are_clipped_by_their_containing_block()
    {
        var page = Page();
        var relative = page.Add(page.Body, "div", Block(100, 20) with
        {
            Position = Position.Relative, OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden,
        });
        var inside = page.Add(relative, "div", Absolute(100, 100) with { Top = Px(1000), Left = Px(0) });

        var tree = page.Layout(800, 600);
        var engine = new LayoutEngine(page.Services());

        Assert.NotSame(inside, engine.HitTest(tree, new Point(20, 1050)));
        Assert.Equal(600f, tree.DocumentSize.Height);
    }

    [Fact]
    public void Fixed_boxes_are_painted_outside_every_clip_at_their_viewport_position()
    {
        var page = Page();
        var headerColor = new Color(10, 20, 30, 255);
        var clipper = page.Add(page.Body, "div", Block(100, 20) with { OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden });
        var relative = page.Add(clipper, "div", Block(100, 20) with { Position = Position.Relative, Top = Px(30) });
        page.Add(relative, "div", Block(height: 40) with
        {
            Position = Position.Fixed, Top = Px(0), Left = Px(0), Right = Px(0), BackgroundColor = headerColor,
        });
        page.Add(page.Body, "div", Block(height: 3000));

        var tree = page.Layout(800, 600);
        var items = new Paint.PaintPhase().BuildDisplayList(tree, new Rect(0, 700, 800, 600)).Items.ToList();

        var index = items.FindIndex(i => i is ManagedWebEngine.Paint.FillRect f && f.Color == headerColor);
        Assert.Equal(new Rect(0, 0, 800, 40), ((ManagedWebEngine.Paint.FillRect)items[index]).Rect);
        var openClips = items.Take(index).Count(i => i is ManagedWebEngine.Paint.PushClip) - items.Take(index).Count(i => i is ManagedWebEngine.Paint.PopClip);
        Assert.Equal(0, openClips);
    }
}
