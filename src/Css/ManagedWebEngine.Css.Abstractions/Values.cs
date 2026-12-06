using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css;

/// <summary>A specified value.</summary>
public abstract record CssValue;

public sealed record CssKeyword(Keyword Value) : CssValue;

public sealed record CssWideKeyword(WideKeyword Value) : CssValue;

public sealed record CssLength(float Value, LengthUnit Unit) : CssValue;

public sealed record CssPercentage(float Value) : CssValue;

public sealed record CssNumber(float Value) : CssValue;

public sealed record CssInteger(int Value) : CssValue;

/// <summary>Named, hex, rgb(), hsl() resolved; currentcolor is a <see cref="CssKeyword"/>.</summary>
public sealed record CssColorValue(Color Value) : CssValue;

public sealed record CssString(string Value) : CssValue;

public sealed record CssUrl(Url Value) : CssValue;

/// <summary>A time of the transition and animation durations and delays, in milliseconds (s and ms resolved).</summary>
public sealed record CssTime(float Milliseconds) : CssValue;

/// <summary>An easing function of transition-timing-function and animation-timing-function; the keywords resolved.</summary>
public sealed record CssEasing(EasingFunction Value) : CssValue;

/// <summary>
/// A custom identifier as written: a keyframes name of animation-name (case-sensitive), or a property name of
/// transition-property (lower case).
/// </summary>
public sealed record CssIdent(string Value) : CssValue;

/// <summary>font-family, background layers, two-value properties.</summary>
public sealed record CssList(IReadOnlyList<CssValue> Items, ListSeparator Separator) : CssValue;

/// <summary>
/// calc() on lengths: the sum of its terms, at most one per unit (calc(1em + 2px - 0.5em) is 0.5em plus 2px).
/// Products and quotients with numbers are folded into the terms. With percentages or min(), max(), clamp() it is a <see cref="CssMath"/>.
/// </summary>
public sealed record CssCalc(IReadOnlyList<CssLength> Terms) : CssValue;

/// <summary>fit-content(&lt;length&gt;) of width, height and their min/max.</summary>
public sealed record CssFitContent(CssValue Limit) : CssValue;

/// <summary>calc(), min(), max() or clamp() with percentages or comparison functions: the expression tree, lengths in their units.</summary>
public sealed record CssMath(CalcNode Expression) : CssValue;

/// <summary>
/// A value with var() that the parser cannot map yet: the style engine substitutes the custom properties into
/// <paramref name="Text"/> at computed-value time and maps the result as the value of <paramref name="Property"/>.
/// Property is the CSS name the text was written for: the longhand itself, or the shorthand it came from (e.g. "margin"),
/// whose longhands each carry the same unresolved value. BaseUrl resolves url() in the result.
/// </summary>
public sealed record CssUnresolved(string Property, string Text, Url BaseUrl) : CssValue;

/// <summary>
/// A gradient as specified: linear-, radial-, conic-gradient() and their repeating forms. Lengths and percentages stay
/// specified values (<see cref="CssLength"/>, <see cref="CssPercentage"/>); angles are in degrees, conic stop angles
/// percentages of the full turn. Each kind reads only its own members, as in <see cref="Gradient"/>.
/// </summary>
public sealed record CssGradient(GradientKind Kind, bool Repeating, IReadOnlyList<CssGradientStop> Stops) : CssValue
{
    /// <summary>Linear: the direction (0 = to top, clockwise). Conic: the "from" angle.</summary>
    public float Angle { get; init; } = 180;

    /// <summary>Linear "to &lt;corner&gt;"; None uses <see cref="Angle"/>.</summary>
    public GradientCorner Corner { get; init; }
    public RadialShape Shape { get; init; }
    public RadialExtent Extent { get; init; }

    /// <summary>Radial with <see cref="RadialExtent.Explicit"/>: the radii; a circle has only SizeX.</summary>
    public CssValue? SizeX { get; init; }
    public CssValue? SizeY { get; init; }
    public CssValue CenterX { get; init; } = new CssPercentage(50);
    public CssValue CenterY { get; init; } = new CssPercentage(50);

