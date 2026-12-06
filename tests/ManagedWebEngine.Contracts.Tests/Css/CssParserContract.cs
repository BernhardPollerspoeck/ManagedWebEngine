using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Contracts.Tests.Css;

/// <summary>
/// The contract of <see cref="ICssParser"/> (design 4.3.1): CSS text in, the own stylesheet model out.
/// Each property mapping is checked as CSS text in, expected own declaration out.
/// </summary>
public abstract class CssParserContract
{
    private static readonly Url Base = Parse("https://example.test/css/site.css");

    protected abstract ICssParser CreateParser();

    [Fact]
    public void Style_sheet_keeps_base_url_origin_and_rule_order()
    {
        var sheet = CreateParser().ParseStyleSheet("p { color: red } div { color: blue }", new CssParseOptions(Base, CssOrigin.UserAgent));

        Assert.Equal(Base, sheet.BaseUrl);
        Assert.Equal(CssOrigin.UserAgent, sheet.Origin);
        Assert.Equal(2, sheet.Rules.Count);
        Assert.Equal("p", Type(Assert.IsType<StyleRule>(sheet.Rules[0])));
        Assert.Equal("div", Type(Assert.IsType<StyleRule>(sheet.Rules[1])));
    }

    [Fact]
    public void Style_rules_keep_their_selector_text_and_source_line()
    {
        var css = "/* header\n comment */\np { color: red }\n\n@media screen {\n  div.a > span,\n  em { color: blue }\n}\nb::after { content: \"{\" }\ni { }";

        var sheet = CreateParser().ParseStyleSheet(css, new CssParseOptions(Base, CssOrigin.Author));

        var p = Assert.IsType<StyleRule>(sheet.Rules[0]);
        Assert.Equal(("p", 3), (p.SelectorText, p.Line));
        var nested = Assert.IsType<StyleRule>(Assert.IsType<MediaRule>(sheet.Rules[1]).Rules[0]);
        Assert.Equal(6, nested.Line);
        Assert.Contains("div.a", nested.SelectorText, StringComparison.Ordinal);
        Assert.Contains("em", nested.SelectorText, StringComparison.Ordinal);
        Assert.Equal(9, Assert.IsType<StyleRule>(sheet.Rules[2]).Line);
        Assert.Equal(10, Assert.IsType<StyleRule>(sheet.Rules[3]).Line);
    }

    [Fact]
    public void Rule_lines_count_from_the_first_line_of_the_options()
    {
        var sheet = CreateParser().ParseStyleSheet("p { color: red }\n\nem { color: blue }",
            new CssParseOptions(Base, CssOrigin.Author) { FirstLine = 10 });

        Assert.Equal([10, 12], sheet.Rules.OfType<StyleRule>().Select(r => r.Line));
    }

    [Fact]
    public void Font_face_rule_with_family_sources_ranges_and_display()
    {
        var sheet = CreateParser().ParseStyleSheet(
            "@font-face { font-family: 'My Font'; src: local(\"My Font Regular\"), url(a.woff2) format('woff2'), url(\"../fonts/b.woff\") format(\"woff\"), url(c.ttf);"
            + " font-weight: 300 700; font-style: italic; font-stretch: condensed; unicode-range: U+0000-00FF, U+0131, U+4??; font-display: swap }",
            new CssParseOptions(Base, CssOrigin.Author));

        var rule = Assert.IsType<FontFaceRule>(Assert.Single(sheet.Rules));
        Assert.Equal("My Font", rule.Family);
        Assert.Equal(
            [
                new FontFaceSource(null, "My Font Regular", null),
                new FontFaceSource(Parse("https://example.test/css/a.woff2"), null, "woff2"),
                new FontFaceSource(Parse("https://example.test/fonts/b.woff"), null, "woff"),
                new FontFaceSource(Parse("https://example.test/css/c.ttf"), null, null),
            ],
            rule.Sources);
        Assert.Equal((300, 700), (rule.MinWeight, rule.MaxWeight));
        Assert.Equal(FontStyle.Italic, rule.Style);
        Assert.Equal((75, 75), (rule.MinStretch, rule.MaxStretch));
        Assert.Equal([new UnicodeRange(0, 0xFF), new UnicodeRange(0x131, 0x131), new UnicodeRange(0x400, 0x4FF)], rule.UnicodeRanges);
        Assert.Equal(FontDisplay.Swap, rule.Display);
    }

    [Theory]
    [InlineData("@font-face { font-family: X; src: url(x.ttf) }", 400, 400, FontStyle.Normal)]
    [InlineData("@font-face { font-family: X; src: url(x.ttf); font-weight: bold; font-style: oblique 10deg }", 700, 700, FontStyle.Oblique)]
    public void Font_face_descriptors_default_and_keywords(string css, int minWeight, int maxWeight, FontStyle style)
    {
        var rule = Assert.IsType<FontFaceRule>(Assert.Single(CreateParser().ParseStyleSheet(css, new CssParseOptions(Base, CssOrigin.Author)).Rules));

        Assert.Equal((minWeight, maxWeight, style, FontDisplay.Auto), (rule.MinWeight, rule.MaxWeight, rule.Style, rule.Display));
        Assert.Empty(rule.UnicodeRanges);
    }

    [Theory]
    [InlineData("@font-face { src: url(x.ttf) }")]
    [InlineData("@font-face { font-family: X }")]
    public void Font_face_without_family_or_source_is_dropped(string css)
    {
        Assert.Empty(CreateParser().ParseStyleSheet(css, new CssParseOptions(Base, CssOrigin.Author)).Rules);
    }

    [Fact]
    public void Compound_selector_with_type_class_id_and_attribute()
    {
        var selector = Single(CreateParser().ParseSelector("a.big#main[href]"));

        Assert.Equal(
            [new TypeSelector(null, "a"), new ClassSelector("big"), new IdSelector("main"), new AttributeSelector("href", AttributeMatch.Exists, null, false)],
            selector.Compounds.Single().Simple);
        Assert.Equal(new Specificity(1, 2, 1), selector.Specificity);
    }

    [Fact]
    public void Combinators_join_compounds_left_to_right()
    {
        var selector = Single(CreateParser().ParseSelector("ul > li + li ~ p span"));

        Assert.Equal(5, selector.Compounds.Count);
        Assert.Equal([Combinator.Child, Combinator.NextSibling, Combinator.SubsequentSibling, Combinator.Descendant], selector.Combinators);
    }

    [Fact]
    public void Attribute_selector_operators()
    {
        var list = CreateParser().ParseSelector("[a=x], [a~=x], [a|=x], [a^=x], [a$=x], [a*=x]");

        Assert.NotNull(list);
        Assert.Equal(
            [AttributeMatch.Equals, AttributeMatch.Includes, AttributeMatch.DashMatch, AttributeMatch.Prefix, AttributeMatch.Suffix, AttributeMatch.Substring],
            list.Selectors.Select(s => ((AttributeSelector)s.Compounds[0].Simple[0]).Match));
        Assert.All(list.Selectors, s => Assert.Equal("x", ((AttributeSelector)s.Compounds[0].Simple[0]).Value));
    }

    [Fact]
    public void Structural_and_link_pseudo_classes()
    {
        var list = CreateParser().ParseSelector(":root, :first-child, :last-child, :link, :visited");

        Assert.NotNull(list);
        Assert.Equal(
            [PseudoClass.Root, PseudoClass.FirstChild, PseudoClass.LastChild, PseudoClass.Link, PseudoClass.Visited],
            list.Selectors.Select(s => ((PseudoClassSelector)s.Compounds[0].Simple[0]).Kind));
    }

