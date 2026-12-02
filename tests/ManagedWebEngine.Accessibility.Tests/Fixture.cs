using System.Text;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Accessibility.Tests;

/// <summary>HTML fixtures parsed into the own DOM (no style, no layout).</summary>
internal static class Fixture
{
    public static Document Parse(string html)
    {
        Url.TryParse("https://a11y.test/", null, out var url);
        return new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes("<!doctype html>" + html), new HtmlParseOptions(url!))
            .Document;
    }

    /// <summary>The element with id "t".</summary>
    public static Element Target(string html) => Parse(html).GetElementById("t") ?? throw new InvalidOperationException("no #t");

    /// <summary>Focusable as Core decides it, in short: links, enabled form controls and elements with tabindex.</summary>
    public static bool IsFocusable(Element element) =>
        element.HasAttribute("tabindex")
        || (element.LocalName is "a" && element.HasAttribute("href"))
        || (element.LocalName is "button" or "input" or "select" or "textarea" && !element.HasAttribute("disabled"));

    public static AccessibilityTreeBuilder Builder() => new(IsFocusable);
}
