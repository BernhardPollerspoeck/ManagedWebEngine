using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css;

/// <summary>CSS text in, own stylesheet model out. Never throws; invalid declarations and rules are dropped.</summary>
public interface ICssParser
{
    StyleSheet ParseStyleSheet(string text, in CssParseOptions options);

    /// <summary>The style="" attribute.</summary>
    DeclarationBlock ParseDeclarations(string text, in CssParseOptions options);

    /// <summary>Null if invalid (querySelector later).</summary>
    SelectorList? ParseSelector(string text);
}

public readonly record struct CssParseOptions(Url BaseUrl, CssOrigin Origin)
{
    /// <summary>Quirks: unitless lengths, case-insensitive class/id.</summary>
    public DocumentMode Mode { get; init; }

    /// <summary>
    /// The line of the source the text starts at (a style element's line in its document), so <see cref="StyleRule.Line"/>
    /// counts in that source; 1 (or 0, the default) for a sheet of its own.
    /// </summary>
    public int FirstLine { get; init; }
}

public enum CssOrigin : byte { UserAgent, User, Author }

public sealed record StyleSheet(IReadOnlyList<CssRule> Rules, Url BaseUrl, CssOrigin Origin);

public abstract record CssRule;

public sealed record StyleRule(SelectorList Selectors, DeclarationBlock Declarations) : CssRule
{
    /// <summary>The selector list as text (for the inspector); empty if the parser does not keep it.</summary>
    public string SelectorText { get; init; } = string.Empty;

    /// <summary>The 1-based line of the rule's selector in the sheet's text (for the inspector); 0 if unknown.</summary>
    public int Line { get; init; }
}

public sealed record MediaRule(MediaQueryList Media, IReadOnlyList<CssRule> Rules) : CssRule;

/// <summary>Core fetches and parses the target.</summary>
public sealed record ImportRule(Url Url, MediaQueryList Media) : CssRule
{
    /// <summary><c>@import ... layer</c> or <c>layer(name)</c>: the target's rules go into a cascade layer.</summary>
    public bool Layered { get; init; }

    /// <summary>The layer of <c>layer(name)</c> as written (dotted for nested layers); null for the anonymous <c>layer</c>.</summary>
    public string? LayerName { get; init; }
}

/// <summary>
/// An @font-face rule (CSS Fonts 4, section 4). Weight and stretch are ranges (a single value has Min == Max); the URLs
/// of the sources are resolved against the sheet's URL. An empty <see cref="UnicodeRanges"/> covers every code point.
/// </summary>
public sealed record FontFaceRule(string Family, IReadOnlyList<FontFaceSource> Sources) : CssRule
{
    public int MinWeight { get; init; } = 400;

    public int MaxWeight { get; init; } = 400;

    public FontStyle Style { get; init; }

    /// <summary>Percent of the normal width.</summary>
    public int MinStretch { get; init; } = 100;

    public int MaxStretch { get; init; } = 100;

    public IReadOnlyList<UnicodeRange> UnicodeRanges { get; init; } = [];

    public FontDisplay Display { get; init; }
}

/// <summary>One entry of src: a url() with its optional format() hint (lower case), or a local() font name.</summary>
public sealed record FontFaceSource(Url? Url, string? LocalName, string? Format);

/// <summary>A range of code points, both ends included.</summary>
public readonly record struct UnicodeRange(int First, int Last);

public enum FontDisplay : byte { Auto, Block, Swap, Fallback, Optional }

/// <summary>
/// <c>@supports</c>: the condition is evaluated by the parser, because only the parser knows which properties and values
/// it maps ("supported" means the parser turns the declaration into at least one <see cref="Declaration"/>).
/// </summary>
public sealed record SupportsRule(string ConditionText, bool Supported, IReadOnlyList<CssRule> Rules) : CssRule;

/// <summary><c>@layer name { ... }</c>; Name null for an anonymous layer. A dotted name (a.b) names a nested layer.</summary>
public sealed record LayerBlockRule(string? Name, IReadOnlyList<CssRule> Rules) : CssRule;

/// <summary>
/// <c>@container name (condition) { ... }</c> (CSS Conditional 5, container queries): the rules apply to an element when its
/// nearest ancestor query container that has the name (any container if Name is null) and a container-type that supports
/// the queried features fulfils the condition. Condition null: the condition could not be read, so the rules never apply.
/// </summary>
public sealed record ContainerRule(string? Name, ContainerCondition? Condition, IReadOnlyList<CssRule> Rules) : CssRule
{
    /// <summary>The condition as written, for the inspector.</summary>
    public string ConditionText { get; init; } = string.Empty;
}

/// <summary>A container query condition: a size feature, not, and, or.</summary>
public abstract record ContainerCondition;

/// <summary>
/// One size feature: width, height, inline-size, block-size, aspect-ratio or orientation, with min-/max- and ranges as in
/// <see cref="MediaFeature"/> (a range with two comparisons is two features joined by <see cref="ContainerAnd"/>).
/// </summary>
public sealed record ContainerFeature(MediaFeature Feature) : ContainerCondition;