    [Fact]
    public void Dynamic_state_pseudo_classes()
    {
        var list = CreateParser().ParseSelector(":hover, :active, :focus, :focus-visible, :focus-within");

        Assert.NotNull(list);
        Assert.Equal(
            [PseudoClass.Hover, PseudoClass.Active, PseudoClass.Focus, PseudoClass.FocusVisible, PseudoClass.FocusWithin],
            list.Selectors.Select(s => ((PseudoClassSelector)s.Compounds[0].Simple[0]).Kind));
    }

    [Fact]
    public void Form_target_lang_and_dir_pseudo_classes()
    {
        var list = CreateParser().ParseSelector(
            ":checked, :indeterminate, :default, :disabled, :enabled, :required, :optional, :read-only, :read-write, "
            + ":placeholder-shown, :valid, :invalid, :in-range, :out-of-range, :user-valid, :user-invalid, :target");

        Assert.NotNull(list);
        Assert.Equal(
            [PseudoClass.Checked, PseudoClass.Indeterminate, PseudoClass.Default, PseudoClass.Disabled, PseudoClass.Enabled,
                PseudoClass.Required, PseudoClass.Optional, PseudoClass.ReadOnly, PseudoClass.ReadWrite, PseudoClass.PlaceholderShown,
                PseudoClass.Valid, PseudoClass.Invalid, PseudoClass.InRange, PseudoClass.OutOfRange, PseudoClass.UserValid,
                PseudoClass.UserInvalid, PseudoClass.Target],
            list.Selectors.Select(s => ((PseudoClassSelector)s.Compounds[0].Simple[0]).Kind));
        Assert.All(list.Selectors, s => Assert.Equal(new Specificity(0, 1, 0), s.Specificity));
    }

    [Fact]
    public void Lang_and_dir_carry_their_values()
    {
        var lang = (PseudoClassSelector)Single(CreateParser().ParseSelector(":lang(de, \"en-US\")")).Compounds[0].Simple[0];
        var dir = (PseudoClassSelector)Single(CreateParser().ParseSelector(":dir(rtl)")).Compounds[0].Simple[0];

        Assert.Equal(PseudoClass.Lang, lang.Kind);
        Assert.Equal(["de", "en-US"], lang.Values);
        Assert.Equal(PseudoClass.Dir, dir.Kind);
        Assert.Equal(["rtl"], dir.Values);
    }

    [Fact]
    public void Has_carries_relative_selectors_with_their_leading_combinators_and_specificity()
    {
        var selector = Single(CreateParser().ParseSelector(".card:has(img, > .badge, + p, ~ h2 em)"));

        var has = Assert.IsType<PseudoClassSelector>(selector.Compounds[0].Simple[1]);
        Assert.Equal(PseudoClass.Has, has.Kind);
        Assert.Equal(
            [Combinator.Descendant, Combinator.Child, Combinator.NextSibling, Combinator.SubsequentSibling],
            has.Argument!.Selectors.Select(s => s.Leading!.Value));
        Assert.Equal([Combinator.Descendant], has.Argument.Selectors[3].Combinators);
        Assert.Null(selector.Leading);
        // :has() counts as its most specific argument (.badge), plus .card.
        Assert.Equal(new Specificity(0, 2, 0), selector.Specificity);
        Assert.Null(CreateParser().ParseSelector(":has(:has(img))"));
    }

    [Fact]
    public void Placeholder_pseudo_element_and_new_selectors_in_style_rules()
    {
        var sheet = CreateParser().ParseStyleSheet(
            "input::placeholder { color: red } .a:has(> b) { color: blue } x:user-invalid, :lang(de, fr) { color: green }",
            new CssParseOptions(Base, CssOrigin.Author));

        var rules = sheet.Rules.Cast<StyleRule>().ToList();
        Assert.Equal(3, rules.Count);
        var placeholder = Single(rules[0].Selectors);
        Assert.Equal(PseudoElement.Placeholder, placeholder.PseudoElement);
        Assert.Equal(new Specificity(0, 0, 2), placeholder.Specificity);
        Assert.Equal(".a:has(> b)", rules[1].SelectorText);
        Assert.Equal(2, rules[2].Selectors.Selectors.Count);
    }

    [Fact]
    public void Defined_pseudo_class()
    {
        var defined = (PseudoClassSelector)Single(CreateParser().ParseSelector("x-item:defined")).Compounds[0].Simple[1];
        var not = (PseudoClassSelector)Single(CreateParser().ParseSelector(":not(:defined)")).Compounds[0].Simple[0];

        Assert.Equal(PseudoClass.Defined, defined.Kind);
        Assert.Equal(PseudoClass.Not, not.Kind);
        Assert.Equal(PseudoClass.Defined, ((PseudoClassSelector)Single(not.Argument).Compounds[0].Simple[0]).Kind);
    }

    [Fact]
    public void Nth_child_carries_its_pattern()
    {
        var odd = (PseudoClassSelector)Single(CreateParser().ParseSelector("li:nth-child(odd)")).Compounds[0].Simple[1];
        var third = (PseudoClassSelector)Single(CreateParser().ParseSelector("li:nth-child(3)")).Compounds[0].Simple[1];

        Assert.Equal(PseudoClass.NthChild, odd.Kind);
        Assert.Equal(new NthPattern(2, 1), odd.Nth);
        Assert.Equal(new NthPattern(0, 3), third.Nth);
    }

    [Fact]
    public void Not_carries_its_argument_and_its_specificity()
    {
        var selector = Single(CreateParser().ParseSelector("p:not(.intro)"));

        var not = Assert.IsType<PseudoClassSelector>(selector.Compounds[0].Simple[1]);
        Assert.Equal(PseudoClass.Not, not.Kind);
        Assert.Equal(new ClassSelector("intro"), Single(not.Argument).Compounds[0].Simple[0]);
        Assert.Equal(new Specificity(0, 1, 1), selector.Specificity);
    }

    [Fact]
    public void Before_and_after_set_the_pseudo_element()
    {
        var selector = Single(CreateParser().ParseSelector("p::before"));

        Assert.Equal(PseudoElement.Before, selector.PseudoElement);
        Assert.Equal([new TypeSelector(null, "p")], selector.Compounds[0].Simple);
    }

    [Fact]
    public void Selection_sets_the_pseudo_element()
    {
        var selector = Single(CreateParser().ParseSelector("p::selection"));

        Assert.Equal(PseudoElement.Selection, selector.PseudoElement);
        Assert.Equal([new TypeSelector(null, "p")], selector.Compounds[0].Simple);
    }

    [Fact]
    public void Invalid_or_unknown_selector_is_null_and_its_rule_is_dropped()
    {
        var parser = CreateParser();

        Assert.Null(parser.ParseSelector("p >"));
        Assert.Null(parser.ParseSelector("p:unknown-thing"));
        Assert.Null(parser.ParseSelector("p::first-line"));
        Assert.Single(parser.ParseStyleSheet("p::first-line { color: red } div { color: red }", Author()).Rules);
    }

