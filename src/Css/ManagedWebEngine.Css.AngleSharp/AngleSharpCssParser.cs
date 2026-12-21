using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Css;
using AngleSharp.Css.Dom;
using AngleSharp.Css.Parser;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// <see cref="ICssParser"/> on AngleSharp.Css: CSS text in, the own stylesheet model out. Never throws;
/// invalid declarations and rules are dropped. @keyframes is kept as <see cref="KeyframesRule"/> (#1184).
/// </summary>
public sealed partial class AngleSharpCssParser : ICssParser
{
    // AngleSharp knows font-variant only with its CSS 2 values (normal, small-caps). It is taken out of the declaration
    // factory, so it arrives as an unknown declaration with its text, and DeclarationMapper expands the full CSS Fonts 4
    // shorthand. Unknown declarations are kept for that; the mapper drops every property it does not know.
    private readonly CssParser _parser = new(new CssParserOptions
    {
        IsIncludingUnknownDeclarations = true,
        IsIncludingUnknownRules = false,
        IsToleratingInvalidSelectors = false,
    }, BrowsingContext.New(Configuration.Default.WithCss().WithOnly<IDeclarationFactory>(new BackgroundDeclarationFactory(new WebkitBoxDeclarationFactory(DeclarationFactory())))));

    private static DefaultDeclarationFactory DeclarationFactory()
    {
        var factory = new DefaultDeclarationFactory();
        factory.Unregister("font-variant");

        // The filter effects and compositing properties are parsed by DeclarationMapper from their text (#1238).
        foreach (var name in (string[])["filter", "backdrop-filter", "mix-blend-mode", "isolation"])
        {
            factory.Unregister(name);
        }

        // Generated content, counters, quotes and the list-style properties are parsed by DeclarationMapper (#1237): AngleSharp
        // knows neither counter-set, reversed() nor gradients in list-style-image.
        foreach (var name in (string[])["content", "counter-reset", "counter-increment", "quotes", "list-style", "list-style-image"])
        {
            factory.Unregister(name);
        }

        // AngleSharp reads "container: a b" as a name and a type; DeclarationMapper expands the shorthand itself (#1242).
        factory.Unregister("container");

        // The transition and animation properties are parsed by DeclarationMapper (#1184).
        foreach (var name in DeclarationMapper.AnimationPropertyNames)
        {
            factory.Unregister(name);
        }

        // clip-path and the mask properties are parsed by DeclarationMapper (#1239).
        foreach (var name in DeclarationMapper.MaskingPropertyNames)
        {
            factory.Unregister(name);
        }

        return factory;
    }

    public StyleSheet ParseStyleSheet(string text, in CssParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(text);

        // AngleSharp does not know layer() in @import and turns such an import into "not all"; take it out first.
        var importLayers = ExtractImportLayers(text, out var rewritten);

        // AngleSharp drops nested rules it does not know and the container query units (#1242): expanded and renamed first.
        rewritten = CssNesting.Flatten(CssNesting.HideContainerUnits(rewritten));

        // AngleSharp drops ::slotted() (CSS Scoping 3.2.2); it becomes :is() with a marker type the selector mapper turns back.
        if (rewritten.Contains("::slotted(", StringComparison.OrdinalIgnoreCase))
        {
            rewritten = rewritten.Replace("::slotted(", ":is(" + SelectorMapper.SlottedMarker + ",", StringComparison.OrdinalIgnoreCase);
        }

        // AngleSharp drops or mangles :has(), :lang() lists, :user-valid, :user-invalid and ::placeholder: hide them (#1234),
        // after the flattening, so the selectors of nested rules are hidden too.
        rewritten = SelectorEncoding.EncodeSheet(rewritten);

        // AngleSharp drops the page selector and the size of @page (#1301): their blocks are kept aside and read here.
        var pages = PageRules.Extract(rewritten, out rewritten);
        var sheet = _parser.ParseStyleSheet(rewritten);
        var importIndex = 0;
        var lines = new RuleLines(rewritten, Math.Max(0, options.FirstLine - 1));
        return new StyleSheet(MapRules(sheet.Rules, options.BaseUrl, importLayers, ref importIndex, lines, pages), options.BaseUrl, options.Origin);
    }

