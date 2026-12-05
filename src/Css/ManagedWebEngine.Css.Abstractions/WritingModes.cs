namespace ManagedWebEngine.Css;

/// <summary>A side of a box in the physical coordinates of the page.</summary>
public enum PhysicalSide : byte { Top, Right, Bottom, Left }

/// <summary>A side of a box relative to the flow: the block axis runs from block-start to block-end, lines from inline-start to inline-end.</summary>
public enum LogicalSide : byte { BlockStart, BlockEnd, InlineStart, InlineEnd }

/// <summary>
/// The mapping of flow-relative sides onto physical ones by writing-mode and direction (CSS Writing Modes 4 §6.4, CSS Logical
/// Properties 1 §4): the logical properties (margin-inline-start, inset-block-end, inline-size, ...) resolve through it.
/// </summary>
public static class WritingModes
{
    /// <summary>The physical side that <paramref name="side"/> is in <paramref name="mode"/> with <paramref name="direction"/>.</summary>
    public static PhysicalSide Physical(LogicalSide side, WritingMode mode, Direction direction)
    {
        var rtl = direction == Direction.Rtl;
        return (mode, side) switch
        {
            (WritingMode.HorizontalTb, LogicalSide.BlockStart) => PhysicalSide.Top,
            (WritingMode.HorizontalTb, LogicalSide.BlockEnd) => PhysicalSide.Bottom,
            (WritingMode.HorizontalTb, LogicalSide.InlineStart) => rtl ? PhysicalSide.Right : PhysicalSide.Left,
            (WritingMode.HorizontalTb, _) => rtl ? PhysicalSide.Left : PhysicalSide.Right,
            (WritingMode.VerticalRl or WritingMode.SidewaysRl, LogicalSide.BlockStart) => PhysicalSide.Right,
            (WritingMode.VerticalRl or WritingMode.SidewaysRl, LogicalSide.BlockEnd) => PhysicalSide.Left,
            (WritingMode.VerticalLr or WritingMode.SidewaysLr, LogicalSide.BlockStart) => PhysicalSide.Left,
            (WritingMode.VerticalLr or WritingMode.SidewaysLr, LogicalSide.BlockEnd) => PhysicalSide.Right,
            // sideways-lr turns its lines counter-clockwise: they start at the bottom.
            (WritingMode.SidewaysLr, LogicalSide.InlineStart) => rtl ? PhysicalSide.Top : PhysicalSide.Bottom,
            (WritingMode.SidewaysLr, _) => rtl ? PhysicalSide.Bottom : PhysicalSide.Top,
            (_, LogicalSide.InlineStart) => rtl ? PhysicalSide.Bottom : PhysicalSide.Top,
            _ => rtl ? PhysicalSide.Top : PhysicalSide.Bottom,
        };
    }

    /// <summary>True when the inline axis is vertical: inline-size is the height and block-size the width.</summary>
    public static bool IsVertical(WritingMode mode) => mode != WritingMode.HorizontalTb;

