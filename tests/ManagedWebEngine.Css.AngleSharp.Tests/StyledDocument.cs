using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>A small HTML document built by hand and styled by <see cref="AngleSharpStyleEngine"/>.</summary>
internal sealed class StyledDocument
{
    public static readonly StyleEnvironment Environment = new(new Size(800, 600), 1);

    private static readonly Url PageUrl = Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException();

    public StyledDocument()
    {
        Document = new Document(PageUrl);
        Html = Document.CreateElement("html");
        Body = Document.CreateElement("body");
        Document.AppendChild(Html);
        Html.AppendChild(Document.CreateElement("head"));
        Html.AppendChild(Body);
    }

    public Document Document { get; }

    public Element Html { get; }

    public Element Body { get; }

    public Element Add(Node parent, string name, params (string Name, string Value)[] attributes)
    {
        var element = Document.CreateElement(name);
        foreach (var (attributeName, value) in attributes)
        {
            element.SetAttribute(attributeName, value);
        }

        parent.AppendChild(element);
        return element;
    }

    public Element Add(string name, params (string Name, string Value)[] attributes) => Add(Body, name, attributes);

    public StyledDocument Style(string css = "", StyleEnvironment? environment = null)
    {
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        engine.SetStyleSheets(Document, [parser.ParseStyleSheet(css, new CssParseOptions(PageUrl, CssOrigin.Author))]);
        engine.UpdateStyles(Document, environment ?? Environment);
        return this;
    }

    public static ComputedStyle Of(Element element) => ElementStyle.Of(element)!.Style;

    /// <summary>The computed style of one element p styled by the given declarations.</summary>
    public static ComputedStyle Declarations(string declarations, StyleEnvironment? environment = null)
    {
        var page = new StyledDocument();
        var element = page.Add("div", ("id", "t"));
        page.Style("#t { " + declarations + " }", environment);
        return Of(element);
    }
}
