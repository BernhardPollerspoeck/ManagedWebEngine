using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>
/// The parse caches of the restyle and the chained custom properties (#1617): style attributes, presentational hints and
/// var() substitutions parsed once per text, the cache keys (changed text, base URL, mode), and custom property maps that
/// keep only an element's own values.
/// </summary>
public sealed class StyleParseCacheTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);

    private static Url UrlOf(string text) => Url.TryParse(text, null, out var url) ? url! : throw new InvalidOperationException(text);

    private static AngleSharpStyleEngine Style(Document document, string css, AngleSharpStyleEngine? engine = null)
    {
        var parser = new AngleSharpCssParser();
        engine ??= new AngleSharpStyleEngine(parser);
        engine.SetStyleSheets(document, [parser.ParseStyleSheet(css, new CssParseOptions(document.Url, CssOrigin.Author))]);
        engine.UpdateStyles(document, StyledDocument.Environment);
        return engine;
    }

    [Fact]
    public void Same_style_attribute_hints_and_var_are_parsed_once()
    {
        var page = new StyledDocument();
        var cells = new List<Element>();
        var table = page.Add("table");
        var row = page.Add(page.Add(table, "tbody"), "tr");
        for (var i = 0; i < 20; i++)
        {
            cells.Add(page.Add(row, "td", ("style", "color: blue; --gap: 4px"), ("align", "center")));
        }

        var engine = Style(page.Document, ":root { --c: green } td { background-color: var(--c); margin: var(--gap) }");

        // One style attribute, one hint text (td align) and the two substitutions ("background-color: green", "margin: 4px"
        // for its four longhands): not one parse per cell.
        Assert.Equal(4, engine.DeclarationParses);
        Assert.All(cells, cell =>
        {
            var style = StyledDocument.Of(cell);
            Assert.Equal(Blue, style.Color);
            Assert.Equal(Green, style.BackgroundColor);
            Assert.Equal(TextAlign.Center, style.TextAlign);
            Assert.Equal(4, style.MarginLeft.Value);
        });
        Assert.Same(StyledDocument.Of(cells[0]).CustomProperties, StyledDocument.Of(cells[0]).CustomProperties);

        var parses = engine.DeclarationParses;
        page.Document.MarkSubtreeStyleDirty();
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(parses, engine.DeclarationParses);
    }

    [Fact]
    public void Substituted_text_too_long_for_the_cache_is_parsed_per_element_and_not_kept()
    {
        var page = new StyledDocument();
        var first = page.Add("p", ("class", "long"));
        var second = page.Add("p", ("class", "long"));
        var family = "F" + new string('a', AngleSharpStyleEngine.MaxCachedText);

        var engine = Style(page.Document, ":root { --family: " + family + " } .long { font-family: var(--family), serif }");

        Assert.Equal(family, StyledDocument.Of(first).FontFamily[0]);
        Assert.Equal(family, StyledDocument.Of(second).FontFamily[0]);
        Assert.Equal(2, engine.DeclarationParses);
        page.Document.MarkSubtreeStyleDirty();
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(4, engine.DeclarationParses);
    }

    [Fact]
    public void Changed_style_attribute_is_parsed_again()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("style", "color: red"));
        var engine = Style(page.Document, "");
        Assert.Equal(Red, StyledDocument.Of(p).Color);

        p.SetAttribute("style", "color: blue");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Blue, StyledDocument.Of(p).Color);

        p.SetAttribute("style", "color: red");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Url_in_a_style_attribute_resolves_against_the_base_url_of_its_document()
    {
        var first = new Document(UrlOf("https://one.test/a/page.html"));
        var second = new Document(UrlOf("https://two.test/b/page.html"));
        var elements = new List<Element>();
        foreach (var document in new[] { first, second })
        {
            var html = document.CreateElement("html");
            document.AppendChild(html);
            var body = document.CreateElement("body");
            html.AppendChild(body);
            var div = document.CreateElement("div");
            div.SetAttribute("style", "background-image: url(img.png); --bg: url(var.png)");
            body.AppendChild(div);
            var span = document.CreateElement("span");
            span.SetAttribute("class", "v");
            div.AppendChild(span);
            elements.Add(div);
            elements.Add(span);
        }

        var engine = Style(first, ".v { background-image: var(--bg) }");
        Style(second, ".v { background-image: var(--bg) }", engine);

        string Href(Element element) => Assert.IsType<UrlImage>(Assert.Single(StyledDocument.Of(element).BackgroundLayers).Image).Url.Href;
        Assert.Equal("https://one.test/a/img.png", Href(elements[0]));
        Assert.Equal("https://one.test/a/var.png", Href(elements[1]));
        Assert.Equal("https://two.test/b/img.png", Href(elements[2]));
        Assert.Equal("https://two.test/b/var.png", Href(elements[3]));
    }

    [Fact]
    public void Quirks_buckets_of_one_rule_set_serve_every_lookup()
    {
        // One engine, a quirks and a standards document with the same style attribute and sheet: the quirks document
        // matches the classes in any case through the rule set's own buckets, the standards one only exactly.
        var quirks = new StyledDocument();
        quirks.Document.Mode = DocumentMode.Quirks;
        var inQuirks = quirks.Add("div", ("style", "width: 50px"), ("class", "Box"));
        var secondInQuirks = quirks.Add("div", ("style", "width: 50px"), ("class", "box"), ("id", "X"));
        var standards = new StyledDocument();
        var inStandards = standards.Add("div", ("style", "width: 50px"), ("class", "Box"));

        const string Css = ".box { color: red } .BOX { background-color: red } #x { border-top-width: 3px; border-top-style: solid }";
        var engine = Style(quirks.Document, Css);
        Style(standards.Document, Css, engine);

        Assert.Equal(new LengthPercentageAuto(50, LengthKind.Length), StyledDocument.Of(inQuirks).Width);
        Assert.Equal(new LengthPercentageAuto(50, LengthKind.Length), StyledDocument.Of(inStandards).Width);
        foreach (var element in new[] { inQuirks, secondInQuirks })
        {
            Assert.Equal(Red, StyledDocument.Of(element).Color);
            Assert.Equal(Red, StyledDocument.Of(element).BackgroundColor);
        }

        Assert.Equal(3, StyledDocument.Of(secondInQuirks).BorderTopWidth);
        Assert.NotEqual(Red, StyledDocument.Of(inStandards).Color);
        Assert.NotEqual(Red, StyledDocument.Of(inStandards).BackgroundColor);
    }

    [Fact]
    public void Cycle_and_fallback_resolve_per_element_over_a_shared_parent_map()
    {
        var page = new StyledDocument();
        var outer = page.Add("div", ("class", "outer"));
        var cyclic = page.Add(outer, "p", ("class", "cycle"));
        var fallback = page.Add(outer, "p", ("class", "fallback"));
        var plain = page.Add(outer, "p");

        Style(page.Document,
            ".outer { --a: red; --b: blue } .cycle { --a: var(--b); --b: var(--a); color: var(--a, green) }"
            + " .fallback { --a: var(--missing, var(--b)); color: var(--a) } p { background-color: var(--b, green) }");

        var outerMap = StyledDocument.Of(outer).CustomProperties;
        Assert.Equal(Green, StyledDocument.Of(cyclic).Color);
        Assert.False(StyledDocument.Of(cyclic).CustomProperties.ContainsKey("--a"));
        Assert.False(StyledDocument.Of(cyclic).CustomProperties.ContainsKey("--b"));
        Assert.Empty(StyledDocument.Of(cyclic).CustomProperties);
        Assert.Equal(Green, StyledDocument.Of(cyclic).BackgroundColor);
        Assert.Equal(Blue, StyledDocument.Of(fallback).Color);
        Assert.Equal(Blue, StyledDocument.Of(fallback).BackgroundColor);
        Assert.Equal(["--a", "--b"], StyledDocument.Of(fallback).CustomProperties.Keys.Order());

        // An element that declares nothing shares its parent's map; one that declares keeps only its own values.
        Assert.Same(outerMap, StyledDocument.Of(plain).CustomProperties);
        var map = Assert.IsType<CustomPropertyMap>(StyledDocument.Of(fallback).CustomProperties);
        Assert.Same(outerMap, map.Parent);
    }

    [Fact]
    public void Pseudo_elements_use_the_map_of_their_element()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("style", "--c: blue"));

        Style(page.Document, "p::before { content: 'x'; color: var(--c) } p::after { content: 'y'; --d: green; color: var(--d) }");

        var style = ElementStyle.Of(p)!;
        Assert.Same(style.Style.CustomProperties, style.Before!.CustomProperties);
        Assert.Equal(Blue, style.Before.Color);
        Assert.Equal(Green, style.After!.Color);
        Assert.Same(style.Style.CustomProperties, Assert.IsType<CustomPropertyMap>(style.After.CustomProperties).Parent);
    }

    [Fact]
    public void Maps_over_equal_parents_with_equal_values_are_equal()
    {
        var root = new CustomPropertyMap(new Dictionary<string, string> { ["--a"] = "1" }, new Dictionary<string, string?> { ["--b"] = "2" });
        var same = new CustomPropertyMap(root, new Dictionary<string, string?> { ["--c"] = "3", ["--a"] = null });
        var again = new CustomPropertyMap(root, new Dictionary<string, string?> { ["--c"] = "3", ["--a"] = null });
        var flat = new Dictionary<string, string> { ["--b"] = "2", ["--c"] = "3" };

        Assert.True(same.Equals(again));
        Assert.True(same.Equals(flat));
        Assert.False(same.Equals(root));
        Assert.Equal(2, same.Count);
        Assert.False(same.ContainsKey("--a"));
        Assert.Equal("2", same["--b"]);
        Assert.Equal(ComputedStyle.Initial with { CustomProperties = same }, ComputedStyle.Initial with { CustomProperties = again });
        Assert.Equal(ComputedStyle.Initial with { CustomProperties = flat }, ComputedStyle.Initial with { CustomProperties = same });
    }

    [Fact]
    public void Deep_chains_are_flattened()
    {
        IReadOnlyDictionary<string, string> map = new Dictionary<string, string>();
        for (var i = 0; i < CustomPropertyMap.MaxDepth * 3; i++)
        {
            map = new CustomPropertyMap(map, new Dictionary<string, string?> { ["--p" + i] = i.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        }

        Assert.Equal(CustomPropertyMap.MaxDepth * 3, map.Count);
        Assert.Equal("0", map["--p0"]);
        var depth = 0;
        for (var current = map; current is CustomPropertyMap chained; current = chained.Parent!)
        {
            depth++;
        }

        Assert.InRange(depth, 1, CustomPropertyMap.MaxDepth);
    }

    [Fact]
    public void Cache_keeps_its_budgets_and_drops_the_least_recently_used()
    {
        var cache = new LruCache<int, string>(capacity: 2, maxCost: 10, maxEntryCost: 6);
        var made = 0;
        string Get(int key, int cost = 1) => cache.GetOrAdd(key, cost, 0, (k, _) => { made++; return k.ToString(System.Globalization.CultureInfo.InvariantCulture); });

        // The entry count: 1 and 2, then 3 drops 2, the least recently used.
        Get(1);
        Get(2);
        Get(1);
        Get(3);
        Assert.Equal(2, cache.Count);
        Assert.Equal(3, made);
        Get(1);
        Assert.Equal(3, made);
        Get(2);
        Assert.Equal(4, made);

        // The cost: 2 (1) and 4 (5) fit, 5 (5) drops 2 to stay within 10; 6 (7) is too dear to keep at all.
        Get(4, 5);
        Get(5, 5);
        Assert.Equal(10, cache.Cost);
        Assert.Equal(2, cache.Count);
        Get(6, 7);
        Get(6, 7);
        Assert.Equal(8, made);
        Assert.Equal(10, cache.Cost);
    }
}