public sealed record ContainerNot(ContainerCondition Condition) : ContainerCondition;

public sealed record ContainerAnd(IReadOnlyList<ContainerCondition> Conditions) : ContainerCondition;

public sealed record ContainerOr(IReadOnlyList<ContainerCondition> Conditions) : ContainerCondition;

/// <summary><c>@layer a, b.c;</c>: declares the order of the layers without rules.</summary>
public sealed record LayerStatementRule(IReadOnlyList<string> Names) : CssRule;

/// <summary>
/// <c>@keyframes name { ... }</c> (CSS Animations 1, §3): the name as written (case-sensitive), the keyframe blocks in
/// source order. Which rule of a name wins (the last one, also across sheets) is the style engine's.
/// </summary>
/// <summary>
/// An @page rule (CSS Paged Media 3, #1301): its page selector (none, :first, :left, :right), its size (null: auto) and its
/// declarations (the margins).
/// </summary>
public sealed record PageRule(PageSelector Selector, PageSize? Size, DeclarationBlock Declarations) : CssRule
{
    /// <summary>The margin box rules in the @page block (@top-left { ... }, #1455), in source order.</summary>
    public IReadOnlyList<PageMarginRule> MarginBoxes { get; init; } = [];
}

/// <summary>A margin box rule of an @page rule (CSS Paged Media 3, §4.2, #1455): which of the 16 boxes, and its declarations.</summary>
public sealed record PageMarginRule(PageMarginBoxName Name, DeclarationBlock Declarations);

/// <summary>The 16 page-margin boxes of CSS Paged Media 3, §4.2.</summary>
public enum PageMarginBoxName : byte
{
    TopLeftCorner, TopLeft, TopCenter, TopRight, TopRightCorner,
    RightTop, RightMiddle, RightBottom,
    BottomRightCorner, BottomRight, BottomCenter, BottomLeft, BottomLeftCorner,
    LeftBottom, LeftMiddle, LeftTop,
}

public enum PageSelector : byte { None, First, Left, Right }

/// <summary>
/// The size descriptor of @page: Width and Height for a length or a paper name (null with only an orientation), the
/// orientation keyword (null without one).
/// </summary>
public sealed record PageSize(CssLength? Width, CssLength? Height, PageOrientation? Orientation);

public enum PageOrientation : byte { Portrait, Landscape }

public sealed record KeyframesRule(string Name, IReadOnlyList<Keyframe> Keyframes) : CssRule;

/// <summary>
/// One keyframe block: its selectors as offsets from 0 to 1 (from = 0, to = 1, 50% = 0.5) and its declarations.
/// !important declarations and the animation and transition longhands are dropped (§3), except animation-timing-function:
/// it is the easing from this keyframe to the next.
/// </summary>
public sealed record Keyframe(IReadOnlyList<float> Offsets, DeclarationBlock Declarations);

public sealed record DeclarationBlock(IReadOnlyList<Declaration> Declarations)
{
    /// <summary>The custom properties (<c>--*</c>) of the block in source order; they cascade by name, apart from the longhands.</summary>
    public IReadOnlyList<CustomPropertyDeclaration> CustomProperties { get; init; } = [];
}

public readonly record struct Declaration(PropertyId Property, CssValue Value, bool Important);

/// <summary>
/// A custom property (<c>--brand: #0a66c2</c>): the name as written (case-sensitive, with the two dashes) and the value as
/// token text, trimmed; var() inside it is substituted by the style engine at computed-value time. The CSS-wide keywords stay text.
/// </summary>
public readonly record struct CustomPropertyDeclaration(string Name, string Value, bool Important);

/// <summary>Every longhand of the computed style (design 4.3.3); shorthands are expanded by the parser.</summary>
public enum PropertyId : ushort
{
    // Box generation and positioning
    Display, Position, Float, Clear, Top, Right, Bottom, Left, ZIndex, Visibility, Opacity, OverflowX, OverflowY,

    // Box model
    BoxSizing, Width, Height, MinWidth, MinHeight, MaxWidth, MaxHeight,
    MarginTop, MarginRight, MarginBottom, MarginLeft,
    PaddingTop, PaddingRight, PaddingBottom, PaddingLeft,
    BorderTopWidth, BorderRightWidth, BorderBottomWidth, BorderLeftWidth,
    BorderTopStyle, BorderRightStyle, BorderBottomStyle, BorderLeftStyle,
    BorderTopColor, BorderRightColor, BorderBottomColor, BorderLeftColor,
    BorderTopLeftRadius, BorderTopRightRadius, BorderBottomRightRadius, BorderBottomLeftRadius,

    // Fonts and text
    FontFamily, FontSize, FontWeight, FontStyle, LineHeight, Color, TextAlign,
    TextDecorationLine, TextDecorationColor, TextDecorationStyle, TextTransform, TextIndent,
    WhiteSpaceCollapse, TextWrapMode, WordBreak, OverflowWrap, LetterSpacing, WordSpacing, VerticalAlign, Direction,
    UnicodeBidi,

    // Backgrounds
    BackgroundColor, BackgroundImage, BackgroundRepeat, BackgroundPositionX, BackgroundPositionY, BackgroundSize,
    BackgroundClip, BackgroundOrigin, BackgroundAttachment,

