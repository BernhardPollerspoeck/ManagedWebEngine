using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Dom.Tests;

public sealed class TreeMutationTests
{
    [Fact]
    public void AppendChild_links_parent_and_siblings()
    {
        var document = TestDocuments.Create();
        var div = document.CreateElement("div");
        var a = document.CreateTextNode("a");
        var b = document.CreateElement("span");
        div.AppendChild(a);
        div.AppendChild(b);

        Assert.Same(div, a.ParentNode);
        Assert.Same(div, b.ParentElement);
        Assert.Same(a, div.FirstChild);
        Assert.Same(b, div.LastChild);
        Assert.Same(b, a.NextSibling);
        Assert.Same(a, b.PreviousSibling);
        Assert.Equal(2, div.ChildNodes.Count);
        Assert.Equal([a, b], TestDocuments.Children(div));
    }

    [Fact]
    public void InsertBefore_inserts_at_reference_child()
    {
        var document = TestDocuments.Create();
        var div = document.CreateElement("div");
        var a = div.AppendChild(document.CreateElement("a"));
        var c = div.AppendChild(document.CreateElement("c"));
        var b = div.InsertBefore(document.CreateElement("b"), c);
        var first = div.InsertBefore(document.CreateElement("first"), a);

        Assert.Equal([first, a, b, c], TestDocuments.Children(div));
    }

    [Fact]
    public void Inserting_a_node_with_a_parent_moves_it()
    {
        var document = TestDocuments.Create();
        var one = document.CreateElement("div");
        var two = document.CreateElement("div");
        var child = one.AppendChild(document.CreateElement("p"));

        two.AppendChild(child);

        Assert.False(one.HasChildNodes);
        Assert.Equal(0, one.ChildNodes.Count);
        Assert.Same(two, child.ParentNode);
    }

    [Fact]
    public void Inserting_a_fragment_moves_its_children()
    {
        var document = TestDocuments.Create();
        var div = document.CreateElement("div");
        var end = div.AppendChild(document.CreateElement("end"));
        var fragment = document.CreateDocumentFragment();
        var a = fragment.AppendChild(document.CreateElement("a"));
        var b = fragment.AppendChild(document.CreateTextNode("b"));

        div.InsertBefore(fragment, end);

        Assert.Equal([a, b, end], TestDocuments.Children(div));
        Assert.False(fragment.HasChildNodes);
    }

    [Fact]
    public void RemoveChild_unlinks_and_Remove_without_parent_does_nothing()
    {
        var document = TestDocuments.Create();
        var div = document.CreateElement("div");
        var a = div.AppendChild(document.CreateElement("a"));
        var b = div.AppendChild(document.CreateElement("b"));
        var c = div.AppendChild(document.CreateElement("c"));

        div.RemoveChild(b);
        a.Remove();
        a.Remove();

        Assert.Equal([c], TestDocuments.Children(div));
        Assert.Null(b.ParentNode);
        Assert.Null(b.NextSibling);
        Assert.Null(b.PreviousSibling);
        Assert.Null(c.PreviousSibling);
    }

    [Fact]
    public void ReplaceChild_swaps_the_node_in_place()
    {
        var document = TestDocuments.Create();
        var div = document.CreateElement("div");
        var a = div.AppendChild(document.CreateElement("a"));
        var old = div.AppendChild(document.CreateElement("old"));
        var c = div.AppendChild(document.CreateElement("c"));
        var replacement = document.CreateElement("new");

        var returned = div.ReplaceChild(replacement, old);

        Assert.Same(old, returned);
        Assert.Equal([a, replacement, c], TestDocuments.Children(div));
        Assert.Null(old.ParentNode);
    }

