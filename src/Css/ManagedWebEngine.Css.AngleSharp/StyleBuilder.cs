using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// The mutable counterpart of <see cref="ComputedStyle"/> (#1618): <see cref="StyleComputer"/> collects the values of one
/// element here and builds exactly one record at the end, instead of a copy of the whole record per declared property.
/// One property per init property of the record, with the same name and type; each SetX sets it and returns the builder.
/// </summary>
// The constructor loads every property (Load), which the compiler's null analysis does not follow.
#pragma warning disable CS8618
internal sealed class StyleBuilder
{
    public StyleBuilder() => Load(ComputedStyle.Initial);
#pragma warning restore CS8618

    public Display Display { get; set; }

    public Position Position { get; set; }

    public Float Float { get; set; }

    public Clear Clear { get; set; }

    public LengthPercentageAuto Top { get; set; }

    public LengthPercentageAuto Right { get; set; }

    public LengthPercentageAuto Bottom { get; set; }

    public LengthPercentageAuto Left { get; set; }

    public int? ZIndex { get; set; }

    public Visibility Visibility { get; set; }

    public float Opacity { get; set; }

    public Overflow OverflowX { get; set; }

    public Overflow OverflowY { get; set; }

    public BoxSizing BoxSizing { get; set; }

    public LengthPercentageAuto Width { get; set; }

    public LengthPercentageAuto Height { get; set; }

    public LengthPercentageAuto MinWidth { get; set; }

    public LengthPercentageAuto MinHeight { get; set; }

    public MaxSize MaxWidth { get; set; }

    public MaxSize MaxHeight { get; set; }

    public LengthPercentageAuto MarginTop { get; set; }

    public LengthPercentageAuto MarginRight { get; set; }

    public LengthPercentageAuto MarginBottom { get; set; }

    public LengthPercentageAuto MarginLeft { get; set; }

    public LengthPercentage PaddingTop { get; set; }

    public LengthPercentage PaddingRight { get; set; }

    public LengthPercentage PaddingBottom { get; set; }

    public LengthPercentage PaddingLeft { get; set; }

    public float BorderTopWidth { get; set; }

    public float BorderRightWidth { get; set; }

    public float BorderBottomWidth { get; set; }

    public float BorderLeftWidth { get; set; }

    public BorderStyle BorderTopStyle { get; set; }

    public BorderStyle BorderRightStyle { get; set; }

    public BorderStyle BorderBottomStyle { get; set; }

    public BorderStyle BorderLeftStyle { get; set; }

    public Color BorderTopColor { get; set; }

    public Color BorderRightColor { get; set; }

    public Color BorderBottomColor { get; set; }

    public Color BorderLeftColor { get; set; }

    public CornerRadius BorderTopLeftRadius { get; set; }

    public CornerRadius BorderTopRightRadius { get; set; }

    public CornerRadius BorderBottomRightRadius { get; set; }

    public CornerRadius BorderBottomLeftRadius { get; set; }

    public float OutlineWidth { get; set; }

    public OutlineStyle OutlineStyle { get; set; }

    public Color OutlineColor { get; set; }

    public float OutlineOffset { get; set; }

    public Cursor Cursor { get; set; }

    public IReadOnlyList<string> FontFamily { get; set; }

    public float FontSize { get; set; }

    public int FontWeight { get; set; }

    public FontStyle FontStyle { get; set; }

    public float FontStretch { get; set; }

    public FontVariantCaps FontVariantCaps { get; set; }

    public FontVariantNumeric FontVariantNumeric { get; set; }

    public FontVariantLigatures FontVariantLigatures { get; set; }

    public IReadOnlyList<FontFeatureSetting> FontFeatureSettings { get; set; }

    public FontKerning FontKerning { get; set; }

    public LineHeight LineHeight { get; set; }

    public Color Color { get; set; }

    public TextAlign TextAlign { get; set; }

    public TextDecorationLine TextDecorationLine { get; set; }

    public Color TextDecorationColor { get; set; }

    public TextDecorationStyle TextDecorationStyle { get; set; }

    public TextTransform TextTransform { get; set; }

    public LengthPercentage TextIndent { get; set; }

    public WhiteSpaceCollapse WhiteSpaceCollapse { get; set; }

    public TextWrapMode TextWrapMode { get; set; }

    public WordBreak WordBreak { get; set; }

    public OverflowWrap OverflowWrap { get; set; }

    public float LetterSpacing { get; set; }

    public float WordSpacing { get; set; }

    public VerticalAlign VerticalAlign { get; set; }

    public Direction Direction { get; set; }

    public UnicodeBidi UnicodeBidi { get; set; }

    public WritingMode WritingMode { get; set; }

    public TextOrientation TextOrientation { get; set; }

    public Color BackgroundColor { get; set; }

    public IReadOnlyList<BackgroundLayer> BackgroundLayers { get; set; }

    public ClipPath? ClipPath { get; set; }

    public IReadOnlyList<MaskLayer> MaskLayers { get; set; }

    public ListStyleType ListStyleType { get; set; }

    public ListStylePosition ListStylePosition { get; set; }

    public StyleImage? ListStyleImage { get; set; }

    public IReadOnlyList<CounterChange> CounterReset { get; set; }

    public IReadOnlyList<CounterChange> CounterIncrement { get; set; }

    public IReadOnlyList<CounterChange> CounterSet { get; set; }

    public IReadOnlyList<string>? Quotes { get; set; }

    public FlexDirection FlexDirection { get; set; }

    public FlexWrap FlexWrap { get; set; }

    public JustifyContent JustifyContent { get; set; }

    public AlignItems AlignItems { get; set; }

    public AlignSelf AlignSelf { get; set; }

    public AlignContent AlignContent { get; set; }

    public float FlexGrow { get; set; }

    public float FlexShrink { get; set; }

    public LengthPercentageAuto FlexBasis { get; set; }

    public int Order { get; set; }

    public LengthPercentage RowGap { get; set; }

    public LengthPercentage ColumnGap { get; set; }

    public bool ColumnGapIsNormal { get; set; }

    public GridTrackList GridTemplateColumns { get; set; }

    public GridTrackList GridTemplateRows { get; set; }

    public GridTemplateAreas? GridTemplateAreas { get; set; }

    public GridTrackList GridAutoColumns { get; set; }

    public GridTrackList GridAutoRows { get; set; }

    public GridAutoFlow GridAutoFlow { get; set; }

    public GridLine GridRowStart { get; set; }

    public GridLine GridRowEnd { get; set; }

    public GridLine GridColumnStart { get; set; }

    public GridLine GridColumnEnd { get; set; }

    public JustifyItems JustifyItems { get; set; }

    public JustifySelf JustifySelf { get; set; }

    public BorderCollapse BorderCollapse { get; set; }

    public float BorderSpacingHorizontal { get; set; }

    public float BorderSpacingVertical { get; set; }

    public TableLayout TableLayout { get; set; }

    public CaptionSide CaptionSide { get; set; }

    public EmptyCells EmptyCells { get; set; }

    public int ColumnSpan { get; set; }

    public int RowSpan { get; set; }

    public IReadOnlyList<ContentItem>? Content { get; set; }

    public ObjectFit ObjectFit { get; set; }

    public LengthPercentage ObjectPositionX { get; set; }

