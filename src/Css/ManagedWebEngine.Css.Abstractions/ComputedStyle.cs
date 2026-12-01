using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css;

/// <summary>
/// The computed style of an element: one immutable record with typed properties, lengths in CSS px,
/// percentages kept until layout resolves them. Start from <see cref="Initial"/> and use <c>with</c>.
/// </summary>
public sealed record ComputedStyle
{
    private static readonly Color Black = new(0, 0, 0, 255);
    private static readonly LengthPercentageAuto ZeroLength = new(0, LengthKind.Length);
    private static readonly LengthPercentage Zero = new(0, false);
    private static readonly CornerRadius NoRadius = new(Zero, Zero);

    // Compared by content (not by list reference), so identical styles compare equal and can be shared.
    private FamilyList _fontFamily = new(["serif"]);
    private FeatureList _fontFeatureSettings = new([]);

    private ComputedStyle()
    {
    }

    /// <summary>Every property at its CSS initial value.</summary>
    public static ComputedStyle Initial { get; } = new();

    /// <summary>
    /// Style of an anonymous box (anonymous block, anonymous table parts, anonymous flex item, list marker):
    /// inherited properties from the parent, all others initial, with the given display. CSS 2.2 §9.2.1.1.
    /// </summary>
    public static ComputedStyle CreateAnonymous(ComputedStyle parent, Display display) => InheritFrom(parent) with { Display = display };

    /// <summary>Style of a child that is not an element (text): the parent's inherited properties.</summary>
    public static ComputedStyle InheritFrom(ComputedStyle parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        return Initial with
        {
            Visibility = parent.Visibility,
            FontFamily = parent.FontFamily,
            FontSize = parent.FontSize,
            FontWeight = parent.FontWeight,
            FontStyle = parent.FontStyle,
            FontStretch = parent.FontStretch,
            FontVariantCaps = parent.FontVariantCaps,
            FontVariantNumeric = parent.FontVariantNumeric,
            FontVariantLigatures = parent.FontVariantLigatures,
            FontFeatureSettings = parent.FontFeatureSettings,
            FontKerning = parent.FontKerning,
            LineHeight = parent.LineHeight,
            Color = parent.Color,
            TextAlign = parent.TextAlign,
            TextTransform = parent.TextTransform,
            TextIndent = parent.TextIndent,
            WhiteSpaceCollapse = parent.WhiteSpaceCollapse,
            TextWrapMode = parent.TextWrapMode,
            WordBreak = parent.WordBreak,
            OverflowWrap = parent.OverflowWrap,
            LetterSpacing = parent.LetterSpacing,
            WordSpacing = parent.WordSpacing,
            Direction = parent.Direction,
            ListStyleType = parent.ListStyleType,
            ListStylePosition = parent.ListStylePosition,
            BorderCollapse = parent.BorderCollapse,
            BorderSpacingHorizontal = parent.BorderSpacingHorizontal,
            BorderSpacingVertical = parent.BorderSpacingVertical,
            CaptionSide = parent.CaptionSide,
            EmptyCells = parent.EmptyCells,
        };
    }

    /// <summary>True for the inherited properties; the same set <see cref="InheritFrom"/> copies.</summary>
    public static bool IsInherited(PropertyId property) => property switch
    {
        PropertyId.Visibility or PropertyId.FontFamily or PropertyId.FontSize or PropertyId.FontWeight or PropertyId.FontStyle
            or PropertyId.LineHeight or PropertyId.Color or PropertyId.TextAlign or PropertyId.TextTransform
            or PropertyId.TextIndent or PropertyId.WhiteSpaceCollapse or PropertyId.TextWrapMode or PropertyId.WordBreak
            or PropertyId.OverflowWrap or PropertyId.LetterSpacing or PropertyId.WordSpacing or PropertyId.Direction
            or PropertyId.ListStyleType or PropertyId.ListStylePosition or PropertyId.BorderCollapse
            or PropertyId.BorderSpacing or PropertyId.CaptionSide or PropertyId.EmptyCells
            or PropertyId.FontStretch or PropertyId.FontVariantCaps or PropertyId.FontVariantNumeric
            or PropertyId.FontVariantLigatures or PropertyId.FontFeatureSettings or PropertyId.FontKerning => true,
        _ => false,
    };

