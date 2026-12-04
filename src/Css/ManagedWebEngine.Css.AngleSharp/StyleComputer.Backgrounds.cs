using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>The background layers: one layer per background-image value, the other longhands' lists repeated (CSS Backgrounds 3, §2.2).</summary>
internal static partial class StyleComputer
{
    private static bool IsLayerProperty(PropertyId property) => property is PropertyId.BackgroundImage or PropertyId.BackgroundRepeat
        or PropertyId.BackgroundPositionX or PropertyId.BackgroundPositionY or PropertyId.BackgroundSize
        or PropertyId.BackgroundClip or PropertyId.BackgroundOrigin or PropertyId.BackgroundAttachment
        || IsMaskLayerProperty(property);

    private static bool IsMaskLayerProperty(PropertyId property) => property is PropertyId.MaskImage or PropertyId.MaskRepeat
        or PropertyId.MaskPositionX or PropertyId.MaskPositionY or PropertyId.MaskSize or PropertyId.MaskClip or PropertyId.MaskOrigin
        or PropertyId.MaskMode or PropertyId.MaskComposite;

    /// <summary>The mask layers (CSS Masking 1, §7): one layer per mask-image value, the other longhands' lists repeated.</summary>
    private static IReadOnlyList<MaskLayer> MaskLayers(Dictionary<PropertyId, CssValue> values, ComputedStyle parent, Lengths lengths, Color color)
    {
        var images = LayerValues(values, PropertyId.MaskImage, () => parent.MaskLayers.Select(layer => layer.Image), value => Image(value, lengths, color));
        var repeats = LayerValues(values, PropertyId.MaskRepeat, () => parent.MaskLayers.Select(layer => layer.Repeat), value => Wrap(RepeatOf(value)));
        var xs = LayerValues(values, PropertyId.MaskPositionX, () => parent.MaskLayers.Select(layer => layer.PositionX),
            value => Wrap(BackgroundPosition(value, lengths, Keyword.Left, Keyword.Right)));
        var ys = LayerValues(values, PropertyId.MaskPositionY, () => parent.MaskLayers.Select(layer => layer.PositionY),
            value => Wrap(BackgroundPosition(value, lengths, Keyword.Top, Keyword.Bottom)));
        var sizes = LayerValues(values, PropertyId.MaskSize, () => parent.MaskLayers.Select(layer => layer.Size), value => Wrap(BackgroundSizeOf(value, lengths)));
        var clips = LayerValues(values, PropertyId.MaskClip, () => parent.MaskLayers.Select(layer => layer.Clip), value => Wrap(Enum<MaskBox>(value)));
        var origins = LayerValues(values, PropertyId.MaskOrigin, () => parent.MaskLayers.Select(layer => layer.Origin),
            value => Wrap(Enum<MaskBox>(value) is { } box and not MaskBox.NoClip ? box : (MaskBox?)null));
        var modes = LayerValues(values, PropertyId.MaskMode, () => parent.MaskLayers.Select(layer => layer.Mode), value => Wrap(Enum<MaskMode>(value)));
        var composites = LayerValues(values, PropertyId.MaskComposite, () => parent.MaskLayers.Select(layer => layer.Composite),
            value => Wrap(Enum<MaskComposite>(value)));

        var count = images?.Count ?? 1;
        var layers = new MaskLayer[count];
        var initial = MaskLayer.Initial;
        for (var i = 0; i < count; i++)
        {
            layers[i] = initial with
            {
                Image = images is null ? null : images[i],
                Repeat = Pick(repeats, i, initial.Repeat),
                PositionX = Pick(xs, i, initial.PositionX),
                PositionY = Pick(ys, i, initial.PositionY),
                Size = Pick(sizes, i, initial.Size),
                Clip = Pick(clips, i, initial.Clip),
                Origin = Pick(origins, i, initial.Origin),
                Mode = Pick(modes, i, initial.Mode),
                Composite = Pick(composites, i, initial.Composite),
            };
        }

        return layers;
    }

