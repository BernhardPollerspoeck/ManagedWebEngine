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

/// <summary>Family names, grid line and area names.</summary>
public sealed record CssCustomIdent(string Value) : CssValue;

/// <summary>A flexible length in fr (grid track sizes).</summary>
public sealed record CssFlex(float Value) : CssValue;

/// <summary>A function with its comma-separated arguments: minmax() and repeat() of grid track lists.</summary>
public sealed record CssFunction(string Name, IReadOnlyList<CssValue> Arguments) : CssValue;

/// <summary>Bracketed grid line names, [a b].</summary>
public sealed record CssLineNames(IReadOnlyList<string> Names) : CssValue;

public enum WideKeyword : byte { Initial, Inherit, Unset }

public enum ListSeparator : byte { Space, Comma, Slash }

public enum LengthUnit : byte { Px, Em, Rem, Ex, Ch, Vw, Vh, VMin, VMax, Pt, Pc, Cm, Mm, In, Q }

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

    // text
    Start, End, Justify, Underline, Overline, LineThrough, Wavy, Uppercase, Lowercase, Capitalize, FullWidth,
    Preserve, PreserveBreaks, BreakSpaces, Wrap, Nowrap, BreakAll, KeepAll, BreakWord, Anywhere,
    Baseline, Sub, Super, TextTop, TextBottom, Middle, Ltr, Rtl,
    Embed, Isolate, BidiOverride, IsolateOverride, Plaintext,

    // backgrounds
    Repeat, RepeatX, RepeatY, NoRepeat, Space, Round, Cover, Contain,

    // lists
    Disc, Circle, Square, Decimal, LowerAlpha, UpperAlpha, LowerLatin, UpperLatin, LowerRoman, UpperRoman, Inside, Outside,

    // flexbox
    Row, RowReverse, Column, ColumnReverse, WrapReverse, FlexStart, FlexEnd, SpaceBetween, SpaceAround, SpaceEvenly,
    Stretch, SelfStart, SelfEnd, Content,

    // tables
    Separate, Show, Hide,

    // object-fit
    Fill, ScaleDown,

    // media queries
    Landscape, Portrait, Light, Dark,

    // grid
    Grid, InlineGrid, Dense, Span, MinContent, MaxContent, AutoFill, AutoFit,

    // sizing keywords (min-content and max-content above), text-overflow
    FitContent, Ellipsis,
}
