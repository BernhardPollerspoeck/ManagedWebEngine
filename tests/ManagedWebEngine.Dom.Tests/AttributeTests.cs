using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Dom.Tests;

public sealed class AttributeTests
{
    [Fact]
    public void SetAttribute_adds_and_changes_values_in_insertion_order()
    {
        var element = TestDocuments.Create().CreateElement("div");
        element.SetAttribute("title", "a");
        element.SetAttribute("lang", "de");
        element.SetAttribute("TITLE", "b");

        Assert.Equal(2, element.Attributes.Count);
        Assert.Equal("title", element.Attributes[0].LocalName);
        Assert.Equal("b", element.GetAttribute("title"));
        Assert.Equal("de", element.GetAttribute("LANG"));
        Assert.True(element.HasAttribute("lang"));
        Assert.Null(element.GetAttribute("missing"));
    }

    [Fact]
    public void RemoveAttribute_reports_whether_it_removed()
    {
        var element = TestDocuments.Create().CreateElement("div");
        element.SetAttribute("a", "1");
        element.SetAttribute("b", "2");

        Assert.True(element.RemoveAttribute("a"));
        Assert.False(element.RemoveAttribute("a"));
        Assert.Equal("b", Assert.Single(Enumerate(element.Attributes)).LocalName);
    }

    [Fact]
    public void Namespaced_attributes_keep_prefix_and_namespace()
    {
        var element = TestDocuments.Create().CreateElementNS(Namespaces.Svg, "use");
        element.SetAttributeNS(Namespaces.XLink, "xlink:href", "#a");
        element.SetAttributeNS(Namespaces.XLink, "xlink:href", "#b");

        var attribute = Assert.Single(Enumerate(element.Attributes));
        Assert.Equal("xlink:href", attribute.QualifiedName);
        Assert.Equal(Namespaces.XLink, attribute.NamespaceUri);
        Assert.Equal("#b", element.GetAttributeNS(Namespaces.XLink, "href"));
        Assert.Equal("#b", element.GetAttribute("xlink:href"));
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => element.SetAttributeNS(null, "x:y", "v")).Name);
        Assert.Equal("InvalidCharacterError", Assert.Throws<DomException>(() => element.SetAttribute("a=b", "v")).Name);
    }

    [Fact]
    public void Id_and_class_are_cached_and_interned()
    {
        var element = TestDocuments.Create().CreateElement("div");
        element.SetAttribute("id", new string("main".ToCharArray()));
        element.SetAttribute("class", "  a b\ta  c ");

        Assert.Equal("main", element.Id);
        Assert.Same(DomNames.Intern("main"), element.Id);
        Assert.Equal(3, element.ClassList.Count);
        Assert.Equal("a", element.ClassList[0]);
        Assert.True(element.ClassList.Contains("c"));
        Assert.False(element.ClassList.Contains("A"));

        element.RemoveAttribute("class");
        element.RemoveAttribute("id");

        Assert.Equal(0, element.ClassList.Count);
        Assert.Null(element.Id);
    }

    [Fact]
    public void GetElementById_follows_attribute_changes_and_tree_order()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var first = document.CreateElement("p");
        var second = document.CreateElement("p");
        second.SetAttribute("id", "x");
        body.AppendChild(first);
        body.AppendChild(second);

        Assert.Same(second, document.GetElementById("x"));

        first.SetAttribute("id", "x");
        Assert.Same(first, document.GetElementById("x"));

        body.RemoveChild(first);
        Assert.Same(second, document.GetElementById("x"));

        second.SetAttribute("id", "y");
        Assert.Null(document.GetElementById("x"));
        Assert.Same(second, document.GetElementById("y"));
    }

    [Fact]
    public void Well_known_names_are_interned_constants()
    {
        var element = TestDocuments.Create().CreateElement("DIV");

        Assert.Same(HtmlNames.Div, element.LocalName);
        Assert.Same(HtmlNames.Img, DomNames.Intern(new string("img".ToCharArray())));
        Assert.Same(DomNames.Intern(new string("my-element".ToCharArray())), DomNames.Intern(new string("my-element".ToCharArray())));
        Assert.True(element.IsHtml);
    }

    [Fact]
    public void Name_table_interns_concurrently()
    {
        var results = new string[64];
        Parallel.For(0, results.Length, i => results[i] = DomNames.Intern(new string("concurrent-name".ToCharArray())));

        Assert.All(results, name => Assert.Same(results[0], name));
    }

    private static List<Attribute> Enumerate(AttributeList attributes)
    {
        var result = new List<Attribute>();
        foreach (var attribute in attributes)
        {
            result.Add(attribute);
        }

        return result;
    }
}