    [Fact]
    public void Shorthands_are_expanded_to_longhands()
    {
        var declarations = Declarations("margin: 1px 2px 3px 4px; padding: 5%");

        Assert.Equal(new CssLength(1, LengthUnit.Px), Value(declarations, PropertyId.MarginTop));
        Assert.Equal(new CssLength(2, LengthUnit.Px), Value(declarations, PropertyId.MarginRight));
        Assert.Equal(new CssLength(3, LengthUnit.Px), Value(declarations, PropertyId.MarginBottom));
        Assert.Equal(new CssLength(4, LengthUnit.Px), Value(declarations, PropertyId.MarginLeft));
        Assert.Equal(new CssPercentage(5), Value(declarations, PropertyId.PaddingLeft));
    }

    [Fact]
    public void Border_shorthand_sets_width_style_and_color_per_side()
    {
        var declarations = Declarations("border: 2px solid #00ff00; border-left-style: dashed");

        Assert.Equal(new CssLength(2, LengthUnit.Px), Value(declarations, PropertyId.BorderTopWidth));
        Assert.Equal(new CssKeyword(Keyword.Solid), Value(declarations, PropertyId.BorderRightStyle));
        Assert.Equal(new CssColorValue(new Color(0, 255, 0, 255)), Value(declarations, PropertyId.BorderBottomColor));
        Assert.Equal(new CssKeyword(Keyword.Dashed), declarations.Last(d => d.Property == PropertyId.BorderLeftStyle).Value);
    }

    [Fact]
    public void Important_is_kept_per_declaration()
    {
        var declarations = Declarations("color: red !important; width: 10px");

        Assert.True(declarations.Single(d => d.Property == PropertyId.Color).Important);
        Assert.False(declarations.Single(d => d.Property == PropertyId.Width).Important);
    }

    [Theory]
    [InlineData("1px", 1f, LengthUnit.Px)]
    [InlineData("1.5em", 1.5f, LengthUnit.Em)]
    [InlineData("2rem", 2f, LengthUnit.Rem)]
    [InlineData("12pt", 12f, LengthUnit.Pt)]
    [InlineData("50vw", 50f, LengthUnit.Vw)]
    [InlineData("25vh", 25f, LengthUnit.Vh)]
    [InlineData("0", 0f, LengthUnit.Px)]
    public void Lengths_keep_their_unit(string text, float value, LengthUnit unit)
    {
        Assert.Equal(new CssLength(value, unit), Value(Declarations("width: " + text), PropertyId.Width));
    }

    [Theory]
    [InlineData("red", 255, 0, 0, 255)]
    [InlineData("#0f0", 0, 255, 0, 255)]
    [InlineData("#0000ff", 0, 0, 255, 255)]
    [InlineData("rgb(1, 2, 3)", 1, 2, 3, 255)]
    [InlineData("rgba(1, 2, 3, 0.5)", 1, 2, 3, 128)]
    [InlineData("hsl(120, 100%, 50%)", 0, 255, 0, 255)]
    [InlineData("hsla(240, 100%, 50%, 0)", 0, 0, 255, 0)]
    [InlineData("transparent", 0, 0, 0, 0)]
    public void Colors_are_resolved(string text, int r, int g, int b, int a)
    {
        var value = Assert.IsType<CssColorValue>(Value(Declarations("color: " + text), PropertyId.Color));

        Assert.Equal(new Color((byte)r, (byte)g, (byte)b, (byte)a), value.Value with { A = (byte)Math.Clamp((int)value.Value.A, a - 1, a + 1) });
        Assert.InRange(value.Value.A, a - 1, a + 1);
    }

    [Fact]
    public void Currentcolor_is_a_keyword()
    {
        Assert.Equal(new CssKeyword(Keyword.CurrentColor), Value(Declarations("border-top-color: currentcolor"), PropertyId.BorderTopColor));
    }

    [Fact]
    public void Css_wide_keywords()
    {
        var declarations = Declarations("color: inherit; width: initial; display: unset");

        Assert.Equal(new CssWideKeyword(WideKeyword.Inherit), Value(declarations, PropertyId.Color));
        Assert.Equal(new CssWideKeyword(WideKeyword.Initial), Value(declarations, PropertyId.Width));
        Assert.Equal(new CssWideKeyword(WideKeyword.Unset), Value(declarations, PropertyId.Display));
    }

    [Theory]
    [InlineData("none", Keyword.None)]
    [InlineData("block", Keyword.Block)]
    [InlineData("inline", Keyword.Inline)]
    [InlineData("inline-block", Keyword.InlineBlock)]
    [InlineData("list-item", Keyword.ListItem)]
    [InlineData("flex", Keyword.Flex)]
    [InlineData("inline-flex", Keyword.InlineFlex)]
    [InlineData("table", Keyword.Table)]
    [InlineData("table-row-group", Keyword.TableRowGroup)]
    [InlineData("table-header-group", Keyword.TableHeaderGroup)]
    [InlineData("table-footer-group", Keyword.TableFooterGroup)]
    [InlineData("table-row", Keyword.TableRow)]
    [InlineData("table-cell", Keyword.TableCell)]
    [InlineData("table-column", Keyword.TableColumn)]
    [InlineData("table-column-group", Keyword.TableColumnGroup)]
    [InlineData("table-caption", Keyword.TableCaption)]
    public void Display_keywords(string text, Keyword keyword)
    {
        Assert.Equal(new CssKeyword(keyword), Value(Declarations("display: " + text), PropertyId.Display));
    }

    [Fact]
    public void Font_family_is_a_comma_list_of_names_and_generic_families()
    {
        var value = Assert.IsType<CssList>(Value(Declarations("font-family: \"Times New Roman\", Arial, sans-serif"), PropertyId.FontFamily));

        Assert.Equal(ListSeparator.Comma, value.Separator);
        Assert.Equal(new CssString("Times New Roman"), value.Items[0]);
        Assert.Equal(new CssCustomIdent("Arial"), value.Items[1]);
        Assert.Equal(new CssKeyword(Keyword.SansSerif), value.Items[2]);
    }

    [Fact]
    public void Font_properties()
    {
        var declarations = Declarations("font-size: 2em; font-weight: bold; font-style: italic; line-height: 1.5");

        Assert.Equal(new CssLength(2, LengthUnit.Em), Value(declarations, PropertyId.FontSize));
        Assert.Equal(new CssKeyword(Keyword.Bold), Value(declarations, PropertyId.FontWeight));
        Assert.Equal(new CssKeyword(Keyword.Italic), Value(declarations, PropertyId.FontStyle));
        Assert.Equal(new CssNumber(1.5f), Value(declarations, PropertyId.LineHeight));
    }

    [Fact]
    public void Text_properties()
    {
        var declarations = Declarations("text-align: center; text-decoration: underline; text-transform: uppercase; vertical-align: middle");

        Assert.Equal(new CssKeyword(Keyword.Center), Value(declarations, PropertyId.TextAlign));
        Assert.Equal(new CssKeyword(Keyword.Underline), Value(declarations, PropertyId.TextDecorationLine));
        Assert.Equal(new CssKeyword(Keyword.Uppercase), Value(declarations, PropertyId.TextTransform));
        Assert.Equal(new CssKeyword(Keyword.Middle), Value(declarations, PropertyId.VerticalAlign));
    }

