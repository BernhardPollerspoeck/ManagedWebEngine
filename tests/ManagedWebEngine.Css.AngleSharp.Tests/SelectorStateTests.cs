using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>The form pseudo-classes, :target, :lang(), :dir(), :has() and ::placeholder of #1234, and their restyles.</summary>
public sealed class SelectorStateTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);

    private static readonly Url PageUrl = Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException();

    private static bool Matches(Element element, string selector) =>
        SelectorMatcher.MatchesAny(Assert.IsType<SelectorList>(SelectorMapper.Parse(selector)), element);

    private static Specificity SpecificityOf(string selector) =>
        Assert.Single(Assert.IsType<SelectorList>(SelectorMapper.Parse(selector)).Selectors).Specificity;

    [Theory]
    [InlineData(":checked", 0, 1, 0)]
    [InlineData(":indeterminate", 0, 1, 0)]
    [InlineData(":default", 0, 1, 0)]
    [InlineData(":disabled", 0, 1, 0)]
    [InlineData(":enabled", 0, 1, 0)]
    [InlineData(":required", 0, 1, 0)]
    [InlineData(":optional", 0, 1, 0)]
    [InlineData(":read-only", 0, 1, 0)]
    [InlineData(":read-write", 0, 1, 0)]
    [InlineData(":placeholder-shown", 0, 1, 0)]
    [InlineData(":valid", 0, 1, 0)]
    [InlineData(":invalid", 0, 1, 0)]
    [InlineData(":in-range", 0, 1, 0)]
    [InlineData(":out-of-range", 0, 1, 0)]
    [InlineData(":user-valid", 0, 1, 0)]
    [InlineData(":user-invalid", 0, 1, 0)]
    [InlineData(":target", 0, 1, 0)]
    [InlineData(":lang(de)", 0, 1, 0)]
    [InlineData(":lang(\"de\", en-US)", 0, 1, 0)]
    [InlineData(":dir(rtl)", 0, 1, 0)]
    [InlineData("input::placeholder", 0, 0, 2)]
    [InlineData(".card:has(img)", 0, 1, 1)]
    [InlineData(".card:has(> #a.b, + p)", 1, 2, 0)]
    [InlineData(":not(:has(img))", 0, 0, 1)]
    [InlineData(":is(:has(.x), p)", 0, 1, 0)]
    [InlineData(":where(:has(#x))", 0, 0, 0)]
    public void Pseudo_class_has_its_specificity(string selector, int ids, int classes, int types)
    {
        Assert.Equal(new Specificity(ids, classes, types), SpecificityOf(selector));
    }

    [Fact]
    public void Has_keeps_the_leading_combinators_of_its_relative_selectors()
    {
        var has = (PseudoClassSelector)Assert.Single(Assert.IsType<SelectorList>(SelectorMapper.Parse(":has(img, > p, + a b, ~ i)")).Selectors)
            .Compounds[0].Simple[0];

        Assert.Equal(PseudoClass.Has, has.Kind);
        Assert.Equal([Combinator.Descendant, Combinator.Child, Combinator.NextSibling, Combinator.SubsequentSibling],
            has.Argument!.Selectors.Select(s => s.Leading!.Value));
        Assert.Equal([Combinator.Descendant], has.Argument.Selectors[2].Combinators);
    }

    [Theory]
    [InlineData(":has()")]
    [InlineData(":has(:has(img))")]
    [InlineData(":has(p::before)")]
    [InlineData(":has(img, :unknown-thing)")]
    public void Invalid_has_drops_the_selector(string selector)
    {
        Assert.Null(SelectorMapper.Parse(selector));
    }

    [Fact]
    public void Style_sheet_keeps_has_lang_user_states_and_placeholder_rules()
    {
        var sheet = new AngleSharpCssParser().ParseStyleSheet(
            "p::placeholder { color: red } .a:has(> b), x:user-invalid { color: blue } @media screen { :lang(de, fr) { color: green } } q { content: ':has(' }",
            new CssParseOptions(PageUrl, CssOrigin.Author));

        var rules = sheet.Rules.OfType<StyleRule>().ToList();
        Assert.Equal(3, rules.Count);
        Assert.Equal(PseudoElement.Placeholder, Assert.Single(rules[0].Selectors.Selectors).PseudoElement);
        Assert.Equal(".a:has(> b), x:user-invalid", rules[1].SelectorText);
        Assert.Single(Assert.IsType<MediaRule>(sheet.Rules[2]).Rules);
        Assert.Contains(":has(", rules[2].Declarations.Declarations.Single().Value.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void State_matches_the_custom_states_of_the_element_s_internals_and_form_pseudo_classes_its_validity()
    {
        var document = new Document(PageUrl);
        var form = document.CreateElement("form");
        var fieldset = document.CreateElement("fieldset");
        var toggle = document.CreateElement("x-toggle");
        document.AppendChild(form);
        form.AppendChild(fieldset);
        fieldset.AppendChild(toggle);
        toggle.CustomElementState = CustomElementState.Custom;
        var internals = toggle.GetOrCreateInternals();
        internals.FormAssociated = true;

        Assert.False(Matches(toggle, ":state(checked)"));
        Assert.True(Matches(toggle, ":valid") && Matches(toggle, ":enabled"));
        internals.AddState("checked");
        internals.SetValidity(ValidityFlags.ValueMissing, "Pick one", null);
        Assert.True(Matches(toggle, "x-toggle:state(checked)"));
        Assert.False(Matches(toggle, ":state(Checked)"));
        Assert.True(Matches(toggle, ":invalid"));
        fieldset.SetAttribute("disabled", "");
        Assert.True(Matches(toggle, ":disabled"));
        Assert.False(Matches(toggle, ":invalid"));
        internals.RemoveState("checked");
        Assert.False(Matches(toggle, ":state(checked)"));
        Assert.Null(SelectorMapper.Parse(":state()"));
    }

    [Fact]
    public void Checked_matches_checked_checkboxes_radios_and_selected_options()
    {
        var page = new StyledDocument();
        var box = page.Add("input", ("type", "checkbox"), ("checked", ""));
        var radio = page.Add("input", ("type", "radio"));
        var select = page.Add("select");
        var first = page.Add(select, "option");
        var second = page.Add(select, "option");

        Assert.True(Matches(box, ":checked"));
        Assert.True(Matches(box, ":default"));
        Assert.False(Matches(radio, ":checked"));
        Assert.True(Matches(radio, ":indeterminate"));
        Assert.True(Matches(first, "option:checked"));
        Assert.False(Matches(second, "option:checked"));

        box.GetOrCreateFormState(string.Empty).Checked = false;
        radio.GetOrCreateFormState(string.Empty).Checked = true;
        Assert.False(Matches(box, ":checked"));
        Assert.True(Matches(box, ":default"));
        Assert.True(Matches(radio, ":checked"));
        Assert.False(Matches(radio, ":indeterminate"));
    }

    [Fact]
    public void Disabled_enabled_required_optional_read_only_and_read_write()
    {
        var page = new StyledDocument();
        var fieldset = page.Add("fieldset", ("disabled", ""));
        var inFieldset = page.Add(fieldset, "input");
        var required = page.Add("input", ("required", ""));
        var readOnly = page.Add("textarea", ("readonly", ""));
        var div = page.Add("div");

        Assert.True(Matches(inFieldset, ":disabled"));
        Assert.True(Matches(required, ":enabled:required:read-write"));
        Assert.True(Matches(readOnly, ":optional:read-only"));
        Assert.True(Matches(div, ":read-only"));
        Assert.False(Matches(div, ":enabled, :disabled, :required, :optional"));
        Assert.True(Matches(inFieldset, ":read-only"));
    }

    [Theory]
    [InlineData("input", "", "", false)]
    [InlineData("input", "required", "", true)]
    [InlineData("input", "required", "x", false)]
    [InlineData("input type=email", "", "not-an-address", true)]
    [InlineData("input type=email", "", "a@example.test", false)]
    [InlineData("input type=url", "", "/relative", true)]
    [InlineData("input type=url", "", "https://example.test/", false)]
    [InlineData("input type=number", "", "abc", true)]
    [InlineData("input type=number min=1 max=5", "", "7", true)]
    [InlineData("input type=number min=1 max=5", "", "3", false)]
    [InlineData("input type=number min=0 step=2", "", "3", true)]
    [InlineData("input pattern=[a-z]+", "", "abc", false)]
    [InlineData("input pattern=[a-z]+", "", "ABC", true)]
    [InlineData("input minlength=3", "dirty", "ab", true)]
    [InlineData("input minlength=3", "", "ab", false)]
    [InlineData("input maxlength=2", "dirty", "abc", true)]
    public void Valid_and_invalid_follow_constraint_validation(string markup, string flags, string value, bool invalid)
    {
        var page = new StyledDocument();
        var parts = markup.Split(' ');
        var input = page.Add(parts[0], [.. parts.Skip(1).Select(p => (p.Split('=')[0], p.Split('=')[1]))]);
        if (flags.Contains("required", StringComparison.Ordinal))
        {
            input.SetAttribute("required", string.Empty);
        }

        if (flags.Contains("dirty", StringComparison.Ordinal))
        {
            input.GetOrCreateFormState(string.Empty).SetValue(value, value.Length);
        }
        else
        {
            input.SetAttribute("value", value);
        }

        Assert.Equal(invalid, Matches(input, ":invalid"));
        Assert.Equal(!invalid, Matches(input, ":valid"));
        Assert.False(Matches(input, ":user-invalid, :user-valid"));

        input.SetState(ElementState.UserInteracted, on: true);
        Assert.Equal(invalid, Matches(input, ":user-invalid"));
        Assert.Equal(!invalid, Matches(input, ":user-valid"));
    }

    [Fact]
    public void Disabled_controls_are_neither_valid_nor_invalid()
    {
        var page = new StyledDocument();
        var input = page.Add("input", ("required", ""), ("disabled", ""));

        Assert.False(Matches(input, ":valid, :invalid"));
    }

    [Fact]
    public void In_range_and_out_of_range()
    {
        var page = new StyledDocument();
        var number = page.Add("input", ("type", "number"), ("min", "0"), ("max", "10"), ("value", "11"));
        var plain = page.Add("input", ("type", "number"), ("value", "11"));

        Assert.True(Matches(number, ":out-of-range"));
        number.GetOrCreateFormState("11").SetValue("4", 1);
        Assert.True(Matches(number, ":in-range"));
        Assert.False(Matches(plain, ":in-range, :out-of-range"));
    }

    [Fact]
    public void Placeholder_shown_follows_the_value()
    {
        var page = new StyledDocument();
        var input = page.Add("input", ("placeholder", "Name"));
        var without = page.Add("input");

        Assert.True(Matches(input, ":placeholder-shown"));
        Assert.False(Matches(without, ":placeholder-shown"));
        input.GetOrCreateFormState(string.Empty).SetValue("Ada", 3);
        Assert.False(Matches(input, ":placeholder-shown"));
    }

    [Fact]
    public void Lang_matches_the_nearest_lang_attribute_or_the_content_language()
    {
        var page = new StyledDocument();
        var section = page.Add("section", ("lang", "de-AT"));
        var inner = page.Add(section, "p");
        var outside = page.Add("p");

        Assert.True(Matches(inner, ":lang(de)"));
        Assert.True(Matches(inner, ":lang(\"en\", de-AT)"));
        Assert.True(Matches(inner, ":lang(\\*-AT)"));
        Assert.False(Matches(inner, ":lang(en)"));
        Assert.False(Matches(outside, ":lang(fr)"));

        page.Document.ContentLanguage = "fr-CH";
        Assert.True(Matches(outside, ":lang(fr)"));
    }

    [Fact]
    public void Dir_follows_the_dir_attribute_and_auto_text()
    {
        var page = new StyledDocument();
        var rtl = page.Add("div", ("dir", "rtl"));
        var inner = page.Add(rtl, "span");
        var auto = page.Add("p", ("dir", "auto"));
        auto.AppendChild(page.Document.CreateTextNode("שלום"));

        Assert.True(Matches(inner, ":dir(rtl)"));
        Assert.True(Matches(auto, ":dir(rtl)"));
        Assert.True(Matches(page.Body, ":dir(ltr)"));
        Assert.False(Matches(page.Body, ":dir(up)"));
    }

    [Fact]
    public void Target_matches_the_target_state()
    {
        var page = new StyledDocument();
        var section = page.Add("section", ("id", "s"));

        Assert.False(Matches(section, ":target"));
        section.SetState(ElementState.Target, on: true);
        Assert.True(Matches(section, ":target"));
    }

    [Fact]
    public void Has_matches_descendants_children_and_siblings()
    {
        var page = new StyledDocument();
        var card = page.Add("div", ("class", "card"));
        var figure = page.Add(card, "figure");
        page.Add(figure, "img");
        var next = page.Add("p");
        page.Add("h2");
        var later = page.Add("div");
        page.Add(later, "b");

        Assert.True(Matches(card, ".card:has(img)"));
        Assert.False(Matches(card, ".card:has(> img)"));
        Assert.True(Matches(card, ".card:has(> figure > img)"));
        Assert.True(Matches(card, ".card:has(+ p)"));
        Assert.False(Matches(card, ".card:has(+ h2)"));
        Assert.True(Matches(card, ".card:has(~ h2)"));
        Assert.True(Matches(card, ".card:has(~ div b)"));
        Assert.False(Matches(next, ":has(img)"));
        Assert.True(Matches(next, ":not(:has(img))"));
        Assert.True(Matches(card, ":is(:has(img), q)"));
        Assert.False(Matches(card, ":not(:has(figure))"));
    }

    [Fact]
    public void Checking_a_checkbox_restyles_its_label_and_nothing_else()
    {
        var page = new StyledDocument();
        for (var i = 0; i < 20; i++)
        {
            page.Add("p");
        }

        var box = page.Add("input", ("type", "checkbox"));
        var label = page.Add("label");
        var (engine, _) = Styled(page, "label { color: red } input:checked + label { color: green }");

        box.GetOrCreateFormState(string.Empty).Checked = true;
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Green, StyledDocument.Of(label).Color);
        Assert.True(engine.RestyledElements <= 2, $"restyled {engine.RestyledElements}");
    }

    [Fact]
    public void Typing_restyles_placeholder_shown_and_invalid_fields()
    {
        var page = new StyledDocument();
        var input = page.Add("input", ("placeholder", "Mail"), ("type", "email"));
        var (engine, _) = Styled(page, "input:placeholder-shown { color: green } input:invalid { color: red }");
        Assert.Equal(Green, StyledDocument.Of(input).Color);

        input.GetOrCreateFormState(string.Empty).SetValue("not-mail", 8);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Red, StyledDocument.Of(input).Color);
        Assert.Equal(1, engine.RestyledElements);
    }

    [Fact]
    public void Placeholder_pseudo_element_styles_the_placeholder_text()
    {
        var page = new StyledDocument();
        var styled = page.Add("input", ("id", "x"), ("placeholder", "Name"));
        var plain = page.Add("textarea", ("placeholder", "Other"));
        var noPlaceholder = page.Add("input");
        var checkbox = page.Add("input", ("type", "checkbox"), ("placeholder", "Not a text control"));
        var div = page.Add("div", ("placeholder", "Not a control"));

        page.Style("input::placeholder { color: green } ::placeholder { font-size: 20px }");

        // An author rule beats the user-agent colour; the user-agent colour stays where no author rule sets one.
        Assert.Equal(Green, ElementStyle.Of(styled)!.Placeholder!.Color);
        Assert.Equal(new Color(117, 117, 117, 255), ElementStyle.Of(plain)!.Placeholder!.Color);
        Assert.Equal(20, ElementStyle.Of(plain)!.Placeholder!.FontSize);
        // Only a text control with a placeholder attribute has a placeholder style.
        Assert.Null(ElementStyle.Of(noPlaceholder)!.Placeholder);
        Assert.Null(ElementStyle.Of(checkbox)!.Placeholder);
        Assert.Null(ElementStyle.Of(div)!.Placeholder);
    }

    [Fact]
    public void Picking_an_option_restyles_a_required_select()
    {
        var page = new StyledDocument();
        var select = page.Add("select", ("required", ""));
        var placeholder = page.Add(select, "option", ("value", ""));
        var real = page.Add(select, "option", ("value", "a"));
        var (engine, _) = Styled(page, "select:invalid { color: red } select:valid { color: green }");
        Assert.Equal(Red, StyledDocument.Of(select).Color);

        // As Core's selection does it: the old option off, the new one on, the select itself untouched.
        placeholder.GetOrCreateFormState(string.Empty).Selected = false;
        real.GetOrCreateFormState(string.Empty).Selected = true;
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Green, StyledDocument.Of(select).Color);
    }

    [Fact]
    public void Has_restyles_the_anchor_when_a_descendant_is_added_without_a_full_restyle()
    {
        var page = new StyledDocument();
        var card = page.Add("div", ("class", "card"));
        var body = page.Add(card, "div");
        var title = page.Add(card, "h2");
        for (var i = 0; i < 30; i++)
        {
            page.Add("p");
        }

        var (engine, full) = Styled(page, ".card { color: red } .card:has(img) { color: green } .card:has(img) h2 { color: blue }");
        Assert.Equal(Red, StyledDocument.Of(card).Color);

        page.Add(body, "img");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Green, StyledDocument.Of(card).Color);
        Assert.Equal(new Color(0, 0, 255, 255), StyledDocument.Of(title).Color);
        Assert.True(engine.RestyledElements < full / 2, $"restyled {engine.RestyledElements} of {full}");

        // A change elsewhere does not touch the card.
        var last = page.Add("p");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        page.Add(last, "span");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.True(engine.RestyledElements <= 3, $"restyled {engine.RestyledElements}");
    }

    [Fact]
    public void Has_with_a_checked_descendant_restyles_on_a_state_change()
    {
        var page = new StyledDocument();
        var row = page.Add("div", ("class", "row"));
        var box = page.Add(row, "input", ("type", "checkbox"));
        var (engine, _) = Styled(page, ".row { color: red } .row:has(:checked) { color: green }");

        box.GetOrCreateFormState(string.Empty).Checked = true;
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Green, StyledDocument.Of(row).Color);
    }

    [Fact]
    public void Has_with_a_sibling_argument_restyles_the_previous_sibling()
    {
        var page = new StyledDocument();
        var heading = page.Add("h2");
        var paragraph = page.Add("p");
        var (engine, _) = Styled(page, "h2 { color: red } h2:has(+ p.note) { color: green }");

        paragraph.SetAttribute("class", "note");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Green, StyledDocument.Of(heading).Color);
    }

    [Fact]
    public void Target_state_restyles_the_target()
    {
        var page = new StyledDocument();
        var section = page.Add("section", ("id", "s"));
        var (engine, _) = Styled(page, "section { color: red } :target { color: green }");

        section.SetState(ElementState.Target, on: true);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Green, StyledDocument.Of(section).Color);
        Assert.Equal(1, engine.RestyledElements);
    }

    private static (AngleSharpStyleEngine Engine, int Restyled) Styled(StyledDocument page, string css)
    {
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        engine.SetStyleSheets(page.Document, [parser.ParseStyleSheet(css, new CssParseOptions(PageUrl, CssOrigin.Author))]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        return (engine, engine.RestyledElements);
    }
}