    // Box generation and positioning
    public Display Display { get; init; } = new(DisplayOutside.Inline, DisplayInside.Flow, false);
    public Position Position { get; init; }
    public Float Float { get; init; }
    public Clear Clear { get; init; }
    public LengthPercentageAuto Top { get; init; }
    public LengthPercentageAuto Right { get; init; }
    public LengthPercentageAuto Bottom { get; init; }
    public LengthPercentageAuto Left { get; init; }

    /// <summary>Null = auto.</summary>
    public int? ZIndex { get; init; }
    public Visibility Visibility { get; init; }
    public float Opacity { get; init; } = 1;
    public Overflow OverflowX { get; init; }
    public Overflow OverflowY { get; init; }

    // Box model
    public BoxSizing BoxSizing { get; init; }
    public LengthPercentageAuto Width { get; init; }
    public LengthPercentageAuto Height { get; init; }

    /// <summary>Auto = 0 except for flex items.</summary>
    public LengthPercentageAuto MinWidth { get; init; }
    public LengthPercentageAuto MinHeight { get; init; }
    public MaxSize MaxWidth { get; init; } = new(0, LengthKind.None);
    public MaxSize MaxHeight { get; init; } = new(0, LengthKind.None);
    public LengthPercentageAuto MarginTop { get; init; } = ZeroLength;
    public LengthPercentageAuto MarginRight { get; init; } = ZeroLength;
    public LengthPercentageAuto MarginBottom { get; init; } = ZeroLength;
    public LengthPercentageAuto MarginLeft { get; init; } = ZeroLength;
    public LengthPercentage PaddingTop { get; init; }
    public LengthPercentage PaddingRight { get; init; }
    public LengthPercentage PaddingBottom { get; init; }
    public LengthPercentage PaddingLeft { get; init; }

    /// <summary>0 if the border style is none or hidden.</summary>
    public float BorderTopWidth { get; init; }
    public float BorderRightWidth { get; init; }
    public float BorderBottomWidth { get; init; }
    public float BorderLeftWidth { get; init; }
    public BorderStyle BorderTopStyle { get; init; }
    public BorderStyle BorderRightStyle { get; init; }
    public BorderStyle BorderBottomStyle { get; init; }
    public BorderStyle BorderLeftStyle { get; init; }
    public Color BorderTopColor { get; init; } = Black;
    public Color BorderRightColor { get; init; } = Black;
    public Color BorderBottomColor { get; init; } = Black;
    public Color BorderLeftColor { get; init; } = Black;
    public CornerRadius BorderTopLeftRadius { get; init; } = NoRadius;
    public CornerRadius BorderTopRightRadius { get; init; } = NoRadius;
    public CornerRadius BorderBottomRightRadius { get; init; } = NoRadius;
    public CornerRadius BorderBottomLeftRadius { get; init; } = NoRadius;

    // Fonts and text

    /// <summary>Generic families as "serif", "sans-serif", "monospace", ...</summary>
    public IReadOnlyList<string> FontFamily
    {
        get => _fontFamily.Items;
        init => _fontFamily = new FamilyList(value ?? throw new ArgumentNullException(nameof(value)));
    }

    public float FontSize { get; init; } = 16;

    /// <summary>1..1000.</summary>
    public int FontWeight { get; init; } = 400;
    public FontStyle FontStyle { get; init; }

    /// <summary>font-stretch as a percentage of the normal width (condensed = 75, expanded = 125).</summary>
    public float FontStretch { get; init; } = 100;
    public FontVariantCaps FontVariantCaps { get; init; }