    [Theory]
    [InlineData("normal", Keyword.Collapse, Keyword.Wrap)]
    [InlineData("pre", Keyword.Preserve, Keyword.Nowrap)]
    [InlineData("nowrap", Keyword.Collapse, Keyword.Nowrap)]
    [InlineData("pre-wrap", Keyword.Preserve, Keyword.Wrap)]
    [InlineData("pre-line", Keyword.PreserveBreaks, Keyword.Wrap)]
    public void White_space_sets_its_two_longhands(string text, Keyword collapse, Keyword wrap)
    {
        var declarations = Declarations("white-space: " + text);

        Assert.Equal(new CssKeyword(collapse), Value(declarations, PropertyId.WhiteSpaceCollapse));
        Assert.Equal(new CssKeyword(wrap), Value(declarations, PropertyId.TextWrapMode));
    }

    [Fact]
    public void Font_variant_shorthand_expands_into_caps_numeric_and_ligatures()
    {
        var declarations = Declarations("font-variant: small-caps tabular-nums");

        Assert.Equal(new CssKeyword(Keyword.SmallCaps), Value(declarations, PropertyId.FontVariantCaps));
        Assert.Equal(new CssKeyword(Keyword.TabularNums), Value(declarations, PropertyId.FontVariantNumeric));
        Assert.Equal(new CssKeyword(Keyword.Normal), Value(declarations, PropertyId.FontVariantLigatures));
    }

    [Fact]
    public void Font_feature_settings_are_a_comma_list_of_tag_and_value()
    {
        var value = Assert.IsType<CssList>(Value(Declarations("font-feature-settings: \"liga\" off, \"tnum\""), PropertyId.FontFeatureSettings));

        Assert.Equal(ListSeparator.Comma, value.Separator);
        Assert.Equal(2, value.Items.Count);
        Assert.Equal([new CssString("liga"), new CssInteger(0)], Assert.IsType<CssList>(value.Items[0]).Items);
        Assert.Equal([new CssString("tnum"), new CssInteger(1)], Assert.IsType<CssList>(value.Items[1]).Items);
    }

    [Fact]
    public void Font_stretch_and_kerning_map_to_their_values()
    {
        var declarations = Declarations("font-stretch: 87.5%; font-kerning: none");

        Assert.Equal(new CssPercentage(87.5f), Value(declarations, PropertyId.FontStretch));
        Assert.Equal(new CssKeyword(Keyword.None), Value(declarations, PropertyId.FontKerning));
    }

    [Fact]
    public void Background_color_and_image_resolved_against_the_base_url()
    {
        var declarations = Declarations("background: url(img/bg.png) #fff");

        Assert.Equal(new CssUrl(Parse("https://example.test/css/img/bg.png")), Value(declarations, PropertyId.BackgroundImage));
        Assert.Equal(new CssColorValue(new Color(255, 255, 255, 255)), Value(declarations, PropertyId.BackgroundColor));
    }

    [Fact]
    public void Background_layers_and_gradients()
    {
        var declarations = Declarations(
            "background: url(img/bg.png) no-repeat content-box, repeating-radial-gradient(circle 10px at 25% 75%, red, blue) fixed");

        var images = Assert.IsType<CssList>(Value(declarations, PropertyId.BackgroundImage));
        Assert.Equal(ListSeparator.Comma, images.Separator);
        Assert.Equal(new CssUrl(Parse("https://example.test/css/img/bg.png")), images.Items[0]);
        var gradient = Assert.IsType<CssGradient>(images.Items[1]);
        Assert.Equal((GradientKind.Radial, true, RadialShape.Circle, RadialExtent.Explicit), (gradient.Kind, gradient.Repeating, gradient.Shape, gradient.Extent));
        Assert.Equal(new CssLength(10, LengthUnit.Px), gradient.SizeX);
        Assert.Equal((new CssPercentage(25), new CssPercentage(75)), (gradient.CenterX, gradient.CenterY));
        Assert.Equal(2, gradient.Stops.Count);
        Assert.Equal(new CssColorValue(new Color(255, 0, 0, 255)), gradient.Stops[0].Color);
        Assert.Equal(
            [new CssKeyword(Keyword.Scroll), new CssKeyword(Keyword.Fixed)],
            Assert.IsType<CssList>(Value(declarations, PropertyId.BackgroundAttachment)).Items);
        Assert.Equal(
            [new CssKeyword(Keyword.ContentBox), new CssKeyword(Keyword.PaddingBox)],
            Assert.IsType<CssList>(Value(declarations, PropertyId.BackgroundOrigin)).Items);
    }

    [Fact]
    public void List_overflow_visibility_opacity_and_position()
    {
        var declarations = Declarations(
            "list-style-type: square; list-style-position: inside; overflow: hidden; visibility: hidden; opacity: 0.5; position: relative; top: 3px; left: 10%");

        Assert.Equal(new CssKeyword(Keyword.Square), Value(declarations, PropertyId.ListStyleType));
        Assert.Equal(new CssKeyword(Keyword.Inside), Value(declarations, PropertyId.ListStylePosition));
        Assert.Equal(new CssKeyword(Keyword.Hidden), Value(declarations, PropertyId.OverflowX));
        Assert.Equal(new CssKeyword(Keyword.Hidden), Value(declarations, PropertyId.OverflowY));
        Assert.Equal(new CssKeyword(Keyword.Hidden), Value(declarations, PropertyId.Visibility));
        Assert.Equal(new CssNumber(0.5f), Value(declarations, PropertyId.Opacity));
        Assert.Equal(new CssKeyword(Keyword.Relative), Value(declarations, PropertyId.Position));
        Assert.Equal(new CssLength(3, LengthUnit.Px), Value(declarations, PropertyId.Top));
        Assert.Equal(new CssPercentage(10), Value(declarations, PropertyId.Left));
    }

    [Fact]
    public void Box_model_properties()
    {
        var declarations = Declarations(
            "box-sizing: border-box; height: auto; min-width: 10px; max-width: none; max-height: 50%; border-radius: 4px");

        Assert.Equal(new CssKeyword(Keyword.BorderBox), Value(declarations, PropertyId.BoxSizing));
        Assert.Equal(new CssKeyword(Keyword.Auto), Value(declarations, PropertyId.Height));
        Assert.Equal(new CssLength(10, LengthUnit.Px), Value(declarations, PropertyId.MinWidth));
        Assert.Equal(new CssKeyword(Keyword.None), Value(declarations, PropertyId.MaxWidth));
        Assert.Equal(new CssPercentage(50), Value(declarations, PropertyId.MaxHeight));
        Assert.Equal(new CssLength(4, LengthUnit.Px), Value(declarations, PropertyId.BorderTopLeftRadius));
        Assert.Equal(new CssLength(4, LengthUnit.Px), Value(declarations, PropertyId.BorderBottomRightRadius));
    }

