using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>
/// The fine invalidation of DOM changes (#1615): after each kind of change (class, id, attribute, style attribute, insert,
/// remove) the incremental style update gives the same styles as a full recomputation, and it restyles only what the rules
/// need.
/// </summary>
public sealed class DomChangeInvalidationTests
{
    private static readonly Url PageUrl = Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException();

    public static TheoryData<string> Rules =>
    [
        ".a { color: rgb(0, 128, 0) } .a span { color: rgb(0, 0, 255) } .list > .a { font-size: 20px }",
        "#x { color: rgb(0, 128, 0) } #x + p { color: rgb(0, 0, 255) } #x ~ p span { color: rgb(255, 0, 0) } #list #x span { font-size: 30px }",
        "[data-x] { color: rgb(0, 128, 0) } [data-x] + p { color: rgb(0, 0, 255) } [data-x] span { font-size: 25px } [class~=a] { font-size: 12px }",
        ".a + p { color: rgb(0, 128, 0) } .a ~ p span { color: rgb(0, 0, 255) } :is(.a + p) span { font-size: 22px }",
        "p:nth-child(2n) { color: rgb(0, 128, 0) } p:nth-child(odd of .a) { color: rgb(0, 0, 255) } p:nth-last-child(1 of .a) span { font-size: 18px }",
        "p:first-child { color: rgb(0, 128, 0) } p:last-child { color: rgb(0, 0, 255) } p:only-child { color: rgb(255, 0, 0) } p:first-of-type span { font-size: 21px }",
        "div:empty { color: rgb(0, 128, 0) } div:empty + div { color: rgb(0, 0, 255) } :not(:empty) > span { font-size: 19px }",
        ".list:has(.a) { color: rgb(0, 128, 0) } p:has(+ .a) { color: rgb(0, 0, 255) } div:has(span.a) p { color: rgb(255, 0, 0) }",
        "p { color: rgb(255, 0, 0) } :not(.a) > span { color: rgb(0, 128, 0) } .list { font-size: 14px } span { font-size: 1.5em }",
    ];

    public static TheoryData<string> Changes =>
    [
        "add-class", "remove-class", "unused-class", "set-id", "remove-id", "set-attribute", "remove-attribute", "style-attribute",
        "insert", "remove", "fill-empty", "empty-a-div", "class-on-span",
    ];

    public static TheoryData<string, string> RulesAndChanges()
    {
        var data = new TheoryData<string, string>();
        foreach (var rules in Rules)
        {
            foreach (var change in Changes)
            {
                data.Add(rules.Data, change.Data);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RulesAndChanges))]
    public void A_change_gives_the_styles_of_a_full_recomputation(string css, string change)
    {
        var page = Page(out var items, out var boxes);
        var engine = Styled(page, css);

        Change(page, items, boxes, change);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        AssertSameAsFull(page, engine, css, change);

        // A second round on the same engine: flags or recorded changes the first round left behind would show now.
        items[1].SetAttribute("class", "a");
        items[1].SetAttribute("data-x", "2");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        AssertSameAsFull(page, engine, css, change + " and a second change");
    }