    public bool Equals(CssGradient? other) =>
        other is not null && Kind == other.Kind && Repeating == other.Repeating && Angle.Equals(other.Angle) && Corner == other.Corner && Shape == other.Shape
        && Extent == other.Extent && Equals(SizeX, other.SizeX) && Equals(SizeY, other.SizeY) && CenterX == other.CenterX
        && CenterY == other.CenterY && Stops.SequenceEqual(other.Stops);

    public override int GetHashCode() => HashCode.Combine(Kind, Repeating, Angle, Shape, Extent, Stops.Count);
}

/// <summary>A colour stop (<see cref="CssColorValue"/> or currentcolor) with an optional position, or a hint (Color null).</summary>
public sealed record CssGradientStop(CssValue? Color, CssValue? Position);

/// <summary>An angle (rotate, skew).</summary>
public sealed record CssAngle(float Value, AngleUnit Unit) : CssValue;

/// <summary>Family names, grid line and area names.</summary>
public sealed record CssCustomIdent(string Value) : CssValue;

/// <summary>A flexible length in fr (grid track sizes).</summary>
public sealed record CssFlex(float Value) : CssValue;

/// <summary>
/// A function with its comma-separated arguments: minmax() and repeat() of grid track lists, the transform functions
/// (name in lower case, e.g. "translatex") and the filter functions (e.g. "drop-shadow").
/// </summary>
public sealed record CssFunction(string Name, IReadOnlyList<CssValue> Arguments) : CssValue;

/// <summary>Bracketed grid line names, [a b].</summary>
public sealed record CssLineNames(IReadOnlyList<string> Names) : CssValue;

public enum WideKeyword : byte { Initial, Inherit, Unset }

public enum ListSeparator : byte { Space, Comma, Slash }

/// <summary>The length units; Cqw to CqMax are the container query units (#1242), resolved by the style engine.</summary>
public enum LengthUnit : byte { Px, Em, Rem, Ex, Ch, Vw, Vh, VMin, VMax, Pt, Pc, Cm, Mm, In, Q, Cqw, Cqh, Cqi, Cqb, CqMin, CqMax }

public enum AngleUnit : byte { Deg, Rad, Grad, Turn }

/// <summary>Every keyword used by the supported properties (names as in CSS, hyphens removed).</summary>
public enum Keyword : ushort
{
    // General
    Auto, None, Normal, CurrentColor, Transparent,

    // display
    Block, Inline, InlineBlock, Flow, FlowRoot, Flex, InlineFlex, Table, InlineTable, TableRowGroup, TableHeaderGroup,
    TableFooterGroup, TableRow, TableCell, TableColumnGroup, TableColumn, TableCaption, ListItem, Contents,

    // position, float, clear
    Static, Relative, Absolute, Fixed, Sticky, Left, Right, Both, Top, Bottom, Center,

    // visibility, overflow
    Visible, Hidden, Collapse, Scroll, Clip,

    // box-sizing
    ContentBox, BorderBox,

    // border styles and widths
    Solid, Dashed, Dotted, Double, Groove, Ridge, Inset, Outset, Thin, Medium, Thick,

    // fonts
    Serif, SansSerif, Monospace, Cursive, Fantasy, SystemUi, Bold, Bolder, Lighter, Italic, Oblique,
    XxSmall, XSmall, Small, Large, XLarge, XxLarge, Smaller, Larger,
    UltraCondensed, ExtraCondensed, Condensed, SemiCondensed, SemiExpanded, Expanded, ExtraExpanded, UltraExpanded,
    SmallCaps, AllSmallCaps, PetiteCaps, AllPetiteCaps, Unicase, TitlingCaps,
    LiningNums, OldstyleNums, ProportionalNums, TabularNums, DiagonalFractions, StackedFractions, Ordinal, SlashedZero,
    CommonLigatures, NoCommonLigatures, DiscretionaryLigatures, NoDiscretionaryLigatures, HistoricalLigatures,
    NoHistoricalLigatures, Contextual, NoContextual,

