using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>The CSSOM rule model's serialization, parsed again by the style engine (#1452).</summary>
public sealed class CssomTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);

    [Fact]
    public void Serialized_rules_parse_back_into_the_same_rules()
    {
        var sheet = new CssStyleSheet
        {
            Text = "p{color:red} /* c */ @media screen { p { color: blue } } @supports (display: grid) { p { color: green } }"
                + " @layer base { p { color: red } } @layer a, b; @keyframes k { from { opacity: 0 } to { opacity: 1 } }"
                + " @font-face { font-family: X; src: url(x.woff2) } @container card (width > 10px) { p { color: red } }",
        };

        var parsed = new AngleSharpCssParser().ParseStyleSheet(sheet.Text, new CssParseOptions(Url.TryParse("https://a.test/", null, out var url) ? url! : null!, CssOrigin.Author));

        Assert.Equal(
            [CssRuleKind.Style, CssRuleKind.Media, CssRuleKind.Supports, CssRuleKind.LayerBlock, CssRuleKind.LayerStatement,
                CssRuleKind.Keyframes, CssRuleKind.FontFace, CssRuleKind.Container],
            sheet.Rules.Select(rule => rule.Kind));
        Assert.Collection(parsed.Rules,
            rule => Assert.IsType<StyleRule>(rule),
            rule => Assert.Single(Assert.IsType<MediaRule>(rule).Rules),
            rule => Assert.True(Assert.IsType<SupportsRule>(rule).Supported),
            rule => Assert.Equal("base", Assert.IsType<LayerBlockRule>(rule).Name),
            rule => Assert.Equal(["a", "b"], Assert.IsType<LayerStatementRule>(rule).Names),
            rule => Assert.Equal(2, Assert.IsType<KeyframesRule>(rule).Keyframes.Count),
            rule => Assert.Equal("X", Assert.IsType<FontFaceRule>(rule).Family),
            rule => Assert.Equal("card", Assert.IsType<ContainerRule>(rule).Name));
        Assert.Equal("0%", sheet.Rules[5].Children![0].Prelude);
        Assert.Equal("@media screen {\n  p { color: blue }\n}", sheet.Rules[1].CssText);
    }

    [Fact]
    public void Inserted_and_deleted_rules_cascade_in_their_new_order()
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        var sheet = new CssStyleSheet { Text = "p { color: red } @media screen { p { color: blue } }" };
        sheet.InsertRule("p { color: green }", 2);
        sheet.Rules[1].InsertRule("p { height: 30px }", 1);
        var engine = new AngleSharpStyleEngine(new AngleSharpCssParser());
        var options = new CssParseOptions(page.Document.Url, CssOrigin.Author);

        engine.SetStyleSheets(page.Document, [new AngleSharpCssParser().ParseStyleSheet(sheet.Text, options)]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Green, StyledDocument.Of(p).Color);
        Assert.Equal(30, StyledDocument.Of(p).Height.Value, 0.01f);

        sheet.DeleteRule(2);
        engine.SetStyleSheets(page.Document, [new AngleSharpCssParser().ParseStyleSheet(sheet.Text, options)]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Blue, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Insert_rule_checks_the_index_the_text_and_the_hierarchy()
    {
        var sheet = new CssStyleSheet { Text = "p { color: red }" };
        var owned = new StyledDocument();

        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => sheet.InsertRule("p {}", 2)).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => sheet.InsertRule("p {} q {}", 0)).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => sheet.InsertRule("@import url(a.css);", 0)).Name);
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => sheet.DeleteRule(1)).Name);
        var style = owned.Add(owned.Document.Head!, "style");
        style.AppendChild(owned.Document.CreateTextNode("@import url(a.css); p { color: red }"));
        var elementSheet = CssStyleSheet.OfStyleElement(style)!;
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => elementSheet.InsertRule("p {}", 0)).Name);
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => elementSheet.InsertRule("@import url(b.css);", 2)).Name);
        Assert.Equal(0, elementSheet.InsertRule("@import url(b.css);", 0));
        Assert.Same(elementSheet, CssStyleSheet.OfStyleElement(style));
        Assert.Equal(3, elementSheet.Rules.Count);
    }

    [Fact]
    public void Style_declarations_change_without_losing_nested_rules_and_unknown_at_rules_do_not_insert()
    {
        var sheet = new CssStyleSheet { Text = ".a { color: red; & .b { color: blue } }" };
        var rule = sheet.Rules[0];

        Assert.Equal("color: red;", rule.Declarations);
        rule.SetDeclarations("color: green;");
        Assert.Equal(".a { color: green; & .b { color: blue } }", rule.CssText);
        Assert.Equal(".a { COLOR: GREEN; & .b { color: blue } }", rule.ToCssText(text => text.ToUpperInvariant()));
        var parsed = new AngleSharpCssParser().ParseStyleSheet(sheet.Text, new CssParseOptions(Url.TryParse("https://a.test/", null, out var url) ? url! : null!, CssOrigin.Author));
        Assert.Equal(2, parsed.Rules.Count);

        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => sheet.InsertRule("@foo bar;", 0)).Name);
        Assert.Equal(0, sheet.InsertRule("@property --x { syntax: \"*\"; inherits: false }", 0));
        Assert.Equal(CssRuleKind.Other, sheet.Rules[0].Kind);
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => sheet.Rules[0].InsertRule("a {}", 0)).Name);
    }
}