    [Fact]
    public void An_attribute_no_rule_uses_restyles_only_the_element()
    {
        var page = Page(out var items, out _);
        var engine = Styled(page, "p { color: rgb(255, 0, 0) } [data-x] + p { color: rgb(0, 128, 0) }");

        items[2].SetAttribute("title", "x");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(1, engine.RestyledElements);

        // Used left of a sibling combinator: the item and the following items with their spans.
        items[2].SetAttribute("data-x", "1");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(7, engine.RestyledElements);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(items[3]).Color);
    }

    [Fact]
    public void An_attribute_the_descendants_look_at_restyles_the_subtree()
    {
        var page = Page(out var items, out _);
        var engine = Styled(page, "span:lang(de) { color: rgb(0, 128, 0) }");

        items[2].SetAttribute("lang", "de");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of((Element)items[2].FirstChild!).Color);
    }

    [Fact]
    public void Inserting_a_first_option_restyles_the_option_that_was_checked_by_default()
    {
        var page = new StyledDocument();
        var select = page.Add("select");
        page.Add(select, "option");
        page.Add(select, "option");
        const string Css = "option { color: rgb(255, 0, 0) } option:checked { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);

        select.InsertBefore(page.Document.CreateElement("option"), select.FirstChild);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        AssertSameAsFull(page, engine, Css, "an option inserted");
    }

    [Fact]
    public void Inserting_right_to_left_text_restyles_an_element_with_dir_auto()
    {
        var page = new StyledDocument();
        var box = page.Add("div", ("dir", "auto"));
        page.Add(box, "span");
        const string Css = "div:dir(rtl) { color: rgb(0, 128, 0) } :dir(rtl) > span { font-size: 30px }";
        var engine = Styled(page, Css);

        box.InsertBefore(page.Document.CreateTextNode("\u05E9\u05DC\u05D5\u05DD"), box.FirstChild);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        AssertSameAsFull(page, engine, Css, "right-to-left text inserted");
    }

    [Fact]
    public void Inserting_right_to_left_text_restyles_the_tagged_children_of_dir_auto()
    {
        var page = new StyledDocument();
        var box = page.Add("div", ("dir", "auto"));
        var span = page.Add(box, "span");
        const string Css = "span { color: rgb(255, 0, 0) } span:dir(rtl) { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);

        box.InsertBefore(page.Document.CreateTextNode("\u05E9\u05DC\u05D5\u05DD"), box.FirstChild);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(span).Color);
        AssertSameAsFull(page, engine, Css, "right-to-left text inserted");
    }

    [Fact]
    public void Inserting_right_to_left_text_deeper_in_dir_auto_restyles_the_other_children()
    {
        var page = new StyledDocument();
        var box = page.Add("div", ("dir", "auto"));
        var paragraph = page.Add(box, "p");
        var span = page.Add(box, "span");
        span.AppendChild(page.Document.CreateTextNode("x"));
        const string Css = "span { color: rgb(255, 0, 0) } span:dir(rtl) { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);
        Assert.Equal(new Color(255, 0, 0, 255), StyledDocument.Of(span).Color);

        paragraph.AppendChild(page.Document.CreateTextNode("\u05E9\u05DC\u05D5\u05DD"));
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(span).Color);
        AssertSameAsFull(page, engine, Css, "right-to-left text inserted deeper");
    }

    [Fact]
    public void Inserting_a_checked_radio_into_a_form_makes_a_required_one_valid()
    {
        var page = new StyledDocument();
        var form = page.Add("form");
        var required = page.Add(form, "input", ("type", "radio"), ("name", "g"), ("required", ""));
        const string Css = "input { color: rgb(255, 0, 0) } input:valid { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);
        Assert.Equal(new Color(255, 0, 0, 255), StyledDocument.Of(required).Color);

        page.Add(form, "input", ("type", "radio"), ("name", "g"), ("checked", ""));
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(required).Color);
        AssertSameAsFull(page, engine, Css, "a checked radio inserted");
    }

    [Fact]
    public void Checking_a_radio_by_attribute_makes_a_required_one_of_its_group_valid()
    {
        var page = new StyledDocument();
        var first = page.Add("input", ("type", "radio"), ("name", "g"));
        var required = page.Add("input", ("type", "radio"), ("name", "g"), ("required", ""));
        const string Css = "input { color: rgb(255, 0, 0) } input:valid { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);
        Assert.Equal(new Color(255, 0, 0, 255), StyledDocument.Of(required).Color);

        first.SetAttribute("checked", "");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(required).Color);
        AssertSameAsFull(page, engine, Css, "a radio checked by attribute");
    }

    [Fact]
    public void Text_in_a_textarea_restyles_its_placeholder_shown()
    {
        var page = new StyledDocument();
        var area = page.Add("textarea", ("placeholder", "x"));
        const string Css = "textarea { color: rgb(255, 0, 0) } textarea:placeholder-shown { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(area).Color);

        area.AppendChild(page.Document.CreateTextNode("abc"));
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(new Color(255, 0, 0, 255), StyledDocument.Of(area).Color);
        AssertSameAsFull(page, engine, Css, "text inserted into a textarea");

        area.RemoveChild(area.FirstChild!);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(area).Color);
        AssertSameAsFull(page, engine, Css, "text removed from a textarea");
    }

    [Fact]
    public void Filling_a_required_textarea_without_a_form_restyles_an_untagged_validity_rule()
    {
        var page = new StyledDocument();
        var area = page.Add("textarea", ("required", ""));
        const string Css = "textarea { color: rgb(0, 128, 0) } :invalid { color: rgb(255, 0, 0) }";
        var engine = Styled(page, Css);
        Assert.Equal(new Color(255, 0, 0, 255), StyledDocument.Of(area).Color);

        area.AppendChild(page.Document.CreateTextNode("abc"));
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(area).Color);
        AssertSameAsFull(page, engine, Css, "a required textarea filled");
    }

    [Fact]
    public void Checking_a_radio_without_a_form_restyles_its_group()
    {
        var page = new StyledDocument();
        var first = page.Add(page.Add("div"), "input", ("type", "radio"), ("name", "g"));
        var second = page.Add(page.Add("div"), "input", ("type", "radio"), ("name", "g"));
        const string Css = "input { color: rgb(255, 0, 0) } input:indeterminate { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(second).Color);

        first.SetAttribute("checked", "");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(255, 0, 0, 255), StyledDocument.Of(second).Color);
        AssertSameAsFull(page, engine, Css, "a radio without a form checked");
    }

    [Fact]
    public void Inserting_an_option_into_an_earlier_optgroup_restyles_the_option_checked_by_default()
    {
        var page = new StyledDocument();
        var select = page.Add("select");
        var first = page.Add(select, "optgroup");
        var second = page.Add(select, "optgroup");
        var shown = page.Add(second, "option");
        const string Css = "option { color: rgb(255, 0, 0) } option:checked { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(shown).Color);

        first.AppendChild(page.Document.CreateElement("option"));
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(255, 0, 0, 255), StyledDocument.Of(shown).Color);
        AssertSameAsFull(page, engine, Css, "an option inserted into an earlier optgroup");
    }

    [Fact]
    public void Inserting_a_submit_button_into_an_earlier_container_restyles_the_old_default_button()
    {
        var page = new StyledDocument();
        var form = page.Add("form");
        var before = page.Add(form, "div");
        var after = page.Add(form, "div");
        var old = page.Add(after, "button");
        const string Css = "button { color: rgb(255, 0, 0) } button:default { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(old).Color);

        before.AppendChild(page.Document.CreateElement("button"));
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(255, 0, 0, 255), StyledDocument.Of(old).Color);
        AssertSameAsFull(page, engine, Css, "a submit button inserted into an earlier container");
    }

    [Fact]
    public void Changing_the_type_of_the_default_button_restyles_the_next_one()
    {
        var page = new StyledDocument();
        var form = page.Add("form");
        var first = page.Add(form, "button");
        var second = page.Add(page.Add(form, "div"), "button");
        const string Css = "button { color: rgb(255, 0, 0) } button:default { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(first).Color);

        first.SetAttribute("type", "button");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(second).Color);
        AssertSameAsFull(page, engine, Css, "the type of the default button changed");
    }

    [Fact]
    public void Enabling_the_first_option_restyles_the_option_checked_by_default()
    {
        var page = new StyledDocument();
        var select = page.Add("select");
        var first = page.Add(select, "option", ("disabled", ""));
        var second = page.Add(select, "option");
        const string Css = "option { color: rgb(255, 0, 0) } option:checked { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(second).Color);

        first.RemoveAttribute("disabled");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(255, 0, 0, 255), StyledDocument.Of(second).Color);
        AssertSameAsFull(page, engine, Css, "the first option enabled");
    }

    [Fact]
    public void Inserting_a_sibling_before_a_shadow_host_restyles_its_host_rules()
    {
        var page = new StyledDocument();
        var list = page.Add("div");
        var host = page.Add(list, "div");
        var root = host.AttachShadow(ShadowRootMode.Open);
        page.Add(root, "span");
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        engine.SetStyleSheets(page.Document, []);
        engine.SetShadowStyleSheets(root,
            [parser.ParseStyleSheet(":host(:first-child) { color: rgb(0, 128, 0) } :host { color: rgb(255, 0, 0) }", new CssParseOptions(PageUrl, CssOrigin.Author))]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(host).Color);

        list.InsertBefore(page.Document.CreateElement("p"), host);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(255, 0, 0, 255), StyledDocument.Of(host).Color);
    }

    [Fact]
    public void A_class_on_a_slotted_element_restyles_its_slotted_siblings_for_nth_child_of()
    {
        var page = new StyledDocument();
        var host = page.Add("div");
        var items = new Element[4];
        for (var i = 0; i < items.Length; i++)
        {
            items[i] = page.Add(host, "p");
        }

        var root = host.AttachShadow(ShadowRootMode.Open);
        page.Add(root, "slot");
        const string Css = "p { color: rgb(255, 0, 0) } p:nth-child(odd of .a) { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);

        items[0].SetAttribute("class", "a");
        items[2].SetAttribute("class", "a");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        items[0].SetAttribute("class", "");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(items[2]).Color);
        AssertSameAsFull(page, engine, Css, "a slotted class removed");
    }

    [Fact]
    public void A_class_no_rule_uses_restyles_nothing_and_a_used_one_only_the_element()
    {
        var page = Page(out var items, out _);
        var engine = Styled(page, "p { color: rgb(255, 0, 0) } .a { color: rgb(0, 128, 0) } .list { font-size: 14px }");

        items[2].SetAttribute("class", "unused");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(0, engine.RestyledElements);

        items[2].SetAttribute("class", "unused a");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        // The item, and its span, which inherits the new colour.
        Assert.Equal(2, engine.RestyledElements);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(items[2]).Color);
    }

    [Fact]
    public void An_id_in_an_ancestor_position_restyles_the_subtree_but_not_the_siblings()
    {
        var page = Page(out var items, out _);
        var engine = Styled(page, "#x span { color: rgb(0, 128, 0) }");

        items[2].SetAttribute("id", "x");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        // The item and its span.
        Assert.Equal(2, engine.RestyledElements);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of((Element)items[2].FirstChild!).Color);
    }

    [Fact]
    public void A_class_left_of_a_sibling_combinator_restyles_the_following_siblings()
    {
        var page = Page(out var items, out _);
        var engine = Styled(page, ".a + p { color: rgb(0, 128, 0) }");

        items[2].SetAttribute("class", "a");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        // The item itself is not the subject of any rule; the three following items, and their spans, which inherit the colour.
        Assert.Equal(6, engine.RestyledElements);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(items[3]).Color);
    }

    [Fact]
    public void The_style_attribute_restyles_the_element_and_passes_inherited_values_to_its_children()
    {
        var page = Page(out var items, out _);
        var engine = Styled(page, "p { color: rgb(255, 0, 0) }");

        items[2].SetAttribute("style", "color: rgb(0, 0, 255)");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        // The item; its span inherits the new colour.
        Assert.Equal(2, engine.RestyledElements);
        Assert.Equal(new Color(0, 0, 255, 255), StyledDocument.Of((Element)items[2].FirstChild!).Color);
    }

    [Fact]
    public void Inserting_and_removing_an_item_restyles_only_the_new_item_without_structural_rules()
    {
        var page = Page(out var items, out _);
        var engine = Styled(page, "li { color: rgb(255, 0, 0) } .a { color: rgb(0, 128, 0) }");
        var list = items[0].ParentElement!;

        var inserted = page.Document.CreateElement("p");
        list.InsertBefore(inserted, items[3]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(1, engine.RestyledElements);

        list.RemoveChild(inserted);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(0, engine.RestyledElements);
    }

    [Fact]
    public void Inserting_an_item_restyles_its_siblings_with_structural_rules()
    {
        var page = Page(out var items, out _);
        var engine = Styled(page, "p:nth-child(2n) { color: rgb(0, 128, 0) }");
        var list = items[0].ParentElement!;

        list.InsertBefore(page.Document.CreateElement("p"), items[3]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        // All seven items with their six spans.
        Assert.Equal(13, engine.RestyledElements);
    }

    [Fact]
    public void A_structural_rule_of_another_tag_leaves_the_siblings_alone()
    {
        var page = Page(out var items, out _);
        var engine = Styled(page, "li:first-child { color: rgb(0, 128, 0) } p { color: rgb(255, 0, 0) }");
        var list = items[0].ParentElement!;

        list.InsertBefore(page.Document.CreateElement("p"), items[0]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(1, engine.RestyledElements);
    }

    [Fact]
    public void A_custom_element_defined_later_restyles_the_siblings_of_nth_child_of_defined()
    {
        // As WPT css/selectors/invalidation/nth-child-of-pseudo-class.html.
        var page = new StyledDocument();
        var list = page.Add("div");
        page.Add(list, "not-defined");
        var late = page.Add(list, "my-element");
        var first = page.Add(list, "p");
        var second = page.Add(list, "p");
        late.CustomElementState = CustomElementState.Undefined;
        const string Css = "p { color: rgb(255, 0, 0) } p:nth-child(odd of :defined) { color: rgb(0, 128, 0) }";
        var engine = Styled(page, Css);
        var before = (StyledDocument.Of(first).Color, StyledDocument.Of(second).Color);

        late.CustomElementState = CustomElementState.Custom;
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        var incremental = (StyledDocument.Of(first).Color, StyledDocument.Of(second).Color);
        Styled(page, Css);

        Assert.NotEqual(before, incremental);
        Assert.Equal((StyledDocument.Of(first).Color, StyledDocument.Of(second).Color), incremental);
    }

    // The page of DomChangeBenchmarks (tests/ManagedWebEngine.Benchmarks/PipelineBenchmarks.cs): a form, a list of 2000 items
    // with a bold word each, 200 paragraphs; its counts are in docs/investigations/layout-baseline.md.
    [Fact]
    public void The_dom_change_benchmark_restyles_the_changed_item_only()
    {
        const string Css = "body { font-family: sans-serif; } li { padding: 2px 4px; border-bottom: 1px solid #ddd; } "
            + ".active { color: #c00; font-weight: bold; } input { width: 300px; }";
        var page = new StyledDocument();
        var label = page.Add(page.Add("form"), "label");
        page.Add(label, "input", ("id", "field"), ("type", "text"), ("value", ""));
        var list = page.Add("ul", ("id", "list"));
        Element? middle = null;
        for (var i = 0; i < 2000; i++)
        {
            var item = i == 1000 ? page.Add(list, "li", ("id", "middle")) : page.Add(list, "li");
            item.AppendChild(page.Document.CreateTextNode($"Item {i} with a "));
            page.Add(item, "b").AppendChild(page.Document.CreateTextNode("few"));
            middle ??= i == 1000 ? item : null;
        }

        for (var i = 0; i < 200; i++)
        {
            var paragraph = page.Add("p");
            page.Add(paragraph, "b");
            page.Add(paragraph, "i");
        }

        var engine = Styled(page, Css);

        // ClassToggle: the item and its bold word, which inherits the colour and the weight.
        middle!.SetAttribute("class", "active");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(2, engine.RestyledElements);
        middle.SetAttribute("class", "");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(2, engine.RestyledElements);

        // ListInsert: the inserted item; removing it again restyles nothing.
        var inserted = page.Document.CreateElement("li");
        inserted.AppendChild(page.Document.CreateTextNode("Inserted item"));
        list.InsertBefore(inserted, middle);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(1, engine.RestyledElements);
        list.RemoveChild(inserted);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(0, engine.RestyledElements);
    }

    // body > div.list#list > six p, each with a span (the first with class a); two divs, one empty, one with a span.
    private static StyledDocument Page(out Element[] items, out Element[] boxes)
    {
        var page = new StyledDocument();
        var list = page.Add("div", ("class", "list"), ("id", "list"));
        items = new Element[6];
        for (var i = 0; i < items.Length; i++)
        {
            items[i] = i == 0 ? page.Add(list, "p", ("class", "a")) : page.Add(list, "p");
            page.Add(items[i], "span");
        }

        var empty = page.Add("div");
        var full = page.Add("div");
        page.Add(full, "span");
        page.Add("div");
        boxes = [empty, full];
        return page;
    }

    private static void Change(StyledDocument page, Element[] items, Element[] boxes, string change)
    {
        switch (change)
        {
            case "add-class":
                items[2].SetAttribute("class", "a");
                break;
            case "remove-class":
                items[0].SetAttribute("class", "");
                break;
            case "unused-class":
                items[2].SetAttribute("class", "unused");
                break;
            case "set-id":
                items[2].SetAttribute("id", "x");
                break;
            case "remove-id":
                items[0].SetAttribute("id", "x");
                items[0].RemoveAttribute("id");
                items[3].SetAttribute("id", "x");
                break;
            case "set-attribute":
                items[2].SetAttribute("data-x", "1");
                break;
            case "remove-attribute":
                items[0].SetAttribute("data-x", "1");
                items[0].RemoveAttribute("data-x");
                break;
            case "style-attribute":
                items[2].SetAttribute("style", "font-size: 40px; color: rgb(1, 2, 3)");
                break;
            case "insert":
                items[0].ParentNode!.InsertBefore(page.Document.CreateElement("p"), items[3]);
                break;
            case "remove":
                items[0].ParentNode!.RemoveChild(items[0]);
                break;
            case "fill-empty":
                page.Add(boxes[0], "span");
                break;
            case "empty-a-div":
                boxes[1].RemoveChild(boxes[1].FirstChild!);
                break;
            case "class-on-span":
                ((Element)items[4].FirstChild!).SetAttribute("class", "a");
                break;
        }
    }

    // The styles of the incremental update against a full recomputation by a new engine (which leaves its styles in place).
    private static void AssertSameAsFull(StyledDocument page, AngleSharpStyleEngine engine, string css, string change)
    {
        var incremental = Snapshot(page.Document);
        var full = Styled(page, css);
        Assert.True(full.RestyledElements > 0 && full != engine);
        var expected = Snapshot(page.Document);

        Assert.Equal(expected.Count, incremental.Count);
        foreach (var (element, style) in expected)
        {
            Assert.True(Equals(style, incremental[element]),
                $"<{element.LocalName} class=\"{element.GetAttribute("class")}\" id=\"{element.Id}\"> differs after {change}");
        }
    }

    private static AngleSharpStyleEngine Styled(StyledDocument page, string css)
    {
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        engine.SetStyleSheets(page.Document, [parser.ParseStyleSheet(css, new CssParseOptions(PageUrl, CssOrigin.Author))]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        return engine;
    }

    private static Dictionary<Element, ComputedStyle> Snapshot(Document document)
    {
        var result = new Dictionary<Element, ComputedStyle>();
        for (Node? node = document.DocumentElement; node is not null; node = Next(node, document))
        {
            if (node is Element element && element.IsConnected)
            {
                result[element] = StyledDocument.Of(element);
            }
        }

        return result;
    }

    private static Node? Next(Node node, Node root)
    {
        if (node.FirstChild is { } child)
        {
            return child;
        }

        for (var current = node; current != root; current = current.ParentNode!)
        {
            if (current.NextSibling is { } next)
            {
                return next;
            }
        }

        return null;
    }
}