    public DeclarationBlock ParseDeclarations(string text, in CssParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(text);
        var style = _parser.ParseDeclaration(CssNesting.HideContainerUnits(text));
        return style is null ? new DeclarationBlock([]) : DeclarationMapper.Map(style, options.BaseUrl);
    }

    public SelectorList? ParseSelector(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return SelectorMapper.Parse(text);
    }

    /// <summary>
    /// The one check behind @supports: a property and value are supported when the engine maps them to at least one
    /// own declaration, so every property the mapper learns later counts automatically.
    /// </summary>
    internal bool IsSupported(string property, string value)
    {
        if (value.Contains('!', StringComparison.Ordinal))
        {
            return false;
        }

        var style = _parser.ParseDeclaration(property + ": " + CssNesting.HideContainerUnits(value));
        return style is not null && DeclarationMapper.Map(style, UserAgentStyleSheet.BaseUrl).Declarations.Count > 0;
    }

    private List<CssRule> MapRules(ICssRuleList rules, Url baseUrl, List<(bool Layered, string? Name)> importLayers, ref int importIndex,
        RuleLines lines, IReadOnlyList<(string Selector, string Body, IReadOnlyList<(string Name, string Body)> MarginBoxes)> pages)
    {
        var result = new List<CssRule>();
        foreach (var rule in rules)
        {
            switch (rule)
            {
                case ICssStyleRule style when style.Selector is not null && SelectorMapper.Map(style.Selector) is { } selectors:
                    result.Add(new StyleRule(selectors, DeclarationMapper.Map(style.Style, baseUrl))
                    {
                        SelectorText = SelectorMapper.RestoreSlotted(SelectorEncoding.DecodeText(style.SelectorText)),
                        Line = lines.Find(style.SelectorText),
                    });
                    break;
                case ICssMediaRule media:
                    result.Add(new MediaRule(MapMedia(media.Media), MapRules(media.Rules, baseUrl, importLayers, ref importIndex, lines, pages)));
                    break;
                case ICssSupportsRule supports:
                    var condition = supports.ConditionText ?? string.Empty;
                    result.Add(new SupportsRule(condition, new SupportsEvaluator(condition, this).Evaluate(), MapRules(supports.Rules, baseUrl, importLayers, ref importIndex, lines, pages)));
                    break;
                case ICssContainerRule container:
                    var containerName = string.IsNullOrWhiteSpace(container.ContainerName) ? null : container.ContainerName.Trim();
                    var query = container.ContainerQuery?.Trim() ?? string.Empty;
                    if (containerName is not null && containerName.Equals("not", StringComparison.OrdinalIgnoreCase))
                    {
                        // AngleSharp takes the "not" of "@container not (...)" for a container name.
                        query = containerName + " " + query;
                        containerName = null;
                    }

                    result.Add(new ContainerRule(containerName, MapContainerCondition(query), MapRules(container.Rules, baseUrl, importLayers, ref importIndex, lines, pages))
                    {
                        ConditionText = container.ConditionText?.Trim() ?? query,
                    });
                    break;
                case ICssLayerRule { IsStatement: true } layer:
                    var names = layer.Name.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    if (names.Length > 0)
                    {
                        result.Add(new LayerStatementRule(names));
                    }

                    break;
                case ICssLayerRule layer:
                    var name = string.IsNullOrWhiteSpace(layer.Name) ? null : layer.Name.Trim();
                    result.Add(new LayerBlockRule(name, MapRules(layer.Rules, baseUrl, importLayers, ref importIndex, lines, pages)));
                    break;
                case ICssImportRule import:
                    var (layered, layerName) = importIndex < importLayers.Count ? importLayers[importIndex] : (false, null);
                    importIndex++;
                    // An import whose media cannot be read is dropped, as before #1146: Core does not evaluate import media.
                    if (Url.TryParse(import.Href, baseUrl, out var url) && url is not null && MapMedia(import.Media, out var readable) is var importMedia && readable)
                    {
                        result.Add(new ImportRule(url, importMedia) { Layered = layered, LayerName = layerName });
                    }

                    break;
                case ICssFontFaceRule fontFace when FontFaceMapper.Map(fontFace, baseUrl) is { } face:
                    result.Add(face);
                    break;
                case ICssKeyframesRule keyframes when MapKeyframes(keyframes, baseUrl) is { } keyframesRule:
                    result.Add(keyframesRule);
                    break;
                case ICssPageRule page when PageRules.Index(page) is { } index && index < pages.Count
                                            && PageRules.Map(pages[index], text => _parser.ParseDeclaration(text), baseUrl) is { } pageRule:
                    result.Add(pageRule);
                    break;
            }
        }

        return result;
    }

