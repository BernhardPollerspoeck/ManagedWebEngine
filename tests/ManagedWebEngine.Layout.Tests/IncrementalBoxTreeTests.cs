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

        var markers = Markers(root);
        Assert.Equal(Markers(FullBuild(page)), markers);
        Assert.Equal(4, markers.Distinct().Count());

        static List<string> Markers(BlockContainerBox root) =>
            BodyBox(root).Children[0].Children.Select(box => ((ListMarkerBox)box.Children[0]).Text).ToList();
    }

    [Fact]
    public void List_items_that_begin_with_the_same_counters_are_kept()
    {
        var page = new LayoutHarness();
        var list = page.Add(page.Body, "ol", BlockStyle);
        var item = ListItemStyle with { ListStyleType = ListStyleType.Decimal };
        var texts = new List<Dom.Text>();
        for (var i = 0; i < 10; i++)
        {
            texts.Add(page.AddText(page.Add(list, "li", item), "item " + i));
        }

        var after = page.AddText(page.Add(page.Body, "p", BlockStyle), "after the list");
        var (first, _) = Build(page);

        // A change after the list keeps the whole list (#1479): it begins with the same counters as before.
        after.Data = "changed";
        var (second, built) = Build(page);
        // The initial containing block, html, body, the paragraph and its text.
        Assert.Equal(5, built);
        Assert.Same(BodyBox(first).Children[0], BodyBox(second).Children[0]);

        // A change in one item builds that item again and keeps the others, with their markers.
        texts[4].Data = "changed";
        var (third, builtItem) = Build(page);
        // The initial containing block, html, body, the list, the item, its marker and its text.
        Assert.Equal(7, builtItem);
        var markers = Walk(third).OfType<ListMarkerBox>().Select(marker => marker.Text).ToList();
        var full = FullBuild(page);
        Assert.Equal(Shape(full), Shape(third));
        Assert.Equal(Walk(full).OfType<ListMarkerBox>().Select(marker => marker.Text), markers);
        Assert.Equal(10, markers.Distinct().Count());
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
        var (first, _) = Build(page);

        text.Data = "changed";
        var (root, _) = Build(page);

        var body = BodyBox(root);
        Assert.Equal(2, body.Children.Count);
        var anonymous = Assert.IsType<BlockContainerBox>(body.Children[0]);
        Assert.Null(anonymous.Node);
        Assert.Same(span, Assert.Single(anonymous.Children).Node);
        Assert.Same(FirstBoxOf(first, span), anonymous.Children[0]);
        Assert.NotSame(first.Children[0].Children[0].Children[0], anonymous);
        Assert.Same(anonymous, anonymous.Children[0].Parent);
    }

    [Fact]
    public void A_form_control_is_built_again_on_every_build()
    {
        var page = new LayoutHarness();
        var input = page.Add(page.Body, "input", InlineBlockStyle);
        input.SetAttribute("value", "abc");
        page.AddText(page.Add(page.Body, "p", BlockStyle), "other");
        var (first, _) = Build(page);

        // Its state changes without a change to the DOM; the box shows it on the next build anyway.
        var (second, _) = Build(page);

        Assert.NotSame(FirstBoxOf(first, input), FirstBoxOf(second, input));
        Assert.Same(BodyBox(first).Children[^1], BodyBox(second).Children[^1]);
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

        // The same box, kept from the first layout, laid out again.
        Assert.Same(((BoxFragment)before.Fragment).Box, ((BoxFragment)after.Fragment).Box);
        Assert.Equal((before.X, before.Y, before.Width, before.Height), (after.X, after.Y, after.Width, after.Height));
        Assert.Equal(WritingMode.VerticalRl, after.Fragment is BoxFragment box ? box.Box.Style.WritingMode : default);
    }

    [Fact]
    public void Counters_and_quotes_in_generated_content_count_again_after_an_insertion_before_them()
    {
        var page = new LayoutHarness();
        var counted = BlockStyle with { CounterIncrement = [new CounterChange("n", 1)] };
        var before = ComputedStyle.Initial with
        {
            Content = [new QuoteContent(QuoteKind.Open), new CounterContent("n", null, ListStyleType.Decimal), new QuoteContent(QuoteKind.Close)],
        };
        page.AddText(page.Add(page.Body, "p", BlockStyle), "plain");
        for (var i = 0; i < 3; i++)
        {
            var heading = page.Add(page.Body, "h2", counted);
            heading.StyleData = new ElementStyle(counted, before);
        }

        Build(page);
        var inserted = page.Element("h2", counted);
        inserted.StyleData = new ElementStyle(counted, before with { Content = [new QuoteContent(QuoteKind.Open)] });
        page.Body.InsertBefore(inserted, page.Body.FirstChild);
        var (root, _) = Build(page);

        var texts = GeneratedTexts(root);
        Assert.Equal(GeneratedTexts(FullBuild(page)), texts);
        // The inserted heading opens a quote and counts: the others' numbers and quote levels follow it.
        Assert.Equal(4, texts.Count);
        Assert.Contains("2", texts[1]);
        Assert.Equal(3, texts.Skip(1).Distinct().Count());

        static List<string> GeneratedTexts(Box root) =>
            [.. Walk(root).OfType<InlineBox>().Where(box => box.Node is null).SelectMany(box => box.Children.OfType<TextBox>()).Select(text => text.Text)];
    }

    [Fact]
    public void An_element_built_around_a_kept_counting_subtree_counts_again_when_the_counters_before_it_change()
    {
        // A counter reset on the body; h2 A, then a section with h2 B and a paragraph, then h2 C (#1479). A change in the
        // paragraph builds the section again around its kept h2 B; the section then depends on the counters too, so removing
        // h2 A builds it again with B at 1.
        var page = new LayoutHarness();
        page.Body.StyleData = new ElementStyle(BlockStyle with { CounterReset = [new CounterChange("n", 0)] });
        var counted = BlockStyle with { CounterIncrement = [new CounterChange("n", 1)] };
        var before = ComputedStyle.Initial with { Content = [new CounterContent("n", null, ListStyleType.Decimal)] };
        Element Heading(Node parent)
        {
            var heading = page.Add(parent, "h2", counted);
            heading.StyleData = new ElementStyle(counted, before);
            return heading;
        }

        var first = Heading(page.Body);
        var section = page.Add(page.Body, "section", BlockStyle);
        Heading(section);
        var text = page.AddText(page.Add(section, "p", BlockStyle), "x");
        Heading(page.Body);
        Build(page);

        text.Data = "changed";
        Build(page);
        page.Body.RemoveChild(first);
        var (root, _) = Build(page);

        var texts = GeneratedTexts(root);
        Assert.Equal(["1", "2"], texts);
        Assert.Equal(GeneratedTexts(FullBuild(page)), texts);

        static List<string> GeneratedTexts(Box root) =>
            [.. Walk(root).OfType<InlineBox>().Where(box => box.Node is null).SelectMany(box => box.Children.OfType<TextBox>()).Select(text => text.Text)];
    }

    [Fact]
    public void The_kept_boxes_of_a_hidden_element_let_go_of_the_old_tree()
    {
        var page = new LayoutHarness();
        var section = page.Add(page.Body, "div", BlockStyle);
        var hidden = page.Add(section, "p", BlockStyle);
        page.AddText(hidden, "hidden later");
        var (first, _) = Build(page);
        var kept = FirstBoxOf(first, hidden);

        // As the style engine does when the section becomes display: none.
        section.StyleData = new ElementStyle(BlockStyle with { Display = Display.None });
        section.MarkSelfLayoutDirty();
        Build(page);

        // The paragraph is not built, its boxes stay for later, but no longer point into the first tree.
        Assert.Null(kept.Parent);
        Assert.Equal("hidden later", ((TextBox)kept.Children[0]).Text);

        section.StyleData = new ElementStyle(BlockStyle);
        section.MarkSelfLayoutDirty();
        // Shown again, the section gets the paragraph's kept box back.
        var (shown, _) = Build(page);
        Assert.Same(kept, FirstBoxOf(shown, hidden));
        Assert.Same(FirstBoxOf(shown, section), kept.Parent);
    }

    [Fact]
    public void A_rebuilt_contents_element_keeps_the_tree_of_its_kept_child_intact()
    {
        var page = new LayoutHarness();
        var contents = page.Add(page.Body, "div", BlockStyle with { Display = Display.Contents });
        var child = page.Add(contents, "section", BlockStyle);
        var grandchild = page.Add(child, "p", BlockStyle);
        page.AddText(grandchild, "kept");
        var (first, _) = Build(page);

        // Text directly in the contents element: it is built again, its child is kept.
        page.AddText(contents, "new");
        AssertParents(Build(page).Root);
        page.AddText(contents, "newer");
        var (third, _) = Build(page);

        Assert.Same(FirstBoxOf(first, child), FirstBoxOf(third, child));
        Assert.Same(FirstBoxOf(third, child), FirstBoxOf(third, grandchild).Parent);
        AssertParents(third);
        Assert.Equal(Shape(FullBuild(page)), Shape(third));
    }

    [Fact]
    public void A_slotted_element_keeps_the_parents_of_its_boxes()
    {
        var page = new LayoutHarness();
        var host = page.Add(page.Body, "div", BlockStyle);
        var slotted = page.Add(host, "section", BlockStyle);
        var inner = page.Add(slotted, "p", BlockStyle);
        page.AddText(inner, "slotted");
        var shadow = host.AttachShadow(ShadowRootMode.Open);
        var wrapper = page.Add(shadow, "div", BlockStyle);
        page.Add(wrapper, "slot", ComputedStyle.Initial with { Display = Display.Contents });
        var other = page.AddText(page.Add(page.Body, "p", BlockStyle), "other");
        Build(page);

        // The host and its slot are built again on every build; the slotted element keeps its boxes.
        other.Data = "changed";
        var (second, _) = Build(page);
        AssertParents(second);
        var keptBox = FirstBoxOf(second, slotted);
        other.Data = "changed again";
        var (third, _) = Build(page);

        Assert.Equal("slot", slotted.AssignedSlot?.LocalName);
        Assert.Same(keptBox, FirstBoxOf(third, slotted));
        Assert.Same(FirstBoxOf(third, slotted), FirstBoxOf(third, inner).Parent);
        AssertParents(third);
        Assert.Equal(Shape(FullBuild(page)), Shape(third));
    }

    // Every box is the parent of the boxes in its list.
    private static void AssertParents(Box root)
    {
        foreach (var box in Walk(root))
        {
            foreach (var child in box.Children)
            {
                Assert.Same(box, child.Parent);
            }
        }
    }

    // The tree as text: box types, nodes and texts in tree order.
    private static List<string> Shape(Box root) =>
        [.. Walk(root).Select(box => $"{box.GetType().Name} {box.Node?.NodeName} {(box as TextBox)?.Text}")];

    // The last build's tree: a box of the new tree that is not in it was built new.
    private BlockContainerBox? _previous;

    private (BlockContainerBox Root, int Built) Build(LayoutHarness page)
    {
        var fonts = new FixedAdvanceFontSystem();
        var root = new BoxTreeBuilder(page.Images, fonts, new FixedAdvanceShaper(fonts)).Build(page.Document);
        var previous = new HashSet<Box>(_previous is null ? [] : Walk(_previous), ReferenceEqualityComparer.Instance);
        _previous = root;
        return (root, Walk(root).Count(box => !previous.Contains(box)));
    }

    // The tree a build without kept boxes gives.
    private BlockContainerBox FullBuild(LayoutHarness page)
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

    private static Box FirstBoxOf(BlockContainerBox root, Node node) => Walk(root).First(box => box.Node == node);

    private static IEnumerable<Box> Walk(Box box) => box.Children.SelectMany(Walk).Prepend(box);
}
