using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Dom.Tests;

public sealed class ChangeNotificationTests
{
    [Fact]
    public void Inserting_a_child_marks_the_child_subtree_dirty_the_parent_child_list_dirty_ancestors_and_layout()
    {
        var (document, html, _, body) = TestDocuments.CreateHtml();
        ClearAll(document);

        var p = body.AppendChild(document.CreateElement("p"));

        // Only the new node is restyled; the style engine adds the parent and its other children for structural rules (#1615).
        Assert.True(p.Flags.HasFlag(NodeFlags.SubtreeStyleDirty));
        Assert.False(body.Flags.HasFlag(NodeFlags.SubtreeStyleDirty));
        Assert.True(body.Flags.HasFlag(NodeFlags.ChildListStyleDirty));
        Assert.True(body.Flags.HasFlag(NodeFlags.ChildStyleDirty));
        Assert.True(html.Flags.HasFlag(NodeFlags.ChildStyleDirty));
        Assert.True(document.Flags.HasFlag(NodeFlags.ChildStyleDirty));
        Assert.True(document.Flags.HasFlag(NodeFlags.LayoutDirty));
    }

    [Fact]
    public void Attribute_changes_mark_style_dirty_by_kind()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var p = document.CreateElement("p");
        body.AppendChild(p);
        ClearAll(document);

        // The element records what changed; the style engine decides what to restyle (#1615).
        p.SetAttribute("title", "x");
        Assert.Equal(NodeFlags.AttributeStyleDirty | NodeFlags.SelfLayoutDirty, p.Flags);
        Assert.Equal(["title"], p.ChangedAttributes!);
        Assert.True(body.Flags.HasFlag(NodeFlags.ChildStyleDirty));
        Assert.True(document.Flags.HasFlag(NodeFlags.LayoutDirty));

