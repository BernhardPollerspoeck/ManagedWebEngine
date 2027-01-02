using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Text.Unicode;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>
/// The layout cache (#1479): a kept box laid out again under the same constraints gets its last result, so after a change
/// deep in the tree only the changed subtree and its ancestors are laid out again; the result is the one a full layout gives.
/// </summary>
public sealed class LayoutCacheTests
{
    private static readonly ComputedStyle Flex = BlockStyle with { Display = new Display(DisplayOutside.Block, DisplayInside.Flex, false) };

    [Fact]
    public void A_text_change_deep_in_the_tree_lays_out_only_its_ancestors_and_its_paragraph()
    {
        var page = new LayoutHarness();
        var texts = new List<Dom.Text>();
        var sections = new List<Element>();
        for (var i = 0; i < 5; i++)
        {
            var section = page.Add(page.Body, "section", BlockStyle);
            sections.Add(section);
            var div = page.Add(section, "div", BlockStyle);
            for (var j = 0; j < 10; j++)
            {
                texts.Add(page.AddText(page.Add(div, "p", BlockStyle), $"paragraph {i} {j} with some words"));
            }
        }

        var engine = new LayoutEngine(page.Services()) { LaidOut = [] };
        engine.Layout(page.Document, Environment());
        // The initial containing block, html, body, 5 sections, 5 divs and 50 paragraphs.
        Assert.Equal(63, engine.LaidOut.Count);

        texts[23].Data = "changed, and long enough now to take more than one line in its paragraph of the page " + new string('x', 40);
        engine.LaidOut.Clear();
        var tree = engine.Layout(page.Document, Environment());

        var paragraph = texts[23].ParentNode!;
        // Without a layout root between the change and the document, every ancestor is laid out again, each once.
        Node?[] expected = [page.Document, page.Html, page.Body, sections[2], paragraph.ParentNode, paragraph];
        Assert.Equal(expected.Length, engine.LaidOut.Count);
        Assert.Equal(expected.ToHashSet(), engine.LaidOut.Select(box => box.Node).ToHashSet());
        Assert.Equal(Geometry(FullLayout(page)), Geometry(tree));
    }

    [Fact]
    public void A_change_inside_a_clipping_box_of_fixed_size_stops_at_that_box()
    {
        var page = new LayoutHarness();
        var (root, inner, text) = Sections(page, BlockStyle with { Width = Px(300), Height = Px(80), OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden });
        var engine = new LayoutEngine(page.Services()) { LaidOut = [] };
        engine.Layout(page.Document, Environment());
        engine.LaidOut.Clear();

        text.Data = "changed, and long enough now to take more than one line in its paragraph " + new string('x', 60);
        var tree = engine.Layout(page.Document, Environment());

        // The initial containing block, the layout root, the div and the paragraph in it: html, body and the section take
        // their last fragments with the root's new one.
        Node?[] expected = [page.Document, root, inner, text.ParentNode];
        Assert.Equal(expected.ToHashSet(), engine.LaidOut.Select(box => box.Node).ToHashSet());
        Assert.Equal(Geometry(FullLayout(page)), Geometry(tree));
        Assert.Contains(tree.All(), placed => placed.Fragment is TextFragment && FragmentQueries.TextOf(placed).StartsWith("changed", StringComparison.Ordinal));
    }

    [Fact]
    public void A_clipping_box_that_grows_lays_out_its_ancestors_again()
    {
        var page = new LayoutHarness();
        var (root, _, text) = Sections(page, BlockStyle with { OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden });
        var engine = new LayoutEngine(page.Services()) { LaidOut = [] };
        engine.Layout(page.Document, Environment());
        engine.LaidOut.Clear();

        text.Data = "changed, and long enough now to take more than one line in its paragraph " + new string('x', 60);
        var tree = engine.Layout(page.Document, Environment());

        var laidOut = engine.LaidOut.Select(box => box.Node).ToHashSet();
        Assert.Contains(page.Html, laidOut);
        Assert.Contains(page.Body, laidOut);
        Assert.Contains(root.ParentNode, laidOut);
        Assert.Equal(Geometry(FullLayout(page)), Geometry(tree));
    }

    [Fact]
    public void An_absolutely_positioned_box_in_a_layout_root_lays_out_its_ancestors_again()
    {
        var page = new LayoutHarness();
        var (root, inner, text) = Sections(page, BlockStyle with { Width = Px(300), Height = Px(80), OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden });
        page.AddText(page.Add(inner, "div", BlockStyle with { Position = Position.Absolute, Top = Px(5), Left = Px(500) }), "outside");
        var engine = new LayoutEngine(page.Services()) { LaidOut = [] };
        engine.Layout(page.Document, Environment());
        engine.LaidOut.Clear();

        text.Data = "changed";
        var tree = engine.Layout(page.Document, Environment());

        Assert.Contains(page.Body, engine.LaidOut.Select(box => box.Node));
        Assert.Equal(Geometry(FullLayout(page)), Geometry(tree));
    }

