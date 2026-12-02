using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css;

/// <summary>The cascade: stylesheet model plus DOM in, computed styles on the elements out. Synchronous, engine thread.</summary>
public interface IStyleEngine
{
    /// <summary>
    /// Replaces the page's style sheets that apply to the document: user, then author sheets in document order (with the
    /// fetched targets of @import before the sheet that imports them). The style engine brings and applies its own
    /// user-agent style sheet first (#1125, design 9.3); a sheet passed with origin UserAgent still cascades as UA.
    /// </summary>
    void SetStyleSheets(Document document, IReadOnlyList<StyleSheet> sheets);

    /// <summary>
    /// Recomputes the styles of all elements with style dirty flags (all elements on first call),
    /// writes them to <see cref="Element.StyleData"/> and clears the flags.
    /// </summary>
    void UpdateStyles(Document document, in StyleEnvironment environment);

    /// <summary>
    /// The rules that match the element (not its pseudo-elements) in the environment of the last <see cref="UpdateStyles"/>,
    /// for the inspector: highest precedence first, as the cascade orders them, the style attribute as a rule without
    /// selector first of all. Each declaration says whether a declaration of higher precedence (including the presentational
    /// hints) sets the same property. Empty before the first <see cref="UpdateStyles"/> of the element's document.
    /// </summary>
    IReadOnlyList<MatchedStyleRule> GetMatchedRules(Element element);
}

/// <summary>
/// A rule that matches an element. Rule is null for the style attribute; Sheet is the style sheet the rule came from (null for
/// the style attribute); Origin is the sheet's origin.
/// </summary>
public sealed record MatchedStyleRule(StyleRule? Rule, StyleSheet? Sheet, CssOrigin Origin, IReadOnlyList<MatchedDeclaration> Declarations);

/// <summary>A declaration of a matched rule; Overridden if a declaration of higher precedence sets the same property.</summary>
public readonly record struct MatchedDeclaration(Declaration Declaration, bool Overridden);

public readonly record struct StyleEnvironment(Size ViewportCssPx, float DevicePixelRatio)
{
    public float DefaultFontSizePx { get; init; } = 16;

    /// <summary>For prefers-color-scheme media queries.</summary>
    public ColorScheme PreferredColorScheme { get; init; }
}

public enum ColorScheme : byte { Light, Dark }

/// <summary>The content of <see cref="Element.StyleData"/>.</summary>
public sealed class ElementStyle
{
    public ElementStyle(ComputedStyle style, ComputedStyle? before = null, ComputedStyle? after = null)
    {
        ArgumentNullException.ThrowIfNull(style);
        Style = style;
        Before = before;
        After = after;
    }

    public ComputedStyle Style { get; }

    /// <summary>::before, null if content is none (design Q7).</summary>
    public ComputedStyle? Before { get; }

    /// <summary>::after, null if content is none.</summary>
    public ComputedStyle? After { get; }

    /// <summary>Typed read of the slot, no interface call.</summary>
    public static ElementStyle? Of(Element element) => element.StyleData as ElementStyle;
}
