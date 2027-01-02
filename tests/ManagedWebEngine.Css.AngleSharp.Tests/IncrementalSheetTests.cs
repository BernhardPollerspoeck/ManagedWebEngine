using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>
/// A sheet appended at the end of the order, or one rule inserted into or deleted from a sheet, restyles only the elements in
/// the buckets of its rules (#1616); every other change of the sheets restyles the whole tree and names the reason. Each
/// result is compared with a full recomputation in a fresh engine.
/// </summary>
public sealed class IncrementalSheetTests
{
    private static readonly AngleSharpCssParser Parser = new();

    private sealed class Page
    {
        public readonly StyledDocument Styled = new();
        public readonly AngleSharpStyleEngine Engine = new(Parser);
        public readonly List<Element> Elements = [];

        public Page()
        {
            for (var i = 0; i < 20; i++)
            {
                Elements.Add(Styled.Add("div", ("class", i == 3 ? "x" : "filler")));
            }

            Elements.Add(Styled.Add("p", ("id", "target")));
            Elements.Add(Styled.Add(Elements[3], "span"));
        }

        public Document Document => Styled.Document;

        public void Set(params StyleSheet[] sheets) => Set(StyledDocument.Environment, sheets);

        public void Set(StyleEnvironment environment, params StyleSheet[] sheets)
        {
            Engine.SetStyleSheets(Document, sheets);
            Engine.UpdateStyles(Document, environment);
        }

        // A shadow root on the first div with four b elements and an em; its elements are added to Elements.
        public ShadowRoot AttachShadow()
        {
            var root = Elements[0].AttachShadow(ShadowRootMode.Open);
            for (var i = 0; i < 5; i++)
            {
                var element = Document.CreateElement(i == 4 ? "em" : "b");
                root.AppendChild(element);
                Elements.Add(element);
            }

            return root;
        }

        public void SetShadow(ShadowRoot root, params StyleSheet[] sheets)
        {
            Engine.SetShadowStyleSheets(root, sheets);
            Engine.UpdateStyles(Document, StyledDocument.Environment);
        }
    }

    private static StyleSheet Sheet(string css) =>
        Parser.ParseStyleSheet(css, new CssParseOptions(Url.TryParse("https://example.test/", null, out var url) ? url! : throw new InvalidOperationException(), CssOrigin.Author));

    // The colours of the elements after a full recomputation of the same sheets.
    private static void AssertSameAsFull(Page page, params StyleSheet[] sheets) => AssertSameAsFull(page, StyledDocument.Environment, sheets);

    private static void AssertSameAsFull(Page page, StyleEnvironment environment, params StyleSheet[] sheets)
    {
        var fresh = new Page();
        fresh.Set(environment, sheets);
        AssertSameStyles(fresh, page);
    }

    // The same shadow root in a fresh engine with the given shadow sheets (the document's sheets as the page's).
    private static void AssertShadowSameAsFull(Page page, StyleSheet[] documentSheets, params StyleSheet[] shadowSheets)
    {
        var fresh = new Page();
        var root = fresh.AttachShadow();
        fresh.Engine.SetShadowStyleSheets(root, shadowSheets);
        fresh.Set(documentSheets);
        AssertSameStyles(fresh, page);
    }

    private static void AssertSameStyles(Page fresh, Page page)
    {
        Assert.Equal(fresh.Elements.Select(e => StyledDocument.Of(e).Color), page.Elements.Select(e => StyledDocument.Of(e).Color));
        Assert.Equal(fresh.Elements.Select(e => StyledDocument.Of(e).FontSize), page.Elements.Select(e => StyledDocument.Of(e).FontSize));
    }

