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
    private static readonly IReadOnlyDictionary<string, string> NoCustomProperties = new Dictionary<string, string>();

    // Compared by content (not by list reference), so identical styles compare equal and can be shared.
    private FamilyList _fontFamily = new(["serif"]);
    private ShadowList _boxShadow = new([]);
    private ShadowList _textShadow = new([]);
    private CustomPropertyMap _customProperties = new(NoCustomProperties);
    private LayerList _backgroundLayers = new([BackgroundLayer.Initial]);
    private ValueList<MaskLayer> _maskLayers = new([MaskLayer.Initial]);
    private TransformList _transform = new([]);
    private FilterList _filter = new([]);
    private FilterList _backdropFilter = new([]);
    private FeatureList _fontFeatureSettings = new([]);
    private ValueList<string> _transitionProperty = new(["all"]);
    private ValueList<CounterChange> _counterReset = new([]);
    private ValueList<CounterChange> _counterIncrement = new([]);
    private ValueList<CounterChange> _counterSet = new([]);
    private ValueList<string>? _quotes;
    private ValueList<ContentItem>? _content;

    // container-type and container-name in one field, null for the initial values (normal, none): every style, and every
    // copy the cascade makes of it, grows by one reference only.
    private ContainerData? _container;
    private ValueList<float> _transitionDuration = new([0f]);
    private ValueList<EasingFunction> _transitionTimingFunction = new([EasingFunction.Ease]);
    private ValueList<float> _transitionDelay = new([0f]);
    private ValueList<string?> _animationName = new([null]);
    private ValueList<float> _animationDuration = new([0f]);
    private ValueList<EasingFunction> _animationTimingFunction = new([EasingFunction.Ease]);
    private ValueList<float> _animationIterationCount = new([1f]);
    private ValueList<AnimationDirection> _animationDirection = new([Css.AnimationDirection.Normal]);
    private ValueList<AnimationFillMode> _animationFillMode = new([Css.AnimationFillMode.None]);
    private ValueList<AnimationPlayState> _animationPlayState = new([Css.AnimationPlayState.Running]);
    private ValueList<float> _animationDelay = new([0f]);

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
            WritingMode = parent.WritingMode,
            TextOrientation = parent.TextOrientation,
            ListStyleType = parent.ListStyleType,
            ListStylePosition = parent.ListStylePosition,
            ListStyleImage = parent.ListStyleImage,
            Quotes = parent.Quotes,
            BorderCollapse = parent.BorderCollapse,
            BorderSpacingHorizontal = parent.BorderSpacingHorizontal,
            BorderSpacingVertical = parent.BorderSpacingVertical,
            CaptionSide = parent.CaptionSide,
            EmptyCells = parent.EmptyCells,
            TextShadow = parent.TextShadow,
            CustomProperties = parent.CustomProperties,
            Cursor = parent.Cursor,
            UserSelect = parent.UserSelect,
            PointerEvents = parent.PointerEvents,
            Fill = parent.Fill,
            Stroke = parent.Stroke,
            StrokeWidth = parent.StrokeWidth,
            StrokeLinecap = parent.StrokeLinecap,
            StrokeLinejoin = parent.StrokeLinejoin,
            StrokeDasharray = parent.StrokeDasharray,
            FillOpacity = parent.FillOpacity,
            StrokeOpacity = parent.StrokeOpacity,
            FillRule = parent.FillRule,
        };
    }

    /// <summary>True for the inherited properties; the same set <see cref="InheritFrom"/> copies.</summary>
    public static bool IsInherited(PropertyId property) => property switch
    {
        PropertyId.Visibility or PropertyId.FontFamily or PropertyId.FontSize or PropertyId.FontWeight or PropertyId.FontStyle
            or PropertyId.LineHeight or PropertyId.Color or PropertyId.TextAlign or PropertyId.TextTransform
            or PropertyId.TextIndent or PropertyId.WhiteSpaceCollapse or PropertyId.TextWrapMode or PropertyId.WordBreak
            or PropertyId.OverflowWrap or PropertyId.LetterSpacing or PropertyId.WordSpacing or PropertyId.Direction
            or PropertyId.ListStyleType or PropertyId.ListStylePosition or PropertyId.ListStyleImage or PropertyId.Quotes
            or PropertyId.BorderCollapse
            or PropertyId.BorderSpacing or PropertyId.CaptionSide or PropertyId.EmptyCells
            or PropertyId.TextShadow or PropertyId.Cursor
            or PropertyId.FontStretch or PropertyId.FontVariantCaps or PropertyId.FontVariantNumeric
            or PropertyId.FontVariantLigatures or PropertyId.FontFeatureSettings or PropertyId.FontKerning
            or PropertyId.UserSelect or PropertyId.PointerEvents
            or PropertyId.Fill or PropertyId.Stroke or PropertyId.StrokeWidth or PropertyId.StrokeLinecap
            or PropertyId.StrokeLinejoin or PropertyId.StrokeDasharray or PropertyId.FillOpacity or PropertyId.StrokeOpacity
            or PropertyId.FillRule or PropertyId.WritingMode or PropertyId.TextOrientation => true,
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

    // Outline (CSS UI 4, §5)

    /// <summary>0 if the outline style is none.</summary>
    public float OutlineWidth { get; init; }
    public OutlineStyle OutlineStyle { get; init; }
    public Color OutlineColor { get; init; } = Black;

    /// <summary>The gap between the border box and the outline; may be negative.</summary>
    public float OutlineOffset { get; init; }

    // User interface

    /// <summary>The cursor keyword; url() cursors compute to their fallback keyword.</summary>
    public Cursor Cursor { get; init; }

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

    /// <summary>Not inherited; how an inline box takes part in the bidi algorithm (CSS Writing Modes 3 §2.2).</summary>
    public UnicodeBidi UnicodeBidi { get; init; }

    /// <summary>Inherited; the block flow direction and the orientation of lines (CSS Writing Modes 4 §3.1).</summary>
    public WritingMode WritingMode { get; init; }

    /// <summary>Inherited; the orientation of the characters in a vertical line (CSS Writing Modes 4 §5.1).</summary>
    public TextOrientation TextOrientation { get; init; }

    /// <summary>True for vertical-rl, vertical-lr, sideways-rl and sideways-lr: lines run top to bottom.</summary>
    public bool IsVerticalWritingMode => WritingMode != WritingMode.HorizontalTb;

    // Backgrounds
    public Color BackgroundColor { get; init; }

    /// <summary>
    /// The background layers, top first (as written in CSS), at least one. There are as many layers as background-image
    /// values; the other background longhands repeat their lists to that count. Compared by content.
    /// </summary>
    public IReadOnlyList<BackgroundLayer> BackgroundLayers
    {
        get => _backgroundLayers.Items;
        init => _backgroundLayers = value is null ? throw new ArgumentNullException(nameof(value))
            : value.Count == 0 ? throw new ArgumentException("A style has at least one background layer.", nameof(value))
            : new LayerList(value);
    }

    // Clipping and masking (CSS Masking 1)

    /// <summary>clip-path; null = none.</summary>
    public ClipPath? ClipPath { get; init; }

    /// <summary>
    /// The mask layers, top first (as written in CSS), at least one: as many as mask-image values, the other mask longhands
    /// repeat their lists to that count. Compared by content.
    /// </summary>
    public IReadOnlyList<MaskLayer> MaskLayers
    {
        get => _maskLayers.Items;
        init => _maskLayers = value is null ? throw new ArgumentNullException(nameof(value))
            : value.Count == 0 ? throw new ArgumentException("A style has at least one mask layer.", nameof(value))
            : new ValueList<MaskLayer>(value);
    }

    /// <summary>True when a mask layer has an image: the element is painted through its mask.</summary>
    public bool HasMask => _maskLayers.Items.Any(layer => layer.Image is not null);

    // Lists
    public ListStyleType ListStyleType { get; init; } = ListStyleType.Disc;
    public ListStylePosition ListStylePosition { get; init; }

    /// <summary>list-style-image (#1237): a url() or a gradient; null = none. Inherited.</summary>
    public StyleImage? ListStyleImage { get; init; }

    // Counters (CSS Lists 3, §4; not inherited): the changes as written, empty = none.

    public IReadOnlyList<CounterChange> CounterReset
    {
        get => _counterReset.Items;
        init => _counterReset = new(value);
    }

    public IReadOnlyList<CounterChange> CounterIncrement
    {
        get => _counterIncrement.Items;
        init => _counterIncrement = new(value);
    }

    public IReadOnlyList<CounterChange> CounterSet
    {
        get => _counterSet.Items;
        init => _counterSet = new(value);
    }

    /// <summary>quotes (CSS Generated Content 3, §2): open and close strings in pairs, outermost first; empty = none; null = auto
    /// (from the content language). Inherited.</summary>
    public IReadOnlyList<string>? Quotes
    {
        get => _quotes?.Items;
        init => _quotes = value is null ? null : new(value);
    }

    // Flexbox
    public FlexDirection FlexDirection { get; init; }
    public FlexWrap FlexWrap { get; init; }
    public JustifyContent JustifyContent { get; init; } = JustifyContent.Normal;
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

    /// <summary>True if column-gap is normal: 0 in flex and grid, 1em in a multi-column container (CSS Box Alignment 3, 8.1).</summary>
    public bool ColumnGapIsNormal { get; init; } = true;

    // Grid (CSS Grid Layout 1); RowGap and ColumnGap above are the grid's gutters too
    public GridTrackList GridTemplateColumns { get; init; } = GridTrackList.None;
    public GridTrackList GridTemplateRows { get; init; } = GridTrackList.None;

    /// <summary>Null = none.</summary>
    public GridTemplateAreas? GridTemplateAreas { get; init; }

    /// <summary>The sizes of implicit tracks: one plain group, never empty.</summary>
    public GridTrackList GridAutoColumns { get; init; } = GridTrackList.Auto;
    public GridTrackList GridAutoRows { get; init; } = GridTrackList.Auto;
    public GridAutoFlow GridAutoFlow { get; init; }
    public GridLine GridRowStart { get; init; }
    public GridLine GridRowEnd { get; init; }
    public GridLine GridColumnStart { get; init; }
    public GridLine GridColumnEnd { get; init; }
    public JustifyItems JustifyItems { get; init; }
    public JustifySelf JustifySelf { get; init; }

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

    /// <summary>
    /// The content items (strings, counter(), counters() and quotes, #1237); empty = none, null = normal. Only on
    /// pseudo-element styles (::before, ::after, ::marker); ::before and ::after without content get no style at all.
    /// </summary>
    public IReadOnlyList<ContentItem>? Content
    {
        get => _content?.Items;
        init => _content = value is null ? null : new(value);
    }

    // Replaced elements
    public ObjectFit ObjectFit { get; init; }

    /// <summary>object-position, against the free space of the content box; initial 50% 50%.</summary>
    public LengthPercentage ObjectPositionX { get; init; } = new(50, true);
    public LengthPercentage ObjectPositionY { get; init; } = new(50, true);

    // Sizing and text overflow
    public AspectRatio AspectRatio { get; init; }
    public TextOverflow TextOverflow { get; init; }

    /// <summary>line-clamp (CSS Overflow 4 §4.3, the integer form): the lines a block container shows; null = none.</summary>
    public int? LineClamp { get; init; }

    /// <summary>
    /// -webkit-line-clamp: the legacy form of line-clamp; null = none. It applies only to a <see cref="Display.WebkitBox"/>
    /// box with -webkit-box-orient: vertical (<see cref="EffectiveLineClamp"/>).
    /// </summary>
    public int? WebkitLineClamp { get; init; }

    /// <summary>-webkit-box-orient: horizontal (initial) or vertical.</summary>
    public BoxOrient WebkitBoxOrient { get; init; }

    /// <summary>
    /// The lines the box is clamped to: line-clamp, else -webkit-line-clamp on a display: -webkit-box or -webkit-inline-box
    /// with -webkit-box-orient: vertical, as browsers implement it; null for no clamp.
    /// </summary>
    public int? EffectiveLineClamp => LineClamp ?? (Display.WebkitBox && WebkitBoxOrient == BoxOrient.Vertical ? WebkitLineClamp : null);

    // Shadows

    /// <summary>box-shadow, first shadow on top; empty = none. Colours are resolved, currentcolor against this element's color.</summary>
    public IReadOnlyList<Shadow> BoxShadow
    {
        get => _boxShadow.Items;
        init => _boxShadow = new ShadowList(value ?? throw new ArgumentNullException(nameof(value)));
    }

    /// <summary>text-shadow (inherited), first shadow on top; empty = none. Spread is 0 and Inset false.</summary>
    public IReadOnlyList<Shadow> TextShadow
    {
        get => _textShadow.Items;
        init => _textShadow = new ShadowList(value ?? throw new ArgumentNullException(nameof(value)));
    }

    private readonly struct ShadowList(IReadOnlyList<Shadow> items) : IEquatable<ShadowList>
    {
        public IReadOnlyList<Shadow> Items { get; } = items;

        public bool Equals(ShadowList other) => ReferenceEquals(Items, other.Items) || Items.SequenceEqual(other.Items);

        public override bool Equals(object? obj) => obj is ShadowList other && Equals(other);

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

    // Transitions and animations (CSS Transitions 1, CSS Animations 1; not inherited). Each is the list as written, one item
    // per comma-separated entry; the lists are not repeated or cut to the length of transition-property or animation-name,
    // that is done where they are used (CSS Animations 1, §4.2). Times are in milliseconds.

    /// <summary>transition-property: lower-case property names or "all"; empty = none.</summary>
    public IReadOnlyList<string> TransitionProperty
    {
        get => _transitionProperty.Items;
        init => _transitionProperty = new(value);
    }

    public IReadOnlyList<float> TransitionDuration
    {
        get => _transitionDuration.Items;
        init => _transitionDuration = new(value);
    }

    public IReadOnlyList<EasingFunction> TransitionTimingFunction
    {
        get => _transitionTimingFunction.Items;
        init => _transitionTimingFunction = new(value);
    }

    /// <summary>transition-delay; negative delays start the transition part-way through.</summary>
    public IReadOnlyList<float> TransitionDelay
    {
        get => _transitionDelay.Items;
        init => _transitionDelay = new(value);
    }

    /// <summary>animation-name: the keyframes names as written (case-sensitive); null for an entry "none".</summary>
    public IReadOnlyList<string?> AnimationName
    {
        get => _animationName.Items;
        init => _animationName = new(value);
    }

    public IReadOnlyList<float> AnimationDuration
    {
        get => _animationDuration.Items;
        init => _animationDuration = new(value);
    }

    public IReadOnlyList<EasingFunction> AnimationTimingFunction
    {
        get => _animationTimingFunction.Items;
        init => _animationTimingFunction = new(value);
    }

    /// <summary>animation-iteration-count; infinite is <see cref="float.PositiveInfinity"/>.</summary>
    public IReadOnlyList<float> AnimationIterationCount
    {
        get => _animationIterationCount.Items;
        init => _animationIterationCount = new(value);
    }

    public IReadOnlyList<AnimationDirection> AnimationDirection
    {
        get => _animationDirection.Items;
        init => _animationDirection = new(value);
    }

    public IReadOnlyList<AnimationFillMode> AnimationFillMode
    {
        get => _animationFillMode.Items;
        init => _animationFillMode = new(value);
    }

    public IReadOnlyList<AnimationPlayState> AnimationPlayState
    {
        get => _animationPlayState.Items;
        init => _animationPlayState = new(value);
    }

    public IReadOnlyList<float> AnimationDelay
    {
        get => _animationDelay.Items;
        init => _animationDelay = new(value);
    }

    // Compared by content, like the other lists.
    private readonly struct ValueList<T>(IReadOnlyList<T> items) : IEquatable<ValueList<T>>
    {
        public IReadOnlyList<T> Items { get; } = items ?? throw new ArgumentNullException(nameof(items));

        public bool Equals(ValueList<T> other) => ReferenceEquals(Items, other.Items) || Items.SequenceEqual(other.Items);

        public override bool Equals(object? obj) => obj is ValueList<T> other && Equals(other);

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

    // Custom properties

    /// <summary>
    /// The custom properties (<c>--*</c>) by name, with var() substituted, as token text; inherited. Empty (and shared)
    /// when no custom property is set. Compared by content.
    /// </summary>
    public IReadOnlyDictionary<string, string> CustomProperties
    {
        get => _customProperties.Items;
        init => _customProperties = new CustomPropertyMap(value ?? throw new ArgumentNullException(nameof(value)));
    }

    private readonly struct LayerList(IReadOnlyList<BackgroundLayer> items) : IEquatable<LayerList>
    {
        public IReadOnlyList<BackgroundLayer> Items { get; } = items;

        public bool Equals(LayerList other) => ReferenceEquals(Items, other.Items) || Items.SequenceEqual(other.Items);

        public override bool Equals(object? obj) => obj is LayerList other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Items.Count, Items[0]);
    }

    // Filter effects and compositing (#1238)

    /// <summary>filter: the functions in the order written; empty = none (also for a url() reference, Filter Effects 1, §5).</summary>
    public IReadOnlyList<FilterFunction> Filter
    {
        get => _filter.Items;
        init => _filter = new FilterList(value ?? throw new ArgumentNullException(nameof(value)));
    }

    /// <summary>backdrop-filter: the functions in the order written; empty = none.</summary>
    public IReadOnlyList<FilterFunction> BackdropFilter
    {
        get => _backdropFilter.Items;
        init => _backdropFilter = new FilterList(value ?? throw new ArgumentNullException(nameof(value)));
    }

    public BlendMode MixBlendMode { get; init; }

    public Isolation Isolation { get; init; }

    // Multi-column layout (CSS Multicol 1, ticket #1241)

    /// <summary>column-count: null = auto.</summary>
    public int? ColumnCount { get; init; }

    /// <summary>column-width in px: null = auto.</summary>
    public float? ColumnWidth { get; init; }

    public ColumnFill ColumnFill { get; init; }

    /// <summary>column-span: all. (The table cell's colspan is <see cref="ColumnSpan"/>.)</summary>
    public bool ColumnSpanAll { get; init; }

    /// <summary>0 if the column rule style is none or hidden.</summary>
    public float ColumnRuleWidth { get; init; }
    public BorderStyle ColumnRuleStyle { get; init; }
    public Color ColumnRuleColor { get; init; } = Black;

    /// <summary>The element is a multi-column container: column-count or column-width is not auto.</summary>
    public bool IsMulticolContainer => ColumnCount is not null || ColumnWidth is not null;

    public BreakBetween BreakBefore { get; init; }
    public BreakBetween BreakAfter { get; init; }
    public BreakInside BreakInside { get; init; }

    private readonly struct FilterList(IReadOnlyList<FilterFunction> items) : IEquatable<FilterList>
    {
        public IReadOnlyList<FilterFunction> Items { get; } = items;

        public bool Equals(FilterList other) => ReferenceEquals(Items, other.Items) || Items.SequenceEqual(other.Items);

        public override bool Equals(object? obj) => obj is FilterList other && Equals(other);

        public override int GetHashCode() => Items.Count == 0 ? 0 : HashCode.Combine(Items.Count, Items[0]);
    }

    // Transforms (2D and 3D, #1240)

    /// <summary>transform: the functions in the order written; empty = none. Applied after translate, rotate and scale.</summary>
    public IReadOnlyList<TransformFunction> Transform
    {
        get => _transform.Items;
        init => _transform = new TransformList(value ?? throw new ArgumentNullException(nameof(value)));
    }

    /// <summary>transform-origin, relative to the border box; initial 50% 50%.</summary>
    public LengthPercentage TransformOriginX { get; init; } = new(50, true);
    public LengthPercentage TransformOriginY { get; init; } = new(50, true);

    /// <summary>The z offset of transform-origin in CSS px (its third value); initial 0.</summary>
    public float TransformOriginZ { get; init; }

    /// <summary>The individual property translate; null = none.</summary>
    public TranslateTransform? Translate { get; init; }

    /// <summary>The individual property rotate, with its axis; null = none.</summary>
    public RotateTransform? Rotate { get; init; }

    /// <summary>The individual property scale, with its z factor; null = none.</summary>
    public ScaleTransform? Scale { get; init; }

    /// <summary>perspective: the distance in CSS px from the z = 0 plane to the viewer of the children; null = none.</summary>
    public float? Perspective { get; init; }

    /// <summary>perspective-origin, relative to the border box; initial 50% 50%.</summary>
    public LengthPercentage PerspectiveOriginX { get; init; } = new(50, true);
    public LengthPercentage PerspectiveOriginY { get; init; } = new(50, true);

    /// <summary>transform-style: preserve-3d keeps the children in the box's 3D space.</summary>
    public TransformStyle TransformStyle { get; init; }

    /// <summary>backface-visibility: hidden hides the box where its back faces the viewer.</summary>
    public BackfaceVisibility BackfaceVisibility { get; init; }

    /// <summary>True if any of transform, translate, rotate or scale is set.</summary>
    public bool HasTransform => _transform.Items.Count > 0 || Translate is not null || Rotate is not null || Scale is not null;

    private readonly struct TransformList(IReadOnlyList<TransformFunction> items) : IEquatable<TransformList>
    {
        public IReadOnlyList<TransformFunction> Items { get; } = items;

        public bool Equals(TransformList other) => ReferenceEquals(Items, other.Items) || Items.SequenceEqual(other.Items);

        public override bool Equals(object? obj) => obj is TransformList other && Equals(other);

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

    // Form controls

    /// <summary>None drops the native widget look of a form control, so author styles take over.</summary>
    public Appearance Appearance { get; init; }

    // User interface

    /// <summary>
    /// Inherited, as in Blink and WebKit (CSS UI 4 makes it non-inherited with an "auto" that follows the parent): text
    /// inside user-select: none stays none unless a descendant sets text or all.
    /// </summary>
    public UserSelect UserSelect { get; init; }

    /// <summary>
    /// Inherited: none takes the box and its text out of hit testing (mouse events, hover, cursor, link clicks,
    /// elementFromPoint), so the point goes to what is painted below; a descendant with auto is hit again. The SVG values
    /// compute to auto (none stays none).
    /// </summary>
    public PointerEvents PointerEvents { get; init; }

    // Smooth scrolling and scroll snap (ticket #1292); none of them is inherited.

    /// <summary>scroll-behavior: smooth animates the programmatic scrolls and fragment jumps of this scroll container.</summary>
    public ScrollBehavior ScrollBehavior { get; init; }

    /// <summary>The axis of scroll-snap-type; None makes the box no scroll snap container.</summary>
    public ScrollSnapAxis ScrollSnapAxis { get; init; }

    /// <summary>The strictness of scroll-snap-type: mandatory always rests on a snap position, proximity only near one.</summary>
    public ScrollSnapStrictness ScrollSnapStrictness { get; init; }

    /// <summary>scroll-snap-align on the block axis (the first value).</summary>
    public ScrollSnapAlign ScrollSnapAlignBlock { get; init; }

    /// <summary>scroll-snap-align on the inline axis (the second value, the first when there is one).</summary>
    public ScrollSnapAlign ScrollSnapAlignInline { get; init; }

    /// <summary>scroll-snap-stop: always keeps a scroll from passing over this snap area.</summary>
    public ScrollSnapStop ScrollSnapStop { get; init; }

    /// <summary>scroll-padding of a scroll container (auto is 0), percentages of the scrollport's size on that axis.</summary>
    public LengthPercentage ScrollPaddingTop { get; init; }

    public LengthPercentage ScrollPaddingRight { get; init; }

    public LengthPercentage ScrollPaddingBottom { get; init; }

    public LengthPercentage ScrollPaddingLeft { get; init; }

    /// <summary>scroll-margin of a snap area in px: its snap area is the border box grown by it.</summary>
    public float ScrollMarginTop { get; init; }

    public float ScrollMarginRight { get; init; }

    public float ScrollMarginBottom { get; init; }

    public float ScrollMarginLeft { get; init; }

    // Containment (ticket #1242)

    /// <summary>Normal, or a query container with size containment on the inline axis (InlineSize) or both axes (Size).</summary>
    public ContainerType ContainerType
    {
        get => _container?.Type ?? ContainerType.Normal;
        init => _container = ContainerData.Of(value, ContainerName);
    }

    /// <summary>The container's names for @container; empty for none.</summary>
    public IReadOnlyList<string> ContainerName
    {
        get => _container?.Names.Items ?? [];
        init => _container = ContainerData.Of(ContainerType, value);
    }

    private sealed record ContainerData(ContainerType Type, ValueList<string> Names)
    {
        public static ContainerData? Of(ContainerType type, IReadOnlyList<string> names) =>
            type == ContainerType.Normal && names.Count == 0 ? null : new(type, new ValueList<string>(names));
    }

    // SVG presentation properties (SVG 2 §13, ticket #1267): all inherited. Only inline SVG uses them; its serialisation
    // writes them back as attributes.

    /// <summary>Black by default; currentcolor stays a keyword, so it inherits as such and resolves to each element's color.</summary>
    public SvgPaint Fill { get; init; } = SvgPaint.Black;

    public SvgPaint Stroke { get; init; } = SvgPaint.None;

    /// <summary>In px (a number is user units, the same in the outer coordinate system).</summary>
    public float StrokeWidth { get; init; } = 1;

    public StrokeLinecap StrokeLinecap { get; init; }

    public StrokeLinejoin StrokeLinejoin { get; init; }

    /// <summary>The dash lengths in px, separated by spaces; null = none.</summary>
    public string? StrokeDasharray { get; init; }

    public float FillOpacity { get; init; } = 1;

    public float StrokeOpacity { get; init; } = 1;

    public FillRule FillRule { get; init; }

    private readonly struct FamilyList(IReadOnlyList<string> items) : IEquatable<FamilyList>
    {
        public IReadOnlyList<string> Items { get; } = items;

        public bool Equals(FamilyList other)
        {
            if (ReferenceEquals(Items, other.Items))
            {
                return true;
            }

            // A style engine's own map may compare faster than by its values (the AngleSharp engine's chained maps, #1617).
            if (Items is IEquatable<IReadOnlyDictionary<string, string>> equatable)
            {
                return equatable.Equals(other.Items);
            }

            if (other.Items is IEquatable<IReadOnlyDictionary<string, string>> otherEquatable)
            {
                return otherEquatable.Equals(Items);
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

    private readonly struct CustomPropertyMap(IReadOnlyDictionary<string, string> items) : IEquatable<CustomPropertyMap>
    {
        public IReadOnlyDictionary<string, string> Items { get; } = items;

        public bool Equals(CustomPropertyMap other)
        {
            if (ReferenceEquals(Items, other.Items))
            {
                return true;
            }

            // A style engine's own map may compare faster than by its values (the AngleSharp engine's chained maps, #1617).
            if (Items is IEquatable<IReadOnlyDictionary<string, string>> equatable)
            {
                return equatable.Equals(other.Items);
            }

            if (other.Items is IEquatable<IReadOnlyDictionary<string, string>> otherEquatable)
            {
                return otherEquatable.Equals(Items);
            }

            if (Items.Count != other.Items.Count)
            {
                return false;
            }

            foreach (var (name, value) in Items)
            {
                if (!other.Items.TryGetValue(name, out var otherValue) || !string.Equals(value, otherValue, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj) => obj is CustomPropertyMap other && Equals(other);

        // Order-independent: the count and the names, so equal maps hash equally whatever their order.
        public override int GetHashCode()
        {
            var hash = Items.Count;
            foreach (var name in Items.Keys)
            {
                hash ^= StringComparer.Ordinal.GetHashCode(name);
            }

            return hash;
        }
    }
}

/// <summary>
/// A length in px or a percentage. A calc() with percentages has <see cref="IsPercentage"/> set and the expression
/// in <see cref="Calc"/> (Value is 0); layout always goes through <see cref="Resolve"/>.
/// </summary>
public readonly record struct LengthPercentage(float Value, bool IsPercentage)
{
    /// <summary>calc(), min(), max(), clamp() with percentages, lengths in px; null for a plain length or percentage.</summary>
    public CalcNode? Calc { get; init; }

    /// <summary>The used value in px, percentages taken of <paramref name="basis"/>.</summary>
    public float Resolve(float basis) => Calc?.Resolve(basis) ?? (IsPercentage ? Value / 100f * basis : Value);
}

/// <summary>One computed transform function; lengths in CSS px, angles in degrees.</summary>
public abstract record TransformFunction;

/// <summary>translate() and translate3d(): percentages of the border box width (X) and height (Y); Z in CSS px.</summary>
public sealed record TranslateTransform(LengthPercentage X, LengthPercentage Y, float Z = 0) : TransformFunction;

/// <summary>scale() and scale3d().</summary>
public sealed record ScaleTransform(float X, float Y, float Z = 1) : TransformFunction;

/// <summary>
/// rotate() and rotate3d(): around the axis (<paramref name="AxisX"/>, <paramref name="AxisY"/>, <paramref name="AxisZ"/>),
/// the z axis for 2D; clockwise on screen for positive angles around z.
/// </summary>
public sealed record RotateTransform(float Degrees, float AxisX = 0, float AxisY = 0, float AxisZ = 1) : TransformFunction
{
    /// <summary>True for a rotation around the z axis (a 2D rotation).</summary>
    public bool Is2D => AxisX == 0 && AxisY == 0 && AxisZ > 0;
}

/// <summary>perspective(): the distance in CSS px; null = none (no perspective).</summary>
public sealed record PerspectiveTransform(float? Distance) : TransformFunction;

/// <summary>matrix3d(): the 16 values in the order written (column by column); lengths in CSS px.</summary>
public sealed record Matrix3DTransform(IReadOnlyList<float> Values) : TransformFunction
{
    public bool Equals(Matrix3DTransform? other) => other is not null && Values.SequenceEqual(other.Values);

    public override int GetHashCode() => Values.Count == 0 ? 0 : HashCode.Combine(Values.Count, Values[0], Values[^1]);
}

public sealed record SkewTransform(float XDegrees, float YDegrees) : TransformFunction;

/// <summary>matrix(a, b, c, d, e, f); e and f in CSS px.</summary>
public sealed record MatrixTransform(float A, float B, float C, float D, float E, float F) : TransformFunction;

/// <summary>
/// Kind Auto, Length or Percentage; FlexBasis may also be Content; width, height and min-width/min-height may also be
/// MinContent, MaxContent, FitContent or FitContentLength. A calc() with percentages is Kind Percentage with the expression
/// in <see cref="Calc"/> (Value is 0).
/// </summary>
public readonly record struct LengthPercentageAuto(float Value, LengthKind Kind)
{
    /// <summary>calc(), min(), max(), clamp() with percentages, lengths in px; null otherwise.</summary>
    public CalcNode? Calc { get; init; }

    /// <summary>The used value in px of a Length or Percentage, percentages taken of <paramref name="basis"/>; 0 for the other kinds.</summary>
    public float Resolve(float basis) => Kind switch
    {
        LengthKind.Length => Value,
        LengthKind.Percentage => Calc?.Resolve(basis) ?? Value / 100f * basis,
        _ => 0,
    };
}

/// <summary>
/// Kind None, Length or Percentage, or one of the intrinsic sizing kinds (MinContent, MaxContent, FitContent,
/// FitContentLength); a calc() with percentages is Kind Percentage with <see cref="Calc"/>.
/// </summary>
public readonly record struct MaxSize(float Value, LengthKind Kind)
{
    /// <summary>calc(), min(), max(), clamp() with percentages, lengths in px; null otherwise.</summary>
    public CalcNode? Calc { get; init; }

    /// <summary>The used value in px of a Length or Percentage, percentages taken of <paramref name="basis"/>; 0 for None.</summary>
    public float Resolve(float basis) => Kind switch
    {
        LengthKind.Length => Value,
        LengthKind.Percentage => Calc?.Resolve(basis) ?? Value / 100f * basis,
        _ => 0,
    };
}

/// <summary>
/// Content occurs only in <see cref="ComputedStyle.FlexBasis"/> (flex-basis: content). MinContent, MaxContent and
/// FitContent are the sizing keywords; FitContentLength is fit-content(&lt;length&gt;) with the length in px as the value.
/// </summary>
public enum LengthKind : byte { Auto, Length, Percentage, None, Content, MinContent, MaxContent, FitContent, FitContentLength }

/// <summary>
/// aspect-ratio: Ratio is width / height, 0 for auto (no preferred ratio). PreferNatural is "auto &lt;ratio&gt;": a replaced
/// element with a natural ratio uses that one instead.
/// </summary>
public readonly record struct AspectRatio(float Ratio, bool PreferNatural);

/// <summary>One corner of border-radius: horizontal and vertical radius.</summary>
public readonly record struct CornerRadius(LengthPercentage Horizontal, LengthPercentage Vertical);

/// <summary>
/// One shadow of box-shadow or text-shadow, lengths in CSS px (CSS Backgrounds 3, §7.1). IsCurrentColor: the colour is
/// currentcolor (given or missing), which computes to itself and inherits as the keyword (CSS Color 4, §6.4); Color is then
/// the element's own color, resolved again on every element that inherits the shadow.
/// </summary>
public readonly record struct Shadow(float OffsetX, float OffsetY, float Blur, float Spread, Color Color, bool Inset, bool IsCurrentColor = false);

/// <summary>line-height: Normal, a Number (times the font size) or a Length in px.</summary>
public readonly record struct LineHeight(LineHeightKind Kind, float Value);

public enum LineHeightKind : byte { Normal, Number, Length }

/// <summary>vertical-align: a keyword, or Length (px) / Percentage (of line-height) with Value.</summary>
public readonly record struct VerticalAlign(VerticalAlignKind Kind, float Value);

public enum VerticalAlignKind : byte { Baseline, Sub, Super, TextTop, TextBottom, Middle, Top, Bottom, Length, Percentage }

/// <summary>background-size: Auto, Cover, Contain, or Explicit with Width and Height (each may be auto).</summary>
public readonly record struct BackgroundSize(BackgroundSizeKind Kind, LengthPercentageAuto Width, LengthPercentageAuto Height);

public enum BackgroundSizeKind : byte { Auto, Cover, Contain, Explicit }

/// <summary>
/// The display type. WebkitBox marks display: -webkit-box and -webkit-inline-box (a flow-root block container whose
/// -webkit-line-clamp applies).
/// </summary>
public readonly record struct Display(DisplayOutside Outside, DisplayInside Inside, bool ListItem, bool WebkitBox = false)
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

public enum DisplayInside : byte { Flow, FlowRoot, Flex, Table, Grid }

public enum Position : byte { Static, Relative, Absolute, Fixed, Sticky }

public enum Float : byte { None, Left, Right }

public enum Clear : byte { None, Left, Right, Both }

public enum Visibility : byte { Visible, Hidden, Collapse }

public enum Overflow : byte { Visible, Hidden, Clip, Scroll, Auto }

public enum TransformStyle : byte { Flat, Preserve3D }

public enum BackfaceVisibility : byte { Visible, Hidden }

public enum BoxSizing : byte { ContentBox, BorderBox }

public enum BorderStyle : byte { None, Hidden, Solid, Dashed, Dotted, Double, Groove, Ridge, Inset, Outset }

/// <summary>outline-style: the border styles without hidden, plus auto (the host's focus ring).</summary>
public enum OutlineStyle : byte { None, Auto, Solid, Dashed, Dotted, Double, Groove, Ridge, Inset, Outset }

/// <summary>The cursor keywords of CSS UI 4, §7.1.1.</summary>
public enum Cursor : byte
{
    Auto, Default, None, ContextMenu, Help, Pointer, Progress, Wait, Cell, Crosshair, Text, VerticalText, Alias, Copy, Move,
    NoDrop, NotAllowed, Grab, Grabbing, AllScroll, ColResize, RowResize, NResize, EResize, SResize, WResize, NeResize, NwResize,
    SeResize, SwResize, EwResize, NsResize, NeswResize, NwseResize, ZoomIn, ZoomOut,
}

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

public enum BoxOrient : byte { Horizontal, Vertical }

public enum UnicodeBidi : byte { Normal, Embed, Isolate, BidiOverride, IsolateOverride, Plaintext }

/// <summary>writing-mode (CSS Writing Modes 4 §3.1): horizontal-tb, or vertical lines whose blocks stack right to left (rl) or left to right (lr).</summary>
public enum WritingMode : byte { HorizontalTb, VerticalRl, VerticalLr, SidewaysRl, SidewaysLr }

/// <summary>text-orientation (CSS Writing Modes 4 §5.1): mixed sets CJK upright and turns the rest, upright and sideways set all characters one way.</summary>
public enum TextOrientation : byte { Mixed, Upright, Sideways }

public enum BackgroundRepeat : byte { Repeat, RepeatX, RepeatY, NoRepeat, Space, Round }

/// <summary>The list-style-type keywords; disclosure-open and disclosure-closed are the triangles of a details element's summary.</summary>
public enum ListStyleType : byte { None, Disc, Circle, Square, Decimal, LowerAlpha, UpperAlpha, LowerRoman, UpperRoman, DisclosureOpen, DisclosureClosed }

public enum ListStylePosition : byte { Outside, Inside }

public enum FlexDirection : byte { Row, RowReverse, Column, ColumnReverse }

public enum FlexWrap : byte { NoWrap, Wrap, WrapReverse }

/// <summary>Normal and Stretch behave as FlexStart in a flex container; in a grid container they stretch the auto tracks.</summary>
public enum JustifyContent : byte { FlexStart, FlexEnd, Center, SpaceBetween, SpaceAround, SpaceEvenly, Start, End, Left, Right, Normal, Stretch }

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

public enum TextOverflow : byte { Clip, Ellipsis }

public enum Appearance : byte { Auto, None }

/// <summary>user-select: auto and text make text selectable, none excludes it, all selects the element as a whole.</summary>
public enum UserSelect : byte { Auto, Text, None, All }

/// <summary>scroll-behavior (CSSOM View 1, §12.1).</summary>
public enum ScrollBehavior : byte { Auto, Smooth }

/// <summary>The axis of scroll-snap-type (CSS Scroll Snap 1, §5.1.1); block and inline as in horizontal-tb writing.</summary>
public enum ScrollSnapAxis : byte { None, X, Y, Block, Inline, Both }

public enum ScrollSnapStrictness : byte { Proximity, Mandatory }

/// <summary>scroll-snap-align on one axis (CSS Scroll Snap 1, §6.1.1).</summary>
public enum ScrollSnapAlign : byte { None, Start, End, Center }

public enum ScrollSnapStop : byte { Normal, Always }

/// <summary>pointer-events: auto is hit as painted, none is never the target of a pointer.</summary>
public enum PointerEvents : byte { Auto, None }

/// <summary>mix-blend-mode (Compositing and Blending 1, §5.2): the separable and the non-separable modes.</summary>
public enum BlendMode : byte
{
    Normal, Multiply, Screen, Overlay, Darken, Lighten, ColorDodge, ColorBurn, HardLight, SoftLight, Difference, Exclusion,
    Hue, Saturation, Color, Luminosity,
}

public enum Isolation : byte { Auto, Isolate }

/// <summary>column-fill; balance-all balances like balance (there are no pages).</summary>
public enum ColumnFill : byte { Balance, Auto, BalanceAll }

/// <summary>break-before and break-after (CSS Fragmentation 3, 3.1).</summary>
public enum BreakBetween : byte { Auto, Avoid, AvoidPage, Page, Left, Right, Recto, Verso, AvoidColumn, Column }

/// <summary>break-inside (CSS Fragmentation 3, 3.2).</summary>
public enum BreakInside : byte { Auto, Avoid, AvoidPage, AvoidColumn }

/// <summary>A filter function of filter and backdrop-filter (Filter Effects 1, §13).</summary>
public enum FilterKind : byte { Blur, Brightness, Contrast, Grayscale, HueRotate, Invert, Opacity, Saturate, Sepia, DropShadow }

/// <summary>
/// One computed filter function. <see cref="Amount"/> is the blur's standard deviation in px, the hue-rotate angle in
/// degrees, and the factor of the others (percentages divided by 100; grayscale, invert, opacity and sepia clamped to 0..1).
/// A drop-shadow has its offset, blur and resolved colour in <see cref="Shadow"/> (Spread 0, Inset false) and Amount 0.
/// </summary>
public sealed record FilterFunction(FilterKind Kind, float Amount)
{
    public Shadow Shadow { get; init; }
}

/// <summary>container-type (CSS Conditional 5).</summary>
public enum ContainerType : byte { Normal, Size, InlineSize }

public enum StrokeLinecap : byte { Butt, Round, Square }

public enum StrokeLinejoin : byte { Miter, Round, Bevel }

public enum FillRule : byte { Nonzero, Evenodd }

public enum SvgPaintKind : byte { None, Color, CurrentColor, Reference }

/// <summary>
/// The value of fill or stroke (SVG 2 §13.2): none, a color, currentcolor, or a paint server (url(#id), its fragment in
/// <see cref="Reference"/>, the fallback dropped).
/// </summary>
public readonly record struct SvgPaint(SvgPaintKind Kind, Color Color, string? Reference = null)
{
    public static SvgPaint None { get; } = new(SvgPaintKind.None, default);

    public static SvgPaint Black { get; } = new(SvgPaintKind.Color, new Color(0, 0, 0, 255));
}