    public LengthPercentage ObjectPositionY { get; set; }

    public AspectRatio AspectRatio { get; set; }

    public TextOverflow TextOverflow { get; set; }

    public int? LineClamp { get; set; }

    public int? WebkitLineClamp { get; set; }

    public BoxOrient WebkitBoxOrient { get; set; }

    public IReadOnlyList<Shadow> BoxShadow { get; set; }

    public IReadOnlyList<Shadow> TextShadow { get; set; }

    public IReadOnlyList<string> TransitionProperty { get; set; }

    public IReadOnlyList<float> TransitionDuration { get; set; }

    public IReadOnlyList<EasingFunction> TransitionTimingFunction { get; set; }

    public IReadOnlyList<float> TransitionDelay { get; set; }

    public IReadOnlyList<string?> AnimationName { get; set; }

    public IReadOnlyList<float> AnimationDuration { get; set; }

    public IReadOnlyList<EasingFunction> AnimationTimingFunction { get; set; }

    public IReadOnlyList<float> AnimationIterationCount { get; set; }

    public IReadOnlyList<AnimationDirection> AnimationDirection { get; set; }

    public IReadOnlyList<AnimationFillMode> AnimationFillMode { get; set; }

    public IReadOnlyList<AnimationPlayState> AnimationPlayState { get; set; }

    public IReadOnlyList<float> AnimationDelay { get; set; }

    public IReadOnlyDictionary<string, string> CustomProperties { get; set; }

    public IReadOnlyList<FilterFunction> Filter { get; set; }

    public IReadOnlyList<FilterFunction> BackdropFilter { get; set; }

    public BlendMode MixBlendMode { get; set; }

    public Isolation Isolation { get; set; }

    public int? ColumnCount { get; set; }

    public float? ColumnWidth { get; set; }

    public ColumnFill ColumnFill { get; set; }

    public bool ColumnSpanAll { get; set; }

    public float ColumnRuleWidth { get; set; }

    public BorderStyle ColumnRuleStyle { get; set; }

    public Color ColumnRuleColor { get; set; }

    public BreakBetween BreakBefore { get; set; }

    public BreakBetween BreakAfter { get; set; }

    public BreakInside BreakInside { get; set; }

    public IReadOnlyList<TransformFunction> Transform { get; set; }

    public LengthPercentage TransformOriginX { get; set; }

    public LengthPercentage TransformOriginY { get; set; }

    public float TransformOriginZ { get; set; }

    public TranslateTransform? Translate { get; set; }

    public RotateTransform? Rotate { get; set; }

    public ScaleTransform? Scale { get; set; }

    public float? Perspective { get; set; }

    public LengthPercentage PerspectiveOriginX { get; set; }

    public LengthPercentage PerspectiveOriginY { get; set; }

    public TransformStyle TransformStyle { get; set; }

    public BackfaceVisibility BackfaceVisibility { get; set; }

    public Appearance Appearance { get; set; }

    public UserSelect UserSelect { get; set; }

    public PointerEvents PointerEvents { get; set; }

    public ScrollBehavior ScrollBehavior { get; set; }

    public ScrollSnapAxis ScrollSnapAxis { get; set; }

    public ScrollSnapStrictness ScrollSnapStrictness { get; set; }

    public ScrollSnapAlign ScrollSnapAlignBlock { get; set; }

    public ScrollSnapAlign ScrollSnapAlignInline { get; set; }

    public ScrollSnapStop ScrollSnapStop { get; set; }

    public LengthPercentage ScrollPaddingTop { get; set; }

    public LengthPercentage ScrollPaddingRight { get; set; }

    public LengthPercentage ScrollPaddingBottom { get; set; }

    public LengthPercentage ScrollPaddingLeft { get; set; }

    public float ScrollMarginTop { get; set; }

    public float ScrollMarginRight { get; set; }

    public float ScrollMarginBottom { get; set; }

    public float ScrollMarginLeft { get; set; }

    public ContainerType ContainerType { get; set; }

    public IReadOnlyList<string> ContainerName { get; set; }

    public SvgPaint Fill { get; set; }

    public SvgPaint Stroke { get; set; }

    public float StrokeWidth { get; set; }

    public StrokeLinecap StrokeLinecap { get; set; }

    public StrokeLinejoin StrokeLinejoin { get; set; }

    public string? StrokeDasharray { get; set; }

    public float FillOpacity { get; set; }

    public float StrokeOpacity { get; set; }

    public FillRule FillRule { get; set; }