    /// <summary>None = normal.</summary>
    public FontVariantNumeric FontVariantNumeric { get; init; }

    /// <summary>None = normal; <see cref="Css.FontVariantLigatures.NoLigatures"/> alone = none.</summary>
    public FontVariantLigatures FontVariantLigatures { get; init; }

    /// <summary>font-feature-settings in declaration order; empty = normal.</summary>
    public IReadOnlyList<FontFeatureSetting> FontFeatureSettings
    {
        get => _fontFeatureSettings.Items;
        init => _fontFeatureSettings = new FeatureList(value ?? throw new ArgumentNullException(nameof(value)));
    }

    public FontKerning FontKerning { get; init; }
    public LineHeight LineHeight { get; init; }
    public Color Color { get; init; } = Black;
    public TextAlign TextAlign { get; init; }
    public TextDecorationLine TextDecorationLine { get; init; }
    public Color TextDecorationColor { get; init; } = Black;
    public TextDecorationStyle TextDecorationStyle { get; init; }
    public TextTransform TextTransform { get; init; }
    public LengthPercentage TextIndent { get; init; }
    public WhiteSpaceCollapse WhiteSpaceCollapse { get; init; }
    public TextWrapMode TextWrapMode { get; init; }
    public WordBreak WordBreak { get; init; }
    public OverflowWrap OverflowWrap { get; init; }
    public float LetterSpacing { get; init; }
    public float WordSpacing { get; init; }

    /// <summary>Keyword or length/percentage; also used by table cells.</summary>
    public VerticalAlign VerticalAlign { get; init; }

    /// <summary>Ltr, Rtl (design Q16).</summary>
    public Direction Direction { get; init; }

    // Backgrounds (M1: one layer)
    public Color BackgroundColor { get; init; }

    /// <summary>url() only; gradients later.</summary>
    public Url? BackgroundImage { get; init; }
    public BackgroundRepeat BackgroundRepeat { get; init; }
    public LengthPercentage BackgroundPositionX { get; init; } = new(0, true);
    public LengthPercentage BackgroundPositionY { get; init; } = new(0, true);
    public BackgroundSize BackgroundSize { get; init; }

    // Lists
    public ListStyleType ListStyleType { get; init; } = ListStyleType.Disc;
    public ListStylePosition ListStylePosition { get; init; }

    // Flexbox
    public FlexDirection FlexDirection { get; init; }
    public FlexWrap FlexWrap { get; init; }
    public JustifyContent JustifyContent { get; init; }
    public AlignItems AlignItems { get; init; }
    public AlignSelf AlignSelf { get; init; }
    public AlignContent AlignContent { get; init; }
    public float FlexGrow { get; init; }
    public float FlexShrink { get; init; } = 1;

    /// <summary>Auto = use width/height; Content = the content size (flex-basis: content).</summary>
    public LengthPercentageAuto FlexBasis { get; init; }
    public int Order { get; init; }
    public LengthPercentage RowGap { get; init; }
    public LengthPercentage ColumnGap { get; init; }

    // Tables
    public BorderCollapse BorderCollapse { get; init; }
    public float BorderSpacingHorizontal { get; init; }
    public float BorderSpacingVertical { get; init; }
    public TableLayout TableLayout { get; init; }
    public CaptionSide CaptionSide { get; init; }
    public EmptyCells EmptyCells { get; init; }

    /// <summary>From the colspan attribute, carried here so layout does not read attributes.</summary>
    public int ColumnSpan { get; init; } = 1;

    /// <summary>From the rowspan attribute.</summary>
    public int RowSpan { get; init; } = 1;

    // Generated content (only on Before/After styles)

    /// <summary>M1: string content only (design Q7); null = none.</summary>
    public string? Content { get; init; }

    // Replaced elements
    public ObjectFit ObjectFit { get; init; }