    // Lists
    ListStyleType, ListStylePosition,

    // Flexbox
    FlexDirection, FlexWrap, JustifyContent, AlignItems, AlignSelf, AlignContent, FlexGrow, FlexShrink, FlexBasis, Order,
    RowGap, ColumnGap,

    // Grid
    GridTemplateColumns, GridTemplateRows, GridTemplateAreas, GridAutoColumns, GridAutoRows, GridAutoFlow,
    GridRowStart, GridRowEnd, GridColumnStart, GridColumnEnd, JustifyItems, JustifySelf,

    // Tables
    BorderCollapse, BorderSpacing, TableLayout, CaptionSide, EmptyCells,

    // Generated content
    Content,

    // Replaced elements
    ObjectFit,

    // Shadows
    BoxShadow, TextShadow,

    // Sizing, replaced elements and text overflow (ticket #1143)
    AspectRatio, ObjectPosition, TextOverflow,

    // Line clamping (ticket #1291)
    LineClamp, WebkitLineClamp, WebkitBoxOrient,

    // Transforms
    Transform, TransformOrigin, Translate, Rotate, Scale,

    // 3D transforms (#1240)
    Perspective, PerspectiveOrigin, TransformStyle, BackfaceVisibility,

    // Outline
    OutlineWidth, OutlineStyle, OutlineColor, OutlineOffset,

    // User interface
    Cursor,

    // Font variants and features (ticket #1154)
    FontStretch, FontVariantCaps, FontVariantNumeric, FontVariantLigatures, FontFeatureSettings, FontKerning,

    // Form controls
    Appearance,

    // User interface
    UserSelect,

    // User interface (ticket #1235)
    PointerEvents,

    // Container queries (ticket #1242): container-type is a CssCustomIdent (normal, size, inline-size), container-name a
    // CssList of CssCustomIdent or the keyword none.
    ContainerType, ContainerName,

    // Clipping and masking (ticket #1239)
    ClipPath, MaskImage, MaskPositionX, MaskPositionY, MaskSize, MaskRepeat, MaskMode, MaskComposite, MaskClip, MaskOrigin,

    // Transitions and animations (ticket #1184); every value is a comma-separated CssList, also with one item.
    TransitionProperty, TransitionDuration, TransitionTimingFunction, TransitionDelay,
    AnimationName, AnimationDuration, AnimationTimingFunction, AnimationIterationCount, AnimationDirection,
    AnimationFillMode, AnimationPlayState, AnimationDelay,

    // Filter effects and compositing (ticket #1238)
    Filter, BackdropFilter, MixBlendMode, Isolation,

    // Smooth scrolling and scroll snap (ticket #1292): scroll-behavior, scroll-snap-type and scroll-snap-align are custom
    // idents of their normalised keywords ("x mandatory", "start center"); scroll-padding and scroll-margin by side.
    ScrollBehavior, ScrollSnapType, ScrollSnapAlign, ScrollSnapStop,
    ScrollPaddingTop, ScrollPaddingRight, ScrollPaddingBottom, ScrollPaddingLeft,
    ScrollMarginTop, ScrollMarginRight, ScrollMarginBottom, ScrollMarginLeft,

    // Counters, list-style-image and quotes (ticket #1237)
    CounterReset, CounterIncrement, CounterSet, ListStyleImage, Quotes,

    // SVG presentation properties of inline SVG (ticket #1267); opacity, display, visibility and color are above.
    Fill, Stroke, StrokeWidth, StrokeLinecap, StrokeLinejoin, StrokeDasharray, FillOpacity, StrokeOpacity, FillRule,
    // Multi-column layout (ticket #1241); AngleSharp expands columns and column-rule into these.
    ColumnCount, ColumnWidth, ColumnFill, ColumnSpan, ColumnRuleWidth, ColumnRuleStyle, ColumnRuleColor,
    BreakBefore, BreakAfter, BreakInside,

    // Writing modes (ticket #1294): writing-mode and text-orientation are inherited keywords. The flow-relative longhands
    // keep their own ids through the cascade; the style computer maps each onto its physical property by the element's
    // writing-mode and direction (CSS Logical Properties 1, §4), and of the two the later in cascade order wins.
    WritingMode, TextOrientation,
    MarginBlockStart, MarginBlockEnd, MarginInlineStart, MarginInlineEnd,
    PaddingBlockStart, PaddingBlockEnd, PaddingInlineStart, PaddingInlineEnd,
    InsetBlockStart, InsetBlockEnd, InsetInlineStart, InsetInlineEnd,
    InlineSize, BlockSize, MinInlineSize, MinBlockSize, MaxInlineSize, MaxBlockSize,
    BorderBlockStartWidth, BorderBlockEndWidth, BorderInlineStartWidth, BorderInlineEndWidth,
    BorderBlockStartStyle, BorderBlockEndStyle, BorderInlineStartStyle, BorderInlineEndStyle,
    BorderBlockStartColor, BorderBlockEndColor, BorderInlineStartColor, BorderInlineEndColor,
}
