using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>The background shorthand (CSS Backgrounds 3, §3.10), expanded from its specified text into the layer longhands.</summary>
internal static partial class DeclarationMapper
{
    private static readonly PropertyId[] BackgroundLonghands =
    [
        PropertyId.BackgroundImage, PropertyId.BackgroundPositionX, PropertyId.BackgroundPositionY, PropertyId.BackgroundSize,
        PropertyId.BackgroundRepeat, PropertyId.BackgroundAttachment, PropertyId.BackgroundOrigin, PropertyId.BackgroundClip,
        PropertyId.BackgroundColor,
    ];

    private sealed class BackgroundLayerValues
    {
        public CssValue Image { get; set; } = new CssKeyword(Keyword.None);
        public CssValue PositionX { get; set; } = new CssPercentage(0);
        public CssValue PositionY { get; set; } = new CssPercentage(0);
        public CssValue Size { get; set; } = new CssKeyword(Keyword.Auto);
        public CssValue Repeat { get; set; } = new CssKeyword(Keyword.Repeat);
        public CssValue Attachment { get; set; } = new CssKeyword(Keyword.Scroll);
        public CssValue Origin { get; set; } = new CssKeyword(Keyword.PaddingBox);
        public CssValue Clip { get; set; } = new CssKeyword(Keyword.BorderBox);
        public CssValue? Color { get; set; }
    }

