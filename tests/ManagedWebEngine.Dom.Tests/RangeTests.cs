using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Dom.Tests;

/// <summary>
/// Live ranges (#1383): the DOM standard's live range steps of insert, remove, replace data, split text and normalize, the
/// range operations and the document's selection.
/// </summary>
public sealed class RangeTests
{
    [Fact]
    public void Insertion_before_the_range_moves_its_offsets_and_after_it_does_not()
    {
        var (document, body, a, b) = TwoParagraphs();
        var range = new Range(document);
        range.SetStart(body, 1);
        range.SetEnd(body, 2);

        body.InsertBefore(document.CreateElement("hr"), a);
        Assert.Equal((body, 2, body, 3), Points(range));

        body.AppendChild(document.CreateElement("hr"));
        Assert.Equal((body, 2, body, 3), Points(range));

        // An insertion at the boundary point itself leaves it before the new child.
        body.InsertBefore(document.CreateElement("hr"), b);
        Assert.Equal((body, 2, body, 4), Points(range));
    }

    [Fact]
    public void Removing_a_node_that_holds_a_boundary_point_moves_the_point_to_its_parent()
    {
        var (document, body, a, b) = TwoParagraphs();
        var range = new Range(document);
        range.SetStart(a.FirstChild!, 2);
        range.SetEnd(b.FirstChild!, 3);

        body.RemoveChild(a);
        Assert.Equal((body, 0, b.FirstChild!, 3), Points(range));

        body.RemoveChild(b);
        Assert.Equal((body, 0, body, 0), Points(range));
        Assert.True(range.Collapsed);
    }

    [Fact]
    public void Replacing_data_moves_offsets_inside_and_after_the_changed_part()
    {
        var (document, _, a, _) = TwoParagraphs();
        var text = (Text)a.FirstChild!;
        var range = new Range(document);
        range.SetStart(text, 1);
        range.SetEnd(text, 5);

        // A point inside the replaced part moves to its start, a point after it by the change in length.
        text.ReplaceData(0, 1, "XYZ");
        Assert.Equal((text, 0, text, 7), Points(range));

        text.ReplaceData(2, 3, string.Empty);
        Assert.Equal((text, 0, text, 4), Points(range));

        text.Data = "new";
        Assert.Equal((text, 0, text, 0), Points(range));
    }

    [Fact]
    public void Split_text_moves_points_after_the_offset_into_the_new_node()
    {
        var (document, _, a, _) = TwoParagraphs();
        var text = (Text)a.FirstChild!;
        var range = new Range(document);
        range.SetStart(text, 1);
        range.SetEnd(text, 4);

        var tail = text.SplitText(2);

        Assert.Equal("al", text.Data);
        Assert.Equal("pha", tail.Data);
        Assert.Equal((text, 1, tail, 2), Points(range));
        Assert.Equal("lph", range.ToString());
    }

    [Fact]
    public void Normalize_merges_adjacent_text_and_keeps_the_points_on_the_same_characters()
    {
        var document = TestDocuments.Create();
        var div = document.CreateElement("div");
        document.AppendChild(div);
        var first = document.CreateTextNode("ab");
        var second = document.CreateTextNode("cd");
        div.AppendChild(first);
        div.AppendChild(document.CreateTextNode(string.Empty));
        div.AppendChild(second);
        var range = new Range(document);
        range.SetStart(div, 2);
        range.SetEnd(second, 1);

        div.Normalize();

        Assert.Equal(1, div.ChildNodes.Count);
        Assert.Equal("abcd", first.Data);
        Assert.Equal((first, 2, first, 3), Points(range));
    }

    [Fact]
    public void Extract_and_delete_take_the_contents_out_and_collapse_the_range()
    {
        var (document, body, a, b) = TwoParagraphs();
        var range = new Range(document);
        range.SetStart(a.FirstChild!, 2);
        range.SetEnd(b.FirstChild!, 2);

        var fragment = range.ExtractContents();

        Assert.Equal("phabe", fragment.TextContent);
        Assert.Equal("al", a.TextContent);
        Assert.Equal("ta", b.TextContent);
        Assert.True(range.Collapsed);
        Assert.Equal((body, 1), (range.StartContainer, range.StartOffset));

        range.SelectNodeContents(body);
        Assert.Equal("alta", range.ToString());
        Assert.Equal("alta", range.CloneContents().TextContent);
        range.DeleteContents();
        Assert.Equal(0, body.ChildNodes.Count);
    }

    [Fact]
    public void Insert_node_splits_text_and_surround_contents_wraps_the_range()
    {
        var (document, _, a, _) = TwoParagraphs();
        var range = new Range(document);
        range.SetStart(a.FirstChild!, 1);
        range.SetEnd(a.FirstChild!, 3);

        var b = document.CreateElement("b");
        range.SurroundContents(b);

        Assert.Equal("lp", b.TextContent);
        Assert.Equal(3, a.ChildNodes.Count);
        Assert.Equal((a, 1, a, 2), Points(range));

        var collapsed = new Range(document);
        collapsed.SetStart(a.LastChild!, 1);
        collapsed.InsertNode(document.CreateElement("i"));
        Assert.Equal(5, a.ChildNodes.Count);
        Assert.Equal("h", a.LastChild!.PreviousSibling!.PreviousSibling!.TextContent);
        Assert.Equal("i", ((Element)a.LastChild!.PreviousSibling!).LocalName);
    }

