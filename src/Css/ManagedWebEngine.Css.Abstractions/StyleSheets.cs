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
}

public enum CssOrigin : byte { UserAgent, User, Author }

public sealed record StyleSheet(IReadOnlyList<CssRule> Rules, Url BaseUrl, CssOrigin Origin);

public abstract record CssRule;

public sealed record StyleRule(SelectorList Selectors, DeclarationBlock Declarations) : CssRule;

public sealed record MediaRule(MediaQueryList Media, IReadOnlyList<CssRule> Rules) : CssRule;

/// <summary>Core fetches and parses the target.</summary>
public sealed record ImportRule(Url Url, MediaQueryList Media) : CssRule;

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

// @keyframes, @supports, @layer: not in M1 (design Q7); the parser drops them.

public sealed record DeclarationBlock(IReadOnlyList<Declaration> Declarations);

public readonly record struct Declaration(PropertyId Property, CssValue Value, bool Important);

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

    // Backgrounds
    BackgroundColor, BackgroundImage, BackgroundRepeat, BackgroundPositionX, BackgroundPositionY, BackgroundSize,

    // Lists
    ListStyleType, ListStylePosition,

    // Flexbox
    FlexDirection, FlexWrap, JustifyContent, AlignItems, AlignSelf, AlignContent, FlexGrow, FlexShrink, FlexBasis, Order,
    RowGap, ColumnGap,

    // Tables
    BorderCollapse, BorderSpacing, TableLayout, CaptionSide, EmptyCells,

    // Generated content
    Content,

    // Replaced elements
    ObjectFit,
}