    /// <summary>Takes every property of <paramref name="style"/>.</summary>
    public StyleBuilder Load(ComputedStyle style)
    {
        Display = style.Display;
        Position = style.Position;
        Float = style.Float;
        Clear = style.Clear;
        Top = style.Top;
        Right = style.Right;
        Bottom = style.Bottom;
        Left = style.Left;
        ZIndex = style.ZIndex;
        Visibility = style.Visibility;
        Opacity = style.Opacity;
        OverflowX = style.OverflowX;
        OverflowY = style.OverflowY;
        BoxSizing = style.BoxSizing;
        Width = style.Width;
        Height = style.Height;
        MinWidth = style.MinWidth;
        MinHeight = style.MinHeight;
        MaxWidth = style.MaxWidth;
        MaxHeight = style.MaxHeight;
        MarginTop = style.MarginTop;
        MarginRight = style.MarginRight;
        MarginBottom = style.MarginBottom;
        MarginLeft = style.MarginLeft;
        PaddingTop = style.PaddingTop;
        PaddingRight = style.PaddingRight;
        PaddingBottom = style.PaddingBottom;
        PaddingLeft = style.PaddingLeft;
        BorderTopWidth = style.BorderTopWidth;
        BorderRightWidth = style.BorderRightWidth;
        BorderBottomWidth = style.BorderBottomWidth;
        BorderLeftWidth = style.BorderLeftWidth;
        BorderTopStyle = style.BorderTopStyle;
        BorderRightStyle = style.BorderRightStyle;
        BorderBottomStyle = style.BorderBottomStyle;
        BorderLeftStyle = style.BorderLeftStyle;
        BorderTopColor = style.BorderTopColor;
        BorderRightColor = style.BorderRightColor;
        BorderBottomColor = style.BorderBottomColor;
        BorderLeftColor = style.BorderLeftColor;
        BorderTopLeftRadius = style.BorderTopLeftRadius;
        BorderTopRightRadius = style.BorderTopRightRadius;
        BorderBottomRightRadius = style.BorderBottomRightRadius;
        BorderBottomLeftRadius = style.BorderBottomLeftRadius;
        OutlineWidth = style.OutlineWidth;
        OutlineStyle = style.OutlineStyle;
        OutlineColor = style.OutlineColor;
        OutlineOffset = style.OutlineOffset;
        Cursor = style.Cursor;
        FontFamily = style.FontFamily;
        FontSize = style.FontSize;
        FontWeight = style.FontWeight;
        FontStyle = style.FontStyle;
        FontStretch = style.FontStretch;
        FontVariantCaps = style.FontVariantCaps;
        FontVariantNumeric = style.FontVariantNumeric;
        FontVariantLigatures = style.FontVariantLigatures;
        FontFeatureSettings = style.FontFeatureSettings;
        FontKerning = style.FontKerning;
        LineHeight = style.LineHeight;
        Color = style.Color;
        TextAlign = style.TextAlign;
        TextDecorationLine = style.TextDecorationLine;
        TextDecorationColor = style.TextDecorationColor;
        TextDecorationStyle = style.TextDecorationStyle;
        TextTransform = style.TextTransform;
        TextIndent = style.TextIndent;
        WhiteSpaceCollapse = style.WhiteSpaceCollapse;
        TextWrapMode = style.TextWrapMode;
        WordBreak = style.WordBreak;
        OverflowWrap = style.OverflowWrap;
        LetterSpacing = style.LetterSpacing;
        WordSpacing = style.WordSpacing;
        VerticalAlign = style.VerticalAlign;
        Direction = style.Direction;
        UnicodeBidi = style.UnicodeBidi;
        WritingMode = style.WritingMode;
        TextOrientation = style.TextOrientation;
        BackgroundColor = style.BackgroundColor;
        BackgroundLayers = style.BackgroundLayers;
        ClipPath = style.ClipPath;
        MaskLayers = style.MaskLayers;
        ListStyleType = style.ListStyleType;
        ListStylePosition = style.ListStylePosition;
        ListStyleImage = style.ListStyleImage;
        CounterReset = style.CounterReset;
        CounterIncrement = style.CounterIncrement;
        CounterSet = style.CounterSet;
        Quotes = style.Quotes;
        FlexDirection = style.FlexDirection;
        FlexWrap = style.FlexWrap;
        JustifyContent = style.JustifyContent;
        AlignItems = style.AlignItems;
        AlignSelf = style.AlignSelf;
        AlignContent = style.AlignContent;
        FlexGrow = style.FlexGrow;
        FlexShrink = style.FlexShrink;
        FlexBasis = style.FlexBasis;
        Order = style.Order;
        RowGap = style.RowGap;
        ColumnGap = style.ColumnGap;
        ColumnGapIsNormal = style.ColumnGapIsNormal;
        GridTemplateColumns = style.GridTemplateColumns;
        GridTemplateRows = style.GridTemplateRows;
        GridTemplateAreas = style.GridTemplateAreas;
        GridAutoColumns = style.GridAutoColumns;
        GridAutoRows = style.GridAutoRows;
        GridAutoFlow = style.GridAutoFlow;
        GridRowStart = style.GridRowStart;
        GridRowEnd = style.GridRowEnd;
        GridColumnStart = style.GridColumnStart;
        GridColumnEnd = style.GridColumnEnd;
        JustifyItems = style.JustifyItems;
        JustifySelf = style.JustifySelf;
        BorderCollapse = style.BorderCollapse;
        BorderSpacingHorizontal = style.BorderSpacingHorizontal;
        BorderSpacingVertical = style.BorderSpacingVertical;
        TableLayout = style.TableLayout;
        CaptionSide = style.CaptionSide;
        EmptyCells = style.EmptyCells;
        ColumnSpan = style.ColumnSpan;
        RowSpan = style.RowSpan;
        Content = style.Content;
        ObjectFit = style.ObjectFit;
        ObjectPositionX = style.ObjectPositionX;
        ObjectPositionY = style.ObjectPositionY;
        AspectRatio = style.AspectRatio;
        TextOverflow = style.TextOverflow;
        LineClamp = style.LineClamp;
        WebkitLineClamp = style.WebkitLineClamp;
        WebkitBoxOrient = style.WebkitBoxOrient;
        BoxShadow = style.BoxShadow;
        TextShadow = style.TextShadow;
        TransitionProperty = style.TransitionProperty;
        TransitionDuration = style.TransitionDuration;
        TransitionTimingFunction = style.TransitionTimingFunction;
        TransitionDelay = style.TransitionDelay;
        AnimationName = style.AnimationName;
        AnimationDuration = style.AnimationDuration;
        AnimationTimingFunction = style.AnimationTimingFunction;
        AnimationIterationCount = style.AnimationIterationCount;
        AnimationDirection = style.AnimationDirection;
        AnimationFillMode = style.AnimationFillMode;
        AnimationPlayState = style.AnimationPlayState;
        AnimationDelay = style.AnimationDelay;
        CustomProperties = style.CustomProperties;
        Filter = style.Filter;
        BackdropFilter = style.BackdropFilter;
        MixBlendMode = style.MixBlendMode;
        Isolation = style.Isolation;
        ColumnCount = style.ColumnCount;
        ColumnWidth = style.ColumnWidth;
        ColumnFill = style.ColumnFill;
        ColumnSpanAll = style.ColumnSpanAll;
        ColumnRuleWidth = style.ColumnRuleWidth;
        ColumnRuleStyle = style.ColumnRuleStyle;
        ColumnRuleColor = style.ColumnRuleColor;
        BreakBefore = style.BreakBefore;
        BreakAfter = style.BreakAfter;
        BreakInside = style.BreakInside;
        Transform = style.Transform;
        TransformOriginX = style.TransformOriginX;
        TransformOriginY = style.TransformOriginY;
        TransformOriginZ = style.TransformOriginZ;
        Translate = style.Translate;
        Rotate = style.Rotate;
        Scale = style.Scale;
        Perspective = style.Perspective;
        PerspectiveOriginX = style.PerspectiveOriginX;
        PerspectiveOriginY = style.PerspectiveOriginY;
        TransformStyle = style.TransformStyle;
        BackfaceVisibility = style.BackfaceVisibility;
        Appearance = style.Appearance;
        UserSelect = style.UserSelect;
        PointerEvents = style.PointerEvents;
        ScrollBehavior = style.ScrollBehavior;
        ScrollSnapAxis = style.ScrollSnapAxis;
        ScrollSnapStrictness = style.ScrollSnapStrictness;
        ScrollSnapAlignBlock = style.ScrollSnapAlignBlock;
        ScrollSnapAlignInline = style.ScrollSnapAlignInline;
        ScrollSnapStop = style.ScrollSnapStop;
        ScrollPaddingTop = style.ScrollPaddingTop;
        ScrollPaddingRight = style.ScrollPaddingRight;
        ScrollPaddingBottom = style.ScrollPaddingBottom;
        ScrollPaddingLeft = style.ScrollPaddingLeft;
        ScrollMarginTop = style.ScrollMarginTop;
        ScrollMarginRight = style.ScrollMarginRight;
        ScrollMarginBottom = style.ScrollMarginBottom;
        ScrollMarginLeft = style.ScrollMarginLeft;
        ContainerType = style.ContainerType;
        ContainerName = style.ContainerName;
        Fill = style.Fill;
        Stroke = style.Stroke;
        StrokeWidth = style.StrokeWidth;
        StrokeLinecap = style.StrokeLinecap;
        StrokeLinejoin = style.StrokeLinejoin;
        StrokeDasharray = style.StrokeDasharray;
        FillOpacity = style.FillOpacity;
        StrokeOpacity = style.StrokeOpacity;
        FillRule = style.FillRule;
        return this;
    }