    /// <summary>
    /// The physical property a flow-relative longhand sets in <paramref name="mode"/> with <paramref name="direction"/>, or
    /// <paramref name="property"/> itself when it is no flow-relative longhand.
    /// </summary>
    public static PropertyId Physical(PropertyId property, WritingMode mode, Direction direction)
    {
        var vertical = IsVertical(mode);
        return property switch
        {
            PropertyId.MarginBlockStart => Side(LogicalSide.BlockStart, PropertyId.MarginTop, PropertyId.MarginRight, PropertyId.MarginBottom, PropertyId.MarginLeft),
            PropertyId.MarginBlockEnd => Side(LogicalSide.BlockEnd, PropertyId.MarginTop, PropertyId.MarginRight, PropertyId.MarginBottom, PropertyId.MarginLeft),
            PropertyId.MarginInlineStart => Side(LogicalSide.InlineStart, PropertyId.MarginTop, PropertyId.MarginRight, PropertyId.MarginBottom, PropertyId.MarginLeft),
            PropertyId.MarginInlineEnd => Side(LogicalSide.InlineEnd, PropertyId.MarginTop, PropertyId.MarginRight, PropertyId.MarginBottom, PropertyId.MarginLeft),
            PropertyId.PaddingBlockStart => Side(LogicalSide.BlockStart, PropertyId.PaddingTop, PropertyId.PaddingRight, PropertyId.PaddingBottom, PropertyId.PaddingLeft),
            PropertyId.PaddingBlockEnd => Side(LogicalSide.BlockEnd, PropertyId.PaddingTop, PropertyId.PaddingRight, PropertyId.PaddingBottom, PropertyId.PaddingLeft),
            PropertyId.PaddingInlineStart => Side(LogicalSide.InlineStart, PropertyId.PaddingTop, PropertyId.PaddingRight, PropertyId.PaddingBottom, PropertyId.PaddingLeft),
            PropertyId.PaddingInlineEnd => Side(LogicalSide.InlineEnd, PropertyId.PaddingTop, PropertyId.PaddingRight, PropertyId.PaddingBottom, PropertyId.PaddingLeft),
            PropertyId.InsetBlockStart => Side(LogicalSide.BlockStart, PropertyId.Top, PropertyId.Right, PropertyId.Bottom, PropertyId.Left),
            PropertyId.InsetBlockEnd => Side(LogicalSide.BlockEnd, PropertyId.Top, PropertyId.Right, PropertyId.Bottom, PropertyId.Left),
            PropertyId.InsetInlineStart => Side(LogicalSide.InlineStart, PropertyId.Top, PropertyId.Right, PropertyId.Bottom, PropertyId.Left),
            PropertyId.InsetInlineEnd => Side(LogicalSide.InlineEnd, PropertyId.Top, PropertyId.Right, PropertyId.Bottom, PropertyId.Left),
            PropertyId.BorderBlockStartWidth => Side(LogicalSide.BlockStart, PropertyId.BorderTopWidth, PropertyId.BorderRightWidth, PropertyId.BorderBottomWidth, PropertyId.BorderLeftWidth),
            PropertyId.BorderBlockEndWidth => Side(LogicalSide.BlockEnd, PropertyId.BorderTopWidth, PropertyId.BorderRightWidth, PropertyId.BorderBottomWidth, PropertyId.BorderLeftWidth),
            PropertyId.BorderInlineStartWidth => Side(LogicalSide.InlineStart, PropertyId.BorderTopWidth, PropertyId.BorderRightWidth, PropertyId.BorderBottomWidth, PropertyId.BorderLeftWidth),
            PropertyId.BorderInlineEndWidth => Side(LogicalSide.InlineEnd, PropertyId.BorderTopWidth, PropertyId.BorderRightWidth, PropertyId.BorderBottomWidth, PropertyId.BorderLeftWidth),
            PropertyId.BorderBlockStartStyle => Side(LogicalSide.BlockStart, PropertyId.BorderTopStyle, PropertyId.BorderRightStyle, PropertyId.BorderBottomStyle, PropertyId.BorderLeftStyle),
            PropertyId.BorderBlockEndStyle => Side(LogicalSide.BlockEnd, PropertyId.BorderTopStyle, PropertyId.BorderRightStyle, PropertyId.BorderBottomStyle, PropertyId.BorderLeftStyle),
            PropertyId.BorderInlineStartStyle => Side(LogicalSide.InlineStart, PropertyId.BorderTopStyle, PropertyId.BorderRightStyle, PropertyId.BorderBottomStyle, PropertyId.BorderLeftStyle),
            PropertyId.BorderInlineEndStyle => Side(LogicalSide.InlineEnd, PropertyId.BorderTopStyle, PropertyId.BorderRightStyle, PropertyId.BorderBottomStyle, PropertyId.BorderLeftStyle),
            PropertyId.BorderBlockStartColor => Side(LogicalSide.BlockStart, PropertyId.BorderTopColor, PropertyId.BorderRightColor, PropertyId.BorderBottomColor, PropertyId.BorderLeftColor),
            PropertyId.BorderBlockEndColor => Side(LogicalSide.BlockEnd, PropertyId.BorderTopColor, PropertyId.BorderRightColor, PropertyId.BorderBottomColor, PropertyId.BorderLeftColor),
            PropertyId.BorderInlineStartColor => Side(LogicalSide.InlineStart, PropertyId.BorderTopColor, PropertyId.BorderRightColor, PropertyId.BorderBottomColor, PropertyId.BorderLeftColor),
            PropertyId.BorderInlineEndColor => Side(LogicalSide.InlineEnd, PropertyId.BorderTopColor, PropertyId.BorderRightColor, PropertyId.BorderBottomColor, PropertyId.BorderLeftColor),
            PropertyId.InlineSize => vertical ? PropertyId.Height : PropertyId.Width,
            PropertyId.BlockSize => vertical ? PropertyId.Width : PropertyId.Height,
            PropertyId.MinInlineSize => vertical ? PropertyId.MinHeight : PropertyId.MinWidth,
            PropertyId.MinBlockSize => vertical ? PropertyId.MinWidth : PropertyId.MinHeight,
            PropertyId.MaxInlineSize => vertical ? PropertyId.MaxHeight : PropertyId.MaxWidth,
            PropertyId.MaxBlockSize => vertical ? PropertyId.MaxWidth : PropertyId.MaxHeight,
            _ => property,
        };

        PropertyId Side(LogicalSide side, PropertyId top, PropertyId right, PropertyId bottom, PropertyId left) =>
            Physical(side, mode, direction) switch
            {
                PhysicalSide.Top => top,
                PhysicalSide.Right => right,
                PhysicalSide.Bottom => bottom,
                _ => left,
            };
    }

    /// <summary>True for the flow-relative longhands that <see cref="Physical(PropertyId, WritingMode, Direction)"/> maps.</summary>
    public static bool IsLogical(PropertyId property) => property is >= PropertyId.MarginBlockStart and <= PropertyId.BorderInlineEndColor;
}
