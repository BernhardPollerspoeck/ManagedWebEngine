using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// clip-path (CSS Masking 1, §5.1) with the basic shapes of CSS Shapes 1, §3, and the mask longhands and shorthand
/// (§7), with the -webkit- aliases real sites still use. AngleSharp does not parse them; they arrive with their text.
/// </summary>
internal static partial class DeclarationMapper
{
    /// <summary>The names taken out of AngleSharp's declaration factory: DeclarationMapper parses them itself.</summary>
    internal static readonly string[] MaskingPropertyNames =
    [
        "clip-path", "mask", "mask-image", "mask-position", "mask-size", "mask-repeat", "mask-mode", "mask-composite", "mask-clip",
        "mask-origin",
    ];

    private static readonly Dictionary<string, PropertyId> MaskProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        ["clip-path"] = PropertyId.ClipPath,
        ["-webkit-clip-path"] = PropertyId.ClipPath,
        ["mask-image"] = PropertyId.MaskImage,
        ["-webkit-mask-image"] = PropertyId.MaskImage,
        ["mask-size"] = PropertyId.MaskSize,
        ["-webkit-mask-size"] = PropertyId.MaskSize,
        ["mask-repeat"] = PropertyId.MaskRepeat,
        ["-webkit-mask-repeat"] = PropertyId.MaskRepeat,
        ["mask-mode"] = PropertyId.MaskMode,
        ["mask-composite"] = PropertyId.MaskComposite,
        ["-webkit-mask-composite"] = PropertyId.MaskComposite,
        ["mask-clip"] = PropertyId.MaskClip,
        ["-webkit-mask-clip"] = PropertyId.MaskClip,
        ["mask-origin"] = PropertyId.MaskOrigin,
        ["-webkit-mask-origin"] = PropertyId.MaskOrigin,
        ["-webkit-mask-position-x"] = PropertyId.MaskPositionX,
        ["-webkit-mask-position-y"] = PropertyId.MaskPositionY,
    };

    private static readonly PropertyId[] MaskLonghands =
    [
        PropertyId.MaskImage, PropertyId.MaskPositionX, PropertyId.MaskPositionY, PropertyId.MaskSize, PropertyId.MaskRepeat,
        PropertyId.MaskOrigin, PropertyId.MaskClip, PropertyId.MaskComposite, PropertyId.MaskMode,
    ];

    /// <summary>Maps one masking declaration; false if the name is none of them.</summary>
    private static bool AddMasking(List<Declaration> result, string name, string text, bool important, Url baseUrl)
    {
        switch (name)
        {
            case "mask" or "-webkit-mask":
                AddMask(result, text, important, baseUrl);
                return true;
            case "mask-position" or "-webkit-mask-position":
                AddMaskPosition(result, text, important);
                return true;
        }

        if (!MaskProperties.TryGetValue(name, out var id))
        {
            return false;
        }

        var value = WideKeyword(text) is { } wide ? wide
            : UnresolvedDeclarations.Contains(text) ? null
            : MapMaskingValue(id, text, baseUrl, webkit: name.StartsWith('-'));
        if (value is not null)
        {
            result.Add(new Declaration(id, value, important));
        }

        return true;
    }

    private static CssValue? MapMaskingValue(PropertyId id, string text, Url baseUrl, bool webkit) => id switch
    {
        PropertyId.ClipPath => MapClipPath(text),
        PropertyId.MaskImage => MapLayers(PropertyId.BackgroundImage, text, baseUrl),
        PropertyId.MaskSize => text.Contains("calc(", StringComparison.OrdinalIgnoreCase) ? null : MapLayers(PropertyId.BackgroundSize, text, baseUrl),
        PropertyId.MaskPositionX or PropertyId.MaskPositionY => MapLayers(PropertyId.BackgroundPositionX, text, baseUrl),
        _ => MapMaskList(text, layer => MaskLayerKeyword(id, layer, webkit)),
    };

    /// <summary>A comma list of one value per layer; one invalid layer drops the declaration.</summary>
    private static CssValue? MapMaskList(string text, Func<string, CssValue?> map)
    {
        var items = new List<CssValue>();
        foreach (var layer in GradientParser.Split(text, ','))
        {
            if (map(layer.Trim()) is not { } item)
            {
                return null;
            }

            items.Add(item);
        }

        return items.Count switch
        {
            0 => null,
            1 => items[0],
            _ => new CssList(items, ListSeparator.Comma),
        };
    }

    private static CssValue? MaskLayerKeyword(PropertyId id, string layer, bool webkit)
    {
        var tokens = layer.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (id)
        {
            case PropertyId.MaskRepeat when tokens.Length == 2 && IsRepeatStyle(tokens[0]) && IsRepeatStyle(tokens[1]):
                return new CssList([MapKeyword(tokens[0])!, MapKeyword(tokens[1])!], ListSeparator.Space);
            case PropertyId.MaskRepeat when tokens is [var repeat] && (IsRepeatStyle(repeat) || repeat is "repeat-x" or "repeat-y"):
                return MapKeyword(repeat);
            case PropertyId.MaskMode when tokens is ["alpha" or "luminance" or "match-source"]:
                return MapKeyword(tokens[0]);
            case PropertyId.MaskComposite when tokens is [var op]:
                return CompositeKeyword(op, webkit);
            case PropertyId.MaskClip when tokens is [var clip] && (IsGeometryBox(clip) || clip == "no-clip"):
                return MapKeyword(GeometryBox(clip));
            case PropertyId.MaskClip when webkit && tokens is ["text"]:
                // -webkit-mask-clip: text has no equivalent here: the declaration is dropped.
                return null;
            case PropertyId.MaskOrigin when tokens is [var origin] && IsGeometryBox(origin):
                return MapKeyword(GeometryBox(origin));
            default:
                return null;
        }
    }

    /// <summary>
    /// mask-composite; the -webkit- property also takes the Porter-Duff names of the old WebKit syntax (source-over is add,
    /// source-in intersect, source-out subtract, xor exclude).
    /// </summary>
    private static CssKeyword? CompositeKeyword(string token, bool webkit) => token switch
    {
        "add" or "subtract" or "intersect" or "exclude" => MapKeyword(token),
        "source-over" when webkit => new CssKeyword(Keyword.Add),
        "source-in" when webkit => new CssKeyword(Keyword.Intersect),
        "source-out" when webkit => new CssKeyword(Keyword.Subtract),
        "xor" when webkit => new CssKeyword(Keyword.Exclude),
        _ => null,
    };

    private static bool IsGeometryBox(string token) =>
        token is "border-box" or "padding-box" or "content-box" or "margin-box" or "fill-box" or "stroke-box" or "view-box";

    /// <summary>The SVG boxes are the border box of an HTML box (CSS Masking 1, §7.5).</summary>
    private static string GeometryBox(string token) => token is "fill-box" or "stroke-box" or "view-box" ? "border-box" : token;

    /// <summary>mask-position: a comma list of positions, split into the x and y longhands.</summary>
    private static void AddMaskPosition(List<Declaration> result, string text, bool important)
    {
        if (WideKeyword(text) is { } wide)
        {
            result.Add(new Declaration(PropertyId.MaskPositionX, wide, important));
            result.Add(new Declaration(PropertyId.MaskPositionY, wide, important));
            return;
        }

        if (UnresolvedDeclarations.Contains(text) || text.Contains("calc(", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var xs = new List<CssValue>();
        var ys = new List<CssValue>();
        foreach (var layer in GradientParser.Split(text, ','))
        {
            var tokens = layer.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (tokens.Count is 0 or > 4 || !tokens.All(t => IsPositionToken(t.ToLowerInvariant())) || BackgroundPositionOf(tokens) is not { } xy)
            {
                return;
            }

            xs.Add(xy.X);
            ys.Add(xy.Y);
        }

        result.Add(new Declaration(PropertyId.MaskPositionX, xs.Count == 1 ? xs[0] : new CssList(xs, ListSeparator.Comma), important));
        result.Add(new Declaration(PropertyId.MaskPositionY, ys.Count == 1 ? ys[0] : new CssList(ys, ListSeparator.Comma), important));
    }

    private sealed class MaskLayerValues
    {
        public CssValue Image { get; set; } = new CssKeyword(Keyword.None);
        public CssValue PositionX { get; set; } = new CssPercentage(0);
        public CssValue PositionY { get; set; } = new CssPercentage(0);
        public CssValue Size { get; set; } = new CssKeyword(Keyword.Auto);
        public CssValue Repeat { get; set; } = new CssKeyword(Keyword.Repeat);
        public CssValue Origin { get; set; } = new CssKeyword(Keyword.BorderBox);
        public CssValue Clip { get; set; } = new CssKeyword(Keyword.BorderBox);
        public CssValue Composite { get; set; } = new CssKeyword(Keyword.Add);
        public CssValue Mode { get; set; } = new CssKeyword(Keyword.MatchSource);
    }

    /// <summary>The mask shorthand: every longhand of every layer, the omitted ones at their initial values.</summary>
    private static void AddMask(List<Declaration> result, string text, bool important, Url baseUrl)
    {
        if (WideKeyword(text) is { } wide)
        {
            result.AddRange(MaskLonghands.Select(property => new Declaration(property, wide, important)));
            return;
        }

        if (UnresolvedDeclarations.Contains(text) || text.Contains("calc(", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var layers = new List<MaskLayerValues>();
        foreach (var layerText in GradientParser.Split(text, ','))
        {
            if (MaskLayerOf(layerText, baseUrl) is not { } layer)
            {
                return;
            }

            layers.Add(layer);
        }

        if (layers.Count == 0)
        {
            return;
        }

        void Add(PropertyId property, Func<MaskLayerValues, CssValue> value) => result.Add(new Declaration(property,
            layers.Count == 1 ? value(layers[0]) : new CssList(layers.Select(value).ToList(), ListSeparator.Comma), important));

        Add(PropertyId.MaskImage, layer => layer.Image);
        Add(PropertyId.MaskPositionX, layer => layer.PositionX);
        Add(PropertyId.MaskPositionY, layer => layer.PositionY);
        Add(PropertyId.MaskSize, layer => layer.Size);
        Add(PropertyId.MaskRepeat, layer => layer.Repeat);
        Add(PropertyId.MaskOrigin, layer => layer.Origin);
        Add(PropertyId.MaskClip, layer => layer.Clip);
        Add(PropertyId.MaskComposite, layer => layer.Composite);
        Add(PropertyId.MaskMode, layer => layer.Mode);
    }

    /// <summary>One layer: image, position [/ size], repeat, one or two boxes (or no-clip), composite and mode, in any order.</summary>
    private static MaskLayerValues? MaskLayerOf(string text, Url baseUrl)
    {
        var tokens = BackgroundTokens(text);
        var layer = new MaskLayerValues();
        bool image = false, position = false, repeat = false, composite = false, mode = false;
        var boxes = new List<string>();
        var i = 0;
        while (i < tokens.Count)
        {
            var token = tokens[i];
            var lower = token.ToLowerInvariant();
            if (!image && (lower == "none" || lower.StartsWith("url(", StringComparison.Ordinal) || lower.Contains("gradient(", StringComparison.Ordinal)))
            {
                if (MapImage(token, baseUrl) is not { } value)
                {
                    return null;
                }

                layer.Image = value;
                image = true;
                i++;
            }
            else if (!position && IsPositionToken(lower))
            {
                var end = i;
                while (end < tokens.Count && end - i < 4 && IsPositionToken(tokens[end].ToLowerInvariant()))
                {
                    end++;
                }

                if (BackgroundPositionOf(tokens[i..end]) is not { } xy)
                {
                    return null;
                }

                (layer.PositionX, layer.PositionY) = xy;
                position = true;
                i = end;
                if (i < tokens.Count && tokens[i] == "/")
                {
                    var sizeEnd = i + 1;
                    while (sizeEnd < tokens.Count && sizeEnd - i - 1 < 2 && IsSizeToken(tokens[sizeEnd].ToLowerInvariant()))
                    {
                        sizeEnd++;
                    }

                    var sizes = tokens[(i + 1)..sizeEnd].Select(t => MapToken(PropertyId.BackgroundSize, t)).ToList();
                    if (sizes.Count == 0 || sizes.Contains(null)
                        || (sizes.Count == 2 && sizes.Any(s => s is CssKeyword { Value: Keyword.Cover or Keyword.Contain })))
                    {
                        return null;
                    }

                    layer.Size = sizes.Count == 1 ? sizes[0]! : new CssList(sizes!, ListSeparator.Space);
                    i = sizeEnd;
                }
            }
            else if (!repeat && lower is "repeat-x" or "repeat-y")
            {
                layer.Repeat = MapKeyword(lower)!;
                repeat = true;
                i++;
            }
            else if (!repeat && IsRepeatStyle(lower))
            {
                if (i + 1 < tokens.Count && IsRepeatStyle(tokens[i + 1].ToLowerInvariant()))
                {
                    layer.Repeat = new CssList([MapKeyword(lower)!, MapKeyword(tokens[i + 1])!], ListSeparator.Space);
                    i += 2;
                }
                else
                {
                    layer.Repeat = MapKeyword(lower)!;
                    i++;
                }

                repeat = true;
            }
            else if (boxes.Count < 2 && (IsGeometryBox(lower) || (lower == "no-clip" && boxes.Count <= 1)))
            {
                boxes.Add(lower);
                i++;
            }
            else if (!composite && CompositeKeyword(lower, webkit: false) is { } op)
            {
                layer.Composite = op;
                composite = true;
                i++;
            }
            else if (!mode && lower is "alpha" or "luminance" or "match-source")
            {
                layer.Mode = MapKeyword(lower)!;
                mode = true;
                i++;
            }
            else
            {
                return null;
            }
        }

        // One box sets origin and clip; two set origin, then clip. no-clip is a clip only.
        switch (boxes)
        {
            case ["no-clip"]:
                layer.Clip = new CssKeyword(Keyword.NoClip);
                break;
            case [var both]:
                layer.Origin = layer.Clip = MapKeyword(GeometryBox(both))!;
                break;
            case ["no-clip", _]:
                return null;
            case [var origin, var clip]:
                layer.Origin = MapKeyword(GeometryBox(origin))!;
                layer.Clip = MapKeyword(GeometryBox(clip))!;
                break;
        }

        return layer;
    }

    /// <summary>
    /// clip-path: none, or a basic shape and/or a reference box. The shape is a <see cref="CssFunction"/> with its arguments in
    /// a fixed order (see <see cref="MapBasicShape"/>); with a box both form a space list, shape first.
    /// url() references to SVG &lt;clipPath&gt; elements are not supported and drop the declaration.
    /// </summary>
    private static CssValue? MapClipPath(string text)
    {
        if (text.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return new CssKeyword(Keyword.None);
        }

        CssFunction? shape = null;
        CssKeyword? box = null;
        foreach (var token in GradientParser.Split(text, ' '))
        {
            var lower = token.ToLowerInvariant();
            if (box is null && IsGeometryBox(lower))
            {
                box = MapKeyword(GeometryBox(lower));
            }
            else if (shape is null && token.EndsWith(')') && token.IndexOf('(', StringComparison.Ordinal) is > 0 and var open)
            {
                shape = MapBasicShape(lower[..open], token[(open + 1)..^1].Trim());
                if (shape is null)
                {
                    return null;
                }
            }
            else
            {
                return null;
            }
        }

        return (shape, box) switch
        {
            (null, null) => null,
            (null, { } onlyBox) => onlyBox,
            ({ } onlyShape, null) => onlyShape,
            _ => new CssList([shape, box], ListSeparator.Space),
        };
    }

    /// <summary>
    /// A basic shape as a function with normalised arguments:
    /// inset/rect/xywh: four values, then the eight radii (horizontal top-left, top-right, bottom-right, bottom-left, then
    /// vertical); circle: radius, centre x, centre y; ellipse: two radii and the centre; polygon and path: the fill rule,
    /// then the points (x y pairs) or the path data as a string.
    /// </summary>
    private static CssFunction? MapBasicShape(string name, string arguments)
    {
        switch (name)
        {
            case "inset" or "rect" or "xywh":
            {
                var round = RoundIndex(arguments);
                var main = round < 0 ? arguments : arguments[..round];
                var tokens = GradientParser.Split(main, ' ');
                var values = new List<CssValue>();
                foreach (var token in tokens)
                {
                    var value = token.Equals("auto", StringComparison.OrdinalIgnoreCase) && name == "rect"
                        ? new CssKeyword(Keyword.Auto)
                        : ShapeLength(token);
                    if (value is null)
                    {
                        return null;
                    }

                    values.Add(value);
                }

                // inset() takes one to four offsets like margin; rect() and xywh() exactly four.
                if (name == "inset")
                {
                    values = values.Count switch
                    {
                        1 => [values[0], values[0], values[0], values[0]],
                        2 => [values[0], values[1], values[0], values[1]],
                        3 => [values[0], values[1], values[2], values[1]],
                        4 => values,
                        _ => [],
                    };
                }

                if (values.Count != 4 || (name == "xywh" && values.Skip(2).Any(v => v is CssLength { Value: < 0 } or CssPercentage { Value: < 0 })))
                {
                    return null;
                }

                if (ShapeRadii(round < 0 ? null : arguments[(round + 5)..]) is not { } radii)
                {
                    return null;
                }

                return new CssFunction(name, [.. values, .. radii]);
            }

            case "circle" or "ellipse":
            {
                var tokens = GradientParser.Split(arguments, ' ');
                var at = tokens.FindIndex(t => t.Equals("at", StringComparison.OrdinalIgnoreCase));
                var radiusTokens = at < 0 ? tokens : tokens[..at];
                var radii = new List<CssValue>();
                foreach (var token in radiusTokens)
                {
                    var lower = token.ToLowerInvariant();
                    var radius = lower is "closest-side" or "farthest-side" ? MapKeyword(lower) : ShapeLength(token);
                    if (radius is null or CssLength { Value: < 0 } or CssPercentage { Value: < 0 })
                    {
                        return null;
                    }

                    radii.Add(radius);
                }

                var count = name == "circle" ? 1 : 2;
                if (radii.Count == 0)
                {
                    radii = name == "circle" ? [new CssKeyword(Keyword.ClosestSide)] : [new CssKeyword(Keyword.ClosestSide), new CssKeyword(Keyword.ClosestSide)];
                }

                if (radii.Count != count)
                {
                    return null;
                }

                CssValue x = new CssPercentage(50), y = new CssPercentage(50);
                if (at >= 0)
                {
                    var position = tokens[(at + 1)..];
                    if (position.Count is 0 or > 4 || !position.All(t => IsPositionToken(t.ToLowerInvariant())) || BackgroundPositionOf(position) is not { } xy)
                    {
                        return null;
                    }

                    (x, y) = xy;
                }

                return new CssFunction(name, [.. radii, x, y]);
            }

            case "polygon":
            {
                var parts = GradientParser.Split(arguments, ',');
                var rule = FillRuleOf(ref parts);
                if (rule is null || parts.Count == 0)
                {
                    return null;
                }

                var values = new List<CssValue> { rule };
                foreach (var part in parts)
                {
                    var xy = GradientParser.Split(part, ' ');
                    if (xy.Count != 2 || ShapeLength(xy[0]) is not { } x || ShapeLength(xy[1]) is not { } y)
                    {
                        return null;
                    }

                    values.Add(x);
                    values.Add(y);
                }

                return new CssFunction(name, values);
            }

            case "path":
            {
                var parts = GradientParser.Split(arguments, ',');
                var rule = FillRuleOf(ref parts);
                if (rule is null || parts.Count != 1 || Unquote(parts[0].Trim()) is not { } data)
                {
                    return null;
                }

                return new CssFunction(name, [rule, new CssString(data)]);
            }

            default:
                return null;
        }
    }

    /// <summary>The leading fill rule of polygon() and path() (taken off the parts); nonzero when there is none.</summary>
    private static CssKeyword? FillRuleOf(ref List<string> parts)
    {
        if (parts.Count == 0)
        {
            return null;
        }

        var first = parts[0].Trim().ToLowerInvariant();
        if (first is "nonzero" or "evenodd")
        {
            parts = parts[1..];
            return MapKeyword(first);
        }

        return new CssKeyword(Keyword.NonZero);
    }

    /// <summary>The position of " round " at the top level of the arguments, or -1.</summary>
    private static int RoundIndex(string arguments)
    {
        var depth = 0;
        for (var i = 0; i + 5 <= arguments.Length; i++)
        {
            depth += arguments[i] == '(' ? 1 : arguments[i] == ')' ? -1 : 0;
            if (depth == 0 && (i == 0 || arguments[i - 1] == ' ') && string.Compare(arguments, i, "round", 0, 5, StringComparison.OrdinalIgnoreCase) == 0
                && (i + 5 == arguments.Length || arguments[i + 5] == ' '))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The border-radius syntax of "round": one to four horizontal radii [/ one to four vertical], as eight values.</summary>
    private static List<CssValue>? ShapeRadii(string? text)
    {
        CssValue zero = new CssLength(0, LengthUnit.Px);
        if (text is null)
        {
            return [zero, zero, zero, zero, zero, zero, zero, zero];
        }

        var halves = text.Split('/');
        if (halves.Length > 2)
        {
            return null;
        }

        static List<CssValue>? Corners(string half)
        {
            var values = new List<CssValue>();
            foreach (var token in GradientParser.Split(half.Trim(), ' '))
            {
                if (ShapeLength(token) is not { } value || value is CssLength { Value: < 0 } or CssPercentage { Value: < 0 })
                {
                    return null;
                }

                values.Add(value);
            }

            return values.Count switch
            {
                1 => [values[0], values[0], values[0], values[0]],
                2 => [values[0], values[1], values[0], values[1]],
                3 => [values[0], values[1], values[2], values[1]],
                4 => values,
                _ => null,
            };
        }

        var horizontal = Corners(halves[0]);
        var vertical = halves.Length == 2 ? Corners(halves[1]) : horizontal;
        return horizontal is null || vertical is null ? null : [.. horizontal, .. vertical];
    }

    /// <summary>A length or percentage in a shape (calc() included).</summary>
    private static CssValue? ShapeLength(string token) =>
        MapToken(PropertyId.Width, token.Trim()) is { } value and (CssLength or CssPercentage or CssCalc or CssMath) ? value : null;
}