    /// <summary>The initial values with the inherited properties of <paramref name="parent"/>, as <see cref="ComputedStyle.InheritFrom"/>.</summary>
    public StyleBuilder Inherit(ComputedStyle parent)
    {
        Load(ComputedStyle.Initial);
        Visibility = parent.Visibility;
        FontFamily = parent.FontFamily;
        FontSize = parent.FontSize;
        FontWeight = parent.FontWeight;
        FontStyle = parent.FontStyle;
        FontStretch = parent.FontStretch;
        FontVariantCaps = parent.FontVariantCaps;
        FontVariantNumeric = parent.FontVariantNumeric;
        FontVariantLigatures = parent.FontVariantLigatures;
        FontFeatureSettings = parent.FontFeatureSettings;
        FontKerning = parent.FontKerning;
        LineHeight = parent.LineHeight;
        Color = parent.Color;
        TextAlign = parent.TextAlign;
        TextTransform = parent.TextTransform;
        TextIndent = parent.TextIndent;
        WhiteSpaceCollapse = parent.WhiteSpaceCollapse;
        TextWrapMode = parent.TextWrapMode;
        WordBreak = parent.WordBreak;
        OverflowWrap = parent.OverflowWrap;
        LetterSpacing = parent.LetterSpacing;
        WordSpacing = parent.WordSpacing;
        Direction = parent.Direction;
        WritingMode = parent.WritingMode;
        TextOrientation = parent.TextOrientation;
        ListStyleType = parent.ListStyleType;
        ListStylePosition = parent.ListStylePosition;
        ListStyleImage = parent.ListStyleImage;
        Quotes = parent.Quotes;
        BorderCollapse = parent.BorderCollapse;
        BorderSpacingHorizontal = parent.BorderSpacingHorizontal;
        BorderSpacingVertical = parent.BorderSpacingVertical;
        CaptionSide = parent.CaptionSide;
        EmptyCells = parent.EmptyCells;
        TextShadow = parent.TextShadow;
        CustomProperties = parent.CustomProperties;
        Cursor = parent.Cursor;
        UserSelect = parent.UserSelect;
        PointerEvents = parent.PointerEvents;
        Fill = parent.Fill;
        Stroke = parent.Stroke;
        StrokeWidth = parent.StrokeWidth;
        StrokeLinecap = parent.StrokeLinecap;
        StrokeLinejoin = parent.StrokeLinejoin;
        StrokeDasharray = parent.StrokeDasharray;
        FillOpacity = parent.FillOpacity;
        StrokeOpacity = parent.StrokeOpacity;
        FillRule = parent.FillRule;
        return this;
    }

    /// <summary>The one record of the collected values.</summary>
    public ComputedStyle Build() => ComputedStyle.Initial with
    {
        Display = Display,
        Position = Position,
        Float = Float,
        Clear = Clear,
        Top = Top,
        Right = Right,
        Bottom = Bottom,
        Left = Left,
        ZIndex = ZIndex,
        Visibility = Visibility,
        Opacity = Opacity,
        OverflowX = OverflowX,
        OverflowY = OverflowY,
        BoxSizing = BoxSizing,
        Width = Width,
        Height = Height,
        MinWidth = MinWidth,
        MinHeight = MinHeight,
        MaxWidth = MaxWidth,
        MaxHeight = MaxHeight,
        MarginTop = MarginTop,
        MarginRight = MarginRight,
        MarginBottom = MarginBottom,
        MarginLeft = MarginLeft,
        PaddingTop = PaddingTop,
        PaddingRight = PaddingRight,
        PaddingBottom = PaddingBottom,
        PaddingLeft = PaddingLeft,
        BorderTopWidth = BorderTopWidth,
        BorderRightWidth = BorderRightWidth,
        BorderBottomWidth = BorderBottomWidth,
        BorderLeftWidth = BorderLeftWidth,
        BorderTopStyle = BorderTopStyle,
        BorderRightStyle = BorderRightStyle,
        BorderBottomStyle = BorderBottomStyle,
        BorderLeftStyle = BorderLeftStyle,
        BorderTopColor = BorderTopColor,
        BorderRightColor = BorderRightColor,
        BorderBottomColor = BorderBottomColor,
        BorderLeftColor = BorderLeftColor,
        BorderTopLeftRadius = BorderTopLeftRadius,
        BorderTopRightRadius = BorderTopRightRadius,
        BorderBottomRightRadius = BorderBottomRightRadius,
        BorderBottomLeftRadius = BorderBottomLeftRadius,
        OutlineWidth = OutlineWidth,
        OutlineStyle = OutlineStyle,
        OutlineColor = OutlineColor,
        OutlineOffset = OutlineOffset,
        Cursor = Cursor,
        FontFamily = FontFamily,
        FontSize = FontSize,
        FontWeight = FontWeight,
        FontStyle = FontStyle,
        FontStretch = FontStretch,
        FontVariantCaps = FontVariantCaps,
        FontVariantNumeric = FontVariantNumeric,
        FontVariantLigatures = FontVariantLigatures,
        FontFeatureSettings = FontFeatureSettings,
        FontKerning = FontKerning,
        LineHeight = LineHeight,
        Color = Color,
        TextAlign = TextAlign,
        TextDecorationLine = TextDecorationLine,
        TextDecorationColor = TextDecorationColor,
        TextDecorationStyle = TextDecorationStyle,
        TextTransform = TextTransform,
        TextIndent = TextIndent,
        WhiteSpaceCollapse = WhiteSpaceCollapse,
        TextWrapMode = TextWrapMode,
        WordBreak = WordBreak,
        OverflowWrap = OverflowWrap,
        LetterSpacing = LetterSpacing,
        WordSpacing = WordSpacing,
        VerticalAlign = VerticalAlign,
        Direction = Direction,
        UnicodeBidi = UnicodeBidi,
        WritingMode = WritingMode,
        TextOrientation = TextOrientation,
        BackgroundColor = BackgroundColor,
        BackgroundLayers = BackgroundLayers,
        ClipPath = ClipPath,
        MaskLayers = MaskLayers,
        ListStyleType = ListStyleType,
        ListStylePosition = ListStylePosition,
        ListStyleImage = ListStyleImage,
        CounterReset = CounterReset,
        CounterIncrement = CounterIncrement,
        CounterSet = CounterSet,
        Quotes = Quotes,
        FlexDirection = FlexDirection,
        FlexWrap = FlexWrap,
        JustifyContent = JustifyContent,
        AlignItems = AlignItems,
        AlignSelf = AlignSelf,
        AlignContent = AlignContent,
        FlexGrow = FlexGrow,
        FlexShrink = FlexShrink,
        FlexBasis = FlexBasis,
        Order = Order,
        RowGap = RowGap,
        ColumnGap = ColumnGap,
        ColumnGapIsNormal = ColumnGapIsNormal,
        GridTemplateColumns = GridTemplateColumns,
        GridTemplateRows = GridTemplateRows,
        GridTemplateAreas = GridTemplateAreas,
        GridAutoColumns = GridAutoColumns,
        GridAutoRows = GridAutoRows,
        GridAutoFlow = GridAutoFlow,
        GridRowStart = GridRowStart,
        GridRowEnd = GridRowEnd,
        GridColumnStart = GridColumnStart,
        GridColumnEnd = GridColumnEnd,
        JustifyItems = JustifyItems,
        JustifySelf = JustifySelf,
        BorderCollapse = BorderCollapse,
        BorderSpacingHorizontal = BorderSpacingHorizontal,
        BorderSpacingVertical = BorderSpacingVertical,
        TableLayout = TableLayout,
        CaptionSide = CaptionSide,
        EmptyCells = EmptyCells,
        ColumnSpan = ColumnSpan,
        RowSpan = RowSpan,
        Content = Content,
        ObjectFit = ObjectFit,
        ObjectPositionX = ObjectPositionX,
        ObjectPositionY = ObjectPositionY,
        AspectRatio = AspectRatio,
        TextOverflow = TextOverflow,
        LineClamp = LineClamp,
        WebkitLineClamp = WebkitLineClamp,
        WebkitBoxOrient = WebkitBoxOrient,
        BoxShadow = BoxShadow,
        TextShadow = TextShadow,
        TransitionProperty = TransitionProperty,
        TransitionDuration = TransitionDuration,
        TransitionTimingFunction = TransitionTimingFunction,
        TransitionDelay = TransitionDelay,
        AnimationName = AnimationName,
        AnimationDuration = AnimationDuration,
        AnimationTimingFunction = AnimationTimingFunction,
        AnimationIterationCount = AnimationIterationCount,
        AnimationDirection = AnimationDirection,
        AnimationFillMode = AnimationFillMode,
        AnimationPlayState = AnimationPlayState,
        AnimationDelay = AnimationDelay,
        CustomProperties = CustomProperties,
        Filter = Filter,
        BackdropFilter = BackdropFilter,
        MixBlendMode = MixBlendMode,
        Isolation = Isolation,
        ColumnCount = ColumnCount,
        ColumnWidth = ColumnWidth,
        ColumnFill = ColumnFill,
        ColumnSpanAll = ColumnSpanAll,
        ColumnRuleWidth = ColumnRuleWidth,
        ColumnRuleStyle = ColumnRuleStyle,
        ColumnRuleColor = ColumnRuleColor,
        BreakBefore = BreakBefore,
        BreakAfter = BreakAfter,
        BreakInside = BreakInside,
        Transform = Transform,
        TransformOriginX = TransformOriginX,
        TransformOriginY = TransformOriginY,
        TransformOriginZ = TransformOriginZ,
        Translate = Translate,
        Rotate = Rotate,
        Scale = Scale,
        Perspective = Perspective,
        PerspectiveOriginX = PerspectiveOriginX,
        PerspectiveOriginY = PerspectiveOriginY,
        TransformStyle = TransformStyle,
        BackfaceVisibility = BackfaceVisibility,
        Appearance = Appearance,
        UserSelect = UserSelect,
        PointerEvents = PointerEvents,
        ScrollBehavior = ScrollBehavior,
        ScrollSnapAxis = ScrollSnapAxis,
        ScrollSnapStrictness = ScrollSnapStrictness,
        ScrollSnapAlignBlock = ScrollSnapAlignBlock,
        ScrollSnapAlignInline = ScrollSnapAlignInline,
        ScrollSnapStop = ScrollSnapStop,
        ScrollPaddingTop = ScrollPaddingTop,
        ScrollPaddingRight = ScrollPaddingRight,
        ScrollPaddingBottom = ScrollPaddingBottom,
        ScrollPaddingLeft = ScrollPaddingLeft,
        ScrollMarginTop = ScrollMarginTop,
        ScrollMarginRight = ScrollMarginRight,
        ScrollMarginBottom = ScrollMarginBottom,
        ScrollMarginLeft = ScrollMarginLeft,
        ContainerType = ContainerType,
        ContainerName = ContainerName,
        Fill = Fill,
        Stroke = Stroke,
        StrokeWidth = StrokeWidth,
        StrokeLinecap = StrokeLinecap,
        StrokeLinejoin = StrokeLinejoin,
        StrokeDasharray = StrokeDasharray,
        FillOpacity = FillOpacity,
        StrokeOpacity = StrokeOpacity,
        FillRule = FillRule,
    };