    private static IReadOnlyList<BackgroundLayer> BackgroundLayers(Dictionary<PropertyId, CssValue> values, ComputedStyle parent, Lengths lengths, Color color)
    {
        var images = LayerValues(values, PropertyId.BackgroundImage, () => parent.BackgroundLayers.Select(layer => layer.Image), value => Image(value, lengths, color));
        var repeats = LayerValues(values, PropertyId.BackgroundRepeat, () => parent.BackgroundLayers.Select(layer => layer.Repeat), value => Wrap(RepeatOf(value)));
        var xs = LayerValues(values, PropertyId.BackgroundPositionX, () => parent.BackgroundLayers.Select(layer => layer.PositionX),
            value => Wrap(BackgroundPosition(value, lengths, Keyword.Left, Keyword.Right)));
        var ys = LayerValues(values, PropertyId.BackgroundPositionY, () => parent.BackgroundLayers.Select(layer => layer.PositionY),
            value => Wrap(BackgroundPosition(value, lengths, Keyword.Top, Keyword.Bottom)));
        var sizes = LayerValues(values, PropertyId.BackgroundSize, () => parent.BackgroundLayers.Select(layer => layer.Size), value => Wrap(BackgroundSizeOf(value, lengths)));
        var clips = LayerValues(values, PropertyId.BackgroundClip, () => parent.BackgroundLayers.Select(layer => layer.Clip), value => Wrap(Box(value)));
        var origins = LayerValues(values, PropertyId.BackgroundOrigin, () => parent.BackgroundLayers.Select(layer => layer.Origin),
            value => Wrap(Box(value) is { } box and not BackgroundBox.Text ? box : (BackgroundBox?)null));
        var attachments = LayerValues(values, PropertyId.BackgroundAttachment, () => parent.BackgroundLayers.Select(layer => layer.Attachment), value => Wrap(Attachment(value)));

        var count = images?.Count ?? 1;
        var layers = new BackgroundLayer[count];
        var initial = BackgroundLayer.Initial;
        for (var i = 0; i < count; i++)
        {
            layers[i] = initial with
            {
                Image = images is null ? null : images[i],
                Repeat = Pick(repeats, i, initial.Repeat),
                PositionX = Pick(xs, i, initial.PositionX),
                PositionY = Pick(ys, i, initial.PositionY),
                Size = Pick(sizes, i, initial.Size),
                Clip = Pick(clips, i, initial.Clip),
                Origin = Pick(origins, i, initial.Origin),
                Attachment = Pick(attachments, i, initial.Attachment),
            };
        }

        return layers;
    }

    private static T Pick<T>(List<T>? list, int index, T initial) => list is null ? initial : list[index % list.Count];

    private static (bool Ok, T Value) Wrap<T>(T? value)
        where T : struct => value is { } v ? (true, v) : (false, default);

    /// <summary>
    /// The computed list of one longhand; null = its initial value (not declared, initial, unset, or a value that does not compute).
    /// The background longhands are not inherited, so unset is initial.
    /// </summary>
    private static List<T>? LayerValues<T>(Dictionary<PropertyId, CssValue> values, PropertyId property,
        Func<IEnumerable<T>> fromParent, Func<CssValue, (bool Ok, T Value)> compute)
    {
        if (!values.TryGetValue(property, out var value))
        {
            return null;
        }

        if (value is CssWideKeyword wide)
        {
            return wide.Value == WideKeyword.Inherit ? fromParent().ToList() : null;
        }

        var items = value is CssList { Separator: ListSeparator.Comma } list ? list.Items : [value];
        var result = new List<T>(items.Count);
        foreach (var item in items)
        {
            var (ok, computed) = compute(item);
            if (!ok)
            {
                return null;
            }

            result.Add(computed);
        }

        return result;
    }

    private static (bool Ok, StyleImage? Value) Image(CssValue value, Lengths lengths, Color color) => value switch
    {
        CssKeyword { Value: Keyword.None } => (true, null),
        CssUrl url => (true, new UrlImage(url.Value)),
        CssGradient gradient when GradientOf(gradient, lengths, color) is { } computed => (true, computed),
        _ => (false, null),
    };