    [Fact]
    public void An_appended_sheet_restyles_only_the_elements_in_its_buckets()
    {
        var page = new Page();
        var first = Sheet("div { color: red } p { color: blue }");
        page.Set(first);

        var appended = Sheet("@font-face { font-family: Web; src: url(web.woff2) } .x { color: green; font-size: 30px } #target { color: green }");
        Assert.IsType<FontFaceRule>(appended.Rules[0]);
        page.Set(first, appended);

        // The .x div, its span (inherits the new colour) and the p: not the 19 other divs.
        Assert.Equal(3, page.Engine.RestyledElements);
        Assert.Null(page.Engine.LastFullRestyleReason);
        AssertSameAsFull(page, first, appended);
    }

    [Fact]
    public void An_appended_sheet_in_quirks_mode_matches_classes_and_ids_in_any_case()
    {
        // The quirks buckets of the rule set are built on the first styling; the appended rules must reach them too.
        var page = new Page();
        page.Document.Mode = DocumentMode.Quirks;
        var first = Sheet("div { color: red }");
        page.Set(first);

        var appended = Sheet(".X { color: green } #TARGET { color: green }");
        page.Set(first, appended);

        Assert.Null(page.Engine.LastFullRestyleReason);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(page.Elements[3]).Color);
        var fresh = new Page();
        fresh.Document.Mode = DocumentMode.Quirks;
        fresh.Set(first, appended);
        AssertSameStyles(fresh, page);
    }

    [Fact]
    public void An_appended_sheet_restyles_only_for_its_media_rules_that_match()
    {
        var page = new Page();
        var first = Sheet("div { color: red }");
        page.Set(first);

        var appended = Sheet("@media (max-width: 100px) { div { color: green } } @media (min-width: 100px) { p { color: green } }");
        page.Set(first, appended);

        Assert.Equal(1, page.Engine.RestyledElements);
        AssertSameAsFull(page, first, appended);
    }

    [Theory]
    [InlineData("* { color: green }", "universal")]
    [InlineData("@layer base { .x { color: green } }", "@layer")]
    [InlineData("@import url(other.css); .x { color: green }", "@import")]
    [InlineData("div:has(span) { color: green }", ":has()")]
    public void An_appended_sheet_that_can_reach_any_element_restyles_all(string css, string reason)
    {
        var page = new Page();
        var first = Sheet("div { color: red }");
        page.Set(first);

        var appended = Sheet(css);
        page.Set(first, appended);

        Assert.Contains(reason, page.Engine.LastFullRestyleReason);
        Assert.True(page.Engine.RestyledElements >= page.Elements.Count);
        AssertSameAsFull(page, first, appended);
    }

    [Fact]
    public void A_sheet_inserted_in_the_middle_removed_or_disabled_restyles_all()
    {
        var page = new Page();
        var first = Sheet("div { color: red }");
        var last = Sheet(".x { color: blue }");
        page.Set(first, last);

        var middle = Sheet(".x { color: green } #target { color: green }");
        page.Set(first, middle, last);
        Assert.Equal("a sheet was inserted before others", page.Engine.LastFullRestyleReason);
        Assert.True(page.Engine.RestyledElements >= page.Elements.Count);
        AssertSameAsFull(page, first, middle, last);

        // Removed, or disabled: Core leaves a disabled sheet out.
        page.Set(first, last);
        Assert.Equal("a sheet was removed or disabled", page.Engine.LastFullRestyleReason);
        AssertSameAsFull(page, first, last);
    }

    [Fact]
    public void One_rule_inserted_into_or_deleted_from_a_sheet_restyles_only_the_elements_in_its_bucket()
    {
        var page = new Page();
        var sheet = Sheet("div { color: red } .x { color: blue } p { color: blue }");
        page.Set(sheet);

        // insertRule in the middle of the sheet: before the .x rule, so that rule still wins for the .x div.
        var inserted = Sheet(".x { color: green; font-size: 30px }").Rules[0];
        var withRule = sheet with { Rules = [sheet.Rules[0], inserted, sheet.Rules[1], sheet.Rules[2]] };
        page.Set(withRule);
        Assert.Null(page.Engine.LastFullRestyleReason);
        Assert.Equal(2, page.Engine.RestyledElements);
        Assert.Equal(new Color(0, 0, 255, 255), StyledDocument.Of(page.Elements[3]).Color);
        AssertSameAsFull(page, withRule);

        // insertRule at the end of the last sheet: extends the rule set like an appended sheet.
        var appended = Sheet("#target { color: green }").Rules[0];
        var withLast = withRule with { Rules = [.. withRule.Rules, appended] };
        page.Set(withLast);
        Assert.Null(page.Engine.LastFullRestyleReason);
        Assert.Equal(1, page.Engine.RestyledElements);
        AssertSameAsFull(page, withLast);

        // deleteRule of the .x rule that won.
        var deleted = withLast with { Rules = [withLast.Rules[0], withLast.Rules[1], withLast.Rules[3], withLast.Rules[4]] };
        page.Set(deleted);
        Assert.Null(page.Engine.LastFullRestyleReason);
        Assert.Equal(2, page.Engine.RestyledElements);
        AssertSameAsFull(page, deleted);
    }

    [Fact]
    public void A_sheet_appended_to_a_shadow_root_restyles_only_the_elements_in_its_buckets()
    {
        var page = new Page();
        var root = page.AttachShadow();
        var documentSheet = Sheet("div { color: rgb(0, 0, 255) }");
        page.Set(documentSheet);
        var first = Sheet("b { color: red }");
        page.SetShadow(root, first);
        AssertShadowSameAsFull(page, [documentSheet], first);

        // Appended: only the em.
        var appended = Sheet("em { color: green }");
        page.SetShadow(root, first, appended);
        Assert.Null(page.Engine.LastFullRestyleReason);
        Assert.Equal(1, page.Engine.RestyledElements);
        AssertShadowSameAsFull(page, [documentSheet], first, appended);

        // One rule inserted into the first sheet, in the middle of the shadow root's order: only the b elements.
        var withRule = first with { Rules = [Sheet("b { font-size: 30px }").Rules[0], .. first.Rules] };
        page.SetShadow(root, withRule, appended);
        Assert.Null(page.Engine.LastFullRestyleReason);
        Assert.Equal(4, page.Engine.RestyledElements);
        AssertShadowSameAsFull(page, [documentSheet], withRule, appended);

        // A sheet inserted in the middle: the whole shadow tree.
        var middle = Sheet("em { color: rgb(1, 2, 3) } b { color: rgb(1, 2, 3) }");
        page.SetShadow(root, withRule, middle, appended);
        Assert.Equal("a sheet was inserted before others", page.Engine.LastFullRestyleReason);
        AssertShadowSameAsFull(page, [documentSheet], withRule, middle, appended);

        // Removed: the whole shadow tree again, with the rules of the remaining sheets.
        page.SetShadow(root, withRule, middle);
        Assert.Equal("a sheet was removed or disabled", page.Engine.LastFullRestyleReason);
        AssertShadowSameAsFull(page, [documentSheet], withRule, middle);
    }

    // Structural rules that a style element inserted among the elements changes (#1616): a preceding sibling's
    // :last-child and :nth-last-child, the following siblings' + and ~, :nth-child, and :empty of its parent.
    private const string StructuralCss = """
        p:last-child { color: rgb(1, 1, 1) }
        p:nth-last-child(3) { color: rgb(2, 2, 2) }
        style + div { color: rgb(3, 3, 3) }
        style ~ div span { color: rgb(4, 4, 4) }
        #e:empty + p { color: rgb(5, 5, 5) }
        div:nth-child(4) { background-color: rgb(6, 6, 6) }
        """;

    // <p first> <div #e (a comment and empty text: :empty)> <p after> <div mid><span></div> <p last>, below root; returns #e
    // and the mid div.
    private static (Element Empty, Element Mid) BuildStructure(Document document, Node root)
    {
        Element Add(Node parent, string name, string? id = null)
        {
            var element = document.CreateElement(name);
            if (id is not null)
            {
                element.SetAttribute("id", id);
            }

            parent.AppendChild(element);
            return element;
        }

        Add(root, "p");
        var empty = Add(root, "div", "e");
        // :empty with a comment and an empty text node in it: neither counts as content.
        empty.AppendChild(document.CreateComment("placeholder"));
        empty.AppendChild(document.CreateTextNode(string.Empty));
        Add(root, "p");
        var mid = Add(root, "div");
        Add(mid, "span");
        Add(root, "p");
        return (empty, mid);
    }

    // The three insertions of the test: 1 a style element before the mid div, 2 into #e, 3 at the end.
    private static void Insert(Document document, Node root, Element empty, Element mid, int step)
    {
        var style = document.CreateElement("style");
        switch (step)
        {
            case 1:
                root.InsertBefore(style, mid);
                break;
            case 2:
                empty.AppendChild(style);
                break;
            default:
                root.AppendChild(style);
                break;
        }
    }

    private static List<Element> ElementsBelow(Node root)
    {
        var result = new List<Element>();
        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                result.Add(element);
                result.AddRange(ElementsBelow(element));
            }
        }

        return result;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Style_elements_inserted_among_elements_keep_the_structural_rules_as_a_full_recomputation(bool inShadowRoot)
    {
        var sheet = Sheet(StructuralCss);
        (AngleSharpStyleEngine Engine, Document Document, Node Root, Element Empty, Element Mid) Open()
        {
            var styled = new StyledDocument();
            var engine = new AngleSharpStyleEngine(Parser);
            Node root = styled.Body;
            if (inShadowRoot)
            {
                var host = styled.Document.CreateElement("div");
                styled.Body.AppendChild(host);
                var shadow = host.AttachShadow(ShadowRootMode.Open);
                engine.SetShadowStyleSheets(shadow, [sheet]);
                root = shadow;
            }
            else
            {
                engine.SetStyleSheets(styled.Document, [sheet]);
            }

            var (empty, mid) = BuildStructure(styled.Document, root);
            return (engine, styled.Document, root, empty, mid);
        }

        var page = Open();
        page.Engine.UpdateStyles(page.Document, StyledDocument.Environment);
        for (var step = 1; step <= 3; step++)
        {
            Insert(page.Document, page.Root, page.Empty, page.Mid, step);
            page.Engine.UpdateStyles(page.Document, StyledDocument.Environment);

            // The same tree with the same insertions styled once, in a fresh engine.
            var fresh = Open();
            for (var done = 1; done <= step; done++)
            {
                Insert(fresh.Document, fresh.Root, fresh.Empty, fresh.Mid, done);
            }

            fresh.Engine.UpdateStyles(fresh.Document, StyledDocument.Environment);
            Assert.Equal(ElementsBelow(fresh.Root).Select(e => (e.LocalName, StyledDocument.Of(e).Color, StyledDocument.Of(e).BackgroundColor)),
                ElementsBelow(page.Root).Select(e => (e.LocalName, StyledDocument.Of(e).Color, StyledDocument.Of(e).BackgroundColor)));
        }
    }

    [Fact]
    public void A_changed_environment_still_restyles_all_with_the_appended_rules()
    {
        var page = new Page();
        var first = Sheet("div { color: red }");
        page.Set(first);
        var appended = Sheet("@media (max-width: 500px) { .x { color: green } }");
        page.Set(first, appended);
        Assert.Equal(0, page.Engine.RestyledElements);

        var narrow = StyledDocument.Environment with { ViewportCssPx = new Size(400, 600) };
        page.Engine.UpdateStyles(page.Document, narrow);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(page.Elements[3]).Color);
        Assert.True(page.Engine.RestyledElements >= page.Elements.Count);
        AssertSameAsFull(page, narrow, first, appended);
    }
}
