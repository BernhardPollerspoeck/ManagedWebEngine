using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css;

/// <summary>
/// What one style update did (#1613): the elements computed again, and the causes of a full recalculation (the whole document,
/// or the subtree of its root element or body, styled again); <see cref="FullStyleCause.None"/> for an incremental one.
/// </summary>
public readonly record struct StyleUpdateStats(int RestyledElements, FullStyleCause FullRecalc);

/// <summary>The cascade: stylesheet model plus DOM in, computed styles on the elements out. Synchronous, engine thread.</summary>
public interface IStyleEngine
{
    /// <summary>
    /// Replaces the page's style sheets that apply to the document: user, then author sheets in document order (with the
    /// fetched targets of @import before the sheet that imports them). The style engine brings and applies its own
    /// user-agent style sheet first (#1125, design 9.3); a sheet passed with origin UserAgent still cascades as UA.
    /// An engine may compare the sheets with those of the last call by reference (#1616): pass an unchanged sheet, and the
    /// unchanged rules of a changed one, as the same instances, so it restyles only what the changed rules can match; new
    /// instances of the same content restyle the whole document.
    /// </summary>
    void SetStyleSheets(Document document, IReadOnlyList<StyleSheet> sheets);

    /// <summary>
    /// Recomputes the styles of all elements with style dirty flags (all elements on first call),
    /// writes them to <see cref="Element.StyleData"/> and clears the flags.
    /// </summary>
    void UpdateStyles(Document document, in StyleEnvironment environment);

    /// <summary>
    /// What the last <see cref="UpdateStyles"/> (of any document) did (#1613): how many elements it computed again, and why it
    /// styled the whole document again (<see cref="FullStyleCause.None"/> if it did not). Default: nothing known.
    /// </summary>
    StyleUpdateStats LastUpdate => default;

    /// <summary>
    /// Sets the author style sheets of a shadow tree (CSS Scoping 3): its <c>&lt;style&gt;</c> and
    /// <c>&lt;link rel=stylesheet&gt;</c> sheets in tree order, then its adopted sheets. They style the shadow tree, its host
    /// (<c>:host</c>) and the elements slotted into its slots (<c>::slotted()</c>); the document's sheets do not reach into it.
    /// Marks dirty what the changed sheets restyle: the host's subtree, or (#1616) only the elements the new or removed rules
    /// can match; the sheets are compared with the last call's by reference as in <see cref="SetStyleSheets"/>. No default
    /// implementation: an engine without it would leave every shadow tree unstyled.
    /// </summary>
    void SetShadowStyleSheets(ShadowRoot root, IReadOnlyList<StyleSheet> sheets);

    /// <summary>
    /// Sets the filter of the document's style attributes (the document's Content Security Policy, style-src-attr): the
    /// cascade applies an element's <c>style</c> attribute only while <paramref name="allow"/> returns true for the element and
    /// the attribute's text. Null (the default) applies every style attribute. Marks the document's styles dirty.
    /// </summary>
    void SetStyleAttributeFilter(Document document, Func<Element, string, bool>? allow)
    {
    }

    /// <summary>
    /// True if <paramref name="element"/> matches any selector of <paramref name="selectors"/>, with the same matcher the
    /// cascade uses (for <c>matches</c>, <c>closest</c> and <c>querySelector</c>). Needs no style sheets or computed styles.
    /// </summary>
    bool Matches(SelectorList selectors, Element element);

    /// <summary>
    /// The keyframes of the @keyframes rule <paramref name="name"/> for an element, computed against its current style
    /// (#1184): one entry per distinct offset, in offset order, each the element's style with that keyframe's declarations on
    /// top (em, %, var() and currentcolor resolved as for the element). Empty if no such rule applies. Core's animation
    /// timeline calls it right after <see cref="UpdateStyles"/>, while the element's style is still its own.
    /// </summary>
    IReadOnlyList<ComputedKeyframe> ResolveKeyframes(Element element, string name) => [];

    /// <summary>
    /// The keyframes of a script animation (Web Animations, #1429) for an element, computed as <see cref="ResolveKeyframes"/>
    /// computes a rule's: each entry's declarations (CSS text; an <c>animation-timing-function</c> among them is the
    /// keyframe's easing) on top of the element's own style. One result per entry, in the given order, offsets kept; entries
    /// of the same offset are not merged. Empty if the element's document has no styles yet.
    /// </summary>
    IReadOnlyList<ComputedKeyframe> ComputeKeyframes(Element element, IReadOnlyList<(float Offset, string Declarations)> keyframes) => [];

    /// <summary>An easing function's CSS text (<c>ease-in</c>, <c>cubic-bezier(…)</c>, <c>steps(…)</c>) parsed; null if it does not parse.</summary>
    EasingFunction? ParseEasing(string text) => null;

    /// <summary>
    /// The query containers of the document (elements whose computed container-type is not normal) after the last
    /// <see cref="UpdateStyles"/> (#1242). Empty for a page without containers, so the pipeline pays nothing for it.
    /// </summary>
    IReadOnlyCollection<Element> GetQueryContainers(Document document) => [];

    /// <summary>
    /// Hands the content-box sizes (CSS px) of the query containers from the last layout to the cascade (#1242): @container
    /// rules and the container query units of a container's descendants are evaluated against them. Marks the subtrees of
    /// the containers whose size changed dirty and returns true if styles must be updated again (and then laid out again);
    /// false if nothing depends on the changed sizes.
    /// </summary>
    bool SetContainerSizes(Document document, IReadOnlyDictionary<Element, Size> sizes) => false;