    /// <summary>Every longhand of every layer is set, the omitted ones to their initial values; an invalid layer drops the declaration.</summary>
    private static void AddBackground(List<Declaration> result, string text, bool important, Url baseUrl)
    {
        if (WideKeyword(text) is { } wide)
        {
            result.AddRange(BackgroundLonghands.Select(property => new Declaration(property, wide, important)));
            return;
        }

        if (text.Contains("var(", StringComparison.OrdinalIgnoreCase) || text.Contains("calc(", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var texts = GradientParser.Split(text, ',');
        var layers = new List<BackgroundLayerValues>(texts.Count);
        for (var i = 0; i < texts.Count; i++)
        {
            if (BackgroundLayer(texts[i], i == texts.Count - 1, baseUrl) is not { } layer)
            {
                return;
            }

            layers.Add(layer);
        }

        if (layers.Count == 0)
        {
            return;
        }

        void Add(PropertyId property, Func<BackgroundLayerValues, CssValue> value) => result.Add(new Declaration(property,
            layers.Count == 1 ? value(layers[0]) : new CssList(layers.Select(value).ToList(), ListSeparator.Comma), important));

        Add(PropertyId.BackgroundImage, layer => layer.Image);
        Add(PropertyId.BackgroundPositionX, layer => layer.PositionX);
        Add(PropertyId.BackgroundPositionY, layer => layer.PositionY);
        Add(PropertyId.BackgroundSize, layer => layer.Size);
        Add(PropertyId.BackgroundRepeat, layer => layer.Repeat);
        Add(PropertyId.BackgroundAttachment, layer => layer.Attachment);
        Add(PropertyId.BackgroundOrigin, layer => layer.Origin);
        Add(PropertyId.BackgroundClip, layer => layer.Clip);
        result.Add(new Declaration(PropertyId.BackgroundColor, layers[^1].Color ?? new CssColorValue(new Color(0, 0, 0, 0)), important));
    }

    /// <summary>One layer: image, position [/ size], repeat, attachment, one or two boxes, and on the final layer a colour, in any order.</summary>
    private static BackgroundLayerValues? BackgroundLayer(string text, bool final, Url baseUrl)
    {
        var tokens = BackgroundTokens(text);
        var layer = new BackgroundLayerValues();
        bool image = false, position = false, repeat = false, attachment = false;
        var boxes = new List<Keyword>();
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
            else if (!attachment && lower is "scroll" or "fixed" or "local")
            {
                layer.Attachment = MapKeyword(lower)!;
                attachment = true;
                i++;
            }
            else if (boxes.Count < 2 && lower is "border-box" or "padding-box" or "content-box" or "text")
            {
                boxes.Add(MapKeyword(lower)!.Value);
                i++;
            }
            else if (final && layer.Color is null && GradientParser.ParseColor(token) is { } color)
            {
                layer.Color = color;
                i++;
            }
            else
            {
                return null;
            }
        }

        // One box sets origin and clip; two set origin, then clip. "text" is a clip only.
        switch (boxes)
        {
            case [Keyword.Text]:
                layer.Clip = new CssKeyword(Keyword.Text);
                break;
            case [var both]:
                layer.Origin = layer.Clip = new CssKeyword(both);
                break;
            case [Keyword.Text, _]:
                return null;
            case [var origin, var clip]:
                layer.Origin = new CssKeyword(origin);
                layer.Clip = new CssKeyword(clip);
                break;
        }

        return layer;
    }

    /// <summary>
    /// A position of one to four values (CSS Backgrounds 3, §3.6) as x and y; keywords become percentages. An offset from
    /// the right or bottom edge is kept for percentages (right 10% is 90%); a length offset from there cannot be one
    /// length-percentage and falls back to the edge itself.
    /// </summary>
    private static (CssValue X, CssValue Y)? BackgroundPositionOf(List<string> tokens)
    {
        if (tokens.Count <= 2)
        {
            return GradientParser.Center(tokens);
        }

        CssValue? x = null, y = null;
        var i = 0;
        while (i < tokens.Count)
        {
            var keyword = tokens[i].ToLowerInvariant();
            if (keyword is not ("left" or "right" or "top" or "bottom" or "center"))
            {
                return null;
            }

            CssValue? offset = null;
            if (i + 1 < tokens.Count && MapToken(PropertyId.BackgroundPositionX, tokens[i + 1]) is CssLength or CssPercentage)
            {
                offset = MapToken(PropertyId.BackgroundPositionX, tokens[i + 1]);
                i++;
            }

            i++;
            CssValue value = (keyword, offset) switch
            {
                ("center", null) => new CssPercentage(50),
                ("center", _) => null!,
                ("left" or "top", null) => new CssPercentage(0),
                ("left" or "top", _) => offset,
                (_, CssPercentage percentage) => new CssPercentage(100 - percentage.Value),
                _ => new CssPercentage(100),
            };
            if (value is null)
            {
                return null;
            }

            var horizontal = keyword is "left" or "right" || (keyword == "center" && x is null && y is not null);
            if (horizontal ? x is not null : y is not null)
            {
                horizontal = !horizontal;
                if (keyword != "center" || (horizontal ? x is not null : y is not null))
                {
                    return null;
                }
            }

            if (horizontal)
            {
                x = value;
            }
            else
            {
                y = value;
            }
        }

        return x is not null && y is not null ? (x, y) : null;
    }

    private static bool IsPositionToken(string token) =>
        token is "left" or "right" or "top" or "bottom" or "center" || MapToken(PropertyId.BackgroundPositionX, token) is CssLength or CssPercentage;

    private static bool IsSizeToken(string token) =>
        token is "auto" or "cover" or "contain" || MapToken(PropertyId.BackgroundSize, token) is CssLength or CssPercentage;

    private static bool IsRepeatStyle(string token) => token is "repeat" or "space" or "round" or "no-repeat";

    /// <summary>Tokens split at spaces outside parentheses, with "/" a token of its own.</summary>
    private static List<string> BackgroundTokens(string text)
    {
        var tokens = new List<string>();
        foreach (var part in GradientParser.Split(text, ' '))
        {
            var depth = 0;
            var start = 0;
            for (var i = 0; i < part.Length; i++)
            {
                depth += part[i] == '(' ? 1 : part[i] == ')' ? -1 : 0;
                if (part[i] == '/' && depth == 0)
                {
                    if (i > start)
                    {
                        tokens.Add(part[start..i]);
                    }

                    tokens.Add("/");
                    start = i + 1;
                }
            }

            if (start < part.Length)
            {
                tokens.Add(part[start..]);
            }
        }

        return tokens;
    }
}
