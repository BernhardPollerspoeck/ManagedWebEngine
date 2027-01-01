using System.Text;
using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The full cascade of a page with design tokens (#1617), as GitHub and Wikipedia have them: 600 custom properties on
/// :root (300 colours, 300 spaces), a dark theme that redeclares them on a subtree, components whose rules use var() for nearly every property,
/// repeated style attributes with a custom property, and table cells and list items with presentational hints.
/// </summary>
[MemoryDiagnoser]
public class StyleCacheBenchmarks
{
    private readonly AngleSharpCssParser _css = new();
    private Document _document = null!;
    private StyleSheet _sheet = null!;
    private AngleSharpStyleEngine _styleEngine = null!;

    [GlobalSetup]
    public void Setup()
    {
        Url.TryParse("https://tokens.test/", null, out var url);
        var (html, css) = DesignTokenPage();
        _document = new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes(html), new HtmlParseOptions(url!)).Document;
        _sheet = _css.ParseStyleSheet(css, new CssParseOptions(url!, CssOrigin.Author));
        _styleEngine = new AngleSharpStyleEngine(_css);
        Style();
    }

    /// <summary>Setting the sheets drops the rule set and marks the whole document dirty, so this is a full cascade.</summary>
    [Benchmark]
    public void Style()
    {
        _styleEngine.SetStyleSheets(_document, [_sheet]);
        _styleEngine.UpdateStyles(_document, new StyleEnvironment(new Size(1024, 768), 1));
    }

    internal static (string Html, string Css) DesignTokenPage()
    {
        var css = new StringBuilder(":root {");
        for (var i = 0; i < 300; i++)
        {
            css.Append(" --color-").Append(i).Append(": rgb(").Append(i % 256).Append(", 40, 80);")
                .Append(" --space-").Append(i).Append(": ").Append(i % 24).Append("px;");
        }

        css.Append(" --fg: var(--color-1); --bg: var(--color-2); --border: 1px solid var(--color-3); }\n");
        css.Append(".theme-dark { --fg: var(--color-200); --bg: var(--color-201); --color-3: #222; --color-4: #333; }\n");
        for (var i = 0; i < 60; i++)
        {
            css.Append(".c").Append(i).Append(" { color: var(--fg); background-color: var(--color-").Append(i)
                .Append("); padding: var(--space-").Append(i % 8).Append(") var(--space-").Append(i % 5)
                .Append("); border: var(--border); margin-top: var(--space-").Append(i % 3).Append(", 4px); }\n");
            css.Append(".c").Append(i).Append(" > span { --local: var(--color-").Append(i).Append("); color: var(--local); }\n");
        }

        css.Append("td { color: var(--fg); padding: var(--space-2) var(--space-4); } li { margin-left: var(--space-6); }\n");

        var html = new StringBuilder("<!DOCTYPE html><html><head><title>Design tokens</title></head><body>");
        for (var section = 0; section < 20; section++)
        {
            html.Append(section % 2 == 0 ? "<div class=\"theme-dark\">" : "<div>");
            for (var i = 0; i < 60; i++)
            {
                html.Append("<div class=\"c").Append(i).Append("\" style=\"--gap: 8px; margin-bottom: var(--gap)\"><span>Item ")
                    .Append(i).Append("</span> <a href=\"#\">link</a></div>");
            }

            html.Append("<table><tr><td align=\"center\">a</td><td valign=\"top\">b</td><td align=\"center\">c</td></tr></table>");
            html.Append("<ol><li type=\"a\">one</li><li type=\"a\">two</li><li type=\"i\">three</li></ol></div>");
        }

        return (html.Append("</body></html>").ToString(), css.ToString());
    }
}
