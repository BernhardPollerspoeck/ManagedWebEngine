using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Dom.Tests;

/// <summary>Node.CloneNode and the Document.Title setter, which the script bindings call.</summary>
public sealed class CloneAndTitleTests
{
    [Fact]
    public void A_shallow_clone_copies_the_element_and_its_attributes_but_no_children()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var div = document.CreateElement("div");
        div.SetAttribute("id", "x");
        div.SetAttribute("class", "a b");
        div.AppendChild(document.CreateTextNode("text"));
        body.AppendChild(div);

        var clone = Assert.IsType<Element>(div.CloneNode());

        Assert.NotSame(div, clone);
        Assert.Equal(("div", "x", 2), (clone.LocalName, clone.Id, clone.ClassList.Count));
        Assert.Null(clone.ParentNode);
        Assert.False(clone.HasChildNodes);
        Assert.Same(div, document.GetElementById("x"));
    }

    [Fact]
    public void A_deep_clone_copies_the_subtree_and_template_contents()
    {
        var document = TestDocuments.Create();
        var div = document.CreateElement("div");
        var span = div.AppendChild(document.CreateElement("span"));
        span.AppendChild(document.CreateTextNode("inner"));
        div.AppendChild(document.CreateComment("c"));
        var template = (TemplateElement)div.AppendChild(document.CreateElement("template"));
        template.Content.AppendChild(document.CreateElement("b"));

        var clone = (Element)div.CloneNode(deep: true);

        Assert.Equal(3, clone.ChildNodes.Count);
        Assert.Equal("inner", clone.FirstChild!.TextContent);
        Assert.NotSame(span, clone.FirstChild);
        Assert.IsType<Comment>(clone.FirstChild!.NextSibling);
        var templateClone = Assert.IsType<TemplateElement>(clone.LastChild);
        Assert.Equal("b", Assert.IsType<Element>(templateClone.Content.FirstChild).LocalName);
        Assert.NotSame(template.Content.FirstChild, templateClone.Content.FirstChild);
    }

    [Fact]
    public void Setting_the_title_changes_the_first_title_or_appends_one_to_the_head()
    {
        var (document, _, head, _) = TestDocuments.CreateHtml();

        document.Title = "First";
        var title = Assert.IsType<Element>(head.FirstChild);
        Assert.Equal(("title", "First"), (title.LocalName, document.Title));

        document.Title = "  Second   title ";
        Assert.Same(title, head.FirstChild);
        Assert.Single(TestDocuments.Children(head));
        Assert.Equal("Second title", document.Title);
    }

    [Fact]
    public void Setting_the_title_without_a_head_does_nothing()
    {
        var document = TestDocuments.Create();
        document.AppendChild(document.CreateElement("html"));

        document.Title = "ignored";

        Assert.Equal(string.Empty, document.Title);
        Assert.False(document.DocumentElement!.HasChildNodes);
    }
}