    [Fact]
    public void Text_in_an_empty_span_shows_although_the_span_had_no_fragment()
    {
        // An empty span in a box of fixed size (#1479): the inline context lays it out inside its parent's context, and its
        // empty line had no fragment, so nothing compares it; the boxes around it are laid out again.
        var page = new LayoutHarness();
        var root = page.Add(page.Body, "div", BlockStyle with { Width = Px(300), Height = Px(80), OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden });
        var paragraph = page.Add(root, "p", BlockStyle);
        var span = page.Add(paragraph, "span", InlineStyle);
        var text = page.AddText(span, "");
        var engine = new LayoutEngine(page.Services());
        engine.Layout(page.Document, Environment());

        text.Data = "now with text";
        var tree = engine.Layout(page.Document, Environment());

        Assert.Contains(tree.All(), placed => placed.Fragment is TextFragment && FragmentQueries.TextOf(placed).StartsWith("now", StringComparison.Ordinal));
        Assert.Equal(Geometry(FullLayout(page)), Geometry(tree));
    }

    [Fact]
    public void Nothing_changed_lays_out_only_the_initial_containing_block()
    {
        var page = new LayoutHarness();
        page.AddText(page.Add(page.Body, "p", BlockStyle), "text");
        var engine = new LayoutEngine(page.Services()) { LaidOut = [] };
        var first = engine.Layout(page.Document, Environment());
        engine.LaidOut.Clear();

        var second = engine.Layout(page.Document, Environment());

        Assert.Equal([page.Document], engine.LaidOut.Select(box => box.Node));
        Assert.Equal(Geometry(first), Geometry(second));
    }

    [Fact]
    public void Another_viewport_lays_out_every_box_again()
    {
        var page = new LayoutHarness();
        page.AddText(page.Add(page.Body, "p", BlockStyle), "text");
        var engine = new LayoutEngine(page.Services()) { LaidOut = [] };
        engine.Layout(page.Document, Environment());
        engine.LaidOut.Clear();

        var tree = engine.Layout(page.Document, Environment(400));

        Assert.Equal(4, engine.LaidOut.Count);
        Assert.Equal(400, tree.BoxOf(page.Body).Width);
    }

    [Fact]
    public void Changed_web_fonts_lay_out_every_box_again()
    {
        var page = new LayoutHarness();
        page.AddText(page.Add(page.Body, "p", BlockStyle), "text");
        var fonts = new FixedAdvanceFontSystem().CreatePageFonts();
        var engine = new LayoutEngine(new LayoutServices(fonts, new FixedAdvanceShaper(fonts), new SpaceLineBreaker(), page.Images, Contexts())
        {
            BidiResolver = new UnicodeBidiResolver(),
        }) { LaidOut = [] };
        engine.Layout(page.Document, Environment());
        engine.LaidOut.Clear();

        fonts.Clear();
        engine.Layout(page.Document, Environment());

        Assert.Equal(4, engine.LaidOut.Count);
    }

    [Fact]
    public void A_paragraph_next_to_a_float_changes_as_in_a_full_layout()
    {
        var page = new LayoutHarness();
        var floated = page.Add(page.Body, "div", BlockStyle with { Float = Float.Left, Width = Px(200), Height = Px(300) });
        page.AddText(floated, "float");
        var texts = new List<Dom.Text>();
        for (var i = 0; i < 6; i++)
        {
            texts.Add(page.AddText(page.Add(page.Body, "p", BlockStyle), $"paragraph {i} beside the float with words"));
        }

        var engine = new LayoutEngine(page.Services());
        engine.Layout(page.Document, Environment());
        texts[1].Data = string.Join(' ', Enumerable.Repeat("longer", 60));
        var tree = engine.Layout(page.Document, Environment());

        Assert.Equal(Geometry(FullLayout(page)), Geometry(tree));
    }

    [Fact]
    public void A_changed_flex_item_lays_out_its_container_again_and_keeps_the_other_containers()
    {
        var page = new LayoutHarness();
        var items = new List<Dom.Text>();
        var containers = new List<Element>();
        for (var i = 0; i < 4; i++)
        {
            var container = page.Add(page.Body, "div", Flex);
            containers.Add(container);
            for (var j = 0; j < 3; j++)
            {
                items.Add(page.AddText(page.Add(container, "div", BlockStyle), $"item {i} {j}"));
            }
        }

        var engine = new LayoutEngine(page.Services()) { LaidOut = [] };
        engine.Layout(page.Document, Environment());
        engine.LaidOut.Clear();

        items[7].Data = "a much longer item text than before";
        var tree = engine.Layout(page.Document, Environment());

        var laidOut = engine.LaidOut.Select(box => box.Node).Distinct().ToList();
        Assert.Contains(containers[2], laidOut);
        Assert.Contains(items[7].ParentNode, laidOut);
        Assert.DoesNotContain(containers[1], laidOut);
        Assert.DoesNotContain(items[6].ParentNode, laidOut);
        Assert.Equal(Geometry(FullLayout(page)), Geometry(tree));
    }

