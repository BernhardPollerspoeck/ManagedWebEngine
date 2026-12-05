using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Smooth scrolling and scroll snap (#1292): scroll-behavior (CSSOM View 1, §12.1) and the properties of CSS Scroll Snap 1
/// (scroll-snap-type, scroll-snap-align, scroll-snap-stop, scroll-padding and scroll-margin with their longhands). The
/// logical longhands map to the physical ones of horizontal-tb, left-to-right writing. Keywords arrive as custom idents.
/// </summary>
internal static partial class DeclarationMapper
{
    // The physical sides of the shorthands' one to four values (top, right, bottom, left) and of the logical longhands.
    private static readonly Dictionary<string, PropertyId[]> ScrollBoxProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        ["scroll-padding"] = [PropertyId.ScrollPaddingTop, PropertyId.ScrollPaddingRight, PropertyId.ScrollPaddingBottom, PropertyId.ScrollPaddingLeft],
        ["scroll-padding-block"] = [PropertyId.ScrollPaddingTop, PropertyId.ScrollPaddingBottom],
        ["scroll-padding-inline"] = [PropertyId.ScrollPaddingLeft, PropertyId.ScrollPaddingRight],
        ["scroll-padding-top"] = [PropertyId.ScrollPaddingTop],
        ["scroll-padding-right"] = [PropertyId.ScrollPaddingRight],
        ["scroll-padding-bottom"] = [PropertyId.ScrollPaddingBottom],
        ["scroll-padding-left"] = [PropertyId.ScrollPaddingLeft],
        ["scroll-padding-block-start"] = [PropertyId.ScrollPaddingTop],
        ["scroll-padding-block-end"] = [PropertyId.ScrollPaddingBottom],
        ["scroll-padding-inline-start"] = [PropertyId.ScrollPaddingLeft],
        ["scroll-padding-inline-end"] = [PropertyId.ScrollPaddingRight],
        ["scroll-margin"] = [PropertyId.ScrollMarginTop, PropertyId.ScrollMarginRight, PropertyId.ScrollMarginBottom, PropertyId.ScrollMarginLeft],
        ["scroll-margin-block"] = [PropertyId.ScrollMarginTop, PropertyId.ScrollMarginBottom],
        ["scroll-margin-inline"] = [PropertyId.ScrollMarginLeft, PropertyId.ScrollMarginRight],
        ["scroll-margin-top"] = [PropertyId.ScrollMarginTop],
        ["scroll-margin-right"] = [PropertyId.ScrollMarginRight],
        ["scroll-margin-bottom"] = [PropertyId.ScrollMarginBottom],
        ["scroll-margin-left"] = [PropertyId.ScrollMarginLeft],
        ["scroll-margin-block-start"] = [PropertyId.ScrollMarginTop],
        ["scroll-margin-block-end"] = [PropertyId.ScrollMarginBottom],
        ["scroll-margin-inline-start"] = [PropertyId.ScrollMarginLeft],
        ["scroll-margin-inline-end"] = [PropertyId.ScrollMarginRight],
    };

    /// <summary>Adds a scroll-behavior or scroll snap declaration; false if <paramref name="name"/> is none of them.</summary>
    private static bool AddScroll(List<Declaration> result, string name, string text, bool important, Url baseUrl)
    {
        if (ScrollBoxProperties.TryGetValue(name, out var sides))
        {
            AddScrollBox(result, sides, text, important, baseUrl);
            return true;
        }

        var id = name switch
        {
            "scroll-behavior" => PropertyId.ScrollBehavior,
            "scroll-snap-type" => PropertyId.ScrollSnapType,
            "scroll-snap-align" => PropertyId.ScrollSnapAlign,
            "scroll-snap-stop" => PropertyId.ScrollSnapStop,
            _ => (PropertyId?)null,
        };
        if (id is not { } property)
        {
            return false;
        }

        if ((WideKeyword(text) ?? ScrollKeywords(property, text)) is { } value)
        {
            result.Add(new Declaration(property, value, important));
        }

        return true;
    }

    // scroll-behavior: auto | smooth; scroll-snap-type: none | [x | y | block | inline | both] [mandatory | proximity]?;
    // scroll-snap-align: [none | start | end | center]{1,2} (block, then inline); scroll-snap-stop: normal | always. The
    // value is the normalised keyword text (scroll-snap-type with its strictness, proximity when left out).
    private static CssValue? ScrollKeywords(PropertyId property, string text)
    {
        var words = text.ToLowerInvariant().Split((char[])[' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries);
        return property switch
        {
            PropertyId.ScrollBehavior when words is [var behavior and ("auto" or "smooth")] => new CssCustomIdent(behavior),
            PropertyId.ScrollSnapStop when words is [var stop and ("normal" or "always")] => new CssCustomIdent(stop),
            PropertyId.ScrollSnapType when words is ["none"] => new CssCustomIdent("none"),
            PropertyId.ScrollSnapType when words is [var axis and ("x" or "y" or "block" or "inline" or "both")] =>
                new CssCustomIdent(axis + " proximity"),
            PropertyId.ScrollSnapType when words is [var axis and ("x" or "y" or "block" or "inline" or "both"),
                var strictness and ("mandatory" or "proximity")] => new CssCustomIdent(axis + " " + strictness),
            PropertyId.ScrollSnapAlign when words is [var both] && IsSnapAlign(both) => new CssCustomIdent(both + " " + both),
            PropertyId.ScrollSnapAlign when words is [var block, var inline] && IsSnapAlign(block) && IsSnapAlign(inline) =>
                new CssCustomIdent(block + " " + inline),
            _ => null,
        };

        static bool IsSnapAlign(string word) => word is "none" or "start" or "end" or "center";
    }

    // One to four values over the sides as the box shorthands do (top, right = top, bottom = top, left = right), two for
    // the -block and -inline shorthands (start, end = start), one for a longhand.
    private static void AddScrollBox(List<Declaration> result, PropertyId[] sides, string text, bool important, Url baseUrl)
    {
        if (WideKeyword(text) is { } wide)
        {
            result.AddRange(sides.Select(side => new Declaration(side, wide, important)));
            return;
        }

        var parts = TopLevelParts(text);
        if (parts.Count == 0 || parts.Count > sides.Length)
        {
            return;
        }

        var values = new CssValue[parts.Count];
        for (var i = 0; i < parts.Count; i++)
        {
            if (MapValue(sides[0], parts[i], null, baseUrl) is not { } value)
            {
                return;
            }

            values[i] = value;
        }

        int[] pick = (sides.Length, values.Length) switch
        {
            (4, 1) => [0, 0, 0, 0],
            (4, 2) => [0, 1, 0, 1],
            (4, 3) => [0, 1, 2, 1],
            (2, 1) => [0, 0],
            _ => Enumerable.Range(0, sides.Length).ToArray(),
        };
        for (var i = 0; i < sides.Length; i++)
        {
            result.Add(new Declaration(sides[i], values[pick[i]], important));
        }
    }

    // The space-separated parts of a value, not split inside parentheses, so calc(4rem + 10px) stays one part.
    private static List<string> TopLevelParts(string text)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ' ';
            depth += c == '(' ? 1 : c == ')' && depth > 0 ? -1 : 0;
            if (depth == 0 && char.IsWhiteSpace(c))
            {
                if (i > start)
                {
                    parts.Add(text[start..i]);
                }

                start = i + 1;
            }
        }

        return parts;
    }
}
