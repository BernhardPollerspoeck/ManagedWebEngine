using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class DynamicStateTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);

    [Theory]
    [InlineData(":hover", ElementState.Hover)]
    [InlineData(":active", ElementState.Active)]
    [InlineData(":focus", ElementState.Focus)]
    [InlineData(":focus-visible", ElementState.FocusVisible)]
    [InlineData(":focus-within", ElementState.FocusWithin)]
    public void State_pseudo_class_matches_the_element_state(string pseudo, ElementState state)
    {
        var page = new StyledDocument();
        var a = page.Add("a");
        var (engine, _) = Styled(page, "a { color: red } a" + pseudo + " { color: green }");
        Assert.Equal(Red, StyledDocument.Of(a).Color);

        a.SetState(state, on: true);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Green, StyledDocument.Of(a).Color);

        a.SetState(state, on: false);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Red, StyledDocument.Of(a).Color);
    }

    [Fact]
    public void Defined_matches_built_ins_and_upgraded_custom_elements_only()
    {
        var page = new StyledDocument();
        var div = page.Add("div");
        var item = page.Add("x-item");
        var (engine, _) = Styled(page, "div:defined, x-item:defined { color: green } x-item:not(:defined) { color: red }");
        Assert.Equal(Green, StyledDocument.Of(div).Color);
        Assert.Equal(Red, StyledDocument.Of(item).Color);

        item.CustomElementState = CustomElementState.Custom;
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Green, StyledDocument.Of(item).Color);
    }

    [Fact]
    public void Other_states_do_not_match()
    {
        var page = new StyledDocument();
        var a = page.Add("a");
        a.SetState(ElementState.Focus | ElementState.Active | ElementState.FocusWithin, on: true);

        page.Style("a:hover, a:focus-visible { color: green }");

        Assert.NotEqual(Green, StyledDocument.Of(a).Color);
    }

    [Fact]
    public void State_on_an_ancestor_restyles_the_descendants()
    {
        var page = new StyledDocument();
        var li = page.Add("li");
        var a = page.Add(li, "a");
        var (engine, _) = Styled(page, "li:hover > a { color: green }");

        li.SetState(ElementState.Hover, on: true);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Green, StyledDocument.Of(a).Color);
    }

    [Fact]
    public void State_on_a_preceding_sibling_restyles_the_following_siblings()
    {
        var page = new StyledDocument();
        var first = page.Add("p");
        page.Add("p");
        var third = page.Add("div");
        var inner = page.Add(third, "span");
        var (engine, _) = Styled(page, "p:focus ~ div span { color: green }");

        first.SetState(ElementState.Focus, on: true);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Green, StyledDocument.Of(inner).Color);
    }

    [Fact]
    public void State_inside_not_is_matched()
    {
        var page = new StyledDocument();
        var a = page.Add("a");
        var (engine, _) = Styled(page, "a:not(:hover) { color: red } a:is(:hover) { color: green }");
        Assert.Equal(Red, StyledDocument.Of(a).Color);

        a.SetState(ElementState.Hover, on: true);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Green, StyledDocument.Of(a).Color);
    }

    [Fact]
    public void A_hover_change_restyles_fewer_elements_than_a_full_restyle()
    {
        var page = new StyledDocument();
        var list = page.Add("ul");
        var items = new List<Element>();
        for (var i = 0; i < 20; i++)
        {
            var item = page.Add(list, "li", ("class", "item"));
            page.Add(item, "span");
            items.Add(item);
        }

        var (engine, full) = Styled(page, ".item:hover { background-color: green } span { color: red }");

        // The pointer enters the fifth item: html, body, ul and the item itself enter the hover chain.
        foreach (var element in new[] { page.Html, page.Body, list, items[4] })
        {
            element.SetState(ElementState.Hover, on: true);
        }

        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        var enter = engine.RestyledElements;

        // It moves on to the sixth item: only those two change.
        items[4].SetState(ElementState.Hover, on: false);
        items[5].SetState(ElementState.Hover, on: true);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        var move = engine.RestyledElements;

        Assert.Equal(Green, StyledDocument.Of(items[5]).BackgroundColor);
        Assert.NotEqual(Green, StyledDocument.Of(items[4]).BackgroundColor);
        Assert.Equal(44, full); // html, head, body, ul, 20 items, 20 spans
        Assert.True(enter < full / 4, $"enter: {enter} of {full}");
        Assert.True(move < full / 8, $"move: {move} of {full}");
    }

    [Fact]
    public void A_state_change_without_state_selectors_restyles_nothing()
    {
        var page = new StyledDocument();
        var a = page.Add("a");
        var (engine, _) = Styled(page, "a { color: red }");
        a.ClearLayoutFlags();

        a.SetState(ElementState.Hover, on: true);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(0, engine.RestyledElements);
        Assert.Equal(NodeFlags.None, a.Flags);
    }

    [Fact]
    public void A_changed_style_marks_the_element_for_layout_and_an_unchanged_one_does_not()
    {
        var page = new StyledDocument();
        var a = page.Add("a");
        var b = page.Add("b");
        var (engine, _) = Styled(page, "a:hover { color: green } b { color: red }");
        a.ClearLayoutFlags();
        b.ClearLayoutFlags();
        page.Document.ClearLayoutFlags();

        a.SetState(ElementState.Hover, on: true);
        b.SetState(ElementState.Hover, on: true);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        // #1478: the layout builds a's boxes again and keeps b's.
        Assert.Equal(NodeFlags.SelfLayoutDirty, a.Flags);
        Assert.Equal(NodeFlags.None, b.Flags);
        Assert.True(a.ParentElement!.Flags.HasFlag(NodeFlags.ChildLayoutDirty));
    }

    [Fact]
    public void Every_style_update_names_the_cause_of_a_full_recalculation_and_counts_its_restyled_elements()
    {
        var page = new StyledDocument();
        var list = page.Add("ul");
        for (var i = 0; i < 10; i++)
        {
            page.Add(list, "li");
        }

        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        // A structural rule for the body's children and a class of the body used for its descendants (#1615: without them an
        // insertion or a class restyles only what changed).
        const string Css = "li { color: red } body > ul:first-child { margin: 0 } .dark li { color: blue }";
        engine.SetStyleSheets(page.Document, [parser.ParseStyleSheet(Css, new CssParseOptions(page.Document.Url, CssOrigin.Author))]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(new StyleUpdateStats(14, FullStyleCause.Initial), engine.LastUpdate);

        // Inside the list: the new item only, no full recalculation.
        page.Add(list, "li");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(new StyleUpdateStats(1, FullStyleCause.None), engine.LastUpdate);

        // Under the body, where the structural rule looks at the children: the whole body again.
        page.Add("p");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(new StyleUpdateStats(13, FullStyleCause.Insertion), engine.LastUpdate);

        page.Body.SetAttribute("class", "dark");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(FullStyleCause.Attribute, engine.LastUpdate.FullRecalc);

        engine.UpdateStyles(page.Document, new StyleEnvironment(new Size(400, 600), 1));
        Assert.Equal(FullStyleCause.Viewport, engine.LastUpdate.FullRecalc);

        // A new sheet restyles everything; the insertion in the same update adds no cause of its own.
        engine.SetStyleSheets(page.Document, [parser.ParseStyleSheet("li { color: blue }", new CssParseOptions(page.Document.Url, CssOrigin.Author))]);
        page.Add("p");
        engine.UpdateStyles(page.Document, new StyleEnvironment(new Size(400, 600), 1));
        Assert.Equal(FullStyleCause.StyleSheets, engine.LastUpdate.FullRecalc);

        // Nothing changed: nothing restyled.
        engine.UpdateStyles(page.Document, new StyleEnvironment(new Size(400, 600), 1));
        Assert.Equal(default, engine.LastUpdate);
    }

    private static (AngleSharpStyleEngine Engine, int Restyled) Styled(StyledDocument page, string css)
    {
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        engine.SetStyleSheets(page.Document, [parser.ParseStyleSheet(css, new CssParseOptions(page.Document.Url, CssOrigin.Author))]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        return (engine, engine.RestyledElements);
    }
}
