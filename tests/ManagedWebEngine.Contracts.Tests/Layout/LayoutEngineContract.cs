using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Layout;

/// <summary>The contract of <see cref="ILayoutEngine"/> (design section 4.5.1, 4.5.3); one derived class per implementation.</summary>
public abstract class LayoutEngineContract
{
    private static readonly ComputedStyle BlockStyle =
        ComputedStyle.Initial with { Display = new Display(DisplayOutside.Block, DisplayInside.Flow, false) };

    protected abstract ILayoutEngine CreateEngine(LayoutServices services);

    [Fact]
    public void Root_fragment_is_the_initial_containing_block_of_the_viewport()
    {
        var (document, _) = CreateDocument();

        var tree = Layout(document, new Size(640, 480));

        Assert.Equal(default, tree.Root.Offset);
        Assert.Equal(new Size(640, 480), tree.Root.Size);
        Assert.Equal(new Size(640, 480), tree.DocumentSize);
    }

    [Fact]
    public void Document_size_grows_with_content_beyond_the_viewport()
    {
        var (document, body) = CreateDocument();
        Append(body, "div", BlockStyle with { Height = new LengthPercentageAuto(2000, LengthKind.Length) });

        var tree = Layout(document, new Size(640, 480));

        Assert.Equal(new Size(640, 2000), tree.DocumentSize);
    }

    [Fact]
    public void Fragments_point_to_their_nodes_and_display_none_makes_none()
    {
        var (document, body) = CreateDocument();
        var shown = Append(body, "div", BlockStyle with { Height = new LengthPercentageAuto(10, LengthKind.Length) });
        var hidden = Append(body, "div", BlockStyle with { Display = Display.None });

        var nodes = Walk(Layout(document, new Size(640, 480)).Root).Select(f => f.Node).ToList();

        Assert.Contains(shown, nodes);
        Assert.Contains(body, nodes);
        Assert.DoesNotContain(hidden, nodes);
    }

    [Fact]
    public void Text_becomes_shaped_text_fragments_on_lines()
    {
        var (document, body) = CreateDocument();
        var text = document.CreateTextNode("hello");
        body.AppendChild(text);

        var fragments = Walk(Layout(document, new Size(640, 480)).Root).ToList();

        var fragment = Assert.Single(fragments.OfType<TextFragment>());
        Assert.Equal(text, fragment.Node);
        Assert.Equal(5, fragment.Glyphs.GlyphIds.Length);
        Assert.Single(fragments.OfType<LineFragment>());
    }

    [Fact]
    public void Images_reach_the_fragments_through_the_image_lookup()
    {
        var (document, body) = CreateDocument();
        var img = Append(body, "img", BlockStyle);
        var images = new TestImages();
        var id = images.Add(30, 20, new Color(0, 0, 0, 255));
        images.MapElement(img, id);

        var fragment = Assert.Single(Walk(Layout(document, new Size(640, 480), images).Root).OfType<ImageFragment>());

        Assert.Equal(id, fragment.Image);
        Assert.Equal(new Size(30, 20), fragment.Size);
    }

    [Fact]
    public void Unknown_display_lays_out_as_block_without_throwing()
    {
        var (document, body) = CreateDocument();
        var unknown = Append(body, "div", BlockStyle with { Display = new Display((DisplayOutside)200, DisplayInside.Flow, false) });

        var fragment = Walk(Layout(document, new Size(640, 480)).Root).Single(f => f.Node == unknown);

        Assert.Equal(640, fragment.Size.Width);
    }

    [Fact]
    public void Tables_are_laid_out_by_the_table_context_of_the_set()
    {
        var (document, body) = CreateDocument();
        var table = Append(body, "table", BlockStyle with { Display = new Display(DisplayOutside.Block, DisplayInside.Table, false) });
        Append(table, "td", BlockStyle with { Display = new Display(DisplayOutside.TableCell, DisplayInside.Flow, false) });

        var fragment = (BoxFragment)Walk(Layout(document, new Size(640, 480)).Root).Single(f => f.Node == table);

        Assert.IsType<TableWrapperBox>(fragment.Box);
        Assert.Equal(new Size(10, 10), fragment.Size);
    }