    [Fact]
    public void Flex_properties()
    {
        var declarations = Declarations(
            "flex-flow: column wrap; justify-content: space-between; align-items: center; align-self: flex-end; align-content: stretch; flex: 2 0 10px; order: -1; gap: 4px 8px");

        Assert.Equal(new CssKeyword(Keyword.Column), Value(declarations, PropertyId.FlexDirection));
        Assert.Equal(new CssKeyword(Keyword.Wrap), Value(declarations, PropertyId.FlexWrap));
        Assert.Equal(new CssKeyword(Keyword.SpaceBetween), Value(declarations, PropertyId.JustifyContent));
        Assert.Equal(new CssKeyword(Keyword.Center), Value(declarations, PropertyId.AlignItems));
        Assert.Equal(new CssKeyword(Keyword.FlexEnd), Value(declarations, PropertyId.AlignSelf));
        Assert.Equal(new CssKeyword(Keyword.Stretch), Value(declarations, PropertyId.AlignContent));
        Assert.Equal(new CssNumber(2), Value(declarations, PropertyId.FlexGrow));
        Assert.Equal(new CssNumber(0), Value(declarations, PropertyId.FlexShrink));
        Assert.Equal(new CssLength(10, LengthUnit.Px), Value(declarations, PropertyId.FlexBasis));
        Assert.Equal(new CssInteger(-1), Value(declarations, PropertyId.Order));
        Assert.Equal(new CssLength(4, LengthUnit.Px), Value(declarations, PropertyId.RowGap));
        Assert.Equal(new CssLength(8, LengthUnit.Px), Value(declarations, PropertyId.ColumnGap));
    }

    [Fact]
    public void Table_properties()
    {
        var declarations = Declarations(
            "border-collapse: collapse; border-spacing: 2px 3px; table-layout: fixed; caption-side: bottom; empty-cells: hide");

        Assert.Equal(new CssKeyword(Keyword.Collapse), Value(declarations, PropertyId.BorderCollapse));
        var spacing = Assert.IsType<CssList>(Value(declarations, PropertyId.BorderSpacing));
        Assert.Equal(ListSeparator.Space, spacing.Separator);
        Assert.Equal([new CssLength(2, LengthUnit.Px), new CssLength(3, LengthUnit.Px)], spacing.Items);
        Assert.Equal(new CssKeyword(Keyword.Fixed), Value(declarations, PropertyId.TableLayout));
        Assert.Equal(new CssKeyword(Keyword.Bottom), Value(declarations, PropertyId.CaptionSide));
        Assert.Equal(new CssKeyword(Keyword.Hide), Value(declarations, PropertyId.EmptyCells));
    }

    [Fact]
    public void Invalid_and_unsupported_declarations_are_dropped()
    {
        var declarations = Declarations("color: notacolor; width: -webkit-fill; foo: bar; width: 10px");

        Assert.DoesNotContain(declarations, d => d.Property == PropertyId.Color);
        Assert.Equal(new CssLength(10, LengthUnit.Px), Value(declarations, PropertyId.Width));
    }

    [Fact]
    public void Calc_on_lengths_sums_its_terms_by_unit()
    {
        var calc = Assert.IsType<CssCalc>(Value(Declarations("width: calc(2em + 10px - 0.5em)"), PropertyId.Width));

        Assert.Equal([new CssLength(10, LengthUnit.Px), new CssLength(1.5f, LengthUnit.Em)], calc.Terms.OrderBy(t => t.Unit));
    }

    [Fact]
    public void Calc_folds_products_and_quotients_with_numbers()
    {
        var calc = Assert.IsType<CssCalc>(Value(Declarations("margin-left: calc((4px + 1rem) * 2 / 4)"), PropertyId.MarginLeft));

        Assert.Equal([new CssLength(2, LengthUnit.Px), new CssLength(0.5f, LengthUnit.Rem)], calc.Terms.OrderBy(t => t.Unit));
    }

    [Fact]
    public void Calc_with_percentages_is_an_expression_tree()
    {
        var math = Assert.IsType<CssMath>(Value(Declarations("width: calc(100% - 2rem)"), PropertyId.Width));

        Assert.Equal(new CalcSum(new CalcPercentage(100), new CalcProduct(new CalcLength(2, LengthUnit.Rem), -1)), math.Expression);
    }

    [Fact]
    public void Min_max_and_clamp_nest_into_the_expression()
    {
        var declarations = Declarations("max-width: min(600px, 100%); font-size: clamp(1rem, 2.5vw, 2rem); left: calc(max(10%, 20px) * 2)");

        Assert.Equal(new CalcMin(new CalcLength(600, LengthUnit.Px), new CalcPercentage(100)),
            Assert.IsType<CssMath>(Value(declarations, PropertyId.MaxWidth)).Expression);
        Assert.Equal(
            new CalcMax(new CalcLength(1, LengthUnit.Rem), new CalcMin(new CalcLength(2.5f, LengthUnit.Vw), new CalcLength(2, LengthUnit.Rem))),
            Assert.IsType<CssMath>(Value(declarations, PropertyId.FontSize)).Expression);
        Assert.Equal(new CalcProduct(new CalcMax(new CalcPercentage(10), new CalcLength(20, LengthUnit.Px)), 2),
            Assert.IsType<CssMath>(Value(declarations, PropertyId.Left)).Expression);
    }

    [Theory]
    [InlineData("width: calc(2px * 3px)")]
    [InlineData("width: calc(10px + 2)")]
    [InlineData("width: calc(4)")]
    [InlineData("width: calc(10% / 0)")]
    [InlineData("width: min(10px, 2)")]
    [InlineData("width: clamp(1px, 2px)")]
    [InlineData("color: calc(10% + 1px)")]
    public void Invalid_math_expressions_are_dropped(string declaration)
    {
        Assert.Empty(Declarations(declaration));
    }

    [Fact]
    public void Media_rule_with_type_and_features()
    {
        var sheet = CreateParser().ParseStyleSheet(
            "@media screen and (min-width: 600px) and (prefers-color-scheme: light) { p { color: red } }", Author());

        var media = Assert.IsType<MediaRule>(Assert.Single(sheet.Rules));
        var query = Assert.Single(media.Media.Queries);
        Assert.False(query.Not);
        Assert.Equal("screen", query.MediaType);
        Assert.Equal(new MediaFeature("min-width", MediaComparison.Equal, new CssLength(600, LengthUnit.Px)), query.Features[0]);
        Assert.Equal(new MediaFeature("prefers-color-scheme", MediaComparison.Equal, new CssKeyword(Keyword.Light)), query.Features[1]);
        Assert.IsType<StyleRule>(Assert.Single(media.Rules));
    }

    [Fact]
    public void Import_rule_resolves_its_url_and_keeps_its_media()
    {
        var sheet = CreateParser().ParseStyleSheet("@import url(\"print.css\") print; p { color: red }", Author());

        var import = Assert.IsType<ImportRule>(sheet.Rules[0]);
        Assert.Equal(Parse("https://example.test/css/print.css"), import.Url);
        Assert.Equal("print", Assert.Single(import.Media.Queries).MediaType);
    }

    [Fact]
    public void Media_range_syntax_becomes_comparisons()
    {
        var sheet = CreateParser().ParseStyleSheet(
            "@media (400px <= width < 800px) and (aspect-ratio > 16/9) and (resolution >= 2x) and (hover: hover) { p { color: red } }", Author());

        var query = Assert.Single(Assert.IsType<MediaRule>(Assert.Single(sheet.Rules)).Media.Queries);
        Assert.Equal(
        [
            new MediaFeature("width", MediaComparison.GreaterThanOrEqual, new CssLength(400, LengthUnit.Px)),
            new MediaFeature("width", MediaComparison.LessThan, new CssLength(800, LengthUnit.Px)),
            new MediaFeature("aspect-ratio", MediaComparison.GreaterThan, new CssRatio(16, 9)),
            new MediaFeature("resolution", MediaComparison.GreaterThanOrEqual, new CssResolution(2)),
            new MediaFeature("hover", MediaComparison.Equal, new CssCustomIdent("hover")),
        ], query.Features);
    }