    private static Gradient? GradientOf(CssGradient gradient, Lengths lengths, Color color)
    {
        var stops = new List<GradientStop>(gradient.Stops.Count);
        foreach (var stop in gradient.Stops)
        {
            LengthPercentage? position = null;
            if (stop.Position is { } specified)
            {
                if (lengths.Lp(specified) is not { } lp)
                {
                    return null;
                }

                position = lp;
            }

            var stopColor = stop.Color switch
            {
                null => default(Color?),
                CssColorValue value => value.Value,
                CssKeyword { Value: Keyword.CurrentColor } => color,
                _ => null,
            };
            if (stop.Color is not null && stopColor is null)
            {
                return null;
            }

            stops.Add(new GradientStop(stopColor ?? default, position, stop.Color is null));
        }

        var sizeX = gradient.SizeX is { } x ? lengths.Lp(x, nonNegative: true) : default(LengthPercentage);
        var sizeY = gradient.SizeY is { } y ? lengths.Lp(y, nonNegative: true) : default(LengthPercentage);
        if (sizeX is null || sizeY is null || lengths.Lp(gradient.CenterX) is not { } centerX || lengths.Lp(gradient.CenterY) is not { } centerY)
        {
            return null;
        }

        return new Gradient(gradient.Kind, gradient.Repeating, stops)
        {
            Angle = gradient.Angle,
            Corner = gradient.Corner,
            Shape = gradient.Shape,
            Extent = gradient.Extent,
            SizeX = sizeX.Value,
            SizeY = gradient.Shape == RadialShape.Circle ? sizeX.Value : sizeY.Value,
            CenterX = centerX,
            CenterY = centerY,
        };
    }

    private static BackgroundRepeat? RepeatOf(CssValue value) => value switch
    {
        CssList { Items: [CssKeyword { Value: Keyword.Repeat }, CssKeyword { Value: Keyword.NoRepeat }] } => BackgroundRepeat.RepeatX,
        CssList { Items: [CssKeyword { Value: Keyword.NoRepeat }, CssKeyword { Value: Keyword.Repeat }] } => BackgroundRepeat.RepeatY,
        CssList { Items: [var x, var y] } when x == y => Enum<BackgroundRepeat>(x),
        _ => Enum<BackgroundRepeat>(value),
    };

    private static LengthPercentage? BackgroundPosition(CssValue value, Lengths lengths, Keyword start, Keyword end) => value switch
    {
        CssKeyword { Value: var keyword } when keyword == start => new LengthPercentage(0, true),
        CssKeyword { Value: Keyword.Center } => new LengthPercentage(50, true),
        CssKeyword { Value: var keyword } when keyword == end => new LengthPercentage(100, true),
        _ => lengths.Lp(value),
    };

    private static BackgroundSize? BackgroundSizeOf(CssValue value, Lengths lengths)
    {
        var auto = new LengthPercentageAuto(0, LengthKind.Auto);
        return value switch
        {
            CssKeyword { Value: Keyword.Cover } => new BackgroundSize(BackgroundSizeKind.Cover, auto, auto),
            CssKeyword { Value: Keyword.Contain } => new BackgroundSize(BackgroundSizeKind.Contain, auto, auto),
            CssKeyword { Value: Keyword.Auto } => new BackgroundSize(BackgroundSizeKind.Auto, auto, auto),
            CssList { Items: [var w, var h] } when lengths.Lpa(w, true) is { } width && lengths.Lpa(h, true) is { } height =>
                new BackgroundSize(BackgroundSizeKind.Explicit, width, height),
            _ when lengths.Lpa(value, true) is { } width => new BackgroundSize(BackgroundSizeKind.Explicit, width, auto),
            _ => null,
        };
    }

    private static BackgroundBox? Box(CssValue value) => value switch
    {
        CssKeyword { Value: Keyword.BorderBox } => BackgroundBox.BorderBox,
        CssKeyword { Value: Keyword.PaddingBox } => BackgroundBox.PaddingBox,
        CssKeyword { Value: Keyword.ContentBox } => BackgroundBox.ContentBox,
        CssKeyword { Value: Keyword.Text } => BackgroundBox.Text,
        _ => null,
    };

    /// <summary>local scrolls with the element's contents; without scroll containers in M1 it behaves as scroll.</summary>
    private static BackgroundAttachment? Attachment(CssValue value) => value switch
    {
        CssKeyword { Value: Keyword.Scroll or Keyword.Local } => BackgroundAttachment.Scroll,
        CssKeyword { Value: Keyword.Fixed } => BackgroundAttachment.Fixed,
        _ => null,
    };
}
