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
    /// The keyframes of the @keyframes rule <paramref name="name"/> for an element, computed against its current style
    /// (#1184): one entry per distinct offset, in offset order, each the element's style with that keyframe's declarations on
    /// top (em, %, var() and currentcolor resolved as for the element). Empty if no such rule applies. Core's animation
    /// timeline calls it right after <see cref="UpdateStyles"/>, while the element's style is still its own.
    /// </summary>
    IReadOnlyList<ComputedKeyframe> ResolveKeyframes(Element element, string name) => [];
}

/// <summary>
/// One computed keyframe: its offset from 0 to 1, the element's style with the keyframe applied, the longhands the keyframe
/// sets (only these are animated by it) and its animation-timing-function (null: the animation's own).
/// </summary>
public sealed record ComputedKeyframe(float Offset, ComputedStyle Style, IReadOnlySet<PropertyId> Properties, EasingFunction? Easing);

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
