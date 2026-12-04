using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

// Counters, quotes and list markers in the box tree (#1237): the styles are set by hand as the style engine computes them.
public sealed class CounterTests
{
    private static readonly ComputedStyle InlineBefore = ComputedStyle.Initial;

    private static ComputedStyle Content(params ContentItem[] items) => InlineBefore with { Content = items };

    private static Element WithBefore(LayoutHarness page, Node parent, string tag, ComputedStyle style, ComputedStyle before)
    {
        var element = page.Add(parent, tag, style);
        element.StyleData = new ElementStyle(style, before);
        return element;
    }

    // The text of the ::before box of every element, in document order.
    private static List<string> GeneratedTexts(Box root) =>
        [.. All(root).OfType<InlineBox>().Where(b => b.Node is null).SelectMany(b => b.Children.OfType<TextBox>()).Select(t => t.Text)];

    private static IEnumerable<Box> All(Box box) => [box, .. box.Children.SelectMany(All)];

    [Fact]
    public void Nested_scopes_number_headings_and_counters_joins_every_level()
    {
        var page = new LayoutHarness();
        var doc = page.Add(page.Body, "div", BlockStyle with { CounterReset = [new CounterChange("chapter", 0)] });
        var chapter = BlockStyle with { CounterIncrement = [new CounterChange("chapter", 1)], CounterReset = [new CounterChange("section", 0)] };
        var section = BlockStyle with { CounterIncrement = [new CounterChange("section", 1)] };
        var label = Content(new CounterContent("chapter", null, ListStyleType.Decimal), new ContentString("."),
            new CounterContent("section", null, ListStyleType.LowerAlpha));
        WithBefore(page, doc, "h2", chapter, Content(new CounterContent("chapter", null, ListStyleType.Decimal)));
        WithBefore(page, doc, "h3", section, label);
        WithBefore(page, doc, "h3", section, label);
        WithBefore(page, doc, "h2", chapter, Content(new CounterContent("chapter", null, ListStyleType.UpperRoman)));
        WithBefore(page, doc, "h3", section, label);

        // counters() over three nested resets of the same name.
        var item = BlockStyle with { CounterReset = [new CounterChange("item", 0)] };
        var counted = BlockStyle with { CounterIncrement = [new CounterChange("item", 1)] };
        var all = Content(new CounterContent("item", ".", ListStyleType.Decimal));
        var outer = page.Add(page.Body, "ol", item);
        WithBefore(page, outer, "li", counted, all);
        var second = WithBefore(page, outer, "li", counted, all);
        var inner = page.Add(second, "ol", item);
        WithBefore(page, inner, "li", counted, all);
        WithBefore(page, inner, "li", counted, all);
        WithBefore(page, outer, "li", counted, all);

        Assert.Equal(["1", "1.a", "1.b", "II", "2.a", "1", "2", "2.1", "2.2", "3"], GeneratedTexts(page.BuildBoxes()));
    }

    [Fact]
    public void Counters_in_a_shadow_tree_are_scoped_by_the_flat_tree()
    {
        var page = new LayoutHarness();
        var all = Content(new CounterContent("n", ".", ListStyleType.Decimal));
        WithBefore(page, page.Body, "p", BlockStyle with { CounterReset = [new CounterChange("n", 5)] }, all);
        var host = page.Add(page.Body, "div", BlockStyle);
        var light = WithBefore(page, host, "span", InlineStyle with { CounterIncrement = [new CounterChange("n", 1)] }, all);
        var shadow = host.AttachShadow(ShadowRootMode.Open);
        // The top elements of the shadow tree reset n for the host's content; the second replaces the first (siblings).
        var list = page.Add(shadow, "ol", BlockStyle with { CounterReset = [new CounterChange("n", 0)] });
        var counted = BlockStyle with { CounterIncrement = [new CounterChange("n", 1)] };
        WithBefore(page, list, "li", counted, all);
        WithBefore(page, list, "li", counted, all);
        var section = page.Add(shadow, "section", BlockStyle with { CounterReset = [new CounterChange("n", 10)] });
        // The slotted span is in the section's scope through its slot.
        page.Add(section, "slot", ComputedStyle.Initial with { Display = new(DisplayOutside.Contents, DisplayInside.Flow, false) });
        // After the host, only the body's counter is left.
        WithBefore(page, page.Body, "p", BlockStyle, all);

        var texts = GeneratedTexts(page.BuildBoxes());

        Assert.Equal("slot", light.AssignedSlot?.LocalName);
        Assert.Equal(["5", "5.1", "5.2", "5.11", "5"], texts);
    }

    [Fact]
    public void Counter_set_and_a_sibling_reset_replace_the_value()
    {
        var page = new LayoutHarness();
        var use = Content(new CounterContent("n", null, ListStyleType.Decimal));
        WithBefore(page, page.Body, "p", BlockStyle with { CounterReset = [new CounterChange("n", 5)] }, use);
        WithBefore(page, page.Body, "p", BlockStyle with { CounterIncrement = [new CounterChange("n", 2)] }, use);
        WithBefore(page, page.Body, "p", BlockStyle with { CounterIncrement = [new CounterChange("n", 1)], CounterSet = [new CounterChange("n", 20)] }, use);
        WithBefore(page, page.Body, "p", BlockStyle with { CounterReset = [new CounterChange("n", -1)] }, use);
        // A counter that is not in scope is instantiated with 0.
        WithBefore(page, page.Body, "p", BlockStyle, Content(new CounterContent("unknown", null, ListStyleType.Decimal)));

        Assert.Equal(["5", "7", "20", "-1", "0"], GeneratedTexts(page.BuildBoxes()));
    }