    public StyleBuilder SetDisplay(Display value)
    {
        Display = value;
        return this;
    }

    public StyleBuilder SetPosition(Position value)
    {
        Position = value;
        return this;
    }

    public StyleBuilder SetFloat(Float value)
    {
        Float = value;
        return this;
    }

    public StyleBuilder SetClear(Clear value)
    {
        Clear = value;
        return this;
    }

    public StyleBuilder SetTop(LengthPercentageAuto value)
    {
        Top = value;
        return this;
    }

    public StyleBuilder SetRight(LengthPercentageAuto value)
    {
        Right = value;
        return this;
    }

    public StyleBuilder SetBottom(LengthPercentageAuto value)
    {
        Bottom = value;
        return this;
    }

    public StyleBuilder SetLeft(LengthPercentageAuto value)
    {
        Left = value;
        return this;
    }

    public StyleBuilder SetZIndex(int? value)
    {
        ZIndex = value;
        return this;
    }

    public StyleBuilder SetVisibility(Visibility value)
    {
        Visibility = value;
        return this;
    }

    public StyleBuilder SetOpacity(float value)
    {
        Opacity = value;
        return this;
    }

    public StyleBuilder SetOverflowX(Overflow value)
    {
        OverflowX = value;
        return this;
    }

    public StyleBuilder SetOverflowY(Overflow value)
    {
        OverflowY = value;
        return this;
    }

    public StyleBuilder SetBoxSizing(BoxSizing value)
    {
        BoxSizing = value;
        return this;
    }

    public StyleBuilder SetWidth(LengthPercentageAuto value)
    {
        Width = value;
        return this;
    }

    public StyleBuilder SetHeight(LengthPercentageAuto value)
    {
        Height = value;
        return this;
    }

    public StyleBuilder SetMinWidth(LengthPercentageAuto value)
    {
        MinWidth = value;
        return this;
    }

    public StyleBuilder SetMinHeight(LengthPercentageAuto value)
    {
        MinHeight = value;
        return this;
    }

    public StyleBuilder SetMaxWidth(MaxSize value)
    {
        MaxWidth = value;
        return this;
    }

    public StyleBuilder SetMaxHeight(MaxSize value)
    {
        MaxHeight = value;
        return this;
    }

    public StyleBuilder SetMarginTop(LengthPercentageAuto value)
    {
        MarginTop = value;
        return this;
    }

    public StyleBuilder SetMarginRight(LengthPercentageAuto value)
    {
        MarginRight = value;
        return this;
    }

    public StyleBuilder SetMarginBottom(LengthPercentageAuto value)
    {
        MarginBottom = value;
        return this;
    }

    public StyleBuilder SetMarginLeft(LengthPercentageAuto value)
    {
        MarginLeft = value;
        return this;
    }

    public StyleBuilder SetPaddingTop(LengthPercentage value)
    {
        PaddingTop = value;
        return this;
    }

    public StyleBuilder SetPaddingRight(LengthPercentage value)
    {
        PaddingRight = value;
        return this;
    }

    public StyleBuilder SetPaddingBottom(LengthPercentage value)
    {
        PaddingBottom = value;
        return this;
    }

    public StyleBuilder SetPaddingLeft(LengthPercentage value)
    {
        PaddingLeft = value;
        return this;
    }

    public StyleBuilder SetBorderTopWidth(float value)
    {
        BorderTopWidth = value;
        return this;
    }

    public StyleBuilder SetBorderRightWidth(float value)
    {
        BorderRightWidth = value;
        return this;
    }