    // text
    Start, End, Justify, Underline, Overline, LineThrough, Wavy, Uppercase, Lowercase, Capitalize, FullWidth,
    Preserve, PreserveBreaks, BreakSpaces, Wrap, Nowrap, BreakAll, KeepAll, BreakWord, Anywhere,
    Baseline, Sub, Super, TextTop, TextBottom, Middle, Ltr, Rtl,
    Embed, Isolate, BidiOverride, IsolateOverride, Plaintext,

    // backgrounds
    Repeat, RepeatX, RepeatY, NoRepeat, Space, Round, Cover, Contain, PaddingBox, Text, Local,

    // lists
    Disc, Circle, Square, Decimal, LowerAlpha, UpperAlpha, LowerLatin, UpperLatin, LowerRoman, UpperRoman, Inside, Outside,

    // flexbox
    Row, RowReverse, Column, ColumnReverse, WrapReverse, FlexStart, FlexEnd, SpaceBetween, SpaceAround, SpaceEvenly,
    Stretch, SelfStart, SelfEnd, Content,

    // tables
    Separate, Show, Hide,

    // object-fit
    Fill, ScaleDown,

    // cursor (auto, none, text and the others above are shared)
    Default, ContextMenu, Help, Pointer, Progress, Wait, Cell, Crosshair, VerticalText, Alias, Copy, Move, NoDrop, NotAllowed,
    Grab, Grabbing, AllScroll, ColResize, RowResize, NResize, EResize, SResize, WResize, NeResize, NwResize, SeResize, SwResize,
    EwResize, NsResize, NeswResize, NwseResize, ZoomIn, ZoomOut,

    // media queries
    Landscape, Portrait, Light, Dark,

    // grid
    Grid, InlineGrid, Dense, Span, MinContent, MaxContent, AutoFill, AutoFit,

    // sizing keywords (min-content and max-content above), text-overflow
    FitContent, Ellipsis,

    // user-select (text above)
    All,

    // animations (none, normal, both and all above)
    Infinite, Reverse, Alternate, AlternateReverse, Forwards, Backwards, Running, Paused,

    // list-style-type of the details element's summary (ticket #1235)
    DisclosureOpen, DisclosureClosed,

    // mix-blend-mode (normal above), isolation (auto and isolate above)
    Multiply, Screen, Overlay, Darken, Lighten, ColorDodge, ColorBurn, HardLight, SoftLight, Difference, Exclusion,
    Hue, Saturation, Color, Luminosity,

    // content quotes
    OpenQuote, CloseQuote, NoOpenQuote, NoCloseQuote,

    // clip-path and masks (border-box, padding-box and content-box above)
    MarginBox, FillBox, StrokeBox, ViewBox, NoClip, ClosestSide, FarthestSide, NonZero, EvenOdd, Alpha, Luminance, MatchSource,
    Add, Subtract, Intersect, Exclude,

    // 3D transforms: transform-style and the axes of rotate (visible and hidden of backface-visibility above)
    Flat, Preserve3D, X, Y, Z,

    // SVG stroke-linecap and stroke-linejoin (round, square and none above; fill-rule's nonzero and evenodd too)
    Butt, Miter, Bevel,
    // multi-column layout: column-fill, break-before, break-after, break-inside (ticket #1241; auto, all, column, left
    // and right above)
    Balance, BalanceAll, Avoid, AvoidPage, AvoidColumn, Page, Recto, Verso,
    // display: -webkit-box and -webkit-inline-box, -webkit-box-orient (ticket #1291; the display values are mapped from their
    // prefixed names only)
    WebkitBox, WebkitInlineBox, Horizontal, Vertical,

    // writing-mode and text-orientation (ticket #1294)
    HorizontalTb, VerticalRl, VerticalLr, SidewaysRl, SidewaysLr, Mixed, Upright, Sideways,
}