    [Fact]
    public void List_items_follow_the_list_item_counter_with_value_and_reversed()
    {
        var page = new LayoutHarness();
        var list = page.Add(page.Body, "ol", BlockStyle with { CounterReset = [new CounterChange("list-item", 0)] });
        var decimalItem = ListItemStyle with { ListStyleType = ListStyleType.Decimal };
        page.Add(list, "li", decimalItem);
        page.Add(list, "li", decimalItem with { CounterSet = [new CounterChange("list-item", 10)] });
        page.Add(list, "li", decimalItem with { ListStyleType = ListStyleType.LowerRoman });
        var reversed = page.Add(page.Body, "ol", BlockStyle with { CounterReset = [new CounterChange("list-item", null, Reversed: true)] });
        for (var i = 0; i < 3; i++)
        {
            page.Add(reversed, "li", decimalItem with { ListStyleType = ListStyleType.UpperAlpha });
        }

        var markers = All(page.BuildBoxes()).OfType<ListMarkerBox>().Select(m => m.Text).ToList();

        Assert.Equal(["1. ", "10. ", "xi. ", "C. ", "B. ", "A. "], markers);
    }

    [Fact]
    public void Marker_content_uses_the_counters()
    {
        var page = new LayoutHarness();
        var list = page.Add(page.Body, "ol", BlockStyle);
        var item = page.Add(list, "li", ListItemStyle);
        item.StyleData = new ElementStyle(ListItemStyle, marker: ComputedStyle.Initial with
        {
            Content = [new ContentString("("), new CounterContent("list-item", null, ListStyleType.LowerAlpha), new ContentString(")")],
        });
        page.Add(list, "li", ListItemStyle with { ListStyleType = ListStyleType.Decimal });
        // content: none on ::marker removes the marker; the item still counts.
        page.Add(list, "li", ListItemStyle).StyleData = new ElementStyle(ListItemStyle, marker: ComputedStyle.Initial with { Content = [] });
        page.Add(list, "li", ListItemStyle with { ListStyleType = ListStyleType.Decimal });

        var markers = All(page.BuildBoxes()).OfType<ListMarkerBox>().Select(m => m.Text).ToList();

        Assert.Equal(["(a)", "2. ", "4. "], markers);
    }

    [Fact]
    public void Quotes_nest_and_auto_takes_the_language()
    {
        var page = new LayoutHarness();
        var quotes = ComputedStyle.Initial with { Quotes = ["<", ">", "[", "]"] };
        var open = quotes with { Content = [new QuoteContent(QuoteKind.Open)] };
        var close = quotes with { Content = [new QuoteContent(QuoteKind.Close)] };
        var paragraph = page.Add(page.Body, "p", BlockStyle);
        var outer = page.Add(paragraph, "q", quotes);
        outer.StyleData = new ElementStyle(quotes, open, close);
        var inner = page.Add(outer, "q", quotes);
        inner.StyleData = new ElementStyle(quotes, open, close);
        var deeper = page.Add(inner, "q", quotes);
        deeper.StyleData = new ElementStyle(quotes, open, close);
        var german = page.Add(page.Body, "p", BlockStyle);
        german.SetAttribute("lang", "de");
        var auto = page.Add(german, "q", InlineStyle);
        auto.StyleData = new ElementStyle(InlineStyle, InlineStyle with { Content = [new QuoteContent(QuoteKind.Open)] },
            InlineStyle with { Content = [new QuoteContent(QuoteKind.Close)] });
        // A close quote at depth 0 shows nothing.
        page.Add(page.Body, "span", InlineStyle).StyleData = new ElementStyle(InlineStyle, InlineStyle with { Content = [new QuoteContent(QuoteKind.Close)] });

        Assert.Equal(["<", "[", "[", "]", "]", ">", "„", "“", ""], GeneratedTexts(page.BuildBoxes()));
    }

    [Theory]
    [InlineData(1, ListStyleType.LowerAlpha, "a")]
    [InlineData(27, ListStyleType.UpperAlpha, "AA")]
    [InlineData(0, ListStyleType.LowerAlpha, "0")]
    [InlineData(1994, ListStyleType.UpperRoman, "MCMXCIV")]
    [InlineData(4000, ListStyleType.LowerRoman, "4000")]
    [InlineData(-3, ListStyleType.Decimal, "-3")]
    [InlineData(3, ListStyleType.None, "")]
    public void Counter_values_are_formatted_in_the_list_styles(int value, ListStyleType type, string expected)
    {
        Assert.Equal(expected, BoxTreeBuilder.FormatCounter(value, type));
    }

    [Fact]
    public void List_style_image_makes_an_image_marker_and_falls_back_to_the_type()
    {
        var page = new LayoutHarness();
        Assert.True(Url.TryParse("https://example.test/dot.png", null, out var dot));
        Assert.True(Url.TryParse("https://example.test/missing.png", null, out var missing));
        page.Images.MapUrl(dot!, page.Images.Add(12, 10, new Color(255, 0, 0, 255)));
        var list = page.Add(page.Body, "ul", BlockStyle);
        page.Add(list, "li", ListItemStyle with { ListStyleImage = new UrlImage(dot!) });
        page.Add(list, "li", ListItemStyle with { ListStyleImage = new UrlImage(missing!), ListStyleType = ListStyleType.Square });

        var markers = All(page.BuildBoxes()).OfType<ListMarkerBox>().ToList();

        Assert.Equal(new Size(12, 10), markers[0].ImageSize);
        Assert.IsType<UrlImage>(Assert.Single(markers[0].Style.BackgroundLayers).Image);
        Assert.NotNull(Assert.Single(markers[0].Background));
        Assert.Null(markers[1].ImageSize);
        Assert.Equal("▪ ", markers[1].Text);
    }
}
