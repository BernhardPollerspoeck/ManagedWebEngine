using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>
/// The faster selector matching of #1619: the ancestor Bloom filter, the index cache of :nth-child() and its kin, :default
/// without a document search and :has() cached per style run. The results must be those of the plain matcher.
/// </summary>
public sealed class SelectorMatchingSpeedTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);

    private static readonly Url PageUrl = Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException();

    private static bool Matches(Element element, string selector) =>
        SelectorMatcher.MatchesAny(Assert.IsType<SelectorList>(SelectorMapper.Parse(selector)), element);

    private static ComplexSelector Selector(string selector) =>
        Assert.Single(Assert.IsType<SelectorList>(SelectorMapper.Parse(selector)).Selectors);

    [Fact]
    public void Ancestor_filter_holds_the_pushed_keys_until_they_are_popped()
    {
        var page = new StyledDocument();
        var nav = page.Add("nav", ("id", "main"), ("class", "menu Dark"));
        var filter = new AncestorFilter();

        filter.Push(nav);

        Assert.True(filter.MayContainAll(AncestorFilter.HashesOf(Selector("nav#main.menu.dark > a"))!));
        Assert.True(filter.MayContainAll(AncestorFilter.HashesOf(Selector("NAV .menu a"))!));
        filter.Pop();
        Assert.Equal(0, filter.Depth);
        Assert.False(filter.MayContainAll(AncestorFilter.HashesOf(Selector(".menu a"))!));
    }

    [Fact]
    public void Selector_hashes_are_the_keys_of_the_compounds_left_of_a_child_or_descendant_combinator()
    {
        Assert.Null(AncestorFilter.HashesOf(Selector(".a")));
        Assert.Null(AncestorFilter.HashesOf(Selector(".a + .b ~ .c")));
        Assert.Null(AncestorFilter.HashesOf(Selector("* > :is(.a) .b")));
        Assert.Equal(AncestorFilter.HashesOf(Selector(".a .x")), AncestorFilter.HashesOf(Selector(".a > .b + .c")));
        Assert.Equal(3, AncestorFilter.HashesOf(Selector("ul#list.big li"))!.Length);
        // p is a sibling of the div, not an ancestor of the span.
        Assert.Equal(AncestorFilter.HashesOf(Selector("div span")), AncestorFilter.HashesOf(Selector("p ~ div span")));
    }

    [Fact]
    public void Filter_of_an_element_built_from_its_ancestors_keeps_the_descendant_rules_that_can_match()
    {
        var page = new StyledDocument();
        var section = page.Add("section", ("class", "outer"));
        var inner = page.Add(section, "div");
        var filter = AncestorFilter.ForAncestorsOf(inner);

        Assert.Equal(3, filter.Depth);
        Assert.True(SelectorMatcher.Matches(Selector(".outer div"), inner, null, filter, AncestorFilter.HashesOf(Selector(".outer div"))));
        Assert.False(SelectorMatcher.Matches(Selector(".other div"), inner, null, filter, AncestorFilter.HashesOf(Selector(".other div"))));
    }

    [Fact]
    public void Descendant_rules_match_as_before_through_the_filter_in_the_style_traversal()
    {
        var page = new StyledDocument();
        var card = page.Add("div", ("class", "card"), ("id", "c"));
        var list = page.Add(card, "ul");
        var inCard = page.Add(list, "li");
        var other = page.Add("ul");
        var outside = page.Add(other, "li");
        var host = page.Add("div", ("class", "card"));
        var root = host.AttachShadow(ShadowRootMode.Open);
        var shadowItem = page.Document.CreateElement("li");
        root.AppendChild(shadowItem);

        var engine = Styled(page, "li { color: red } .card li, #c > ul > li { color: green } section li { color: blue }");

        Assert.Equal(Green, StyledDocument.Of(inCard).Color);
        Assert.Equal(Red, StyledDocument.Of(outside).Color);
        // Document rules do not reach into a shadow tree; the host's class is in the filter but the rule stays out.
        Assert.NotEqual(Green, StyledDocument.Of(shadowItem).Color);

        // The inspector matches one element on its own, with a filter of its ancestors.
        Assert.Contains(engine.GetMatchedRules(inCard), r => r.Rule!.SelectorText.Contains(".card li", StringComparison.Ordinal));
        Assert.DoesNotContain(engine.GetMatchedRules(outside), r => r.Rule!.SelectorText.Contains(".card li", StringComparison.Ordinal));
    }

    [Fact]
    public void Nth_child_on_a_long_list_uses_one_index_cache_per_parent_and_drops_it_on_insert_and_remove()
    {
        var page = new StyledDocument();
        var list = page.Add("ul");
        var items = new List<Element>();
        for (var i = 0; i < 2000; i++)
        {
            items.Add(page.Add(list, i % 2 == 0 ? "li" : "hr"));
        }

        var engine = Styled(page, "li, hr { color: red } :nth-child(3n+1) { color: green } li:nth-of-type(1000) { color: blue }");

        for (var i = 0; i < items.Count; i++)
        {
            Assert.Equal(i == 1998 ? new Color(0, 0, 255, 255) : i % 3 == 0 ? Green : Red, StyledDocument.Of(items[i]).Color);
        }

        var cache = list.ChildIndexCache;
        Assert.NotNull(cache);
        Assert.True(Matches(items[1999], ":nth-last-child(1)"));
        Assert.True(Matches(items[1998], ":nth-last-of-type(1)"));
        Assert.True(Matches(items[1997], "hr:nth-last-of-type(2)"));
        Assert.Same(cache, list.ChildIndexCache);

        // One new child at the front shifts every position by one.
        list.InsertBefore(page.Document.CreateElement("li"), items[0]);
        Assert.Null(list.ChildIndexCache);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Red, StyledDocument.Of(items[0]).Color);
        Assert.Equal(Green, StyledDocument.Of(items[2]).Color);
        Assert.True(Matches(items[0], "li:nth-of-type(2)"));

        list.RemoveChild(items[0]);
        Assert.Null(list.ChildIndexCache);
        Assert.True(Matches(items[1], ":nth-child(2)"));
        Assert.True(Matches(items[1], ":first-of-type"));
        Assert.True(Matches(items[2], "li:nth-of-type(2)"));
    }

    [Fact]
    public void Nth_child_of_a_selector_counts_only_the_siblings_that_match_it()
    {
        var page = new StyledDocument();
        var list = page.Add("ul");
        var items = new List<Element>();
        for (var i = 0; i < 12; i++)
        {
            items.Add(page.Add(list, "li", ("class", i % 3 == 0 ? "done" : "open")));
        }

        var engine = Styled(page, "li { color: red } li:nth-child(2n of .done) { color: green }");

        // The done items are 0, 3, 6 and 9; every second of them is 3 and 9.
        Assert.Equal([3, 9], Enumerable.Range(0, items.Count).Where(i => StyledDocument.Of(items[i]).Color == Green));
        Assert.True(Matches(items[6], ":nth-last-child(2 of .done)"));
        Assert.False(Matches(items[4], ":nth-child(1 of .done)"));

        items[1].SetAttribute("class", "done");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal([1, 6], Enumerable.Range(0, items.Count).Where(i => StyledDocument.Of(items[i]).Color == Green));
    }

    [Fact]
    public void Has_with_sibling_and_descendant_arguments_matches_in_a_style_run_and_after_a_change()
    {
        var page = new StyledDocument();
        var cards = new List<Element>();
        for (var i = 0; i < 20; i++)
        {
            var card = page.Add("div", ("class", "card"));
            var body = page.Add(card, "div");
            if (i % 4 == 0)
            {
                page.Add(page.Add(body, "figure"), "img");
            }

            cards.Add(card);
            var note = page.Add("p", ("class", i % 5 == 0 ? "note" : "plain"));
            page.Add(note, "span");
        }

        var engine = Styled(page, """
            .card { color: red; background-color: red }
            .card:has(img) { color: green }
            .card:has(> div > figure) { outline-color: green }
            .card:has(+ p.note > span) { background-color: green }
            .card:has(~ p.note) { border-top-color: green }
            """);

        for (var i = 0; i < cards.Count; i++)
        {
            var style = StyledDocument.Of(cards[i]);
            Assert.Equal(i % 4 == 0 ? Green : Red, style.Color);
            Assert.Equal(i % 5 == 0 ? Green : Red, style.BackgroundColor);
            Assert.Equal(i % 4 == 0, Matches(cards[i], ".card:has(> div > figure)"));
            Assert.Equal(i % 4 == 0, Matches(cards[i], ".card:has(div img)"));
            Assert.False(Matches(cards[i], ".card:has(> figure)"));
            Assert.Equal(i <= 15, Matches(cards[i], ".card:has(~ p.note)"));
        }

        page.Add(cards[1].FirstElementChild!, "img");
        cards[2].NextElementSibling!.SetAttribute("class", "note");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Green, StyledDocument.Of(cards[1]).Color);
        Assert.Equal(Green, StyledDocument.Of(cards[2]).BackgroundColor);
        Assert.Equal(Red, StyledDocument.Of(cards[3]).Color);
    }

    [Fact]
    public void Default_is_the_first_submit_button_of_its_form_also_one_outside_that_names_it()
    {
        var page = new StyledDocument();
        var plain = page.Add("form");
        var first = page.Add(plain, "button");
        var second = page.Add(plain, "input", ("type", "submit"));
        var outside = page.Add("button", ("form", "named"));
        var named = page.Add("form", ("id", "named"));
        var inside = page.Add(named, "button");

        Styled(page, "button, input { color: red } :default { color: green }");

        Assert.Equal(Green, StyledDocument.Of(first).Color);
        Assert.Equal(Red, StyledDocument.Of(second).Color);
        Assert.Equal(Green, StyledDocument.Of(outside).Color);
        Assert.Equal(Red, StyledDocument.Of(inside).Color);
        Assert.True(Matches(outside, ":default"));
        Assert.False(Matches(inside, ":default"));
        Assert.True(page.Document.HasFormAttributes);
    }

    [Fact]
    public void Default_of_a_form_with_an_id_in_a_document_without_form_attributes_is_found_in_the_form()
    {
        var page = new StyledDocument();
        var before = page.Add("button");
        var form = page.Add("form", ("id", "f"));
        var reset = page.Add(form, "button", ("type", "reset"));
        var image = page.Add(form, "input", ("type", "image"));
        var last = page.Add(form, "button");

        Styled(page, "button, input { color: red } :default { color: green }");

        Assert.False(page.Document.HasFormAttributes);
        Assert.Equal(Red, StyledDocument.Of(before).Color);
        Assert.Equal(Red, StyledDocument.Of(reset).Color);
        Assert.Equal(Green, StyledDocument.Of(image).Color);
        Assert.Equal(Red, StyledDocument.Of(last).Color);

        // A control that names the form from before it becomes its default button.
        before.SetAttribute("form", "f");
        Assert.True(page.Document.HasFormAttributes);
        Assert.True(Matches(before, ":default"));
        Assert.False(Matches(image, ":default"));
    }

    private static AngleSharpStyleEngine Styled(StyledDocument page, string css)
    {
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        engine.SetStyleSheets(page.Document, [parser.ParseStyleSheet(css, new CssParseOptions(PageUrl, CssOrigin.Author))]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        return engine;
    }
}
