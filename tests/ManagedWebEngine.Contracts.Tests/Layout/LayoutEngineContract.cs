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
    public void A_layout_reports_the_time_of_its_box_tree_within_its_own()
    {
        // #1648: the box tree's part of a layout, for the long tasks' split.
        var (document, body) = CreateDocument();
        for (var i = 0; i < 20; i++)
        {
            Append(body, "div", BlockStyle with { Height = new LengthPercentageAuto(10, LengthKind.Length) });
        }

        var engine = CreateEngine(Services());
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        engine.Layout(document, new LayoutEnvironment(new Size(640, 480), 1));
        var whole = System.Diagnostics.Stopwatch.GetElapsedTime(start);

        Assert.InRange(engine.LastBoxTreeTime, TimeSpan.FromTicks(1), whole);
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
    public void An_iframe_is_a_300_by_150_replaced_box_whose_nested_document_comes_through_the_frame_lookup()
    {
        var (document, body) = CreateDocument();
        var empty = Append(body, "iframe", BlockStyle);
        empty.AppendChild(document.CreateTextNode("never rendered"));
        var framed = Append(body, "iframe", BlockStyle with { Width = new LengthPercentageAuto(200, LengthKind.Length) });
        var (nestedDocument, _) = CreateDocument();
        var nested = CreateEngine(Services()).Layout(nestedDocument, new LayoutEnvironment(new Size(200, 150), 1));
        var content = new FrameContent(nested, new Point(0, 30));
        var services = Services() with { Frames = new Frames(framed, content) };

        var fragments = Walk(CreateEngine(services).Layout(document, new LayoutEnvironment(new Size(640, 480), 1)).Root).ToList();

        var emptyBox = (BoxFragment)fragments.Single(f => f.Node == empty && f is BoxFragment);
        Assert.Equal(new Size(300, 150), emptyBox.Size);
        Assert.Empty(emptyBox.Children);
        Assert.DoesNotContain(fragments, f => f is TextFragment);
        var frame = Assert.Single(fragments.OfType<FrameFragment>());
        Assert.Equal(framed, frame.Node);
        Assert.Equal(new Size(200, 150), frame.Size);
        Assert.Same(content, frame.Content);
    }

    private sealed class Frames(Element element, FrameContent content) : IFrameLookup
    {
        public bool TryGetFrame(Element candidate, out FrameContent found)
        {
            found = content;
            return candidate == element;
        }
    }

    [Fact]
    public void An_object_with_a_nested_context_whose_document_is_not_laid_out_yet_is_a_300_by_150_replaced_box()
    {
        // HTML §4.8.6 (#1483): from the moment an object's document has a context it is a replaced element, so that document
        // gets a viewport to be laid out in; its fallback content is no longer rendered.
        var (document, body) = CreateDocument();
        var loading = Append(body, "object", BlockStyle);
        loading.AppendChild(document.CreateTextNode("fallback"));
        var services = Services() with { Frames = new ContextWithoutLayout(loading) };

        var fragments = Walk(CreateEngine(services).Layout(document, new LayoutEnvironment(new Size(640, 480), 1)).Root).ToList();

        var box = (BoxFragment)fragments.Single(f => f.Node == loading && f is BoxFragment);
        Assert.IsType<ReplacedBox>(box.Box);
        Assert.Equal(new Size(300, 150), box.Size);
        Assert.Empty(box.Children);
        Assert.DoesNotContain(fragments, f => f is TextFragment);
    }

    [Fact]
    public void An_object_without_a_nested_context_or_image_renders_its_fallback_content()
    {
        var (document, body) = CreateDocument();
        var failed = Append(body, "object", BlockStyle);
        failed.AppendChild(document.CreateTextNode("fallback"));

        var fragments = Walk(Layout(document, new Size(640, 480)).Root).ToList();

        Assert.DoesNotContain(fragments, f => f.Node == failed && f is BoxFragment { Box: ReplacedBox });
        Assert.Contains(fragments, f => f is TextFragment);
    }

    // A nested context that exists but whose document has no layout yet: HasFrame true, TryGetFrame false.
    private sealed class ContextWithoutLayout(Element element) : IFrameLookup
    {
        public bool TryGetFrame(Element candidate, out FrameContent found)
        {
            found = null!;
            return false;
        }

        public bool HasFrame(Element candidate) => candidate == element;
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
    public void Scroll_containers_get_their_scrollable_overflow_and_hit_testing_follows_their_scroll_offset()
    {
        var (document, body) = CreateDocument();
        var scroller = Append(body, "div", BlockStyle with
        {
            Height = new LengthPercentageAuto(100, LengthKind.Length), OverflowX = Overflow.Hidden, OverflowY = Overflow.Auto,
        });
        var first = Append(scroller, "p", BlockStyle with { Height = new LengthPercentageAuto(100, LengthKind.Length) });
        var second = Append(scroller, "p", BlockStyle with { Height = new LengthPercentageAuto(100, LengthKind.Length) });
        var engine = CreateEngine(Services());
        var tree = engine.Layout(document, new LayoutEnvironment(new Size(640, 480), 1));
        var fragment = (BoxFragment)Walk(tree.Root).Single(f => f.Node == scroller);

        Assert.True(fragment.IsScrollContainer);
        Assert.Equal(200, fragment.ScrollableOverflow.Height);
        Assert.Equal(100, fragment.MaxScrollOffset.Y);
        Assert.Equal(first, engine.HitTest(tree, new Point(10, 50), default, null));
        Assert.Equal(second, engine.HitTest(tree, new Point(10, 50), default, new Dictionary<Node, Point> { [scroller] = new Point(0, 80) }));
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

    [Fact]
    public void Text_hit_test_finds_character_offsets_across_lines()
    {
        var (document, text) = WrappedText();
        var engine = CreateEngine(Services(new TestImages()));
        var tree = engine.Layout(document, new LayoutEnvironment(new Size(640, 480), 1));
        var lines = PlacedTexts(tree);
        Assert.Equal(3, lines.Count);
        var second = lines[1].Position;

        // 8 px per character: "aaaa bbbb cccc" wraps into aaaa | bbbb | cccc (the spaces hang at the line ends).
        Assert.Equal(new TextPosition(text, 7), engine.HitTestText(tree, new Point(second.X + 17, second.Y + 2)));
        Assert.Equal(new TextPosition(text, 5), engine.HitTestText(tree, new Point(second.X + 1, second.Y + 2)));
        Assert.Equal(new TextPosition(text, 9), engine.HitTestText(tree, new Point(second.X + 300, second.Y + 2)));
        Assert.Equal(new TextPosition(text, 12), engine.HitTestText(tree, new Point(lines[2].Position.X + 15, 470)));
        Assert.Equal(new TextPosition(text, 0), engine.HitTestText(tree, new Point(0, -50)));
    }

    [Fact]
    public void Text_hit_test_maps_collapsed_white_space_to_dom_offsets()
    {
        var (document, body) = CreateDocument();
        var text = document.CreateTextNode("  ab   cd");
        body.AppendChild(text);
        var engine = CreateEngine(Services(new TestImages()));
        var tree = engine.Layout(document, new LayoutEnvironment(new Size(640, 480), 1));
        var line = Assert.Single(PlacedTexts(tree)).Position;

        // Rendered "ab cd": c is the fourth rendered character but comes from offset 7.
        Assert.Equal(new TextPosition(text, 7), engine.HitTestText(tree, new Point(line.X + 8 * 3 + 1, line.Y + 2)));
        Assert.Equal(new TextPosition(text, 2), engine.HitTestText(tree, new Point(line.X, line.Y + 2)));
    }

    [Fact]
    public void Selection_rects_cover_the_selected_characters_on_each_line()
    {
        var (document, text) = WrappedText();
        var engine = CreateEngine(Services(new TestImages()));
        var tree = engine.Layout(document, new LayoutEnvironment(new Size(640, 480), 1));
        var lines = PlacedTexts(tree);

        var rects = engine.GetSelectionRects(tree, TextRange.Between(new TextPosition(text, 7), new TextPosition(text, 2)));

        Assert.Collection(rects,
            r => Assert.Equal(new Rect(lines[0].Position.X + 16, lines[0].Position.Y, 16, lines[0].Text.Size.Height), r),
            r => Assert.Equal(new Rect(lines[1].Position.X, lines[1].Position.Y, 16, lines[1].Text.Size.Height), r));
    }

    [Fact]
    public void Selection_rects_leave_out_user_select_none()
    {
        var (document, body) = CreateDocument();
        var first = document.CreateTextNode("one ");
        body.AppendChild(first);
        var span = Append(body, "span", ComputedStyle.Initial with { UserSelect = UserSelect.None });
        span.AppendChild(document.CreateTextNode("two "));
        var last = document.CreateTextNode("three");
        body.AppendChild(last);
        var engine = CreateEngine(Services(new TestImages()));
        var tree = engine.Layout(document, new LayoutEnvironment(new Size(640, 480), 1));

        var rects = engine.GetSelectionRects(tree, TextRange.Between(new TextPosition(first, 0), new TextPosition(last, 5)));

        Assert.Equal(2, rects.Count);
        Assert.Equal(32, rects[0].Width);
        Assert.Equal(40, rects[1].Width);
    }

    private static (Document Document, Node Text) WrappedText()
    {
        var (document, body) = CreateDocument();
        var block = Append(body, "div", BlockStyle with { Width = new LengthPercentageAuto(40, LengthKind.Length) });
        var text = document.CreateTextNode("aaaa bbbb cccc");
        block.AppendChild(text);
        return (document, text);
    }

    private static List<(TextFragment Text, Point Position)> PlacedTexts(FragmentTree tree)
    {
        var result = new List<(TextFragment, Point)>();
        Collect(tree.Root, default);
        return result;

        void Collect(Fragment fragment, Point origin)
        {
            var position = new Point(origin.X + fragment.Offset.X, origin.Y + fragment.Offset.Y);
            if (fragment is TextFragment text)
            {
                result.Add((text, position));
            }

            var children = fragment switch
            {
                BoxFragment box => box.Children,
                LineFragment line => line.Children,
                _ => [],
            };
            foreach (var child in children)
            {
                Collect(child, position);
            }
        }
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