    [Fact]
    public void Media_comma_list_and_not()
    {
        var sheet = CreateParser().ParseStyleSheet("@media not print, (pointer) { p { color: red } }", Author());

        var queries = Assert.IsType<MediaRule>(Assert.Single(sheet.Rules)).Media.Queries;
        Assert.Equal(2, queries.Count);
        Assert.True(queries[0].Not);
        Assert.Equal("print", queries[0].MediaType);
        Assert.Equal(new MediaFeature("pointer", MediaComparison.Boolean, null), Assert.Single(queries[1].Features));
    }

    [Theory]
    [InlineData("(display: flex)", true)]
    [InlineData("(display: frob)", false)]
    [InlineData("not (display: frob)", true)]
    [InlineData("(display: flex) and (color: red)", true)]
    [InlineData("(display: frob) or (color: red)", true)]
    [InlineData("selector(a > b)", true)]
    public void Supports_rule_keeps_its_rules_and_whether_it_applies(string condition, bool supported)
    {
        var sheet = CreateParser().ParseStyleSheet("@supports " + condition + " { p { color: red } }", Author());

        var supports = Assert.IsType<SupportsRule>(Assert.Single(sheet.Rules));
        Assert.Equal(supported, supports.Supported);
        Assert.IsType<StyleRule>(Assert.Single(supports.Rules));
    }

    [Fact]
    public void Layer_statements_and_blocks()
    {
        var sheet = CreateParser().ParseStyleSheet("@layer a, b.c; @layer b { @layer c { p { color: red } } } @layer { q { color: blue } }", Author());

        Assert.Equal(["a", "b.c"], Assert.IsType<LayerStatementRule>(sheet.Rules[0]).Names);
        var named = Assert.IsType<LayerBlockRule>(sheet.Rules[1]);
        Assert.Equal("b", named.Name);
        Assert.Equal("c", Assert.IsType<LayerBlockRule>(Assert.Single(named.Rules)).Name);
        var anonymous = Assert.IsType<LayerBlockRule>(sheet.Rules[2]);
        Assert.Null(anonymous.Name);
        Assert.IsType<StyleRule>(Assert.Single(anonymous.Rules));
    }

    [Fact]
    public void Container_rule_with_name_and_condition()
    {
        var sheet = CreateParser().ParseStyleSheet(
            "@container card (min-width: 400px) and (orientation: landscape) { p { color: red } } @container not (width < 10em) { q { color: blue } }", Author());

        var named = Assert.IsType<ContainerRule>(sheet.Rules[0]);
        Assert.Equal("card", named.Name);
        var and = Assert.IsType<ContainerAnd>(named.Condition);
        var width = Assert.IsType<ContainerFeature>(and.Conditions[0]).Feature;
        Assert.Equal(new MediaFeature("min-width", MediaComparison.Equal, new CssLength(400, LengthUnit.Px)), width);
        Assert.Equal("orientation", Assert.IsType<ContainerFeature>(and.Conditions[1]).Feature.Name);
        Assert.IsType<StyleRule>(Assert.Single(named.Rules));
        var unnamed = Assert.IsType<ContainerRule>(sheet.Rules[1]);
        Assert.Null(unnamed.Name);
        var not = Assert.IsType<ContainerNot>(unnamed.Condition);
        Assert.Equal(new MediaFeature("width", MediaComparison.LessThan, new CssLength(10, LengthUnit.Em)), Assert.IsType<ContainerFeature>(not.Condition).Feature);
    }

    [Fact]
    public void Container_rule_with_an_unreadable_condition_keeps_its_rules_without_condition()
    {
        var sheet = CreateParser().ParseStyleSheet("@container (min-width: 1px) frob (height) { p { color: red } }", Author());

        var rule = Assert.IsType<ContainerRule>(Assert.Single(sheet.Rules));
        Assert.Null(rule.Condition);
    }

    [Fact]
    public void Container_properties_and_query_units()
    {
        var declarations = CreateParser().ParseDeclarations(
            "container: card main / inline-size; width: 50cqw; height: calc(10cqh + 2px); margin-left: 1cqi; margin-top: 2cqb; padding-left: 3cqmin; padding-top: 4cqmax",
            Author()).Declarations;

        Assert.Equal([new CssCustomIdent("card"), new CssCustomIdent("main")], Assert.IsType<CssList>(Value(declarations, PropertyId.ContainerName)).Items);
        Assert.Equal(new CssCustomIdent("inline-size"), Value(declarations, PropertyId.ContainerType));
        Assert.Equal(new CssLength(50, LengthUnit.Cqw), Value(declarations, PropertyId.Width));
        Assert.Equal(new CssLength(1, LengthUnit.Cqi), Value(declarations, PropertyId.MarginLeft));
        Assert.Equal(new CssLength(2, LengthUnit.Cqb), Value(declarations, PropertyId.MarginTop));
        Assert.Equal(new CssLength(3, LengthUnit.CqMin), Value(declarations, PropertyId.PaddingLeft));
        Assert.Equal(new CssLength(4, LengthUnit.CqMax), Value(declarations, PropertyId.PaddingTop));
        Assert.Contains(LengthUnit.Cqh, Assert.IsType<CssCalc>(Value(declarations, PropertyId.Height)).Terms.Select(t => t.Unit));
    }

