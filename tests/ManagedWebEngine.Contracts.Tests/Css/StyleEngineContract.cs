using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Contracts.Tests.Css;

/// <summary>
/// The contract of <see cref="IStyleEngine"/> (design 4.3.2): style sheets plus the own DOM in, a computed style on every
/// element out, cascaded by origin, importance, specificity and order, with inheritance and the dirty flags cleared.
/// </summary>
public abstract class StyleEngineContract
{
    private static readonly Url PageUrl = Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException();
    private static readonly StyleEnvironment Environment = new(new Size(800, 600), 1);

    protected abstract ICssParser CreateParser();

    protected abstract IStyleEngine CreateEngine(ICssParser parser);

    [Fact]
    public void Every_element_gets_a_style_and_the_flags_are_cleared()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p");

        Update(document, "");

        Assert.NotNull(ElementStyle.Of(document.DocumentElement!));
        Assert.NotNull(ElementStyle.Of(body));
        Assert.NotNull(ElementStyle.Of(p));
        Assert.Equal(NodeFlags.None, p.Flags & (NodeFlags.StyleDirty | NodeFlags.SubtreeStyleDirty | NodeFlags.ChildStyleDirty));
        Assert.Equal(NodeFlags.None, document.Flags & (NodeFlags.StyleDirty | NodeFlags.SubtreeStyleDirty | NodeFlags.ChildStyleDirty));
    }

    [Fact]
    public void Matches_tests_an_element_against_a_parsed_selector_list_without_styles()
    {
        var (document, body) = Page();
        var div = Add(document, body, "div", ("class", "box"));
        var a = Add(document, div, "a", ("id", "link"), ("href", "x"));
        var parser = CreateParser();
        var engine = CreateEngine(parser);

        Assert.True(engine.Matches(parser.ParseSelector("div.box > a")!, a));
        Assert.True(engine.Matches(parser.ParseSelector("p, #link")!, a));
        Assert.True(engine.Matches(parser.ParseSelector("a[href]:link")!, a));
        Assert.False(engine.Matches(parser.ParseSelector("body > a")!, a));
        Assert.False(engine.Matches(parser.ParseSelector(".box")!, a));
        Assert.True(engine.Matches(parser.ParseSelector("body .box")!, div));
    }

    [Fact]
    public void Top_layer_element_gets_its_backdrop_and_matches_modal_and_popover_open()
    {
        var (document, body) = Page();
        var dialog = Add(document, body, "dialog", ("open", ""));
        var popover = Add(document, body, "div", ("popover", ""));
        const string css = "dialog:modal { color: red } div:popover-open { color: blue } dialog::backdrop { background-color: green }";
        var engine = Engine(document, css);
        engine.UpdateStyles(document, Environment);
        Assert.Null(ElementStyle.Of(dialog)!.Backdrop);

        dialog.SetState(ElementState.Modal, on: true);
        popover.SetState(ElementState.PopoverOpen, on: true);
        document.AddToTopLayer(dialog);
        engine.UpdateStyles(document, Environment);

        Assert.Equal(new Color(255, 0, 0, 255), Style(dialog).Color);
        Assert.Equal(new Color(0, 0, 255, 255), Style(popover).Color);
        Assert.Equal(new Color(0, 128, 0, 255), ElementStyle.Of(dialog)!.Backdrop!.BackgroundColor);
    }

    [Fact]
    public void Shadow_tree_sheets_style_the_shadow_tree_its_host_and_slotted_elements_and_document_sheets_stay_outside()
    {
        var (document, body) = Page();
        var host = Add(document, body, "x-card");
        var slotted = Add(document, host, "span");
        var root = host.AttachShadow(ShadowRootMode.Open);
        var title = document.CreateElement("h2");
        root.AppendChild(title);
        root.AppendChild(document.CreateElement("slot"));
        var parser = CreateParser();
        var engine = CreateEngine(parser);
        engine.SetStyleSheets(document, [parser.ParseStyleSheet("h2 { color: red }", new CssParseOptions(PageUrl, CssOrigin.Author))]);
        engine.SetShadowStyleSheets(root, [parser.ParseStyleSheet(
            ":host { color: green } h2 { color: blue } ::slotted(span) { font-weight: 700 }", new CssParseOptions(PageUrl, CssOrigin.Author))]);

        engine.UpdateStyles(document, Environment);

        Assert.Equal(new Color(0, 128, 0, 255), Style(host).Color);
        Assert.Equal(new Color(0, 0, 255, 255), Style(title).Color);
        Assert.Equal(700, Style(slotted).FontWeight);
        // Inherited along the flat tree: host, slot, slotted span.
        Assert.Equal(new Color(0, 128, 0, 255), Style(slotted).Color);
    }

    [Fact]
    public void Higher_specificity_wins_over_source_order()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p", ("id", "x"), ("class", "c"));

        Update(document, "#x { color: red } .c { color: blue } p { color: green }");

        Assert.Equal(new Color(255, 0, 0, 255), Style(p).Color);
    }

    [Fact]
    public void Later_rule_wins_at_equal_specificity()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p");

        Update(document, "p { color: red } p { color: blue }");

        Assert.Equal(new Color(0, 0, 255, 255), Style(p).Color);
    }

    [Fact]
    public void Important_wins_over_specificity_and_the_style_attribute()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p", ("id", "x"), ("style", "color: blue"));

        Update(document, "p { color: red !important } #x { color: green }");

        Assert.Equal(new Color(255, 0, 0, 255), Style(p).Color);
    }

    [Fact]
    public void Flex_basis_content_computes_to_content()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p");

        Update(document, "p { flex-basis: content }");

        Assert.Equal(LengthKind.Content, Style(p).FlexBasis.Kind);
    }

    [Fact]
    public void Style_attribute_wins_over_selectors()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p", ("id", "x"), ("style", "color: blue"));

        Update(document, "#x { color: red }");

        Assert.Equal(new Color(0, 0, 255, 255), Style(p).Color);
    }

    [Fact]
    public void Author_sheet_wins_over_the_user_agent_sheet()
    {
        var (document, body) = Page();

        Update(document, "body { margin: 0 }");

        Assert.Equal(new LengthPercentageAuto(0, LengthKind.Length), Style(body).MarginTop);
    }

    [Fact]
    public void Inherited_properties_inherit_and_others_do_not()
    {
        var (document, body) = Page();
        var div = Add(document, body, "div");
        var span = Add(document, div, "span");

        Update(document, "div { color: red; padding-left: 5px }");

        Assert.Equal(new Color(255, 0, 0, 255), Style(span).Color);
        Assert.Equal(new LengthPercentage(0, false), Style(span).PaddingLeft);
    }

    [Fact]
    public void Cursor_inherits_and_outline_does_not()
    {
        var (document, body) = Page();
        var div = Add(document, body, "div");
        var span = Add(document, div, "span");

        Update(document, "div { cursor: move; outline: 2px solid red; outline-offset: 4px }");

        Assert.Equal(Cursor.Move, Style(span).Cursor);
        Assert.Equal((OutlineStyle.Solid, 2f, 4f), (Style(div).OutlineStyle, Style(div).OutlineWidth, Style(div).OutlineOffset));
        Assert.Equal((OutlineStyle.None, 0f, 0f), (Style(span).OutlineStyle, Style(span).OutlineWidth, Style(span).OutlineOffset));
    }

    [Fact]
    public void Outline_color_defaults_to_currentcolor_and_width_to_medium()
    {
        var (document, body) = Page();
        var div = Add(document, body, "div");

        Update(document, "div { color: rgb(0, 128, 0); outline: dotted }");

        Assert.Equal(new Color(0, 128, 0, 255), Style(div).OutlineColor);
        Assert.Equal(3, Style(div).OutlineWidth);
    }

    [Fact]
    public void Links_show_the_pointer_even_inside_a_declared_cursor()
    {
        var (document, body) = Page();
        var a = Add(document, body, "a", ("href", "next.html"));
        var anchor = Add(document, body, "a");

        Update(document, "body { cursor: default }");

        Assert.Equal(Cursor.Pointer, Style(a).Cursor);
        Assert.Equal(Cursor.Default, Style(anchor).Cursor);
    }

    [Fact]
    public void Inherit_initial_and_unset()
    {
        var (document, body) = Page();
        var div = Add(document, body, "div");
        var a = Add(document, div, "p", ("class", "a"));
        var b = Add(document, div, "p", ("class", "b"));
        var c = Add(document, div, "p", ("class", "c"));

        Update(document, "div { color: red; padding-left: 5px } .a { padding-left: inherit } .b { color: initial } .c { color: unset; padding-left: unset }");

        Assert.Equal(new LengthPercentage(5, false), Style(a).PaddingLeft);
        Assert.Equal(new Color(0, 0, 0, 255), Style(b).Color);
        Assert.Equal(new Color(255, 0, 0, 255), Style(c).Color);
        Assert.Equal(new LengthPercentage(0, false), Style(c).PaddingLeft);
    }

    [Fact]
    public void Media_rules_follow_the_environment()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p");
        var engine = Engine(document, "@media (min-width: 1000px) { p { color: red } } @media (max-width: 999px) { p { color: blue } }");

        engine.UpdateStyles(document, Environment);
        Assert.Equal(new Color(0, 0, 255, 255), Style(p).Color);

        engine.UpdateStyles(document, Environment with { ViewportCssPx = new Size(1200, 600) });
        Assert.Equal(new Color(255, 0, 0, 255), Style(p).Color);
    }

    [Fact]
    public void Class_change_recomputes_the_element_and_its_descendants()
    {
        var (document, body) = Page();
        var div = Add(document, body, "div");
        var span = Add(document, div, "span");
        var engine = Engine(document, ".on span { color: red }");
        engine.UpdateStyles(document, Environment);
        Assert.Equal(new Color(0, 0, 0, 255), Style(span).Color);

        div.SetAttribute("class", "on");
        engine.UpdateStyles(document, Environment);

        Assert.Equal(new Color(255, 0, 0, 255), Style(span).Color);
    }

    [Fact]
    public void Element_state_change_restyles_the_state_pseudo_classes()
    {
        var (document, body) = Page();
        var nav = Add(document, body, "nav");
        var a = Add(document, nav, "a", ("href", "/x"));
        var engine = Engine(document, "a:hover { color: red } nav:focus-within a { background-color: blue } a:focus-visible { color: green }");
        engine.UpdateStyles(document, Environment);
        Assert.Equal(new Color(0, 0, 238, 255), Style(a).Color);

        a.SetState(ElementState.Hover, on: true);
        nav.SetState(ElementState.FocusWithin, on: true);
        engine.UpdateStyles(document, Environment);
        Assert.Equal(new Color(255, 0, 0, 255), Style(a).Color);
        Assert.Equal(new Color(0, 0, 255, 255), Style(a).BackgroundColor);
        Assert.Equal(NodeFlags.None, a.Flags & NodeFlags.StateStyleDirty);

        a.SetState(ElementState.FocusVisible, on: true);
        engine.UpdateStyles(document, Environment);
        Assert.Equal(new Color(0, 128, 0, 255), Style(a).Color);

        a.SetState(ElementState.Hover | ElementState.FocusVisible, on: false);
        nav.SetState(ElementState.FocusWithin, on: false);
        engine.UpdateStyles(document, Environment);
        Assert.Equal(new Color(0, 0, 238, 255), Style(a).Color);
        Assert.Equal(new Color(0, 0, 0, 0), Style(a).BackgroundColor);
    }

    [Fact]
    public void Defined_matches_by_the_custom_element_state()
    {
        var (document, body) = Page();
        var div = Add(document, body, "div");
        var item = Add(document, body, "x-item");
        var engine = Engine(document, "div:defined { color: green } x-item:not(:defined) { color: red } x-item:defined { color: blue }");
        engine.UpdateStyles(document, Environment);
        Assert.Equal(new Color(0, 128, 0, 255), Style(div).Color);
        Assert.Equal(new Color(255, 0, 0, 255), Style(item).Color);

        item.CustomElementState = CustomElementState.Custom;
        engine.UpdateStyles(document, Environment);
        Assert.Equal(new Color(0, 0, 255, 255), Style(item).Color);

        item.CustomElementState = CustomElementState.Failed;
        engine.UpdateStyles(document, Environment);
        Assert.Equal(new Color(255, 0, 0, 255), Style(item).Color);
    }

    [Fact]
    public void Class_change_restyles_following_siblings()
    {
        var (document, body) = Page();
        var first = Add(document, body, "li");
        var next = Add(document, body, "li");
        var later = Add(document, body, "li");
        var engine = Engine(document, ".active + li { color: red } .active ~ li { background-color: blue }");
        engine.UpdateStyles(document, Environment);

        first.SetAttribute("class", "active");
        engine.UpdateStyles(document, Environment);

        Assert.Equal(new Color(255, 0, 0, 255), Style(next).Color);
        Assert.Equal(new Color(0, 0, 255, 255), Style(later).BackgroundColor);
    }

    [Fact]
    public void Attribute_change_restyles_descendants()
    {
        var (document, body) = Page();
        var details = Add(document, body, "div");
        var panel = Add(document, details, "div", ("class", "panel"));
        var engine = Engine(document, ".panel { display: none } [data-state=open] .panel { display: block }");
        engine.UpdateStyles(document, Environment);
        Assert.Equal(Display.None, Style(panel).Display);

        details.SetAttribute("data-state", "open");
        engine.UpdateStyles(document, Environment);

        Assert.Equal(DisplayOutside.Block, Style(panel).Display.Outside);
    }

    [Fact]
    public void Inserted_element_gets_a_style_on_the_next_update()
    {
        var (document, body) = Page();
        var engine = Engine(document, "p { color: red }");
        engine.UpdateStyles(document, Environment);

        var p = Add(document, body, "p");
        engine.UpdateStyles(document, Environment);

        Assert.Equal(new Color(255, 0, 0, 255), Style(p).Color);
    }

    [Fact]
    public void Set_style_sheets_replaces_the_sheets()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p");
        var parser = CreateParser();
        var engine = CreateEngine(parser);
        engine.SetStyleSheets(document, [parser.ParseStyleSheet("p { color: red }", new CssParseOptions(PageUrl, CssOrigin.Author))]);
        engine.UpdateStyles(document, Environment);

        engine.SetStyleSheets(document, [parser.ParseStyleSheet("p { color: blue }", new CssParseOptions(PageUrl, CssOrigin.Author))]);
        engine.UpdateStyles(document, Environment);

        Assert.Equal(new Color(0, 0, 255, 255), Style(p).Color);
    }

    [Fact]
    public void Children_of_a_flex_container_are_blockified()
    {
        var (document, body) = Page();
        var flex = Add(document, body, "div");
        var span = Add(document, flex, "span");

        Update(document, "div { display: flex }");

        Assert.Equal(new Display(DisplayOutside.Block, DisplayInside.Flex, false), Style(flex).Display);
        Assert.Equal(DisplayOutside.Block, Style(span).Display.Outside);
    }

    [Fact]
    public void Counters_quotes_list_style_image_and_marker_content_are_computed()
    {
        var (document, body) = Page();
        var list = Add(document, body, "ol");
        list.SetAttribute("start", "5");
        var item = Add(document, list, "li");
        item.SetAttribute("value", "9");
        var q = Add(document, body, "q");

        Update(document, """
            li { counter-increment: step 2; list-style: inside linear-gradient(red, blue); }
            li::marker { content: counters(list-item, ".", lower-roman) ") "; }
            q { quotes: "<" ">"; }
            """);

        Assert.Equal([new CounterChange("list-item", 4)], Style(list).CounterReset);
        Assert.Equal([new CounterChange("step", 2)], Style(item).CounterIncrement);
        Assert.Equal([new CounterChange("list-item", 9)], Style(item).CounterSet);
        Assert.IsType<Gradient>(Style(item).ListStyleImage);
        Assert.Equal(ListStylePosition.Inside, Style(item).ListStylePosition);
        Assert.Equal([new CounterContent("list-item", ".", ListStyleType.LowerRoman), new ContentString(") ")], ElementStyle.Of(item)!.Marker!.Content!);
        Assert.Equal(["<", ">"], Style(q).Quotes!);
        Assert.Equal([new QuoteContent(QuoteKind.Open)], ElementStyle.Of(q)!.Before!.Content!);
    }

    [Fact]
    public void Before_and_after_get_a_style_only_with_string_content()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p");
        var div = Add(document, body, "div");

        Update(document, "p::before { content: \"» \"; color: red } div::after { color: red }");

        Assert.Equal([new ContentString("» ")], ElementStyle.Of(p)!.Before!.Content!);
        Assert.Equal(new Color(255, 0, 0, 255), ElementStyle.Of(p)!.Before!.Color);
        Assert.Null(ElementStyle.Of(p)!.After);
        Assert.Null(ElementStyle.Of(div)!.After);
    }

    [Fact]
    public void Selection_holds_only_the_colours_a_selection_rule_sets()
    {
        var (document, body) = Page();
        var both = Add(document, body, "p");
        var onlyBackground = Add(document, body, "div");
        var none = Add(document, body, "span");

        Update(document, "p::selection { color: white; background-color: #ff0000; width: 10px } div::selection { background: yellow }");

        var selection = ElementStyle.Of(both)!.Selection!.Value;
        Assert.Equal(new Color(255, 255, 255, 255), selection.Color);
        Assert.Equal(new Color(255, 0, 0, 255), selection.BackgroundColor);
        var background = ElementStyle.Of(onlyBackground)!.Selection!.Value;
        Assert.Null(background.Color);
        Assert.Equal(new Color(255, 255, 0, 255), background.BackgroundColor);
        Assert.Null(ElementStyle.Of(none)!.Selection);
        Assert.Null(ElementStyle.Of(both)!.Before);
    }

    [Fact]
    public void Custom_properties_inherit_and_var_is_substituted()
    {
        var (document, body) = Page();
        var div = Add(document, body, "div");
        var p = Add(document, div, "p");

        Update(document, ":root { --brand: #0a66c2; --space: 6px } div { --space: 9px } p { color: var(--brand); padding: var(--space); width: var(--nope) }");

        Assert.Equal("#0a66c2", Style(p).CustomProperties["--brand"]);
        Assert.Equal(new Color(0x0a, 0x66, 0xc2, 255), Style(p).Color);
        Assert.Equal(new LengthPercentage(9, false), Style(p).PaddingLeft);
        Assert.Equal(LengthKind.Auto, Style(p).Width.Kind);
    }

    [Fact]
    public void Keyframes_resolve_against_the_element_merged_per_offset_in_offset_order()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p");
        var engine = Engine(document, """
            @keyframes k { from { opacity: 0 } }
            @keyframes k {
              to { width: 10em; animation-timing-function: steps(2) }
              from { opacity: 0.5; color: var(--c) }
              from { opacity: 0.25 }
            }
            p { font-size: 20px; color: red; --c: blue }
            """);
        engine.UpdateStyles(document, Environment);

        var keyframes = engine.ResolveKeyframes(p, "k");

        // The last @keyframes of a name wins; keyframes of one offset merge, the later declaration winning.
        Assert.Collection(keyframes,
            from =>
            {
                Assert.Equal(0, from.Offset);
                Assert.Equal(0.25f, from.Style.Opacity);
                Assert.Equal(new Color(0, 0, 255, 255), from.Style.Color);
                Assert.Equal(new HashSet<PropertyId> { PropertyId.Opacity, PropertyId.Color }, from.Properties);
                Assert.Null(from.Easing);
            },
            to =>
            {
                Assert.Equal(1, to.Offset);
                // em of the element's own font size; the rest of the style is the element's.
                Assert.Equal(new LengthPercentageAuto(200, LengthKind.Length), to.Style.Width);
                Assert.Equal(new Color(255, 0, 0, 255), to.Style.Color);
                Assert.Equal(new StepsEasing(2, StepPosition.JumpEnd), to.Easing);
                Assert.Equal(new HashSet<PropertyId> { PropertyId.Width }, to.Properties);
            });
        Assert.Empty(engine.ResolveKeyframes(p, "K"));
    }

    [Fact]
    public void Matched_rules_come_highest_precedence_first_with_overridden_declarations()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p", ("id", "x"), ("class", "c"), ("style", "color: green"));
        var engine = Engine(document, "p { color: red; margin-top: 3px } .c { color: blue } #x { color: navy !important } div { color: gray }");
        engine.UpdateStyles(document, Environment);

        var matched = engine.GetMatchedRules(p);

        Assert.Null(matched[0].Rule);
        Assert.Equal(["#x", ".c", "p"], matched.Skip(1).Where(m => m.Origin == CssOrigin.Author).Select(m => m.Rule!.SelectorText));
        Assert.Contains(matched, m => m.Origin == CssOrigin.UserAgent);
        Assert.All(matched.Where(m => m.Rule is not null), m => Assert.NotNull(m.Sheet));
        var author = matched.Where(m => m.Origin == CssOrigin.Author && m.Rule is not null).ToList();
        Assert.False(author[0].Declarations.Single().Overridden);
        Assert.True(author[1].Declarations.Single().Overridden);
        Assert.Equal([true, false], author[2].Declarations.Select(d => d.Overridden));
        Assert.True(matched[0].Declarations.Single().Overridden);
    }

    [Fact]
    public void Matched_rules_are_empty_before_the_first_update()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p");

        Assert.Empty(CreateEngine(CreateParser()).GetMatchedRules(p));
    }

    [Fact]
    public void A_style_attribute_filter_decides_which_style_attributes_apply()
    {
        var (document, body) = Page();
        var allowed = Add(document, body, "p", ("style", "color: red"));
        var refused = Add(document, body, "p", ("style", "color: blue"));
        var engine = Engine(document, "p { color: green }");
        var asked = new List<string>();

        engine.SetStyleAttributeFilter(document, (element, text) =>
        {
            asked.Add(text);
            return element == allowed;
        });
        engine.UpdateStyles(document, Environment);

        Assert.Equal(new Color(255, 0, 0, 255), Style(allowed).Color);
        Assert.Equal(new Color(0, 128, 0, 255), Style(refused).Color);
        Assert.Contains("color: blue", asked);

        engine.SetStyleAttributeFilter(document, null);
        engine.UpdateStyles(document, Environment);

        Assert.Equal(new Color(0, 0, 255, 255), Style(refused).Color);
    }

    [Fact]
    public void Placeholder_style_is_computed_for_text_controls_with_a_placeholder()
    {
        var (document, body) = Page();
        var input = Add(document, body, "input", ("placeholder", "Name"));
        var textarea = Add(document, body, "textarea", ("placeholder", "Text"));
        var without = Add(document, body, "input");
        var p = Add(document, body, "p");

        Update(document, "input { font-size: 10px } input::placeholder { color: rgb(0, 128, 0) }");

        // The placeholder inherits from its control and takes what the ::placeholder rules set.
        Assert.Equal(new Color(0, 128, 0, 255), ElementStyle.Of(input)!.Placeholder!.Color);
        Assert.Equal(10, ElementStyle.Of(input)!.Placeholder!.FontSize);
        // The user-agent default colour of the placeholder text.
        Assert.Equal(new Color(117, 117, 117, 255), ElementStyle.Of(textarea)!.Placeholder!.Color);
        Assert.Null(ElementStyle.Of(without)!.Placeholder);
        Assert.Null(ElementStyle.Of(p)!.Placeholder);
    }

    [Fact]
    public void Form_state_pseudo_classes_follow_the_form_state_after_an_update()
    {
        var (document, body) = Page();
        var box = Add(document, body, "input", ("type", "checkbox"));
        var label = Add(document, body, "label");
        var field = Add(document, body, "input", ("type", "email"), ("placeholder", "Mail"));
        var parser = CreateParser();
        var engine = CreateEngine(parser);
        engine.SetStyleSheets(document, [parser.ParseStyleSheet(
            "label, input { color: rgb(255, 0, 0) } :checked + label, input:invalid { color: rgb(0, 128, 0) }",
            new CssParseOptions(PageUrl, CssOrigin.Author))]);
        engine.UpdateStyles(document, Environment);

        box.GetOrCreateFormState(string.Empty).Checked = true;
        field.GetOrCreateFormState(string.Empty).SetValue("no-address", 10);
        engine.UpdateStyles(document, Environment);

        Assert.Equal(new Color(0, 128, 0, 255), Style(label).Color);
        Assert.Equal(new Color(0, 128, 0, 255), Style(field).Color);
        Assert.True(engine.Matches(parser.ParseSelector("input:checked")!, box));
        Assert.True(engine.Matches(parser.ParseSelector("body:has(> input:checked)")!, body));
        Assert.False(engine.Matches(parser.ParseSelector("input:placeholder-shown")!, field));
    }

    [Fact]
    public void Target_lang_and_dir_match_in_the_cascade()
    {
        var (document, body) = Page();
        var section = Add(document, body, "section", ("id", "s"), ("lang", "de"), ("dir", "rtl"));
        var other = Add(document, body, "p");
        section.SetState(ElementState.Target, on: true);
        document.ContentLanguage = "fr";

        Update(document, ":target:lang(de):dir(rtl) { color: rgb(0, 128, 0) } p:lang(fr) { color: rgb(0, 0, 255) }");

        Assert.Equal(new Color(0, 128, 0, 255), Style(section).Color);
        Assert.Equal(new Color(0, 0, 255, 255), Style(other).Color);
    }

    [Fact]
    public void Line_clamp_properties_reach_the_computed_style()
    {
        var (document, body) = Page();
        var legacy = Add(document, body, "p", ("class", "legacy"));
        var standard = Add(document, body, "p", ("class", "standard"));
        Update(document, ".legacy { display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 3 } .standard { line-clamp: 2 }");

        Assert.True(Style(legacy).Display.WebkitBox);
        Assert.Equal(DisplayInside.FlowRoot, Style(legacy).Display.Inside);
        Assert.Equal(3, Style(legacy).EffectiveLineClamp);
        Assert.Equal(2, Style(standard).EffectiveLineClamp);
        Assert.Null(Style(body).EffectiveLineClamp);
    }

    [Fact]
    public void Container_properties_reach_the_computed_style_and_containers_are_reported()
    {
        var (document, body) = Page();
        var container = Add(document, body, "div", ("class", "c"));
        var p = Add(document, container, "p");
        var engine = Engine(document, ".c { container: card / size }");
        engine.UpdateStyles(document, Environment);

        Assert.Equal(ContainerType.Size, ElementStyle.Of(container)!.Style.ContainerType);
        Assert.Equal(["card"], ElementStyle.Of(container)!.Style.ContainerName);
        Assert.Equal(ContainerType.Normal, ElementStyle.Of(p)!.Style.ContainerType);
        Assert.Equal([container], engine.GetQueryContainers(document));
    }

    [Fact]
    public void Container_sizes_restyle_the_subtree_only_when_something_depends_on_them()
    {
        var (document, body) = Page();
        var container = Add(document, body, "div", ("class", "c"));
        var p = Add(document, container, "p");
        var plain = Engine(document, ".c { container-type: inline-size }");
        plain.UpdateStyles(document, Environment);
        Assert.False(plain.SetContainerSizes(document, new Dictionary<Element, Size> { [container] = new(500, 0) }));

        var engine = Engine(document, ".c { container-type: inline-size } @container (min-width: 400px) { p { color: red } }");
        engine.UpdateStyles(document, Environment);
        Assert.Equal(new Color(0, 0, 0, 255), ElementStyle.Of(p)!.Style.Color);

        Assert.True(engine.SetContainerSizes(document, new Dictionary<Element, Size> { [container] = new(500, 0) }));
        engine.UpdateStyles(document, Environment);
        Assert.Equal(new Color(255, 0, 0, 255), ElementStyle.Of(p)!.Style.Color);
        Assert.False(engine.SetContainerSizes(document, new Dictionary<Element, Size> { [container] = new(500, 0) }));
    }

    [Fact]
    public void Query_units_resolve_against_the_container_size()
    {
        var (document, body) = Page();
        var container = Add(document, body, "div", ("class", "c"));
        var p = Add(document, container, "p");
        var engine = Engine(document, ".c { container-type: size } p { width: 50cqw; height: 10cqh }");
        engine.UpdateStyles(document, Environment);
        Assert.Equal(400, ElementStyle.Of(p)!.Style.Width.Value);

        Assert.True(engine.SetContainerSizes(document, new Dictionary<Element, Size> { [container] = new(300, 200) }));
        engine.UpdateStyles(document, Environment);
        Assert.Equal(150, ElementStyle.Of(p)!.Style.Width.Value);
        Assert.Equal(20, ElementStyle.Of(p)!.Style.Height.Value);
    }

    private void Update(Document document, string css) => Engine(document, css).UpdateStyles(document, Environment);

    private IStyleEngine Engine(Document document, string css)
    {
        var parser = CreateParser();
        var engine = CreateEngine(parser);
        engine.SetStyleSheets(document, [parser.ParseStyleSheet(css, new CssParseOptions(PageUrl, CssOrigin.Author))]);
        return engine;
    }

    private static ComputedStyle Style(Element element) => ElementStyle.Of(element)!.Style;

    [Fact]
    public void Transition_and_animation_properties_compute_to_lists()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p");

        Update(document, """
            p { transition: opacity 0.2s linear, transform 1s; animation: spin 2s steps(4) infinite reverse forwards paused }
            """);

        var style = Style(p);
        Assert.Equal(["opacity", "transform"], style.TransitionProperty);
        Assert.Equal([200f, 1000f], style.TransitionDuration);
        Assert.Equal([EasingFunction.Linear, EasingFunction.Ease], style.TransitionTimingFunction);
        Assert.Equal([0f, 0f], style.TransitionDelay);
        Assert.Equal(["spin"], style.AnimationName);
        Assert.Equal([2000f], style.AnimationDuration);
        Assert.Equal([new StepsEasing(4, StepPosition.JumpEnd)], style.AnimationTimingFunction);
        Assert.Equal([float.PositiveInfinity], style.AnimationIterationCount);
        Assert.Equal([AnimationDirection.Reverse], style.AnimationDirection);
        Assert.Equal([AnimationFillMode.Forwards], style.AnimationFillMode);
        Assert.Equal([AnimationPlayState.Paused], style.AnimationPlayState);
    }

    [Fact]
    public void Transition_and_animation_properties_start_initial_and_do_not_inherit()
    {
        var (document, body) = Page();
        var p = Add(document, body, "p");

        Update(document, "body { transition: none; animation: spin 1s }");

        var style = Style(p);
        Assert.Empty(Style(body).TransitionProperty);
        Assert.Equal(["all"], style.TransitionProperty);
        Assert.Equal([0f], style.TransitionDuration);
        Assert.Equal([EasingFunction.Ease], style.TransitionTimingFunction);
        Assert.Equal([(string?)null], style.AnimationName);
        Assert.Equal([1f], style.AnimationIterationCount);
        Assert.Equal([AnimationPlayState.Running], style.AnimationPlayState);
    }

    private static (Document Document, Element Body) Page()
    {
        var document = new Document(PageUrl);
        var html = document.CreateElement("html");
        var body = document.CreateElement("body");
        document.AppendChild(html);
        html.AppendChild(document.CreateElement("head"));
        html.AppendChild(body);
        return (document, body);
    }

    private static Element Add(Document document, Node parent, string name, params (string Name, string Value)[] attributes)
    {
        var element = document.CreateElement(name);
        foreach (var (attributeName, value) in attributes)
        {
            element.SetAttribute(attributeName, value);
        }

        parent.AppendChild(element);
        return element;
    }
}

public sealed class AngleSharpStyleEngineContract : StyleEngineContract
{
    protected override ICssParser CreateParser() => new AngleSharpCssParser();

    protected override IStyleEngine CreateEngine(ICssParser parser) => new AngleSharpStyleEngine(parser);
}
