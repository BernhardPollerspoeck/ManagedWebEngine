using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Flex;
using ManagedWebEngine.Layout.Grid;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Container queries in the pipeline (#1242): a container's descendants are styled once its size is known, and again when
/// it resizes with the viewport or with a change of the content.
/// </summary>
public sealed class ContainerQueryPipelineTests
{
    private const string Css = """
        .c { container-type: inline-size }
        @container (min-width: 300px) { p { height: 50px } }
        @container (max-width: 299px) { p { height: 10px } }
        .c p { width: 50cqw }
        """;

    [Fact]
    public void Container_rules_follow_the_container_size_on_resize_and_content_change()
    {
        var document = new Document(Fakes.Url("https://example.test/"));
        var html = Add(document, document, "html");
        var body = Add(document, html, "body");
        var container = Add(document, body, "div");
        container.SetAttribute("class", "c");
        var p = Add(document, container, "p");

        var parser = new AngleSharpCssParser();
        var styles = new AngleSharpStyleEngine(parser);
        styles.SetStyleSheets(document, [parser.ParseStyleSheet(Css, new CssParseOptions(Fakes.Url("https://example.test/"), CssOrigin.Author))]);
        var fonts = new FixedAdvanceFontSystem();
        var images = new TestImages(fonts);
        var contexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(), new FlexFormattingContext(),
            new TableFormattingContext(), new GridFormattingContext());
        var layout = new LayoutEngine(new LayoutServices(fonts, new FixedAdvanceShaper(fonts), new SpaceLineBreaker(), images, contexts));
        var pipeline = new RenderingPipeline(styles, layout, new Layout.Paint.PaintPhase(), new LayerCompositor(new Fakes.PaintBackend([])), images);

        // The body's 8px margins: a 400px viewport gives a 384px container.
        pipeline.LayOut(document, new Size(400, 300), 1, []);
        Assert.Equal(50, Style(p).Height.Value);
        Assert.Equal(192, Style(p).Width.Value);

        pipeline.LayOut(document, new Size(250, 300), 1, []);
        Assert.Equal(10, Style(p).Height.Value);
        Assert.Equal(117, Style(p).Width.Value);

        pipeline.LayOut(document, new Size(400, 300), 1, []);
        Assert.Equal(50, Style(p).Height.Value);
        container.SetAttribute("style", "width: 200px");
        pipeline.LayOut(document, new Size(400, 300), 1, []);
        Assert.Equal(10, Style(p).Height.Value);
        Assert.Equal(100, Style(p).Width.Value);
    }

    private static ComputedStyle Style(Element element) => ElementStyle.Of(element)!.Style;

    private static Element Add(Document document, Node parent, string name)
    {
        var element = document.CreateElement(name);
        parent.AppendChild(element);
        return element;
    }
}
