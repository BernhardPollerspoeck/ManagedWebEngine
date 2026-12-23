using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Dom.Tests;

public sealed class ElementStateTests
{
    [Fact]
    public void A_new_element_has_no_state()
    {
        var document = TestDocuments.Create();

        Assert.Equal(ElementState.None, document.CreateElement("a").State);
    }

    [Fact]
    public void Setting_a_state_marks_the_element_state_dirty_and_its_ancestors()
    {
        var (document, html, _, body) = TestDocuments.CreateHtml();
        var a = (Element)body.AppendChild(document.CreateElement("a"));
        ClearAll(document);

        a.SetState(ElementState.Hover, on: true);

        Assert.Equal(ElementState.Hover, a.State);
        Assert.Equal(NodeFlags.StateStyleDirty, a.Flags);
        Assert.Equal(NodeFlags.ChildStyleDirty, body.Flags);
        Assert.Equal(NodeFlags.ChildStyleDirty, html.Flags);
        Assert.Equal(NodeFlags.ChildStyleDirty, document.Flags);
    }

    [Fact]
    public void States_combine_and_clear_one_by_one()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();

        body.SetState(ElementState.Focus | ElementState.FocusVisible, on: true);
        body.SetState(ElementState.FocusWithin, on: true);
        body.SetState(ElementState.FocusVisible, on: false);

        Assert.Equal(ElementState.Focus | ElementState.FocusWithin, body.State);
        Assert.Equal(ElementState.None, document.DocumentElement!.State);
    }

    [Fact]
    public void Setting_an_unchanged_state_marks_nothing()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        body.SetState(ElementState.Active, on: true);
        ClearAll(document);

        body.SetState(ElementState.Active, on: true);
        body.SetState(ElementState.Hover, on: false);

        Assert.Equal(NodeFlags.None, body.Flags);
        Assert.Equal(NodeFlags.None, document.Flags);
    }

    [Fact]
    public void Clearing_the_style_flags_clears_the_state_flag()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        body.ClearLayoutFlags();
        body.SetState(ElementState.Hover, on: true);

        body.ClearStyleFlags();

        Assert.Equal(NodeFlags.None, body.Flags);
        Assert.Equal(ElementState.Hover, body.State);
    }

    private static void ClearAll(Node node)
    {
        node.ClearStyleFlags();
        node.ClearLayoutFlags();
        if (node is Document document)
        {
            document.ClearLayoutDirty();
        }

        foreach (var child in node.ChildNodes)
        {
            ClearAll(child);
        }
    }
}