    [Fact]
    public void Errors_use_the_standard_error_names()
    {
        var document = TestDocuments.Create();
        var div = document.CreateElement("div");
        var child = div.AppendChild(document.CreateElement("span"));
        var text = document.CreateTextNode("t");

        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => child.AppendChild(div)).Name);
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => div.AppendChild(div)).Name);
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => text.AppendChild(document.CreateElement("b"))).Name);
        Assert.Equal("NotFoundError", Assert.Throws<DomException>(() => document.CreateElement("x").RemoveChild(child)).Name);
        Assert.Equal("NotFoundError", Assert.Throws<DomException>(() => div.InsertBefore(text, document.CreateElement("x"))).Name);
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => div.AppendChild(TestDocuments.Create())).Name);
    }

    [Fact]
    public void Document_allows_one_element_one_doctype_and_no_text()
    {
        var document = TestDocuments.Create();
        var doctype = document.CreateDocumentType("html", "", "");
        var html = document.CreateElement("html");
        document.AppendChild(html);

        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => document.AppendChild(document.CreateElement("x"))).Name);
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => document.AppendChild(document.CreateTextNode("t"))).Name);
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => document.AppendChild(doctype)).Name);
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => html.AppendChild(doctype)).Name);

        document.InsertBefore(doctype, html);
        document.AppendChild(document.CreateComment("c"));

        Assert.Same(doctype, document.Doctype);
        Assert.Same(html, document.DocumentElement);
        Assert.Same(html, document.ReplaceChild(document.CreateElement("other"), html));
    }

    [Fact]
    public void Adopting_a_node_from_another_document_changes_its_node_document()
    {
        var one = TestDocuments.Create();
        var two = TestDocuments.Create();
        var div = one.CreateElement("div");
        var text = div.AppendChild(one.CreateTextNode("x"));
        var target = two.CreateElement("body");

        target.AppendChild(div);

        Assert.Same(two, div.NodeDocument);
        Assert.Same(two, text.NodeDocument);
        Assert.Same(two, text.OwnerDocument);
        Assert.Null(two.OwnerDocument);
        Assert.Same(two, two.NodeDocument);
    }

    [Fact]
    public void TextContent_reads_descendant_text_and_setter_replaces_children()
    {
        var document = TestDocuments.Create();
        var div = document.CreateElement("div");
        div.AppendChild(document.CreateTextNode("a"));
        var span = div.AppendChild(document.CreateElement("span"));
        span.AppendChild(document.CreateTextNode("b"));
        div.AppendChild(document.CreateComment("ignored"));

        Assert.Equal("ab", div.TextContent);

        div.TextContent = "new";

        var only = Assert.IsType<Text>(Assert.Single(TestDocuments.Children(div)));
        Assert.Equal("new", only.Data);
        Assert.Null(document.TextContent);
    }

    [Fact]
    public void Contains_and_IsConnected_follow_the_tree()
    {
        var (document, html, _, body) = TestDocuments.CreateHtml();
        var p = document.CreateElement("p");

        Assert.False(p.IsConnected);
        body.AppendChild(p);
        Assert.True(p.IsConnected);
        Assert.True(html.Contains(p));
        Assert.True(p.Contains(p));
        Assert.False(p.Contains(html));
        Assert.False(p.Contains(null));
    }

    [Fact]
    public void Document_finds_head_body_and_title()
    {
        var (document, _, head, body) = TestDocuments.CreateHtml();
        var title = head.AppendChild(document.CreateElement("title"));
        title.AppendChild(document.CreateTextNode("  Hello \n  world "));

        Assert.Same(head, document.Head);
        Assert.Same(body, document.Body);
        Assert.Equal("Hello world", document.Title);
    }

    [Fact]
    public void CharacterData_edits_its_data()
    {
        var document = TestDocuments.Create();
        var text = document.CreateTextNode("hello");

        text.AppendData(" world");
        text.ReplaceData(0, 5, "goodbye");

        Assert.Equal("goodbye world", text.Data);
        Assert.Equal(13, text.Length);
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => text.ReplaceData(99, 0, "x")).Name);
    }

    [Fact]
    public void Template_contents_live_in_an_inert_document()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var template = Assert.IsType<TemplateElement>(document.CreateElement("template"));
        body.AppendChild(template);
        var inner = template.Content.AppendChild(template.Content.NodeDocument.CreateElement("p"));

        Assert.NotSame(document, template.Content.NodeDocument);
        Assert.Same(template.Content, inner.ParentNode);
        Assert.False(template.HasChildNodes);
    }

    [Fact]
    public void Node_names_follow_the_standard()
    {
        var document = TestDocuments.Create();

        Assert.Equal("#document", document.NodeName);
        Assert.Equal("DIV", document.CreateElement("Div").NodeName);
        Assert.Equal("div", document.CreateElement("Div").LocalName);
        Assert.Equal("svg:rect", document.CreateElementNS(Namespaces.Svg, "svg:rect").TagName);
        Assert.Equal("#text", document.CreateTextNode("x").NodeName);
        Assert.Equal("#comment", document.CreateComment("x").NodeName);
        Assert.Equal("#document-fragment", document.CreateDocumentFragment().NodeName);
        Assert.Equal("html", document.CreateDocumentType("html", "", "").NodeName);
        Assert.Equal(NodeType.ProcessingInstruction, document.CreateProcessingInstruction("xml-stylesheet", "x").NodeType);
        Assert.Equal("InvalidCharacterError", Assert.Throws<DomException>(() => document.CreateElement("a b")).Name);
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => document.CreateElementNS(null, "svg:rect")).Name);
    }
}