    public StyleBuilder SetBorderBottomWidth(float value)
    {
        BorderBottomWidth = value;
        return this;
    }

    public StyleBuilder SetBorderLeftWidth(float value)
    {
        BorderLeftWidth = value;
        return this;
    }

    public StyleBuilder SetBorderTopStyle(BorderStyle value)
    {
        BorderTopStyle = value;
        return this;
    }

    public StyleBuilder SetBorderRightStyle(BorderStyle value)
    {
        BorderRightStyle = value;
        return this;
    }

    public StyleBuilder SetBorderBottomStyle(BorderStyle value)
    {
        BorderBottomStyle = value;
        return this;
    }

    public StyleBuilder SetBorderLeftStyle(BorderStyle value)
    {
        BorderLeftStyle = value;
        return this;
    }

    public StyleBuilder SetBorderTopColor(Color value)
    {
        BorderTopColor = value;
        return this;
    }

    public StyleBuilder SetBorderRightColor(Color value)
    {
        BorderRightColor = value;
        return this;
    }

    public StyleBuilder SetBorderBottomColor(Color value)
    {
        BorderBottomColor = value;
        return this;
    }

    public StyleBuilder SetBorderLeftColor(Color value)
    {
        BorderLeftColor = value;
        return this;
    }

    public StyleBuilder SetBorderTopLeftRadius(CornerRadius value)
    {
        BorderTopLeftRadius = value;
        return this;
    }

    public StyleBuilder SetBorderTopRightRadius(CornerRadius value)
    {
        BorderTopRightRadius = value;
        return this;
    }

    public StyleBuilder SetBorderBottomRightRadius(CornerRadius value)
    {
        BorderBottomRightRadius = value;
        return this;
    }

    public StyleBuilder SetBorderBottomLeftRadius(CornerRadius value)
    {
        BorderBottomLeftRadius = value;
        return this;
    }

    public StyleBuilder SetOutlineWidth(float value)
    {
        OutlineWidth = value;
        return this;
    }

    public StyleBuilder SetOutlineStyle(OutlineStyle value)
    {
        OutlineStyle = value;
        return this;
    }

    public StyleBuilder SetOutlineColor(Color value)
    {
        OutlineColor = value;
        return this;
    }

    public StyleBuilder SetOutlineOffset(float value)
    {
        OutlineOffset = value;
        return this;
    }

    public StyleBuilder SetCursor(Cursor value)
    {
        Cursor = value;
        return this;
    }

    public StyleBuilder SetFontFamily(IReadOnlyList<string> value)
    {
        FontFamily = value;
        return this;
    }

    public StyleBuilder SetFontSize(float value)
    {
        FontSize = value;
        return this;
    }

    public StyleBuilder SetFontWeight(int value)
    {
        FontWeight = value;
        return this;
    }

    public StyleBuilder SetFontStyle(FontStyle value)
    {
        FontStyle = value;
        return this;
    }

    public StyleBuilder SetFontStretch(float value)
    {
        FontStretch = value;
        return this;
    }

    public StyleBuilder SetFontVariantCaps(FontVariantCaps value)
    {
        FontVariantCaps = value;
        return this;
    }

    public StyleBuilder SetFontVariantNumeric(FontVariantNumeric value)
    {
        FontVariantNumeric = value;
        return this;
    }

    public StyleBuilder SetFontVariantLigatures(FontVariantLigatures value)
    {
        FontVariantLigatures = value;
        return this;
    }

    public StyleBuilder SetFontFeatureSettings(IReadOnlyList<FontFeatureSetting> value)
    {
        FontFeatureSettings = value;
        return this;
    }

    public StyleBuilder SetFontKerning(FontKerning value)
    {
        FontKerning = value;
        return this;
    }

    public StyleBuilder SetLineHeight(LineHeight value)
    {
        LineHeight = value;
        return this;
    }

    public StyleBuilder SetColor(Color value)
    {
        Color = value;
        return this;
    }

    public StyleBuilder SetTextAlign(TextAlign value)
    {
        TextAlign = value;
        return this;
    }

    public StyleBuilder SetTextDecorationLine(TextDecorationLine value)
    {
        TextDecorationLine = value;
        return this;
    }

    public StyleBuilder SetTextDecorationColor(Color value)
    {
        TextDecorationColor = value;
        return this;
    }

    public StyleBuilder SetTextDecorationStyle(TextDecorationStyle value)
    {
        TextDecorationStyle = value;
        return this;
    }

    public StyleBuilder SetTextTransform(TextTransform value)
    {
        TextTransform = value;
        return this;
    }

    public StyleBuilder SetTextIndent(LengthPercentage value)
    {
        TextIndent = value;
        return this;
    }

    public StyleBuilder SetWhiteSpaceCollapse(WhiteSpaceCollapse value)
    {
        WhiteSpaceCollapse = value;
        return this;
    }

    public StyleBuilder SetTextWrapMode(TextWrapMode value)
    {
        TextWrapMode = value;
        return this;
    }

    public StyleBuilder SetWordBreak(WordBreak value)
    {
        WordBreak = value;
        return this;
    }

    public StyleBuilder SetOverflowWrap(OverflowWrap value)
    {
        OverflowWrap = value;
        return this;
    }

    public StyleBuilder SetLetterSpacing(float value)
    {
        LetterSpacing = value;
        return this;
    }

    public StyleBuilder SetWordSpacing(float value)
    {
        WordSpacing = value;
        return this;
    }

    public StyleBuilder SetVerticalAlign(VerticalAlign value)
    {
        VerticalAlign = value;
        return this;
    }

    public StyleBuilder SetDirection(Direction value)
    {
        Direction = value;
        return this;
    }

    public StyleBuilder SetUnicodeBidi(UnicodeBidi value)
    {
        UnicodeBidi = value;
        return this;
    }

    public StyleBuilder SetWritingMode(WritingMode value)
    {
        WritingMode = value;
        return this;
    }

    public StyleBuilder SetTextOrientation(TextOrientation value)
    {
        TextOrientation = value;
        return this;
    }

    public StyleBuilder SetBackgroundColor(Color value)
    {
        BackgroundColor = value;
        return this;
    }

    public StyleBuilder SetBackgroundLayers(IReadOnlyList<BackgroundLayer> value)
    {
        BackgroundLayers = value;
        return this;
    }

    public StyleBuilder SetClipPath(ClipPath? value)
    {
        ClipPath = value;
        return this;
    }

    public StyleBuilder SetMaskLayers(IReadOnlyList<MaskLayer> value)
    {
        MaskLayers = value;
        return this;
    }

    public StyleBuilder SetListStyleType(ListStyleType value)
    {
        ListStyleType = value;
        return this;
    }

    public StyleBuilder SetListStylePosition(ListStylePosition value)
    {
        ListStylePosition = value;
        return this;
    }

    public StyleBuilder SetListStyleImage(StyleImage? value)
    {
        ListStyleImage = value;
        return this;
    }

    public StyleBuilder SetCounterReset(IReadOnlyList<CounterChange> value)
    {
        CounterReset = value;
        return this;
    }

    public StyleBuilder SetCounterIncrement(IReadOnlyList<CounterChange> value)
    {
        CounterIncrement = value;
        return this;
    }