    // @keyframes (CSS Animations 1, §3): a block with an invalid selector is dropped, the rule itself stays.
    private static KeyframesRule? MapKeyframes(ICssKeyframesRule rule, Url baseUrl)
    {
        var name = rule.Name?.Trim() ?? string.Empty;
        if (name.Length >= 2 && name[0] is '"' or '\'' && name[^1] == name[0])
        {
            name = name[1..^1];
        }

        if (name.Length == 0 || name.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var keyframes = new List<Keyframe>();
        foreach (var child in rule.Rules)
        {
            if (child is not ICssKeyframeRule keyframe || KeyframeOffsets(keyframe.KeyText) is not { } offsets)
            {
                continue;
            }

            var declarations = DeclarationMapper.Map(keyframe.Style, baseUrl);
            var kept = declarations.Declarations.Where(d => !d.Important && IsAnimatableInKeyframe(d.Property)).ToList();
            keyframes.Add(new Keyframe(offsets, declarations with { Declarations = kept }));
        }

        return new KeyframesRule(name, keyframes);
    }

    private static bool IsAnimatableInKeyframe(PropertyId property) =>
        property == PropertyId.AnimationTimingFunction || property is not (>= PropertyId.TransitionProperty and <= PropertyId.AnimationDelay);

    // "from, 50%, to" → 0, 0.5, 1; null if a selector is not from, to or a percentage from 0% to 100%.
    private static List<float>? KeyframeOffsets(string? keyText)
    {
        var offsets = new List<float>();
        foreach (var part in (keyText ?? string.Empty).Split(',', StringSplitOptions.TrimEntries))
        {
            var lower = part.ToLowerInvariant();
            if (lower == "from")
            {
                offsets.Add(0);
            }
            else if (lower == "to")
            {
                offsets.Add(1);
            }
            else if (lower.EndsWith('%') && float.TryParse(lower[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
                && percent is >= 0 and <= 100)
            {
                offsets.Add(percent / 100);
            }
            else
            {
                return null;
            }
        }

        return offsets.Count > 0 ? offsets : null;
    }

    private static MediaQueryList MapMedia(IMediaList media) => MapMedia(media, out _);

    /// <param name="readable">False if a query could not be read and became "not all".</param>
    private static MediaQueryList MapMedia(IMediaList media, out bool readable)
    {
        readable = true;
        var queries = new List<MediaQuery>();
        foreach (var medium in media)
        {
            var type = string.IsNullOrEmpty(medium.Type) ? "all" : medium.Type.ToLowerInvariant();

            // AngleSharp keeps the feature names but loses the range operators; its serialization keeps both.
            var features = MapFeatures(medium.ToCss());
            readable &= features is not null;

            // A query that cannot be understood is "not all" (Media Queries 4, 3.2).
            queries.Add(features is null ? new MediaQuery(true, "all", []) : new MediaQuery(medium.IsInverse, type, features));
        }

        return new MediaQueryList(queries);
    }

    /// <summary>The features of one query: every top-level (...) group of its text; null if one cannot be read.</summary>
    private static List<MediaFeature>? MapFeatures(string text)
    {
        var features = new List<MediaFeature>();
        var depth = 0;
        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '(')
            {
                if (depth++ == 0)
                {
                    start = i + 1;
                }
            }
            else if (text[i] == ')' && depth > 0 && --depth == 0)
            {
                if (!AddFeature(text[start..i].Trim(), features))
                {
                    return null;
                }
            }
        }

        return features;
    }

    private static bool AddFeature(string text, List<MediaFeature> features)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            if (MapFeatureValue(text[(colon + 1)..]) is not { } value)
            {
                return false;
            }

            features.Add(new MediaFeature(text[..colon].Trim().ToLowerInvariant(), MediaComparison.Equal, value));
            return true;
        }