    /// <summary>
    /// True if the media query list matches the environment, evaluated as the cascade evaluates <c>@media</c> (for
    /// <c>matchMedia</c>, #1173). An empty list matches.
    /// </summary>
    bool MatchesMedia(MediaQueryList media, in StyleEnvironment environment) => media.Queries.Count == 0;

    /// <summary>
    /// The page box of page <paramref name="pageIndex"/> (0 is the first page, a right page; odd indexes are left pages) from
    /// the document's @page rules that apply in the environment (#1301): <c>size</c> resolved against
    /// <paramref name="paper"/> (the host's paper, CSS px: an orientation keyword turns it), the margins in CSS px
    /// (percentages of the page's width or height). :first beats :left and :right, which beat a rule without selector; the
    /// later rule wins among equals. The default applies no @page rule.
    /// </summary>
    PageStyle GetPageStyle(Document document, in StyleEnvironment environment, int pageIndex, Size paper) => PageStyle.None;

    /// <summary>
    /// The rules that match the element (not its pseudo-elements) in the environment of the last <see cref="UpdateStyles"/>,
    /// for the inspector: highest precedence first, as the cascade orders them, the style attribute as a rule without
    /// selector first of all. Each declaration says whether a declaration of higher precedence (including the presentational
    /// hints) sets the same property. Empty before the first <see cref="UpdateStyles"/> of the element's document.
    /// </summary>
    IReadOnlyList<MatchedStyleRule> GetMatchedRules(Element element);
}

/// <summary>
/// One computed keyframe: its offset from 0 to 1, the element's style with the keyframe applied, the longhands the keyframe
/// sets (only these are animated by it) and its animation-timing-function (null: the animation's own).
/// </summary>
public sealed record ComputedKeyframe(float Offset, ComputedStyle Style, IReadOnlySet<PropertyId> Properties, EasingFunction? Easing);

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

    /// <summary>The media type of @media and matchMedia (#1301): screen, or print while the document is laid out for print.</summary>
    public CssMediaType MediaType { get; init; }
}

public enum ColorScheme : byte { Light, Dark }

/// <summary>The media types the engine renders for (#1301).</summary>
public enum CssMediaType : byte { Screen, Print }

/// <summary>
/// The page box of one printed page from the @page rules (CSS Paged Media 3, #1301), in CSS px. Size is null when no rule
/// names a size (the host's paper applies); a margin is null when no rule sets it (the host's margin applies).
/// </summary>
public sealed record PageStyle(Size? Size, float? MarginTop, float? MarginRight, float? MarginBottom, float? MarginLeft)
{
    public static PageStyle None { get; } = new(null, null, null, null, null);

    /// <summary>
    /// The margin boxes the page generates (#1455): those whose computed content is neither none nor normal, each with its
    /// computed style (inheriting from the root element; Content holds the strings and counter(page), counter(pages)).
    /// </summary>
    public IReadOnlyList<PageMarginBox> MarginBoxes { get; init; } = [];
}

/// <summary>One generated page-margin box (CSS Paged Media 3, §4.2, #1455): its name and computed style.</summary>
public sealed record PageMarginBox(PageMarginBoxName Name, ComputedStyle Style);

/// <summary>
/// The properties of ::selection that apply to selected text: the colour of the text and the background colour; null for
/// one a ::selection rule does not set (the paint phase then takes the one of the parent's ::selection, else its default).
/// </summary>
public readonly record struct SelectionStyle(Color? Color, Color? BackgroundColor);

/// <summary>The content of <see cref="Element.StyleData"/>.</summary>
public sealed class ElementStyle
{
    public ElementStyle(ComputedStyle style, ComputedStyle? before = null, ComputedStyle? after = null, SelectionStyle? selection = null, ComputedStyle? placeholder = null,
        ComputedStyle? backdrop = null, ComputedStyle? marker = null)
    {
        Marker = marker;
        ArgumentNullException.ThrowIfNull(style);
        Style = style;
        Before = before;
        After = after;
        Selection = selection;
        Placeholder = placeholder;
        Backdrop = backdrop;
    }

    public ComputedStyle Style { get; }

    /// <summary>::before, null if content is none (design Q7).</summary>
    public ComputedStyle? Before { get; }

    /// <summary>::after, null if content is none.</summary>
    public ComputedStyle? After { get; }

    /// <summary>::marker of a list item (#1237): only when a ::marker rule matches; its content may use counters.</summary>
    public ComputedStyle? Marker { get; }

    /// <summary>::selection of this element's text: only what a ::selection rule sets; null if no such rule matches (#1183).</summary>
    public SelectionStyle? Selection { get; }

    /// <summary>
    /// ::placeholder of a text control with a placeholder attribute (#1234): the style its placeholder text is drawn in
    /// (inherits from the control); null for other elements.
    /// </summary>
    public ComputedStyle? Placeholder { get; }
    /// <summary>::backdrop of an element in the document's top layer (#1236); null outside the top layer or with display none.</summary>
    public ComputedStyle? Backdrop { get; }

    /// <summary>Typed read of the slot, no interface call.</summary>
    public static ElementStyle? Of(Element element) => element.StyleData as ElementStyle;
}