    [Fact]
    public void Query_units_keep_their_text_in_custom_properties_and_urls()
    {
        var declarations = CreateParser().ParseDeclarations("--w: 10cqw; background-image: url(img/2cqw.png)", Author());

        Assert.Equal("10cqw", Assert.Single(declarations.CustomProperties).Value);
        Assert.Contains("img/2cqw.png", Value(declarations.Declarations, PropertyId.BackgroundImage).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Nested_style_rules_become_rules_of_their_own()
    {
        var sheet = CreateParser().ParseStyleSheet(".a { color: red; > .b { color: blue } p { color: green } @media (min-width: 1px) { color: navy } }", Author());

        var rules = Flatten(sheet.Rules).ToList();
        Assert.Equal(4, rules.Count);
        Assert.All(rules.Skip(1), r => Assert.Contains("is(", r.SelectorText, StringComparison.Ordinal));
        Assert.Equal(Combinator.Child, Single(rules[1].Selectors).Combinators[0]);
    }

    private static IEnumerable<StyleRule> Flatten(IReadOnlyList<CssRule> rules) => rules.SelectMany(r => r switch
    {
        StyleRule style => [style],
        MediaRule media => Flatten(media.Rules),
        _ => [],
    });

    [Fact]
    public void Import_rule_keeps_its_layer()
    {
        var sheet = CreateParser().ParseStyleSheet(
            "@charset \"utf-8\"; @layer x; @import url(a.css) layer(base.reset) screen; @import \"b.css\" layer; @import 'c.css'; p { color: red }", Author());

        var imports = sheet.Rules.OfType<ImportRule>().ToList();
        Assert.Equal(3, imports.Count);
        Assert.True(imports[0].Layered);
        Assert.Equal("base.reset", imports[0].LayerName);
        Assert.Equal("screen", Assert.Single(imports[0].Media.Queries).MediaType);
        Assert.True(imports[1].Layered);
        Assert.Null(imports[1].LayerName);
        Assert.Empty(imports[1].Media.Queries);
        Assert.False(imports[2].Layered);
        Assert.Equal(Parse("https://example.test/css/c.css"), imports[2].Url);
        Assert.IsType<StyleRule>(sheet.Rules[^1]);
    }

    [Fact]
    public void Import_rule_with_unreadable_media_is_dropped()
    {
        var sheet = CreateParser().ParseStyleSheet("@import url(a.css) (width >= calc(1px + 2px)); p { color: red }", Author());

        Assert.IsType<StyleRule>(Assert.Single(sheet.Rules));
    }

    [Fact]
    public void Unsupported_at_rules_are_dropped()
    {
        var sheet = CreateParser().ParseStyleSheet(
            "@font-face { font-family: x; src: url(x.woff) } @page { margin: 1cm } @keyframes k { from { opacity: 0 } } @frob x { a: b } p { color: red }",
            Author());

        // @font-face is supported since #1153, @keyframes since #1184, @page since #1301; @frob is dropped.
        Assert.Collection(sheet.Rules, rule => Assert.IsType<FontFaceRule>(rule), rule => Assert.IsType<PageRule>(rule),
            rule => Assert.IsType<KeyframesRule>(rule), rule => Assert.IsType<StyleRule>(rule));
    }

    [Fact]
    public void Page_rule_keeps_its_selector_size_and_margins()
    {
        var sheet = CreateParser().ParseStyleSheet(
            "@page :first { size: A5 landscape; margin: 1cm 2cm } @page :left { size: 100mm 50mm } @page :blank { margin: 0 }", Author());

        Assert.Collection(sheet.Rules,
            rule =>
            {
                var first = Assert.IsType<PageRule>(rule);
                Assert.Equal(PageSelector.First, first.Selector);
                Assert.Equal(new PageSize(new CssLength(148, LengthUnit.Mm), new CssLength(210, LengthUnit.Mm), PageOrientation.Landscape), first.Size);
                Assert.Equal(new CssLength(1, LengthUnit.Cm), first.Declarations.Declarations.Single(d => d.Property == PropertyId.MarginTop).Value);
                Assert.Equal(new CssLength(2, LengthUnit.Cm), first.Declarations.Declarations.Single(d => d.Property == PropertyId.MarginLeft).Value);
            },
            rule =>
            {
                var left = Assert.IsType<PageRule>(rule);
                Assert.Equal(PageSelector.Left, left.Selector);
                Assert.Equal(new PageSize(new CssLength(100, LengthUnit.Mm), new CssLength(50, LengthUnit.Mm), null), left.Size);
            });
    }

    [Fact]
    public void Keyframes_rule_keeps_its_name_offsets_and_declarations()
    {
        var sheet = CreateParser().ParseStyleSheet("""
            @keyframes Spin {
              from { transform: rotate(0deg); animation-timing-function: linear }
              50%, 75% { opacity: 0.5; color: red !important; animation-duration: 3s }
              to { transform: rotate(360deg) }
              bogus { opacity: 1 }
            }
            """, Author());

        var rule = Assert.IsType<KeyframesRule>(Assert.Single(sheet.Rules));
        Assert.Equal("Spin", rule.Name);
        Assert.Collection(rule.Keyframes,
            frame =>
            {
                Assert.Equal([0f], frame.Offsets);
                Assert.Equal([PropertyId.Transform, PropertyId.AnimationTimingFunction], frame.Declarations.Declarations.Select(d => d.Property));
            },
            frame =>
            {
                Assert.Equal([0.5f, 0.75f], frame.Offsets);

                // !important and the animation longhands other than the timing function are ignored in keyframes.
                Assert.Equal(new CssNumber(0.5f), Assert.Single(frame.Declarations.Declarations).Value);
            },
            frame => Assert.Equal([1f], frame.Offsets));
    }

    [Fact]
    public void Transition_shorthand_sets_its_longhands_per_entry()
    {
        var declarations = Declarations("transition: opacity 200ms ease-in, transform 1s steps(4, jump-none) -0.5s, 2s");

        Assert.Equal(Comma(new CssIdent("opacity"), new CssIdent("transform"), new CssIdent("all")), Items(declarations, PropertyId.TransitionProperty));
        Assert.Equal(Comma(new CssTime(200), new CssTime(1000), new CssTime(2000)), Items(declarations, PropertyId.TransitionDuration));
        Assert.Equal(Comma(new CssEasing(EasingFunction.EaseIn), new CssEasing(new StepsEasing(4, StepPosition.JumpNone)),
            new CssEasing(EasingFunction.Ease)), Items(declarations, PropertyId.TransitionTimingFunction));
        Assert.Equal(Comma(new CssTime(0), new CssTime(-500), new CssTime(0)), Items(declarations, PropertyId.TransitionDelay));
    }

    [Fact]
    public void Transition_none_and_invalid_values()
    {
        Assert.Equal(Comma(new CssKeyword(Keyword.None)), Items(Declarations("transition: none"), PropertyId.TransitionProperty));
        Assert.Empty(Declarations("transition: none, opacity 1s"));
        Assert.Empty(Declarations("transition: opacity 1s 2s 3s"));
        Assert.Empty(Declarations("transition-duration: -1s"));
        Assert.Empty(Declarations("transition-timing-function: cubic-bezier(2, 0, 1, 1)"));
        Assert.Empty(Declarations("transition-timing-function: steps(0)"));
    }

    [Fact]
    public void Animation_shorthand_sets_its_longhands_per_entry()
    {
        var declarations = Declarations(
            "animation: spin 2s cubic-bezier(0.1, 0.7, 1, 0.1) 500ms infinite alternate both paused, fade 1s");

        Assert.Equal(Comma(new CssIdent("spin"), new CssIdent("fade")), Items(declarations, PropertyId.AnimationName));
        Assert.Equal(Comma(new CssTime(2000), new CssTime(1000)), Items(declarations, PropertyId.AnimationDuration));
        Assert.Equal(Comma(new CssEasing(new CubicBezierEasing(0.1f, 0.7f, 1, 0.1f)), new CssEasing(EasingFunction.Ease)),
            Items(declarations, PropertyId.AnimationTimingFunction));
        Assert.Equal(Comma(new CssTime(500), new CssTime(0)), Items(declarations, PropertyId.AnimationDelay));
        Assert.Equal(Comma(new CssKeyword(Keyword.Infinite), new CssNumber(1)), Items(declarations, PropertyId.AnimationIterationCount));
        Assert.Equal(Comma(new CssKeyword(Keyword.Alternate), new CssKeyword(Keyword.Normal)), Items(declarations, PropertyId.AnimationDirection));
        Assert.Equal(Comma(new CssKeyword(Keyword.Both), new CssKeyword(Keyword.None)), Items(declarations, PropertyId.AnimationFillMode));
        Assert.Equal(Comma(new CssKeyword(Keyword.Paused), new CssKeyword(Keyword.Running)), Items(declarations, PropertyId.AnimationPlayState));
    }

    [Fact]
    public void Animation_longhands()
    {
        var declarations = Declarations(
            "animation-name: a, none; animation-iteration-count: 2.5; animation-direction: alternate-reverse; animation-timing-function: step-start");

        Assert.Equal(Comma(new CssIdent("a"), new CssKeyword(Keyword.None)), Items(declarations, PropertyId.AnimationName));
        Assert.Equal(Comma(new CssNumber(2.5f)), Items(declarations, PropertyId.AnimationIterationCount));
        Assert.Equal(Comma(new CssKeyword(Keyword.AlternateReverse)), Items(declarations, PropertyId.AnimationDirection));
        Assert.Equal(Comma(new CssEasing(EasingFunction.StepStart)), Items(declarations, PropertyId.AnimationTimingFunction));
        Assert.Empty(Declarations("animation-iteration-count: -1"));
    }

    private static IEnumerable<CssValue> Comma(params CssValue[] items) => items;

    // The transition and animation longhands are comma lists, also with one item.
    private static IEnumerable<CssValue> Items(IReadOnlyList<Declaration> declarations, PropertyId property)
    {
        var list = Assert.IsType<CssList>(Value(declarations, property));
        Assert.Equal(ListSeparator.Comma, list.Separator);
        return list.Items;
    }

    [Fact]
    public void Style_attribute_declarations()
    {
        var block = CreateParser().ParseDeclarations("color: blue; margin-left: 2em !important", Author());

        Assert.Equal(new CssColorValue(new Color(0, 0, 255, 255)), Value(block.Declarations, PropertyId.Color));
        Assert.True(block.Declarations.Single(d => d.Property == PropertyId.MarginLeft).Important);
    }

    [Fact]
    public void Sizing_keywords_aspect_ratio_object_position_and_text_overflow()
    {
        var declarations = Declarations(
            "width: min-content; max-width: fit-content(200px); aspect-ratio: auto 16 / 9; object-position: left top; text-overflow: ellipsis");

        Assert.Equal(new CssKeyword(Keyword.MinContent), Value(declarations, PropertyId.Width));
        Assert.Equal(new CssFitContent(new CssLength(200, LengthUnit.Px)), Value(declarations, PropertyId.MaxWidth));
        var ratio = Assert.IsType<CssList>(Value(declarations, PropertyId.AspectRatio));
        Assert.Equal(new CssKeyword(Keyword.Auto), ratio.Items[0]);
        var pair = Assert.IsType<CssList>(ratio.Items[1]);
        Assert.Equal(ListSeparator.Slash, pair.Separator);
        Assert.Equal([new CssNumber(16), new CssNumber(9)], pair.Items);
        Assert.Equal([new CssKeyword(Keyword.Left), new CssKeyword(Keyword.Top)], Assert.IsType<CssList>(Value(declarations, PropertyId.ObjectPosition)).Items);
        Assert.Equal(new CssKeyword(Keyword.Ellipsis), Value(declarations, PropertyId.TextOverflow));
    }

    [Fact]
    public void Outline_shorthand_expands_to_the_longhands()
    {
        var declarations = Declarations("outline: 2px dashed red; outline-offset: -3px");

        Assert.Equal(new CssLength(2, LengthUnit.Px), Value(declarations, PropertyId.OutlineWidth));
        Assert.Equal(new CssKeyword(Keyword.Dashed), Value(declarations, PropertyId.OutlineStyle));
        Assert.Equal(new CssColorValue(new Color(255, 0, 0, 255)), Value(declarations, PropertyId.OutlineColor));
        Assert.Equal(new CssLength(-3, LengthUnit.Px), Value(declarations, PropertyId.OutlineOffset));
    }

    [Fact]
    public void Outline_auto_and_invert_are_keywords()
    {
        var declarations = Declarations("outline: auto; outline-color: invert");

        Assert.Equal(new CssKeyword(Keyword.Auto), Value(declarations, PropertyId.OutlineStyle));
        Assert.Equal(new CssKeyword(Keyword.CurrentColor), Value(declarations, PropertyId.OutlineColor));
    }

    [Theory]
    [InlineData("pointer", Keyword.Pointer)]
    [InlineData("text", Keyword.Text)]
    [InlineData("move", Keyword.Move)]
    [InlineData("not-allowed", Keyword.NotAllowed)]
    [InlineData("nwse-resize", Keyword.NwseResize)]
    [InlineData("auto", Keyword.Auto)]
    public void Cursor_keywords(string text, Keyword expected)
    {
        Assert.Equal(new CssKeyword(expected), Value(Declarations("cursor: " + text), PropertyId.Cursor));
    }

    [Fact]
    public void Image_cursor_keeps_only_its_fallback_keyword()
    {
        Assert.Equal(new CssKeyword(Keyword.Grab), Value(Declarations("cursor: url(hand.cur) 4 4, url(hand.png), grab"), PropertyId.Cursor));
    }

    [Fact]
    public void Garbage_never_throws()
    {
        var parser = CreateParser();

        var sheet = parser.ParseStyleSheet("}}} {{{ @media ( { p { color", Author());

        Assert.DoesNotContain(sheet.Rules.OfType<StyleRule>(), r => r.Declarations.Declarations.Count > 0);
        Assert.Empty(parser.ParseDeclarations(";;; : ;", Author()).Declarations);
    }

    [Fact]
    public void Custom_properties_are_kept_with_their_token_text()
    {
        var sheet = CreateParser().ParseStyleSheet("p { --brand: #0a66c2; --Pad: 4px 8px !important; color: red }", Author());
        var block = Assert.IsType<StyleRule>(Assert.Single(sheet.Rules)).Declarations;

        Assert.Equal([new CustomPropertyDeclaration("--brand", "#0a66c2", false), new CustomPropertyDeclaration("--Pad", "4px 8px", true)], block.CustomProperties);
        Assert.Equal(PropertyId.Color, Assert.Single(block.Declarations).Property);
        Assert.Empty(CreateParser().ParseDeclarations("color: red", Author()).CustomProperties);
    }

    [Fact]
    public void Var_keeps_the_declaration_unresolved()
    {
        var declarations = Declarations("color: var(--brand, red) !important; width: calc(var(--w) * 2)");

        Assert.Equal(new CssUnresolved("color", "var(--brand, red)", Base), Value(declarations, PropertyId.Color));
        Assert.True(declarations.Single(d => d.Property == PropertyId.Color).Important);
        Assert.Equal(new CssUnresolved("width", "calc(var(--w) * 2)", Base), Value(declarations, PropertyId.Width));
    }

    [Fact]
    public void Var_in_a_shorthand_gives_every_longhand_the_shorthand_text()
    {
        var declarations = Declarations("margin: var(--pad) 3px");

        foreach (var property in new[] { PropertyId.MarginTop, PropertyId.MarginRight, PropertyId.MarginBottom, PropertyId.MarginLeft })
        {
            Assert.Equal(new CssUnresolved("margin", "var(--pad) 3px", Base), Value(declarations, property));
        }
    }

    private IReadOnlyList<Declaration> Declarations(string text)
    {
        var sheet = CreateParser().ParseStyleSheet("p { " + text + " }", Author());
        return Assert.IsType<StyleRule>(Assert.Single(sheet.Rules)).Declarations.Declarations;
    }

    private static CssValue Value(IReadOnlyList<Declaration> declarations, PropertyId property) =>
        declarations.Last(d => d.Property == property).Value;

    private static CssParseOptions Author() => new(Base, CssOrigin.Author);

    private static ComplexSelector Single(SelectorList? list) => Assert.Single(Assert.IsType<SelectorList>(list).Selectors);

    private static string Type(StyleRule rule) => ((TypeSelector)Single(rule.Selectors).Compounds[0].Simple[0]).LocalName;

    private static Url Parse(string href) => Url.TryParse(href, null, out var url) ? url! : throw new ArgumentException(href);
}

public sealed class AngleSharpCssParserContract : CssParserContract
{
    protected override ICssParser CreateParser() => new AngleSharpCssParser();
}