        var parts = RangeOperator().Split(text).Select(p => p.Trim()).ToArray();
        if (parts.Length == 1)
        {
            features.Add(new MediaFeature(text.ToLowerInvariant(), MediaComparison.Boolean, null));
            return true;
        }

        // The split keeps the operators: name op value, value op name, or value op name op value.
        switch (parts.Length)
        {
            case 3 when MapFeatureValue(parts[2]) is { } value && IsFeatureName(parts[0]):
                features.Add(new MediaFeature(parts[0].ToLowerInvariant(), Comparison(parts[1]), value));
                return true;
            case 3 when MapFeatureValue(parts[0]) is { } value && IsFeatureName(parts[2]):
                features.Add(new MediaFeature(parts[2].ToLowerInvariant(), Flip(Comparison(parts[1])), value));
                return true;
            case 5 when MapFeatureValue(parts[0]) is { } low && MapFeatureValue(parts[4]) is { } high && IsFeatureName(parts[2])
                && parts[1][0] == parts[3][0] && parts[1][0] != '=':
                var name = parts[2].ToLowerInvariant();
                features.Add(new MediaFeature(name, Flip(Comparison(parts[1])), low));
                features.Add(new MediaFeature(name, Comparison(parts[3]), high));
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// A container query condition (CSS Conditional 5, 6.1): <c>not</c> a query in parens, or queries in parens joined by
    /// only <c>and</c> or only <c>or</c>; a query in parens is a condition or a size feature. Null if it cannot be read.
    /// </summary>
    internal static ContainerCondition? MapContainerCondition(string text)
    {
        text = text.Trim();
        if (StartsWithWord(text, "not"))
        {
            return MapQueryInParens(text[3..].Trim(), out var rest) is { } inner && rest.Length == 0 ? new ContainerNot(inner) : null;
        }

        var items = new List<ContainerCondition>();
        string? joiner = null;
        while (true)
        {
            if (MapQueryInParens(text, out var rest) is not { } item)
            {
                return null;
            }

            items.Add(item);
            if (rest.Length == 0)
            {
                break;
            }

            var word = StartsWithWord(rest, "and") ? "and" : StartsWithWord(rest, "or") ? "or" : null;
            if (word is null || (joiner is not null && joiner != word))
            {
                return null;
            }

            joiner = word;
            text = rest[word.Length..].Trim();
        }

        return items.Count == 1 ? items[0] : joiner == "and" ? new ContainerAnd(items) : new ContainerOr(items);
    }

    // One "( ... )" at the start of text: a nested condition or a size feature; rest is the text after it.
    private static ContainerCondition? MapQueryInParens(string text, out string rest)
    {
        rest = string.Empty;
        if (!text.StartsWith('('))
        {
            return null;
        }

        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '(')
            {
                depth++;
            }
            else if (text[i] == ')' && --depth == 0)
            {
                var inner = text[1..i].Trim();
                rest = text[(i + 1)..].Trim();
                if (inner.StartsWith('(') || StartsWithWord(inner, "not"))
                {
                    return MapContainerCondition(inner);
                }

                var features = new List<MediaFeature>();
                if (!AddFeature(inner, features))
                {
                    return null;
                }

                return features.Count == 1 ? new ContainerFeature(features[0]) : new ContainerAnd(features.Select(f => (ContainerCondition)new ContainerFeature(f)).ToList());
            }
        }