    [Fact]
    public void Hit_test_finds_the_deepest_node_under_the_point()
    {
        var (document, body) = CreateDocument();
        var first = Append(body, "div", BlockStyle with { Height = new LengthPercentageAuto(100, LengthKind.Length) });
        var second = Append(body, "div", BlockStyle with { Height = new LengthPercentageAuto(100, LengthKind.Length) });
        var inner = Append(second, "p", BlockStyle with { Height = new LengthPercentageAuto(20, LengthKind.Length) });
        var engine = CreateEngine(Services());
        var tree = engine.Layout(document, new LayoutEnvironment(new Size(640, 480), 1));

        Assert.Equal(first, engine.HitTest(tree, new Point(10, 50)));
        Assert.Equal(inner, engine.HitTest(tree, new Point(10, 110)));
        Assert.Equal(second, engine.HitTest(tree, new Point(10, 150)));
        Assert.Null(engine.HitTest(tree, new Point(10, 5000)));
    }

    [Fact]
    public void Hit_test_with_a_scroll_position_finds_fixed_boxes_where_they_are_painted_and_positioned_boxes_on_top()
    {
        var (document, body) = CreateDocument();
        var content = Append(body, "div", BlockStyle with { Height = new LengthPercentageAuto(3000, LengthKind.Length) });
        var header = Append(body, "div", BlockStyle with
        {
            Position = Position.Fixed,
            Top = new LengthPercentageAuto(0, LengthKind.Length),
            Left = new LengthPercentageAuto(0, LengthKind.Length),
            Width = new LengthPercentageAuto(640, LengthKind.Length),
            Height = new LengthPercentageAuto(40, LengthKind.Length),
        });
        var engine = CreateEngine(Services());
        var tree = engine.Layout(document, new LayoutEnvironment(new Size(640, 480), 1));

        Assert.Equal(header, engine.HitTest(tree, new Point(10, 10)));
        Assert.Equal(header, engine.HitTest(tree, new Point(10, 1010), new Point(0, 1000)));
        Assert.Equal(content, engine.HitTest(tree, new Point(10, 10), new Point(0, 1000)));
        Assert.Equal(new Size(640, 3000), tree.DocumentSize);
    }

    [Fact]
    public void Hit_test_finds_text_on_lines()
    {
        var (document, body) = CreateDocument();
        var text = document.CreateTextNode("hello");
        body.AppendChild(text);
        var engine = CreateEngine(Services());
        var tree = engine.Layout(document, new LayoutEnvironment(new Size(640, 480), 1));
        var fragment = Assert.Single(Walk(tree.Root).OfType<TextFragment>());

        Assert.Equal(text, engine.HitTest(tree, new Point(1, 1)));
        Assert.Equal(body, engine.HitTest(tree, new Point(fragment.Size.Width + 50, 1)));
    }

    private FragmentTree Layout(Document document, Size viewport, TestImages? images = null) =>
        CreateEngine(Services(images)).Layout(document, new LayoutEnvironment(viewport, 1));

    private static LayoutServices Services(TestImages? images = null)
    {
        var fonts = new FixedAdvanceFontSystem();
        var stub = new FixedSizeFormattingContext(new Size(10, 10));
        return new LayoutServices(fonts, new FixedAdvanceShaper(fonts), new SpaceLineBreaker(), images ?? new TestImages(),
            new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(), stub, stub, stub));
    }

    private static (Document Document, Element Body) CreateDocument()
    {
        Url.TryParse("https://example.test/", null, out var url);
        var document = new Document(url!);
        var html = document.CreateElement("html");
        html.StyleData = new ElementStyle(BlockStyle);
        document.AppendChild(html);
        return (document, Append(html, "body", BlockStyle));
    }

    private static Element Append(Node parent, string tag, ComputedStyle style)
    {
        var element = parent.NodeDocument.CreateElement(tag);
        element.StyleData = new ElementStyle(style);
        parent.AppendChild(element);
        return element;
    }

    private static IEnumerable<Fragment> Walk(Fragment fragment)
    {
        yield return fragment;
        var children = fragment switch
        {
            BoxFragment box => box.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var descendant in children.SelectMany(Walk))
        {
            yield return descendant;
        }
    }
}

public sealed class OwnLayoutEngineContract : LayoutEngineContract
{
    protected override ILayoutEngine CreateEngine(LayoutServices services) => new LayoutEngine(services);
}