    private readonly struct FeatureList(IReadOnlyList<FontFeatureSetting> items) : IEquatable<FeatureList>
    {
        public IReadOnlyList<FontFeatureSetting> Items { get; } = items;

        public bool Equals(FeatureList other) => ReferenceEquals(Items, other.Items) || Items.SequenceEqual(other.Items);

        public override bool Equals(object? obj) => obj is FeatureList other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (var item in Items)
            {
                hash.Add(item);
            }

            return hash.ToHashCode();
        }
    }

    private readonly struct FamilyList(IReadOnlyList<string> items) : IEquatable<FamilyList>
    {
        public IReadOnlyList<string> Items { get; } = items;

        public bool Equals(FamilyList other)
        {
            if (ReferenceEquals(Items, other.Items))
            {
                return true;
            }

            if (Items.Count != other.Items.Count)
            {
                return false;
            }

            for (var i = 0; i < Items.Count; i++)
            {
                if (!string.Equals(Items[i], other.Items[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj) => obj is FamilyList other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (var item in Items)
            {
                hash.Add(item, StringComparer.Ordinal);
            }

            return hash.ToHashCode();
        }
    }
}

public readonly record struct LengthPercentage(float Value, bool IsPercentage);

/// <summary>Kind Auto, Length or Percentage; FlexBasis may also be Content.</summary>
public readonly record struct LengthPercentageAuto(float Value, LengthKind Kind);

/// <summary>Kind None, Length or Percentage.</summary>
public readonly record struct MaxSize(float Value, LengthKind Kind);

/// <summary>Content occurs only in <see cref="ComputedStyle.FlexBasis"/> (flex-basis: content).</summary>
public enum LengthKind : byte { Auto, Length, Percentage, None, Content }

/// <summary>One corner of border-radius: horizontal and vertical radius.</summary>
public readonly record struct CornerRadius(LengthPercentage Horizontal, LengthPercentage Vertical);

/// <summary>line-height: Normal, a Number (times the font size) or a Length in px.</summary>
public readonly record struct LineHeight(LineHeightKind Kind, float Value);

public enum LineHeightKind : byte { Normal, Number, Length }

/// <summary>vertical-align: a keyword, or Length (px) / Percentage (of line-height) with Value.</summary>
public readonly record struct VerticalAlign(VerticalAlignKind Kind, float Value);

public enum VerticalAlignKind : byte { Baseline, Sub, Super, TextTop, TextBottom, Middle, Top, Bottom, Length, Percentage }

/// <summary>background-size: Auto, Cover, Contain, or Explicit with Width and Height (each may be auto).</summary>
public readonly record struct BackgroundSize(BackgroundSizeKind Kind, LengthPercentageAuto Width, LengthPercentageAuto Height);

public enum BackgroundSizeKind : byte { Auto, Cover, Contain, Explicit }

public readonly record struct Display(DisplayOutside Outside, DisplayInside Inside, bool ListItem)
{
    /// <summary>Outside = None.</summary>
    public static readonly Display None = new(DisplayOutside.None, DisplayInside.Flow, false);

    public static readonly Display Contents = new(DisplayOutside.Contents, DisplayInside.Flow, false);
}

public enum DisplayOutside : byte
{
    None, Contents, Block, Inline, TableRowGroup, TableHeaderGroup, TableFooterGroup,
    TableRow, TableCell, TableColumnGroup, TableColumn, TableCaption,
}

public enum DisplayInside : byte { Flow, FlowRoot, Flex, Table }

public enum Position : byte { Static, Relative, Absolute, Fixed, Sticky }

public enum Float : byte { None, Left, Right }

public enum Clear : byte { None, Left, Right, Both }

public enum Visibility : byte { Visible, Hidden, Collapse }

public enum Overflow : byte { Visible, Hidden, Clip, Scroll, Auto }

public enum BoxSizing : byte { ContentBox, BorderBox }

public enum BorderStyle : byte { None, Hidden, Solid, Dashed, Dotted, Double, Groove, Ridge, Inset, Outset }

public enum FontStyle : byte { Normal, Italic, Oblique }

public enum FontVariantCaps : byte { Normal, SmallCaps, AllSmallCaps, PetiteCaps, AllPetiteCaps, Unicase, TitlingCaps }

[Flags]
public enum FontVariantNumeric : ushort
{
    Normal = 0,
    LiningNums = 1,
    OldstyleNums = 2,
    ProportionalNums = 4,
    TabularNums = 8,
    DiagonalFractions = 16,
    StackedFractions = 32,
    Ordinal = 64,
    SlashedZero = 128,
}

[Flags]
public enum FontVariantLigatures : ushort
{
    Normal = 0,

    /// <summary>font-variant-ligatures: none.</summary>
    NoLigatures = 1,
    CommonLigatures = 2,
    NoCommonLigatures = 4,
    DiscretionaryLigatures = 8,
    NoDiscretionaryLigatures = 16,
    HistoricalLigatures = 32,
    NoHistoricalLigatures = 64,
    Contextual = 128,
    NoContextual = 256,
}

public enum FontKerning : byte { Auto, Normal, None }

/// <summary>One entry of font-feature-settings: a four-letter OpenType tag and its value (on = 1, off = 0).</summary>
public readonly record struct FontFeatureSetting(string Tag, int Value);

public enum TextAlign : byte { Start, End, Left, Right, Center, Justify }

[Flags]
public enum TextDecorationLine : byte { None = 0, Underline = 1, Overline = 2, LineThrough = 4 }

public enum TextDecorationStyle : byte { Solid, Double, Dotted, Dashed, Wavy }

public enum TextTransform : byte { None, Capitalize, Uppercase, Lowercase, FullWidth }

public enum WhiteSpaceCollapse : byte { Collapse, Preserve, PreserveBreaks, BreakSpaces }

public enum TextWrapMode : byte { Wrap, NoWrap }

public enum WordBreak : byte { Normal, BreakAll, KeepAll, BreakWord }

public enum OverflowWrap : byte { Normal, BreakWord, Anywhere }

public enum Direction : byte { Ltr, Rtl }

public enum BackgroundRepeat : byte { Repeat, RepeatX, RepeatY, NoRepeat, Space, Round }

public enum ListStyleType : byte { None, Disc, Circle, Square, Decimal, LowerAlpha, UpperAlpha, LowerRoman, UpperRoman }

public enum ListStylePosition : byte { Outside, Inside }

public enum FlexDirection : byte { Row, RowReverse, Column, ColumnReverse }

public enum FlexWrap : byte { NoWrap, Wrap, WrapReverse }

/// <summary>"normal" computes to its flex behaviour (FlexStart).</summary>
public enum JustifyContent : byte { FlexStart, FlexEnd, Center, SpaceBetween, SpaceAround, SpaceEvenly, Start, End, Left, Right }

/// <summary>"normal" computes to its flex behaviour (Stretch).</summary>
public enum AlignItems : byte { Stretch, FlexStart, FlexEnd, Center, Baseline, Start, End, SelfStart, SelfEnd }

public enum AlignSelf : byte { Auto, Stretch, FlexStart, FlexEnd, Center, Baseline, Start, End, SelfStart, SelfEnd }

/// <summary>"normal" computes to its flex behaviour (Stretch).</summary>
public enum AlignContent : byte { Stretch, FlexStart, FlexEnd, Center, SpaceBetween, SpaceAround, SpaceEvenly, Start, End }

public enum BorderCollapse : byte { Separate, Collapse }

public enum TableLayout : byte { Auto, Fixed }

public enum CaptionSide : byte { Top, Bottom }

public enum EmptyCells : byte { Show, Hide }

public enum ObjectFit : byte { Fill, Contain, Cover, None, ScaleDown }