    public StyleBuilder SetCounterSet(IReadOnlyList<CounterChange> value)
    {
        CounterSet = value;
        return this;
    }

    public StyleBuilder SetQuotes(IReadOnlyList<string>? value)
    {
        Quotes = value;
        return this;
    }

    public StyleBuilder SetFlexDirection(FlexDirection value)
    {
        FlexDirection = value;
        return this;
    }

    public StyleBuilder SetFlexWrap(FlexWrap value)
    {
        FlexWrap = value;
        return this;
    }

    public StyleBuilder SetJustifyContent(JustifyContent value)
    {
        JustifyContent = value;
        return this;
    }

    public StyleBuilder SetAlignItems(AlignItems value)
    {
        AlignItems = value;
        return this;
    }

    public StyleBuilder SetAlignSelf(AlignSelf value)
    {
        AlignSelf = value;
        return this;
    }

    public StyleBuilder SetAlignContent(AlignContent value)
    {
        AlignContent = value;
        return this;
    }

    public StyleBuilder SetFlexGrow(float value)
    {
        FlexGrow = value;
        return this;
    }

    public StyleBuilder SetFlexShrink(float value)
    {
        FlexShrink = value;
        return this;
    }

    public StyleBuilder SetFlexBasis(LengthPercentageAuto value)
    {
        FlexBasis = value;
        return this;
    }

    public StyleBuilder SetOrder(int value)
    {
        Order = value;
        return this;
    }

    public StyleBuilder SetRowGap(LengthPercentage value)
    {
        RowGap = value;
        return this;
    }

    public StyleBuilder SetColumnGap(LengthPercentage value)
    {
        ColumnGap = value;
        return this;
    }

    public StyleBuilder SetColumnGapIsNormal(bool value)
    {
        ColumnGapIsNormal = value;
        return this;
    }

    public StyleBuilder SetGridTemplateColumns(GridTrackList value)
    {
        GridTemplateColumns = value;
        return this;
    }

    public StyleBuilder SetGridTemplateRows(GridTrackList value)
    {
        GridTemplateRows = value;
        return this;
    }

    public StyleBuilder SetGridTemplateAreas(GridTemplateAreas? value)
    {
        GridTemplateAreas = value;
        return this;
    }

    public StyleBuilder SetGridAutoColumns(GridTrackList value)
    {
        GridAutoColumns = value;
        return this;
    }

    public StyleBuilder SetGridAutoRows(GridTrackList value)
    {
        GridAutoRows = value;
        return this;
    }

    public StyleBuilder SetGridAutoFlow(GridAutoFlow value)
    {
        GridAutoFlow = value;
        return this;
    }

    public StyleBuilder SetGridRowStart(GridLine value)
    {
        GridRowStart = value;
        return this;
    }

    public StyleBuilder SetGridRowEnd(GridLine value)
    {
        GridRowEnd = value;
        return this;
    }

    public StyleBuilder SetGridColumnStart(GridLine value)
    {
        GridColumnStart = value;
        return this;
    }

    public StyleBuilder SetGridColumnEnd(GridLine value)
    {
        GridColumnEnd = value;
        return this;
    }

    public StyleBuilder SetJustifyItems(JustifyItems value)
    {
        JustifyItems = value;
        return this;
    }

    public StyleBuilder SetJustifySelf(JustifySelf value)
    {
        JustifySelf = value;
        return this;
    }

    public StyleBuilder SetBorderCollapse(BorderCollapse value)
    {
        BorderCollapse = value;
        return this;
    }

    public StyleBuilder SetBorderSpacingHorizontal(float value)
    {
        BorderSpacingHorizontal = value;
        return this;
    }

    public StyleBuilder SetBorderSpacingVertical(float value)
    {
        BorderSpacingVertical = value;
        return this;
    }

    public StyleBuilder SetTableLayout(TableLayout value)
    {
        TableLayout = value;
        return this;
    }

    public StyleBuilder SetCaptionSide(CaptionSide value)
    {
        CaptionSide = value;
        return this;
    }

    public StyleBuilder SetEmptyCells(EmptyCells value)
    {
        EmptyCells = value;
        return this;
    }

    public StyleBuilder SetColumnSpan(int value)
    {
        ColumnSpan = value;
        return this;
    }

    public StyleBuilder SetRowSpan(int value)
    {
        RowSpan = value;
        return this;
    }

    public StyleBuilder SetContent(IReadOnlyList<ContentItem>? value)
    {
        Content = value;
        return this;
    }

    public StyleBuilder SetObjectFit(ObjectFit value)
    {
        ObjectFit = value;
        return this;
    }

    public StyleBuilder SetObjectPositionX(LengthPercentage value)
    {
        ObjectPositionX = value;
        return this;
    }

    public StyleBuilder SetObjectPositionY(LengthPercentage value)
    {
        ObjectPositionY = value;
        return this;
    }

    public StyleBuilder SetAspectRatio(AspectRatio value)
    {
        AspectRatio = value;
        return this;
    }

    public StyleBuilder SetTextOverflow(TextOverflow value)
    {
        TextOverflow = value;
        return this;
    }

    public StyleBuilder SetLineClamp(int? value)
    {
        LineClamp = value;
        return this;
    }

    public StyleBuilder SetWebkitLineClamp(int? value)
    {
        WebkitLineClamp = value;
        return this;
    }

    public StyleBuilder SetWebkitBoxOrient(BoxOrient value)
    {
        WebkitBoxOrient = value;
        return this;
    }

    public StyleBuilder SetBoxShadow(IReadOnlyList<Shadow> value)
    {
        BoxShadow = value;
        return this;
    }

    public StyleBuilder SetTextShadow(IReadOnlyList<Shadow> value)
    {
        TextShadow = value;
        return this;
    }

    public StyleBuilder SetTransitionProperty(IReadOnlyList<string> value)
    {
        TransitionProperty = value;
        return this;
    }

    public StyleBuilder SetTransitionDuration(IReadOnlyList<float> value)
    {
        TransitionDuration = value;
        return this;
    }

    public StyleBuilder SetTransitionTimingFunction(IReadOnlyList<EasingFunction> value)
    {
        TransitionTimingFunction = value;
        return this;
    }

    public StyleBuilder SetTransitionDelay(IReadOnlyList<float> value)
    {
        TransitionDelay = value;
        return this;
    }

    public StyleBuilder SetAnimationName(IReadOnlyList<string?> value)
    {
        AnimationName = value;
        return this;
    }

    public StyleBuilder SetAnimationDuration(IReadOnlyList<float> value)
    {
        AnimationDuration = value;
        return this;
    }

    public StyleBuilder SetAnimationTimingFunction(IReadOnlyList<EasingFunction> value)
    {
        AnimationTimingFunction = value;
        return this;
    }

    public StyleBuilder SetAnimationIterationCount(IReadOnlyList<float> value)
    {
        AnimationIterationCount = value;
        return this;
    }

    public StyleBuilder SetAnimationDirection(IReadOnlyList<AnimationDirection> value)
    {
        AnimationDirection = value;
        return this;
    }

    public StyleBuilder SetAnimationFillMode(IReadOnlyList<AnimationFillMode> value)
    {
        AnimationFillMode = value;
        return this;
    }