    [Fact]
    public void Compare_and_intersect_follow_tree_order()
    {
        var (document, body, a, b) = TwoParagraphs();
        var range = new Range(document);
        range.SelectNode(a);

        Assert.True(range.IntersectsNode(a));
        Assert.False(range.IntersectsNode(b));
        Assert.Equal(0, range.ComparePoint(a.FirstChild!, 1));
        Assert.Equal(1, range.ComparePoint(b, 0));
        Assert.Equal(0, range.ComparePoint(body, 0));
        Assert.Equal(-1, range.ComparePoint(document, 0));
        Assert.Equal(body, range.CommonAncestorContainer);

        var other = new Range(document);
        other.SelectNode(b);
        Assert.Equal(-1, range.CompareBoundaryPoints(Range.StartToStart, other));
        Assert.Equal(0, range.CompareBoundaryPoints(Range.StartToEnd, other));
        Assert.Equal(-1, range.CompareBoundaryPoints(Range.EndToStart, other));
        Assert.Throws<DomException>(() => range.SetStart(body, 9));
    }

    [Fact]
    public void Selection_keeps_direction_and_reports_every_change()
    {
        var (document, body, a, b) = TwoParagraphs();
        var changes = 0;
        document.SelectionChanged = () => changes++;
        var selection = document.Selection;

        selection.SetBaseAndExtent(b.FirstChild!, 2, a.FirstChild!, 1);

        Assert.Equal(SelectionDirection.Backward, selection.Direction);
        Assert.Equal((b.FirstChild, 2, a.FirstChild, 1), (selection.AnchorNode, selection.AnchorOffset, selection.FocusNode, selection.FocusOffset));
        Assert.Equal("lphabe", selection.ToString());
        Assert.Equal("Range", selection.Type);

        // A mutation inside the selection's live range changes the selection too.
        var before = changes;
        ((Text)a.FirstChild!).ReplaceData(0, 3, string.Empty);
        Assert.True(changes > before);
        Assert.Equal("habe", selection.ToString());

        selection.Collapse(body, 0);
        Assert.True(selection.IsCollapsed);
        Assert.Equal("Caret", selection.Type);
        selection.Extend(b, 1);
        Assert.Equal(SelectionDirection.Forward, selection.Direction);
        Assert.True(selection.ContainsNode(a, allowPartialContainment: false));

        selection.RemoveAllRanges();
        Assert.Equal(0, selection.RangeCount);
        Assert.Throws<DomException>(() => selection.GetRangeAt(0));
    }

    [Fact]
    public void A_user_selection_across_shadow_hosts_covers_both_hosts_in_either_direction()
    {
        var (document, body, a, b) = TwoParagraphs();
        var hostA = document.CreateElement("div");
        var hostB = document.CreateElement("div");
        body.InsertBefore(hostA, a);
        body.AppendChild(hostB);
        var inA = document.CreateTextNode("in A");
        var inB = document.CreateTextNode("in B");
        hostA.AttachShadow(ShadowRootMode.Open).AppendChild(inA);
        hostB.AttachShadow(ShadowRootMode.Open).AppendChild(inB);
        var selection = document.Selection;

        // body: hostA (0), a (1), b (2), hostB (3).
        selection.SelectAcrossTrees(inA, 1, inB, 2);
        Assert.Equal(SelectionDirection.Forward, selection.Direction);
        Assert.Equal((body, 0, body, 4), (selection.AnchorNode, selection.AnchorOffset, selection.FocusNode, selection.FocusOffset));
        Assert.Equal("alphabeta", selection.ToString());

        selection.SelectAcrossTrees(inB, 2, inA, 1);
        Assert.Equal(SelectionDirection.Backward, selection.Direction);
        Assert.Equal((body, 4, body, 0), (selection.AnchorNode, selection.AnchorOffset, selection.FocusNode, selection.FocusOffset));
        Assert.Equal("alphabeta", selection.ToString());

        // One end in the document tree stays where it is.
        selection.SelectAcrossTrees(b.FirstChild!, 2, inA, 1);
        Assert.Equal(SelectionDirection.Backward, selection.Direction);
        Assert.Equal((b.FirstChild, 2, body, 0), (selection.AnchorNode, selection.AnchorOffset, selection.FocusNode, selection.FocusOffset));
        Assert.Equal("alphabe", selection.ToString());

        selection.SelectAcrossTrees(a.FirstChild!, 1, inB, 0);
        Assert.Equal(SelectionDirection.Forward, selection.Direction);
        Assert.Equal((a.FirstChild, 1, body, 4), (selection.AnchorNode, selection.AnchorOffset, selection.FocusNode, selection.FocusOffset));
        Assert.Equal("lphabeta", selection.ToString());
    }

    private static (Document Document, Element Body, Element A, Element B) TwoParagraphs()
    {
        var document = TestDocuments.Create();
        var body = document.CreateElement("body");
        document.AppendChild(body);
        var a = document.CreateElement("p");
        a.AppendChild(document.CreateTextNode("alpha"));
        var b = document.CreateElement("p");
        b.AppendChild(document.CreateTextNode("beta"));
        body.AppendChild(a);
        body.AppendChild(b);
        return (document, body, a, b);
    }

    private static (Node, int, Node, int) Points(Range range) =>
        (range.StartContainer, range.StartOffset, range.EndContainer, range.EndOffset);
}
