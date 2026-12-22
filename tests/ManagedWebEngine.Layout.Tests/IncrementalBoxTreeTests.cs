using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.TestDoubles;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>
/// The incremental box tree (#1478): after a change only the boxes of the changed subtree and of its ancestors are built
/// again, the others are kept; the non-local cases (counters, anonymous boxes, form controls, the top layer, vertical
/// writing modes) still give the tree a full build gives.
/// </summary>
public sealed class IncrementalBoxTreeTests
{
    private static readonly ComputedStyle Table = BlockStyle with { Display = new Display(DisplayOutside.Block, DisplayInside.Table, false) };
    private static readonly ComputedStyle Cell = BlockStyle with { Display = new Display(DisplayOutside.TableCell, DisplayInside.Flow, false) };

    [Fact]
    public void A_text_change_builds_only_the_boxes_of_its_paragraph_and_its_ancestors()
    {
        var page = new LayoutHarness();
        var texts = new List<Dom.Text>();
        for (var i = 0; i < 50; i++)
        {
            texts.Add(page.AddText(page.Add(page.Body, "p", BlockStyle), "paragraph " + i));
        }

        var (first, builtFirst) = Build(page);
        // The initial containing block, html, body, 50 paragraphs and their 50 texts.
        Assert.Equal(103, builtFirst);

        texts[10].Data = "changed";
        var (second, built) = Build(page);

        // The initial containing block, html, body, the paragraph and its text.
        Assert.Equal(5, built);
        var oldParagraphs = BodyBox(first).Children;
        var paragraphs = BodyBox(second).Children;
        Assert.Equal(50, paragraphs.Count);
        Assert.Same(oldParagraphs[9], paragraphs[9]);
        Assert.Same(oldParagraphs[11], paragraphs[11]);
        Assert.NotSame(oldParagraphs[10], paragraphs[10]);
        Assert.Equal("changed", ((TextBox)paragraphs[10].Children[0]).Text);
        Assert.Same(BodyBox(second), paragraphs[9].Parent);
    }

    [Fact]
    public void Nothing_changed_keeps_every_box_below_the_initial_containing_block()
    {
        var page = new LayoutHarness();
        page.AddText(page.Add(page.Body, "p", BlockStyle), "text");
        Build(page);

        var (_, built) = Build(page);

        Assert.Equal(1, built);
    }

    [Fact]
    public void An_inserted_paragraph_builds_its_boxes_and_keeps_its_siblings()
    {
        var page = new LayoutHarness();
        for (var i = 0; i < 10; i++)
        {
            page.AddText(page.Add(page.Body, "p", BlockStyle), "paragraph " + i);
        }

        Build(page);
        var inserted = page.Element("p", BlockStyle);
        page.AddText(inserted, "new");
        page.Body.InsertBefore(inserted, page.Body.FirstChild);
        var (root, built) = Build(page);

        Assert.Equal(5, built);
        Assert.Equal(11, BodyBox(root).Children.Count);
        Assert.Equal("new", ((TextBox)BodyBox(root).Children[0].Children[0]).Text);
    }