    // Five sections of paragraphs; the third holds the given box around a div of paragraphs. Returns the box, the div and
    // the text of the div's second paragraph.
    private static (Element Root, Element Inner, Dom.Text Text) Sections(LayoutHarness page, ComputedStyle rootStyle)
    {
        Element? root = null;
        Element? inner = null;
        Dom.Text? text = null;
        for (var i = 0; i < 5; i++)
        {
            var section = page.Add(page.Body, "section", BlockStyle);
            page.AddText(page.Add(section, "p", BlockStyle), $"section {i}");
            if (i == 2)
            {
                root = page.Add(section, "div", rootStyle);
                inner = page.Add(root, "div", BlockStyle);
                for (var j = 0; j < 3; j++)
                {
                    var paragraph = page.AddText(page.Add(inner, "p", BlockStyle), $"paragraph {j}");
                    text = j == 1 ? paragraph : text;
                }
            }

            page.AddText(page.Add(section, "p", BlockStyle), $"after {i}");
        }

        return (root!, inner!, text!);
    }

    [Fact]
    public void A_change_elsewhere_keeps_the_placed_absolute_and_fixed_boxes_whose_containing_block_stayed()
    {
        // #1620: the placement walk skips subtrees without out-of-flow boxes and takes a box placed for the same placeholder
        // in the same containing block as it was; the document's size comes from the cached extents of unchanged subtrees.
        var page = new LayoutHarness();
        var container = page.Add(page.Body, "div", BlockStyle with { Position = Position.Relative, Height = Px(50) });
        var absolute = page.Add(container, "div", BlockStyle with { Position = Position.Absolute, Top = Px(10), Left = Px(900), Width = Px(40) });
        page.AddText(absolute, "absolute");
        var fixedBox = page.Add(container, "div", BlockStyle with { Position = Position.Fixed, Top = Px(2000), Left = Px(0), Width = Px(40) });
        page.AddText(fixedBox, "fixed");
        var text = page.AddText(page.Add(page.Body, "p", BlockStyle), "paragraph");
        var engine = new LayoutEngine(page.Services());
        var before = engine.Layout(page.Document, Environment());

        text.Data = "changed, and long enough now to take more than one line in its paragraph of the page " + new string('x', 40);
        var tree = engine.Layout(page.Document, Environment());

        Assert.Same(FragmentOf(before, absolute), FragmentOf(tree, absolute));
        Assert.Same(FragmentOf(before, fixedBox), FragmentOf(tree, fixedBox));
        var full = FullLayout(page);
        Assert.Equal(Geometry(full), Geometry(tree));
        Assert.Equal(full.DocumentSize, tree.DocumentSize);
        // The absolute box widens the document; the fixed box, which stays in the viewport, does not make it taller.
        Assert.True(tree.DocumentSize.Width > 900);
        Assert.True(tree.DocumentSize.Height < 2000);
    }

    [Fact]
    public void An_absolute_box_whose_containing_block_moves_is_placed_again()
    {
        var page = new LayoutHarness();
        var text = page.AddText(page.Add(page.Body, "p", BlockStyle), "paragraph");
        var container = page.Add(page.Body, "div", BlockStyle with { Position = Position.Relative, Height = Px(50) });
        var absolute = page.Add(container, "div", BlockStyle with { Position = Position.Absolute, Top = Px(700), Left = Px(10), Width = Px(40) });
        page.AddText(absolute, "absolute");
        var engine = new LayoutEngine(page.Services());
        var before = engine.Layout(page.Document, Environment());

        text.Data = "changed, and long enough now to take more than one line in its paragraph of the page " + new string('x', 40);
        var tree = engine.Layout(page.Document, Environment());

        var full = FullLayout(page);
        Assert.Equal(Geometry(full), Geometry(tree));
        Assert.Equal(full.DocumentSize, tree.DocumentSize);
        var moved = tree.All().First(p => p.Fragment.Node == absolute);
        var old = before.All().First(p => p.Fragment.Node == absolute);
        Assert.True(moved.Y > old.Y);
        Assert.Equal(moved.Y + moved.Height, tree.DocumentSize.Height);
    }

    private static Fragment FragmentOf(FragmentTree tree, Node node) => tree.All().First(p => p.Fragment.Node == node).Fragment;

    private static LayoutEnvironment Environment(float width = 800) => new(new Size(width, 600), 1);

    // A layout without kept boxes, so without cached results.
    private static FragmentTree FullLayout(LayoutHarness page)
    {
        Forget(page.Document);
        return new LayoutEngine(page.Services()).Layout(page.Document, Environment());

        static void Forget(Node node)
        {
            node.LayoutData = null;
            foreach (var child in node.ChildNodes)
            {
                Forget(child);
            }
        }
    }

    private static List<string> Geometry(FragmentTree tree) =>
        [.. tree.All().Select(p => $"{p.Fragment.GetType().Name} {p.Fragment.Node?.NodeName} {p.X} {p.Y} {p.Width} {p.Height}")];
}