        foreach (var name in new[] { "id", "class", "style" })
        {
            ClearAll(document);
            p.ClearChangedAttributes();
            p.SetAttribute(name, "v");
            Assert.Equal(NodeFlags.AttributeStyleDirty | NodeFlags.SelfLayoutDirty, p.Flags);
            Assert.Equal([name], p.ChangedAttributes!);
            if (name == "id")
            {
                Assert.Equal(["v"], p.ChangedIds!);
            }
            else if (name == "class")
            {
                Assert.Equal(["v"], p.ChangedClasses!);
            }
        }
    }

    [Fact]
    public void A_class_change_records_the_added_and_removed_classes()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var p = document.CreateElement("p");
        p.SetAttribute("class", "a b");
        p.SetAttribute("id", "one");
        body.AppendChild(p);
        p.ClearChangedAttributes();

        p.SetAttribute("class", "b c");
        p.SetAttribute("id", "two");

        Assert.Equal(["a", "c"], p.ChangedClasses!);
        Assert.Equal(["one", "two"], p.ChangedIds!);

        // The same classes in another order change no class, only the attribute's value.
        p.ClearChangedAttributes();
        p.SetAttribute("class", "c b");
        Assert.Null(p.ChangedClasses);
        Assert.Equal(["class"], p.ChangedAttributes!);
    }

    [Fact]
    public void Text_changes_mark_only_layout_dirty()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var text = (Text)body.AppendChild(document.CreateTextNode("a"));
        ClearAll(document);

        text.Data = "b";

        // No style flags: the text node's boxes are built again, and the boxes of its ancestors around them (#1478).
        Assert.Equal(NodeFlags.SelfLayoutDirty, text.Flags);
        Assert.Equal(NodeFlags.ChildLayoutDirty, body.Flags);
        Assert.Equal(NodeFlags.LayoutDirty | NodeFlags.ChildLayoutDirty, document.Flags);
    }

    [Fact]
    public void Clearing_flags_resets_them()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        body.MarkStyleDirty();
        body.ClearStyleFlags();
        body.ClearLayoutFlags();
        document.ClearLayoutDirty();
        document.ClearStyleFlags();
        document.ClearLayoutFlags();

        Assert.Equal(NodeFlags.None, body.Flags);
        Assert.Equal(NodeFlags.None, document.Flags);

        document.MarkLayoutDirty();
        Assert.Equal(NodeFlags.LayoutDirty, document.Flags);
    }

    [Fact]
    public void Image_source_changes_of_html_img_elements_are_reported()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var changed = new List<string>();
        document.ImageSourceChanged = element => changed.Add(element.LocalName + " " + element.GetAttribute("src"));
        var img = (Element)body.AppendChild(document.CreateElement("img"));
        var div = (Element)body.AppendChild(document.CreateElement("div"));

        img.SetAttribute("src", "a.png");
        img.SetAttribute("alt", "not a source");
        img.SetAttribute("srcset", "b.png 2x");
        div.SetAttribute("src", "c.png");
        img.RemoveAttribute("src");

        Assert.Equal(["img a.png", "img a.png", "img "], changed);
    }

    [Fact]
    public void Iframes_entering_and_leaving_the_document_tree_and_their_source_changes_are_reported()
    {
        // #1380: insertions and removals of the document tree only (a subtree is reported once, at its root); src changes only
        // without srcdoc, which wins.
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var seen = new List<string>();
        document.FrameInserted = node => seen.Add("inserted " + node.NodeName.ToLowerInvariant());
        document.FrameRemoved = node => seen.Add("removed " + node.NodeName.ToLowerInvariant());
        document.FrameSourceChanged = iframe => seen.Add("source " + iframe.GetAttribute("src") + " " + iframe.GetAttribute("srcdoc"));
        var wrap = document.CreateElement("div");
        var iframe = (Element)wrap.AppendChild(document.CreateElement("iframe"));
        iframe.SetAttribute("src", "detached.html");

        body.AppendChild(wrap);
        iframe.SetAttribute("src", "a.html");
        iframe.SetAttribute("srcdoc", "<p>x");
        iframe.SetAttribute("src", "ignored.html");
        iframe.RemoveAttribute("srcdoc");
        body.AppendChild(document.CreateTextNode("text"));
        body.RemoveChild(wrap);
        iframe.SetAttribute("src", "removed.html");

        Assert.Equal(["inserted div", "source a.html ", "source a.html <p>x", "source ignored.html ", "removed div"], seen);
    }

    [Fact]
    public void Listener_is_called_after_each_mutation()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var listener = new RecordingListener();
        document.MutationListener = listener;

        var a = body.AppendChild(document.CreateElement("a"));
        var text = (Text)body.AppendChild(document.CreateTextNode("t"));
        ((Element)a).SetAttribute("href", "x");
        ((Element)a).SetAttribute("href", "y");
        text.AppendData("u");
        body.RemoveChild(a);

        Assert.Equal(
        [
            "children BODY +A -- prev=- next=-",
            "children BODY +#text -- prev=A next=-",
            "attribute a href old=null",
            "attribute a href old=x",
            "data #text old=t",
            "children BODY +- -A prev=- next=#text",
        ], listener.Events);
    }

    [Fact]
    public void Listener_sees_the_finished_mutation()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        Node? seenParent = null;
        document.MutationListener = new CallbackListener(added => seenParent = added.ParentNode);

        body.AppendChild(document.CreateElement("p"));

        Assert.Same(body, seenParent);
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

    private sealed class CallbackListener(Action<Node> onAdded) : IDomMutationListener
    {
        public void ChildrenChanged(Node parent, Node? addedOrNull, Node? removedOrNull, Node? previousSibling, Node? nextSibling)
        {
            if (addedOrNull is not null)
            {
                onAdded(addedOrNull);
            }
        }

        public void AttributeChanged(Element element, string? namespaceUri, string localName, string? oldValue)
        {
        }

        public void CharacterDataChanged(CharacterData node, string oldValue)
        {
        }
    }
}