    [Fact]
    public void A_changed_style_builds_the_element_again()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "text");
        page.AddText(page.Add(page.Body, "p", BlockStyle), "other");
        Build(page);

        // As the style engine does when the computed style changed.
        p.StyleData = new ElementStyle(BlockStyle with { MarginTop = Px(10) });
        p.MarkSelfLayoutDirty();
        var (root, built) = Build(page);

        // The initial containing block, html, body, the paragraph and its text: the other paragraph is kept.
        Assert.Equal(5, built);
        Assert.Equal(10, BodyBox(root).Children[0].Style.MarginTop.Value);
    }

    [Fact]
    public void List_markers_count_again_after_an_item_is_inserted_before_them()
    {
        var page = new LayoutHarness();
        var list = page.Add(page.Body, "ol", BlockStyle);
        var item = ListItemStyle with { ListStyleType = ListStyleType.Decimal };
        for (var i = 0; i < 3; i++)
        {
            page.AddText(page.Add(list, "li", item), "item");
        }

        Build(page);
        var inserted = page.Element("li", item);
        page.AddText(inserted, "first");
        list.InsertBefore(inserted, list.FirstChild);
        var (root, _) = Build(page);

        var markers = BodyBox(root).Children[0].Children.Select(box => ((ListMarkerBox)box.Children[0]).Text).ToList();
        Assert.Equal(Markers(FullBuild(page)), markers);
        Assert.Equal(4, markers.Distinct().Count());

        static List<string> Markers(BlockContainerBox root) =>
            BodyBox(root).Children[0].Children.Select(box => ((ListMarkerBox)box.Children[0]).Text).ToList();
    }

    [Fact]
    public void Kept_table_cells_go_into_a_new_anonymous_row()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "div", Table);
        var cells = new List<Dom.Text>();
        for (var i = 0; i < 3; i++)
        {
            cells.Add(page.AddText(page.Add(table, "div", Cell), "cell " + i));
        }

        var (first, _) = Build(page);
        cells[1].Data = "changed";
        var (second, built) = Build(page);

        // The initial containing block, html, body, the table wrapper, the table, the anonymous row, the cell and its text.
        Assert.Equal(8, built);
        var oldRow = BodyBox(first).Children[0].Children[0].Children[0];
        var row = BodyBox(second).Children[0].Children[0].Children[0];
        Assert.IsType<TableRowBox>(row);
        Assert.Null(row.Node);
        Assert.Equal(3, row.Children.Count);
        Assert.Same(oldRow.Children[0], row.Children[0]);
        Assert.Same(row, row.Children[0].Parent);
        Assert.Equal("changed", ((TextBox)row.Children[1].Children[0]).Text);
    }

    [Fact]
    public void Kept_inline_content_goes_into_new_anonymous_blocks()
    {
        var page = new LayoutHarness();
        var span = page.Add(page.Body, "span", InlineStyle);
        page.AddText(span, "inline");
        var block = page.Add(page.Body, "div", BlockStyle);
        var text = page.AddText(block, "block");
        Build(page);

        text.Data = "changed";
        var (root, _) = Build(page);

        var body = BodyBox(root);
        Assert.Equal(2, body.Children.Count);
        var anonymous = Assert.IsType<BlockContainerBox>(body.Children[0]);
        Assert.Null(anonymous.Node);
        Assert.Same(span, Assert.Single(anonymous.Children).Node);
        Assert.Same(anonymous, anonymous.Children[0].Parent);
    }

    [Fact]
    public void A_form_control_is_built_again_on_every_build()
    {
        var page = new LayoutHarness();
        var input = page.Add(page.Body, "input", InlineBlockStyle);
        input.SetAttribute("value", "abc");
        var other = page.AddText(page.Add(page.Body, "p", BlockStyle), "other");
        var (first, _) = Build(page);

        // Its state changes without a change to the DOM; the box shows it on the next build anyway.
        var (second, _) = Build(page);

        Assert.NotSame(Boxes(first, input), Boxes(second, input));
        Assert.Same(BodyBox(first).Children[^1], BodyBox(second).Children[^1]);
        Assert.Equal("other", other.Data);
    }

    [Fact]
    public void An_element_in_the_top_layer_builds_the_whole_tree()
    {
        var page = new LayoutHarness();
        var dialog = page.Add(page.Body, "div", BlockStyle);
        page.AddText(dialog, "dialog");
        page.AddText(page.Add(page.Body, "p", BlockStyle), "text");
        Build(page);

        page.Document.AddToTopLayer(dialog);
        var (withTopLayer, built) = Build(page);
        page.Document.RemoveFromTopLayer(dialog);
        var (afterwards, builtAfterwards) = Build(page);

        // Every box is new, with the top layer and in the build after it.
        Assert.Equal(Walk(withTopLayer).Count(), built);
        Assert.Equal(Walk(afterwards).Count(), builtAfterwards);
        Assert.Equal(2, BodyBox(afterwards).Children.Count);
    }

    [Fact]
    public void A_kept_vertical_box_lays_out_as_a_new_one()
    {
        var page = new LayoutHarness();
        var vertical = page.Add(page.Body, "div", BlockStyle with { WritingMode = WritingMode.VerticalRl, Height = Px(100) });
        page.AddText(vertical, "vertical text in lines");
        var other = page.AddText(page.Add(page.Body, "p", BlockStyle), "other");
        var before = page.Layout().BoxOf(vertical);

        other.Data = "changed";
        var after = page.Layout().BoxOf(vertical);

        Assert.Equal((before.X, before.Y, before.Width, before.Height), (after.X, after.Y, after.Width, after.Height));
        Assert.Equal(WritingMode.VerticalRl, after.Fragment is BoxFragment box ? box.Box.Style.WritingMode : default);
    }

    private static (BlockContainerBox Root, int Built) Build(LayoutHarness page)
    {
        var fonts = new FixedAdvanceFontSystem();
        var builder = new BoxTreeBuilder(page.Images, fonts, new FixedAdvanceShaper(fonts));
        var root = builder.Build(page.Document);
        return (root, builder.CountBuiltBoxes(root));
    }

    // The tree a build without kept boxes gives.
    private static BlockContainerBox FullBuild(LayoutHarness page)
    {
        Forget(page.Document);
        return Build(page).Root;

        static void Forget(Node node)
        {
            node.LayoutData = null;
            foreach (var child in node.ChildNodes)
            {
                Forget(child);
            }
        }
    }

    private static Box BodyBox(BlockContainerBox root) => root.Children[0].Children[0];

    private static Box Boxes(BlockContainerBox root, Node node) => Walk(root).First(box => box.Node == node);

    private static IEnumerable<Box> Walk(Box box) => box.Children.SelectMany(Walk).Prepend(box);
}
