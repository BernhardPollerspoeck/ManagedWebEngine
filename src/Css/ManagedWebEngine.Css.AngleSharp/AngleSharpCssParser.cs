using AngleSharp;
using AngleSharp.Css;
using AngleSharp.Css.Dom;
using AngleSharp.Css.Parser;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// <see cref="ICssParser"/> on AngleSharp.Css: CSS text in, the own stylesheet model out. Never throws;
/// invalid declarations and rules are dropped, as are @font-face, @keyframes, @supports and @layer (design Q7).
/// </summary>
public sealed class AngleSharpCssParser : ICssParser
{
    // AngleSharp knows font-variant only with its CSS 2 values (normal, small-caps). It is taken out of the declaration
    // factory, so it arrives as an unknown declaration with its text, and DeclarationMapper expands the full CSS Fonts 4
    // shorthand. Unknown declarations are kept for that; the mapper drops every property it does not know.
    private readonly CssParser _parser = new(new CssParserOptions
    {
        IsIncludingUnknownDeclarations = true,
        IsIncludingUnknownRules = false,
        IsToleratingInvalidSelectors = false,
    }, BrowsingContext.New(Configuration.Default.WithCss().WithOnly<IDeclarationFactory>(DeclarationFactory())));

    private static DefaultDeclarationFactory DeclarationFactory()
    {
        var factory = new DefaultDeclarationFactory();
        factory.Unregister("font-variant");
        return factory;
    }

    public StyleSheet ParseStyleSheet(string text, in CssParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sheet = _parser.ParseStyleSheet(text);
        return new StyleSheet(MapRules(sheet.Rules, options.BaseUrl), options.BaseUrl, options.Origin);
    }

    public DeclarationBlock ParseDeclarations(string text, in CssParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(text);
        var style = _parser.ParseDeclaration(text);
        return style is null ? new DeclarationBlock([]) : DeclarationMapper.Map(style, options.BaseUrl);
    }

    public SelectorList? ParseSelector(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return SelectorMapper.Parse(text);
    }

    private static List<CssRule> MapRules(ICssRuleList rules, Url baseUrl)
    {
        var result = new List<CssRule>();
        foreach (var rule in rules)
        {
            switch (rule)
            {
                case ICssStyleRule style when style.Selector is not null && SelectorMapper.Map(style.Selector) is { } selectors:
                    result.Add(new StyleRule(selectors, DeclarationMapper.Map(style.Style, baseUrl)));
                    break;
                case ICssMediaRule media when MapMedia(media.Media) is { } queries:
                    result.Add(new MediaRule(queries, MapRules(media.Rules, baseUrl)));
                    break;
                case ICssImportRule import when Url.TryParse(import.Href, baseUrl, out var url) && url is not null && MapMedia(import.Media) is { } importMedia:
                    result.Add(new ImportRule(url, importMedia));
                    break;
            }
        }

        return result;
    }

    private static MediaQueryList? MapMedia(IMediaList media)
    {
        var queries = new List<MediaQuery>();
        foreach (var medium in media)
        {
            var features = new List<MediaFeature>();
            foreach (var feature in medium.Features)
            {
                var name = feature.Name.ToLowerInvariant();
                if (string.IsNullOrEmpty(feature.Value))
                {
                    features.Add(new MediaFeature(name, MediaComparison.Boolean, null));
                    continue;
                }

                if (MapFeatureValue(feature.Value) is not { } value)
                {
                    return null;
                }

                features.Add(new MediaFeature(name, MediaComparison.Equal, value));
            }

            var type = string.IsNullOrEmpty(medium.Type) ? "all" : medium.Type.ToLowerInvariant();
            queries.Add(new MediaQuery(medium.IsInverse, type, features));
        }

        return new MediaQueryList(queries);
    }

    private static CssValue? MapFeatureValue(string text)
    {
        if (DeclarationMapper.MapLength(text.Trim()) is { } length)
        {
            return length;
        }

        var trimmed = text.Trim().ToLowerInvariant();
        return trimmed switch
        {
            "light" => new CssKeyword(Keyword.Light),
            "dark" => new CssKeyword(Keyword.Dark),
            "landscape" => new CssKeyword(Keyword.Landscape),
            "portrait" => new CssKeyword(Keyword.Portrait),
            _ when float.TryParse(trimmed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) => new CssNumber(number),
            _ => null,
        };
    }
}