    public StyleBuilder SetAnimationPlayState(IReadOnlyList<AnimationPlayState> value)
    {
        AnimationPlayState = value;
        return this;
    }

    public StyleBuilder SetAnimationDelay(IReadOnlyList<float> value)
    {
        AnimationDelay = value;
        return this;
    }

    public StyleBuilder SetCustomProperties(IReadOnlyDictionary<string, string> value)
    {
        CustomProperties = value;
        return this;
    }

    public StyleBuilder SetFilter(IReadOnlyList<FilterFunction> value)
    {
        Filter = value;
        return this;
    }

    public StyleBuilder SetBackdropFilter(IReadOnlyList<FilterFunction> value)
    {
        BackdropFilter = value;
        return this;
    }

    public StyleBuilder SetMixBlendMode(BlendMode value)
    {
        MixBlendMode = value;
        return this;
    }

    public StyleBuilder SetIsolation(Isolation value)
    {
        Isolation = value;
        return this;
    }

    public StyleBuilder SetColumnCount(int? value)
    {
        ColumnCount = value;
        return this;
    }

    public StyleBuilder SetColumnWidth(float? value)
    {
        ColumnWidth = value;
        return this;
    }

    public StyleBuilder SetColumnFill(ColumnFill value)
    {
        ColumnFill = value;
        return this;
    }

    public StyleBuilder SetColumnSpanAll(bool value)
    {
        ColumnSpanAll = value;
        return this;
    }

    public StyleBuilder SetColumnRuleWidth(float value)
    {
        ColumnRuleWidth = value;
        return this;
    }

    public StyleBuilder SetColumnRuleStyle(BorderStyle value)
    {
        ColumnRuleStyle = value;
        return this;
    }

    public StyleBuilder SetColumnRuleColor(Color value)
    {
        ColumnRuleColor = value;
        return this;
    }

    public StyleBuilder SetBreakBefore(BreakBetween value)
    {
        BreakBefore = value;
        return this;
    }

    public StyleBuilder SetBreakAfter(BreakBetween value)
    {
        BreakAfter = value;
        return this;
    }

    public StyleBuilder SetBreakInside(BreakInside value)
    {
        BreakInside = value;
        return this;
    }

    public StyleBuilder SetTransform(IReadOnlyList<TransformFunction> value)
    {
        Transform = value;
        return this;
    }

    public StyleBuilder SetTransformOriginX(LengthPercentage value)
    {
        TransformOriginX = value;
        return this;
    }

    public StyleBuilder SetTransformOriginY(LengthPercentage value)
    {
        TransformOriginY = value;
        return this;
    }

    public StyleBuilder SetTransformOriginZ(float value)
    {
        TransformOriginZ = value;
        return this;
    }

    public StyleBuilder SetTranslate(TranslateTransform? value)
    {
        Translate = value;
        return this;
    }

    public StyleBuilder SetRotate(RotateTransform? value)
    {
        Rotate = value;
        return this;
    }

    public StyleBuilder SetScale(ScaleTransform? value)
    {
        Scale = value;
        return this;
    }

    public StyleBuilder SetPerspective(float? value)
    {
        Perspective = value;
        return this;
    }

    public StyleBuilder SetPerspectiveOriginX(LengthPercentage value)
    {
        PerspectiveOriginX = value;
        return this;
    }

    public StyleBuilder SetPerspectiveOriginY(LengthPercentage value)
    {
        PerspectiveOriginY = value;
        return this;
    }

    public StyleBuilder SetTransformStyle(TransformStyle value)
    {
        TransformStyle = value;
        return this;
    }

    public StyleBuilder SetBackfaceVisibility(BackfaceVisibility value)
    {
        BackfaceVisibility = value;
        return this;
    }

    public StyleBuilder SetAppearance(Appearance value)
    {
        Appearance = value;
        return this;
    }

    public StyleBuilder SetUserSelect(UserSelect value)
    {
        UserSelect = value;
        return this;
    }

    public StyleBuilder SetPointerEvents(PointerEvents value)
    {
        PointerEvents = value;
        return this;
    }

    public StyleBuilder SetScrollBehavior(ScrollBehavior value)
    {
        ScrollBehavior = value;
        return this;
    }

    public StyleBuilder SetScrollSnapAxis(ScrollSnapAxis value)
    {
        ScrollSnapAxis = value;
        return this;
    }

    public StyleBuilder SetScrollSnapStrictness(ScrollSnapStrictness value)
    {
        ScrollSnapStrictness = value;
        return this;
    }

    public StyleBuilder SetScrollSnapAlignBlock(ScrollSnapAlign value)
    {
        ScrollSnapAlignBlock = value;
        return this;
    }

    public StyleBuilder SetScrollSnapAlignInline(ScrollSnapAlign value)
    {
        ScrollSnapAlignInline = value;
        return this;
    }

    public StyleBuilder SetScrollSnapStop(ScrollSnapStop value)
    {
        ScrollSnapStop = value;
        return this;
    }

    public StyleBuilder SetScrollPaddingTop(LengthPercentage value)
    {
        ScrollPaddingTop = value;
        return this;
    }

    public StyleBuilder SetScrollPaddingRight(LengthPercentage value)
    {
        ScrollPaddingRight = value;
        return this;
    }

    public StyleBuilder SetScrollPaddingBottom(LengthPercentage value)
    {
        ScrollPaddingBottom = value;
        return this;
    }

    public StyleBuilder SetScrollPaddingLeft(LengthPercentage value)
    {
        ScrollPaddingLeft = value;
        return this;
    }

    public StyleBuilder SetScrollMarginTop(float value)
    {
        ScrollMarginTop = value;
        return this;
    }

    public StyleBuilder SetScrollMarginRight(float value)
    {
        ScrollMarginRight = value;
        return this;
    }

    public StyleBuilder SetScrollMarginBottom(float value)
    {
        ScrollMarginBottom = value;
        return this;
    }

    public StyleBuilder SetScrollMarginLeft(float value)
    {
        ScrollMarginLeft = value;
        return this;
    }

    public StyleBuilder SetContainerType(ContainerType value)
    {
        ContainerType = value;
        return this;
    }

    public StyleBuilder SetContainerName(IReadOnlyList<string> value)
    {
        ContainerName = value;
        return this;
    }

    public StyleBuilder SetFill(SvgPaint value)
    {
        Fill = value;
        return this;
    }

    public StyleBuilder SetStroke(SvgPaint value)
    {
        Stroke = value;
        return this;
    }

    public StyleBuilder SetStrokeWidth(float value)
    {
        StrokeWidth = value;
        return this;
    }

    public StyleBuilder SetStrokeLinecap(StrokeLinecap value)
    {
        StrokeLinecap = value;
        return this;
    }

    public StyleBuilder SetStrokeLinejoin(StrokeLinejoin value)
    {
        StrokeLinejoin = value;
        return this;
    }

    public StyleBuilder SetStrokeDasharray(string? value)
    {
        StrokeDasharray = value;
        return this;
    }

    public StyleBuilder SetFillOpacity(float value)
    {
        FillOpacity = value;
        return this;
    }

    public StyleBuilder SetStrokeOpacity(float value)
    {
        StrokeOpacity = value;
        return this;
    }

    public StyleBuilder SetFillRule(FillRule value)
    {
        FillRule = value;
        return this;
    }
}
