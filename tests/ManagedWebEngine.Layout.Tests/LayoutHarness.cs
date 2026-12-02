using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Flex;
using ManagedWebEngine.Layout.Grid;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>
/// Styled DOMs built by hand (no cascade) and laid out with the real block, inline, flex and table contexts, the fixed-advance font
/// (16px text: 8px per character, ascent 12.8, descent 3.2, normal line-height 16), the space line breaker and the UAX #9
/// bidi resolver.
/// </summary>
internal sealed class LayoutHarness
{
    public static readonly ComputedStyle BlockStyle = ComputedStyle.Initial with { Display = new(DisplayOutside.Block, DisplayInside.Flow, false) };
    public static readonly ComputedStyle InlineStyle = ComputedStyle.Initial;
    public static readonly ComputedStyle InlineBlockStyle = ComputedStyle.Initial with { Display = new(DisplayOutside.Inline, DisplayInside.FlowRoot, false) };
    public static readonly ComputedStyle ListItemStyle = ComputedStyle.Initial with { Display = new(DisplayOutside.Block, DisplayInside.Flow, true) };

    public LayoutHarness()
    {
        Url.TryParse("https://example.test/", null, out var url);
        Document = new Document(url!);
        Html = Element("html", BlockStyle);
        Document.AppendChild(Html);
        Body = Add(Html, "body", BlockStyle);
    }

    public Document Document { get; }

    public Element Html { get; }

    public Element Body { get; }

    public TestImages Images { get; } = new();

    public static LengthPercentageAuto Px(float value) => new(value, LengthKind.Length);

    public static LengthPercentageAuto Percent(float value) => new(value, LengthKind.Percentage);

    public static LengthPercentageAuto Auto => new(0, LengthKind.Auto);

    public Element Element(string tag, ComputedStyle style)
    {
        var element = Document.CreateElement(tag);
        element.StyleData = new ElementStyle(style);
        return element;
    }

    public Element Add(Node parent, string tag, ComputedStyle style)
    {
        var element = Element(tag, style);
        parent.AppendChild(element);
        return element;
    }

    public Dom.Text AddText(Node parent, string text)
    {
        var node = Document.CreateTextNode(text);
        parent.AppendChild(node);
        return node;
    }

    public static FormattingContextSet Contexts()
    {
        return new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(), new FlexFormattingContext(), new TableFormattingContext(),
            new GridFormattingContext());
    }

    public LayoutServices Services()
    {
        var fonts = new FixedAdvanceFontSystem();
        return new LayoutServices(fonts, new FixedAdvanceShaper(fonts), new SpaceLineBreaker(), Images, Contexts())
        {
            BidiResolver = new UnicodeBidiResolver(),
        };
    }

    public FragmentTree Layout(float width = 800, float height = 600) =>
        new LayoutEngine(Services()).Layout(Document, new LayoutEnvironment(new Size(width, height), 1));

    public BlockContainerBox BuildBoxes()
    {
        var fonts = new FixedAdvanceFontSystem();
        return new BoxTreeBuilder(Images, fonts, new FixedAdvanceShaper(fonts)).Build(Document);
    }
}

/// <summary>A fragment with its position in the document (top left of the initial containing block).</summary>
internal readonly record struct Placed(Fragment Fragment, float X, float Y)
{
    public float Width => Fragment.Size.Width;

    public float Height => Fragment.Size.Height;
}

internal static class FragmentQueries
{
    public static IEnumerable<Placed> All(this FragmentTree tree) => Walk(tree.Root, 0, 0);

    /// <summary>The box fragments of a node, in order (an inline box split over lines has several).</summary>
    public static List<Placed> BoxesOf(this FragmentTree tree, Node node) =>
        tree.All().Where(p => p.Fragment is BoxFragment && p.Fragment.Node == node).ToList();

    public static Placed BoxOf(this FragmentTree tree, Node node) => Assert.Single(tree.BoxesOf(node));

    public static List<Placed> Lines(this FragmentTree tree, Node container)
    {
        var box = (BoxFragment)tree.BoxOf(container).Fragment;
        var origin = tree.BoxOf(container);
        return box.Children.OfType<LineFragment>().Select(l => new Placed(l, origin.X + l.Offset.X, origin.Y + l.Offset.Y)).ToList();
    }

    public static List<Placed> Texts(this FragmentTree tree) => tree.All().Where(p => p.Fragment is TextFragment).ToList();

    public static string TextOf(Placed placed) => new(((TextFragment)placed.Fragment).Glyphs.GlyphIds.Select(g => (char)g).ToArray());

    private static IEnumerable<Placed> Walk(Fragment fragment, float originX, float originY)
    {
        var x = originX + fragment.Offset.X;
        var y = originY + fragment.Offset.Y;
        yield return new Placed(fragment, x, y);
        var children = fragment switch
        {
            BoxFragment box => box.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            foreach (var placed in Walk(child, x, y))
            {
                yield return placed;
            }
        }
    }
}