        return null;
    }

    private static bool StartsWithWord(string text, string word) =>
        text.StartsWith(word, StringComparison.OrdinalIgnoreCase) && text.Length > word.Length && (char.IsWhiteSpace(text[word.Length]) || text[word.Length] == '(');

    private static bool IsFeatureName(string text) => text.Length > 0 && text.All(c => char.IsAsciiLetter(c) || c == '-');

    private static MediaComparison Comparison(string op) => op switch
    {
        "<" => MediaComparison.LessThan,
        "<=" => MediaComparison.LessThanOrEqual,
        ">" => MediaComparison.GreaterThan,
        ">=" => MediaComparison.GreaterThanOrEqual,
        _ => MediaComparison.Equal,
    };

    // value < name is name > value.
    private static MediaComparison Flip(MediaComparison comparison) => comparison switch
    {
        MediaComparison.LessThan => MediaComparison.GreaterThan,
        MediaComparison.LessThanOrEqual => MediaComparison.GreaterThanOrEqual,
        MediaComparison.GreaterThan => MediaComparison.LessThan,
        MediaComparison.GreaterThanOrEqual => MediaComparison.LessThanOrEqual,
        _ => comparison,
    };

    private static CssValue? MapFeatureValue(string text)
    {
        var trimmed = text.Trim().ToLowerInvariant();
        var slash = trimmed.IndexOf('/', StringComparison.Ordinal);
        if (slash >= 0)
        {
            return TryNumber(trimmed[..slash].Trim(), out var numerator) && TryNumber(trimmed[(slash + 1)..].Trim(), out var denominator)
                && numerator >= 0 && denominator >= 0
                ? new CssRatio(numerator, denominator)
                : null;
        }

        if (MapResolution(trimmed) is { } resolution)
        {
            return resolution;
        }

        if (DeclarationMapper.MapLength(trimmed) is { } length)
        {
            return length;
        }

        return trimmed switch
        {
            "light" => new CssKeyword(Keyword.Light),
            "dark" => new CssKeyword(Keyword.Dark),
            "landscape" => new CssKeyword(Keyword.Landscape),
            "portrait" => new CssKeyword(Keyword.Portrait),
            _ when TryNumber(trimmed, out var number) => new CssNumber(number),
            _ when IsFeatureName(trimmed) => new CssCustomIdent(trimmed),
            _ => null,
        };
    }

    private static CssResolution? MapResolution(string text)
    {
        (string Unit, float Factor)[] units = [("dppx", 1), ("dpcm", 2.54f / 96), ("dpi", 1f / 96), ("x", 1)];
        foreach (var (unit, factor) in units)
        {
            if (text.EndsWith(unit, StringComparison.Ordinal) && TryNumber(text[..^unit.Length], out var number) && number >= 0)
            {
                return new CssResolution(number * factor);
            }
        }

        return null;
    }

    private static bool TryNumber(string text, out float number) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);

    [GeneratedRegex("(<=|>=|<|>|=)")]
    private static partial Regex RangeOperator();

    [GeneratedRegex(@"(?<![\w-])layer(\(\s*([^)]*?)\s*\))?(?![\w-])", RegexOptions.IgnoreCase)]
    private static partial Regex ImportLayer();

    /// <summary>
    /// The layer() of every @import at the start of the sheet (only @charset and @layer statements may come before an
    /// @import), in order; the layer keywords are removed from the text handed to AngleSharp.
    /// </summary>
    private static List<(bool Layered, string? Name)> ExtractImportLayers(string text, out string rewritten)
    {
        var layers = new List<(bool, string?)>();
        var builder = new StringBuilder(text.Length);
        var copied = 0;
        var i = 0;
        while (true)
        {
            i = SkipWhitespaceAndComments(text, i);
            var isImport = At(text, i, "@import");
            if (!isImport && !At(text, i, "@charset") && !At(text, i, "@layer"))
            {
                break;
            }

            var end = PreludeEnd(text, i);
            if (end >= text.Length || text[end] != ';')
            {
                break;
            }

            if (isImport)
            {
                var targetEnd = ImportTargetEnd(text, i + "@import".Length, end);
                var match = ImportLayer().Match(text[targetEnd..end]);
                if (match.Success)
                {
                    var name = match.Groups[1].Success ? match.Groups[2].Value : null;
                    layers.Add((true, string.IsNullOrWhiteSpace(name) ? null : name));
                    builder.Append(text, copied, targetEnd + match.Index - copied);
                    copied = targetEnd + match.Index + match.Length;
                }
                else
                {
                    layers.Add((false, null));
                }
            }

            i = end + 1;
        }

        builder.Append(text, copied, text.Length - copied);
        rewritten = copied == 0 ? text : builder.ToString();
        return layers;
    }

    private static bool At(string text, int index, string word) =>
        string.Compare(text, index, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
        && (index + word.Length >= text.Length || !char.IsAsciiLetterOrDigit(text[index + word.Length]) && text[index + word.Length] != '-');

    private static int SkipWhitespaceAndComments(string text, int i)
    {
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
            }
            else if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '*')
            {
                var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? text.Length : close + 2;
            }
            else
            {
                break;
            }
        }

        return i;
    }

    /// <summary>The index of the ';' or '{' that ends the prelude starting at <paramref name="i"/>, outside strings and parentheses.</summary>
    private static int PreludeEnd(string text, int i)
    {
        var depth = 0;
        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                var close = text.IndexOf(c, i + 1);
                i = close < 0 ? text.Length : close;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0 && c is ';' or '{')
            {
                return i;
            }
        }

        return i;
    }

    /// <summary>The end of the string or url() that follows @import.</summary>
    private static int ImportTargetEnd(string text, int i, int end)
    {
        i = SkipWhitespaceAndComments(text, i);
        if (i < end && text[i] is '"' or '\'')
        {
            var close = text.IndexOf(text[i], i + 1);
            return close < 0 || close > end ? end : close + 1;
        }

        if (At(text, i, "url"))
        {
            var close = text.IndexOf(')', i);
            return close < 0 || close > end ? end : close + 1;
        }

        return i;
    }

    /// <summary>
    /// The condition of @supports (CSS Conditional 3, 6.1): (property: value), not, and, or, selector(...). Anything else
    /// in parentheses or a function is false; a condition that cannot be read is false.
    /// </summary>
    private sealed class SupportsEvaluator(string text, AngleSharpCssParser parser)
    {
        private int _position;

        public bool Evaluate()
        {
            try
            {
                var result = Condition();
                SkipWhitespace();
                return result && _position == text.Length;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private bool Condition()
        {
            SkipWhitespace();
            if (Keyword("not"))
            {
                return !InParens();
            }

            var result = InParens();
            string? combinator = null;
            while (true)
            {
                SkipWhitespace();
                var next = Keyword("and") ? "and" : Keyword("or") ? "or" : null;
                if (next is null)
                {
                    return result;
                }

                // and and or must not be mixed without parentheses.
                if (combinator is not null && combinator != next)
                {
                    throw new FormatException();
                }

                combinator = next;
                var operand = InParens();
                result = next == "and" ? result && operand : result || operand;
            }
        }

        private bool InParens()
        {
            SkipWhitespace();
            if (_position < text.Length && text[_position] == '(')
            {
                var content = Balanced().Trim();
                if (content.StartsWith('(') || StartsWithKeyword(content, "not") || content.StartsWith("selector(", StringComparison.OrdinalIgnoreCase))
                {
                    return new SupportsEvaluator(content, parser).Evaluate();
                }

                var colon = content.IndexOf(':', StringComparison.Ordinal);
                return colon > 0 && parser.IsSupported(content[..colon].Trim(), content[(colon + 1)..].Trim());
            }

            var start = _position;
            while (_position < text.Length && (char.IsAsciiLetterOrDigit(text[_position]) || text[_position] == '-'))
            {
                _position++;
            }

            if (_position == start || _position >= text.Length || text[_position] != '(')
            {
                throw new FormatException();
            }

            var function = text[start.._position];
            var argument = Balanced();
            return function.Equals("selector", StringComparison.OrdinalIgnoreCase) && SelectorMapper.Parse(argument.Trim()) is not null;
        }

        /// <summary>The text inside the parentheses at the position; moves past the closing one.</summary>
        private string Balanced()
        {
            var start = _position + 1;
            var depth = 0;
            for (; _position < text.Length; _position++)
            {
                var c = text[_position];
                if (c is '"' or '\'')
                {
                    var close = text.IndexOf(c, _position + 1);
                    _position = close < 0 ? throw new FormatException() : close;
                }
                else if (c == '(')
                {
                    depth++;
                }
                else if (c == ')' && --depth == 0)
                {
                    _position++;
                    return text[start..(_position - 1)];
                }
            }

            throw new FormatException();
        }

        private bool Keyword(string word)
        {
            if (!StartsWithKeyword(text[_position..], word))
            {
                return false;
            }

            _position += word.Length;
            return true;
        }

        private static bool StartsWithKeyword(string text, string word) =>
            text.StartsWith(word, StringComparison.OrdinalIgnoreCase) && text.Length > word.Length && (char.IsWhiteSpace(text[word.Length]) || text[word.Length] == '(');

        private void SkipWhitespace()
        {
            while (_position < text.Length && char.IsWhiteSpace(text[_position]))
            {
                _position++;
            }
        }
    }
}
