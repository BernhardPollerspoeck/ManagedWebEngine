using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout;

/// <summary>Resolved margins, borders and padding of a box; which margins were auto.</summary>
public readonly record struct BoxEdges(Edges Margin, Edges Border, Edges Padding, AutoMargins AutoMargins);

/// <summary>Auto margins resolve to 0 in <see cref="BoxModel.ResolveEdges"/>; the context distributes them.</summary>
[Flags]
public enum AutoMargins : byte { None = 0, Top = 1, Right = 2, Bottom = 4, Left = 8 }

/// <summary>The CSS box model (CSS 2.2 §8, §10), resolved the same way by every formatting context.</summary>
public static class BoxModel
{
    /// <summary>Margins, borders and padding; percentages against the containing block's width (also for vertical edges).</summary>
    public static BoxEdges ResolveEdges(ComputedStyle style, float percentageBaseInlineSize)
    {
        ArgumentNullException.ThrowIfNull(style);
        var auto = AutoMargins.None;
        var margin = new Edges(
            Resolve(style.MarginTop, percentageBaseInlineSize, AutoMargins.Top, ref auto),
            Resolve(style.MarginRight, percentageBaseInlineSize, AutoMargins.Right, ref auto),
            Resolve(style.MarginBottom, percentageBaseInlineSize, AutoMargins.Bottom, ref auto),
            Resolve(style.MarginLeft, percentageBaseInlineSize, AutoMargins.Left, ref auto));
        var border = new Edges(style.BorderTopWidth, style.BorderRightWidth, style.BorderBottomWidth, style.BorderLeftWidth);
        var padding = new Edges(
            Resolve(style.PaddingTop, percentageBaseInlineSize),
            Resolve(style.PaddingRight, percentageBaseInlineSize),
            Resolve(style.PaddingBottom, percentageBaseInlineSize),
            Resolve(style.PaddingLeft, percentageBaseInlineSize));
        return new BoxEdges(margin, border, padding, auto);
    }

    /// <summary>Border-box width from width/min-width/max-width and box-sizing; null if width is auto (the context decides).</summary>
    public static float? ResolveInlineSize(ComputedStyle style, in BoxEdges edges, float percentageBaseInlineSize)
    {
        ArgumentNullException.ThrowIfNull(style);
        if (style.Width.Kind is not (LengthKind.Length or LengthKind.Percentage))
        {
            return null;
        }

        var specified = BorderBox(Resolve(style.Width, percentageBaseInlineSize), style.BoxSizing, InlineExtras(edges));
        return ClampInlineSize(style, edges, specified, percentageBaseInlineSize);
    }

    /// <summary>Clamps a border-box width by min-width and max-width (min wins over max), never below borders plus padding.</summary>
    public static float ClampInlineSize(ComputedStyle style, in BoxEdges edges, float borderBoxInlineSize, float percentageBaseInlineSize)
    {
        ArgumentNullException.ThrowIfNull(style);
        var extras = InlineExtras(edges);
        return Clamp(borderBoxInlineSize, style.MinWidth, style.MaxWidth, style.BoxSizing, extras, percentageBaseInlineSize);
    }

    /// <summary>
    /// Border-box height from height/min-height/max-height and box-sizing, given the content height the context measured.
    /// A percentage height against an indefinite base behaves as auto; percentage min/max against it are ignored.
    /// </summary>
    public static float ResolveBlockSize(ComputedStyle style, in BoxEdges edges, float contentBlockSize, float? percentageBaseBlockSize)
    {
        ArgumentNullException.ThrowIfNull(style);
        var extras = edges.Border.Top + edges.Border.Bottom + edges.Padding.Top + edges.Padding.Bottom;
        var height = style.Height;
        var size = height.Kind switch
        {
            LengthKind.Length => BorderBox(height.Value, style.BoxSizing, extras),
            LengthKind.Percentage when percentageBaseBlockSize is { } basis =>
                BorderBox(height.Value / 100f * basis, style.BoxSizing, extras),
            _ => contentBlockSize + extras,
        };

        var min = style.MinHeight;
        var max = style.MaxHeight;
        if (percentageBaseBlockSize is null)
        {
            min = min.Kind == LengthKind.Percentage ? default : min;
            max = max.Kind == LengthKind.Percentage ? new MaxSize(0, LengthKind.None) : max;
        }

        return Clamp(size, min, max, style.BoxSizing, extras, percentageBaseBlockSize ?? 0);
    }

    private static float Clamp(float borderBoxSize, LengthPercentageAuto min, MaxSize max, BoxSizing boxSizing, float extras, float basis)
    {
        var result = borderBoxSize;
        if (max.Kind is LengthKind.Length or LengthKind.Percentage)
        {
            var maxValue = max.Kind == LengthKind.Percentage ? max.Value / 100f * basis : max.Value;
            result = Math.Min(result, BorderBox(maxValue, boxSizing, extras));
        }

        if (min.Kind is LengthKind.Length or LengthKind.Percentage)
        {
            result = Math.Max(result, BorderBox(Resolve(min, basis), boxSizing, extras));
        }

        return Math.Max(result, extras);
    }

    private static float InlineExtras(in BoxEdges edges) =>
        edges.Border.Left + edges.Border.Right + edges.Padding.Left + edges.Padding.Right;

    // A width/height value as a border-box size.
    private static float BorderBox(float value, BoxSizing boxSizing, float extras) =>
        boxSizing == BoxSizing.BorderBox ? Math.Max(value, extras) : value + extras;

    private static float Resolve(LengthPercentageAuto value, float basis, AutoMargins flag, ref AutoMargins auto)
    {
        if (value.Kind == LengthKind.Auto)
        {
            auto |= flag;
            return 0;
        }

        return Resolve(value, basis);
    }

    private static float Resolve(LengthPercentageAuto value, float basis) => value.Kind switch
    {
        LengthKind.Length => value.Value,
        LengthKind.Percentage => value.Value / 100f * basis,
        _ => 0,
    };

    private static float Resolve(LengthPercentage value, float basis) => value.IsPercentage ? value.Value / 100f * basis : value.Value;
}
