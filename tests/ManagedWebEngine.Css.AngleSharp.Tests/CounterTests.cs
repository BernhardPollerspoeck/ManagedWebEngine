using ManagedWebEngine.Css;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

// counter-reset, counter-increment, counter-set, quotes, list-style-image and content with counters and quotes (#1237).
public sealed class CounterTests
{
    [Fact]
    public void Counter_properties_take_names_values_and_defaults()
    {
        var style = StyledDocument.Declarations("counter-reset: chapter section 3 reversed(list-item); counter-increment: chapter -2 page; counter-set: section");

        Assert.Equal([new CounterChange("chapter", 0), new CounterChange("section", 3), new CounterChange("list-item", null, true)], style.CounterReset);
        Assert.Equal([new CounterChange("chapter", -2), new CounterChange("page", 1)], style.CounterIncrement);
        Assert.Equal([new CounterChange("section", 0)], style.CounterSet);
        Assert.Empty(StyledDocument.Declarations("counter-reset: none").CounterReset);
    }

    [Theory]
    [InlineData("counter-reset: 3")]
    [InlineData("counter-increment: none chapter")]
    [InlineData("counter-set: reversed(x)")]
    [InlineData("counter-reset: inherit 2")]
    public void Invalid_counter_values_are_dropped(string declaration)
    {
        var style = StyledDocument.Declarations(declaration);

        Assert.Empty(style.CounterReset);
        Assert.Empty(style.CounterIncrement);
        Assert.Empty(style.CounterSet);
    }

    [Fact]
    public void Content_takes_strings_counters_and_quotes()
    {
        var page = new StyledDocument();
        var element = page.Add("p");
        page.Style("""
            p::before { content: "\201C" counter(c) counters(c, ". ", upper-alpha) open-quote no-close-quote 'it\'s'; }
            p::after { content: url(x.png); }
            """);

        Assert.Equal([
            new ContentString("“"), new CounterContent("c", null, ListStyleType.Decimal), new CounterContent("c", ". ", ListStyleType.UpperAlpha),
            new QuoteContent(QuoteKind.Open), new QuoteContent(QuoteKind.NoClose), new ContentString("it's"),
        ], ElementStyle.Of(element)!.Before!.Content!);
        Assert.Null(ElementStyle.Of(element)!.After);
    }

    [Fact]
    public void Marker_content_none_is_empty_and_normal_is_null()
    {
        var page = new StyledDocument();
        var list = page.Add("ul");
        var none = page.Add(list, "li", ("class", "none"));
        var normal = page.Add(list, "li");
        page.Style("li::marker { color: red } li.none::marker { content: none }");

        Assert.Empty(ElementStyle.Of(none)!.Marker!.Content!);
        Assert.Null(ElementStyle.Of(normal)!.Marker!.Content);
    }

    [Fact]
    public void Quotes_are_inherited_pairs_none_or_auto()
    {
        Assert.Equal(["«", "»", "‹", "›"], StyledDocument.Declarations("quotes: '\\AB' \"»\" '‹' '›'").Quotes!);
        Assert.Empty(StyledDocument.Declarations("quotes: none").Quotes!);
        Assert.Null(StyledDocument.Declarations("quotes: auto").Quotes);
        Assert.Null(StyledDocument.Declarations("quotes: 'a' 'b' 'c'").Quotes);

        var page = new StyledDocument();
        var child = page.Add(page.Add("div"), "span");
        page.Style("div { quotes: '<' '>'; }");
        Assert.Equal(["<", ">"], StyledDocument.Of(child).Quotes!);
    }

    [Fact]
    public void List_style_shorthand_sets_type_position_and_image()
    {
        var image = StyledDocument.Declarations("list-style: square inside url(dot.png)");
        Assert.Equal(ListStyleType.Square, image.ListStyleType);
        Assert.Equal(ListStylePosition.Inside, image.ListStylePosition);
        Assert.Equal("https://example.test/dot.png", Assert.IsType<UrlImage>(image.ListStyleImage).Url.ToString());

        var none = StyledDocument.Declarations("list-style: none");
        Assert.Equal(ListStyleType.None, none.ListStyleType);
        Assert.Null(none.ListStyleImage);

        Assert.IsType<Gradient>(StyledDocument.Declarations("list-style-image: repeating-linear-gradient(red, blue 4px)").ListStyleImage);
    }

    [Fact]
    public void Lists_reset_the_list_item_counter_and_start_reversed_and_value_are_hints()
    {
        var page = new StyledDocument();
        var plain = page.Add("ul");
        var started = page.Add("ol", ("start", "3"));
        var reversed = page.Add("ol", ("reversed", ""));
        var reversedStart = page.Add("ol", ("reversed", ""), ("start", "10"));
        var item = page.Add(started, "li", ("value", "7"));
        var quote = page.Add("q");
        page.Style();

        Assert.Equal([new CounterChange("list-item", 0)], StyledDocument.Of(plain).CounterReset);
        Assert.Equal([new CounterChange("list-item", 2)], StyledDocument.Of(started).CounterReset);
        Assert.Equal([new CounterChange("list-item", null, true)], StyledDocument.Of(reversed).CounterReset);
        Assert.Equal([new CounterChange("list-item", 11, true)], StyledDocument.Of(reversedStart).CounterReset);
        Assert.Equal([new CounterChange("list-item", 7)], StyledDocument.Of(item).CounterSet);
        Assert.Equal([new QuoteContent(QuoteKind.Open)], ElementStyle.Of(quote)!.Before!.Content!);
    }
}
