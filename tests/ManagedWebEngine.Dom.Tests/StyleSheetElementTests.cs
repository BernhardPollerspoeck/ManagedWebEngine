using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Dom.Tests;

/// <summary>The document keeps its style and link elements as they are inserted and removed (#1616).</summary>
public sealed class StyleSheetElementTests
{
    [Fact]
    public void Style_and_link_elements_are_kept_in_tree_order_as_they_are_inserted_and_removed()
    {
        var (document, _, head, body) = TestDocuments.CreateHtml();
        var link = head.AppendChild(document.CreateElement("link"));
        var late = body.AppendChild(document.CreateElement("style"));

        // A subtree with a style element, inserted before the others: found without a walk, in tree order.
        var wrapper = document.CreateElement("div");
        var early = wrapper.AppendChild(document.CreateElement("style"));
        head.InsertBefore(wrapper, link);
        Assert.Equal([early, link, late], document.StyleSheetElements());

        body.RemoveChild(late);
        head.RemoveChild(wrapper);
        Assert.Equal([link], document.StyleSheetElements());
    }

    [Fact]
    public void Style_elements_outside_the_document_tree_are_not_kept()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var detached = document.CreateElement("div");
        detached.AppendChild(document.CreateElement("style"));
        var host = document.CreateElement("div");
        body.AppendChild(host);
        var root = host.AttachShadow(ShadowRootMode.Open);
        root.AppendChild(document.CreateElement("style"));
        var svg = body.AppendChild(document.CreateElementNS(Namespaces.Svg, "style"));

        Assert.Empty(document.StyleSheetElements());
        body.RemoveChild(svg);
    }
}
