using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The locale handling of Intl (ECMA-402 section 9): structural validation and canonicalization of language tags, the
/// available locales of .NET globalization (ICU on Linux, ICU or NLS on Windows), the lookup matcher and the option readers.
/// Without ICU (invariant globalization mode) only en-US is available.
/// </summary>
internal static partial class IntlLocales
{
    /// <summary>Whether .NET runs without ICU (DOTNET_SYSTEM_GLOBALIZATION_INVARIANT): Intl then knows en-US only.</summary>
    public static readonly bool Invariant = (AppContext.TryGetSwitch("System.Globalization.Invariant", out var invariant) && invariant)
        || Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT") is "1" or "true" or "TRUE" or "True";

    private static readonly Lazy<HashSet<string>> Available = new(() =>
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Invariant)
        {
            names.Add("en-US");
            names.Add("en");
            return names;
        }

        foreach (var culture in CultureInfo.GetCultures(CultureTypes.AllCultures))
        {
            if (culture.Name.Length > 0)
            {
                names.Add(culture.Name);
            }
        }

        return names;
    });

    [GeneratedRegex(@"^(?<lang>[a-z]{2,3}|[a-z]{5,8})(-(?<script>[a-z]{4}))?(-(?<region>[a-z]{2}|[0-9]{3}))?(?<variants>(-([a-z0-9]{5,8}|[0-9][a-z0-9]{3}))*)(?<ext>(-[0-9a-wy-z](-[a-z0-9]{2,8})+)*)(-x(-[a-z0-9]{1,8})+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();

    private static readonly Dictionary<string, string> LanguageAliases = new(StringComparer.Ordinal)
    {
        ["iw"] = "he", ["in"] = "id", ["ji"] = "yi", ["jw"] = "jv", ["mo"] = "ro", ["cmn"] = "zh", ["tl"] = "fil", ["aar"] = "aa",
        ["deu"] = "de", ["eng"] = "en", ["fra"] = "fr", ["spa"] = "es", ["jpn"] = "ja", ["zho"] = "zh", ["arb"] = "ar", ["no"] = "no",
        ["sh"] = "sr-Latn", ["swh"] = "sw", ["prs"] = "fa-AF", ["aju"] = "jrb", ["tw"] = "ak",
    };

    private static readonly Dictionary<string, string> RegionAliases = new(StringComparer.Ordinal)
    {
        ["DD"] = "DE", ["BU"] = "MM", ["FX"] = "FR", ["TP"] = "TL", ["YD"] = "YE", ["ZR"] = "CD", ["UK"] = "GB", ["276"] = "DE", ["840"] = "US",
    };

    /// <summary>IsStructurallyValidLanguageTag and CanonicalizeUnicodeLocaleId; null for an invalid tag.</summary>
    public static string? Canonicalize(string tag)
    {
        var match = TagPattern().Match(tag);
        if (!match.Success || tag.Contains('_'))
        {
            return null;
        }

        var lang = match.Groups["lang"].Value.ToLowerInvariant();
        var script = match.Groups["script"].Success ? char.ToUpperInvariant(match.Groups["script"].Value[0]) + match.Groups["script"].Value[1..].ToLowerInvariant() : null;
        var region = match.Groups["region"].Success ? match.Groups["region"].Value.ToUpperInvariant() : null;
        var variants = match.Groups["variants"].Value.ToLowerInvariant().Split('-', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (variants.Distinct().Count() != variants.Count)
        {
            return null;
        }

        var rest = tag[(match.Groups["ext"].Index)..].ToLowerInvariant();
        var extensions = new SortedDictionary<char, List<string>>();
        string? privateUse = null;
        var parts = rest.Split('-', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length;)
        {
            var singleton = parts[i][0];
            if (singleton == 'x')
            {
                privateUse = string.Join('-', parts[i..]);
                break;
            }

            if (extensions.ContainsKey(singleton))
            {
                return null;
            }

            var subtags = new List<string>();
            i++;
            while (i < parts.Length && parts[i].Length > 1)
            {
                subtags.Add(parts[i]);
                i++;
            }

            extensions[singleton] = subtags;
        }

        if (LanguageAliases.TryGetValue(lang, out var alias))
        {
            var aliasParts = alias.Split('-');
            lang = aliasParts[0];
            if (aliasParts.Length > 1)
            {
                if (aliasParts[1].Length == 4)
                {
                    script ??= aliasParts[1];
                }
                else
                {
                    region ??= aliasParts[1];
                }
            }
        }

        if (region is not null && RegionAliases.TryGetValue(region, out var regionAlias))
        {
            region = regionAlias;
        }

        var builder = new StringBuilder(lang);
        if (script is not null)
        {
            builder.Append('-').Append(script);
        }

        if (region is not null)
        {
            builder.Append('-').Append(region);
        }

        foreach (var variant in variants.Order(StringComparer.Ordinal))
        {
            builder.Append('-').Append(variant);
        }

        foreach (var (singleton, subtags) in extensions)
        {
            builder.Append('-').Append(singleton);
            builder.Append(singleton == 'u' ? CanonicalUnicodeExtension(subtags) : subtags.Count > 0 ? "-" + string.Join('-', subtags) : string.Empty);
        }

        if (privateUse is not null)
        {
            builder.Append('-').Append(privateUse);
        }

        return builder.ToString();
    }

    private static string CanonicalUnicodeExtension(List<string> subtags)
    {
        var attributes = new List<string>();
        var keywords = new List<(string Key, List<string> Value)>();
        foreach (var subtag in subtags)
        {
            if (subtag.Length == 2)
            {
                keywords.Add((subtag, []));
            }
            else if (keywords.Count == 0)
            {
                attributes.Add(subtag);
            }
            else
            {
                keywords[^1].Value.Add(subtag);
            }
        }

        var builder = new StringBuilder();
        foreach (var attribute in attributes.Distinct())
        {
            builder.Append('-').Append(attribute);
        }

        foreach (var (key, value) in keywords.DistinctBy(k => k.Key).OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            builder.Append('-').Append(key);
            var joined = string.Join('-', value);
            if (joined.Length > 0 && joined != "true")
            {
                builder.Append('-').Append(joined);
            }
        }

        return builder.ToString();
    }

    /// <summary>CanonicalizeLocaleList.</summary>
    public static List<string> CanonicalizeList(object locales)
    {
        var result = new List<string>();
        if (locales is Undefined)
        {
            return result;
        }

        if (locales is string single)
        {
            Add(single);
            return result;
        }

        if (locales is JsLocale locale)
        {
            result.Add(locale.Tag);
            return result;
        }

        var o = ToObject(locales);
        var length = ToLength(Get(o, "length"));
        for (var k = 0; k < length; k++)
        {
            var key = k.ToString(CultureInfo.InvariantCulture);
            if (!HasProperty(o, key))
            {
                continue;
            }

            var value = Get(o, key);
            if (value is not (string or JsObject))
            {
                throw TypeError("Language ID should be string or object.");
            }

            if (value is JsLocale tagged)
            {
                if (!result.Contains(tagged.Tag))
                {
                    result.Add(tagged.Tag);
                }

                continue;
            }

            Add(Operations.ToString(value));
        }

        return result;

        void Add(string tag)
        {
            var canonical = Canonicalize(tag) ?? throw new JsThrow(CurrentRealm!.MakeError("RangeError", $"Incorrect locale information provided"));
            if (!result.Contains(canonical))
            {
                result.Add(canonical);
            }
        }
    }

    public static double ToLength(object value)
    {
        var length = ToIntegerOrInfinity(value);
        return length <= 0 ? 0 : Math.Min(length, 9007199254740991);
    }

    /// <summary>The tag without its extensions.</summary>
    public static string BaseName(string tag)
    {
        var parts = tag.Split('-');
        var end = Array.FindIndex(parts, 1, p => p.Length == 1);
        return end < 0 ? tag : string.Join('-', parts[..end]);
    }

    /// <summary>BestAvailableLocale: the tag or its longest prefix that .NET globalization knows.</summary>
    public static string? BestAvailable(string tag)
    {
        var candidate = BaseName(tag);
        while (true)
        {
            if (Available.Value.Contains(candidate) || IsScriptlessAlias(candidate))
            {
                return candidate;
            }

            var dash = candidate.LastIndexOf('-');
            if (dash < 0)
            {
                return null;
            }

            if (dash >= 2 && candidate[dash - 2] == '-')
            {
                dash -= 2;
            }

            candidate = candidate[..dash];
        }
    }

    /// <summary>
    /// A language and region whose culture .NET lists only with its script (zh-TW as zh-Hant-TW, zh-CN as zh-Hans-CN,
    /// sr-RS as sr-Cyrl-RS), but loads under the short name too, with that region's data (#1604).
    /// </summary>
    private static bool IsScriptlessAlias(string candidate)
    {
        var subtags = candidate.Split('-');
        return subtags.Length == 2 && subtags[1].Length == 2
            && Available.Value.Any(name => name.Split('-') is [var language, { Length: 4 }, var region]
                && string.Equals(language, subtags[0], StringComparison.OrdinalIgnoreCase)
                && string.Equals(region, subtags[1], StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The Unicode extension keywords of a tag (key to value, "true" for a key without one).</summary>
    public static Dictionary<string, string> UnicodeKeywords(string tag)
    {
        var keywords = new Dictionary<string, string>(StringComparer.Ordinal);
        var parts = tag.Split('-');
        var u = Array.IndexOf(parts, "u");
        if (u < 0)
        {
            return keywords;
        }

        string? key = null;
        var value = new List<string>();
        for (var i = u + 1; i < parts.Length && parts[i].Length > 1; i++)
        {
            if (parts[i].Length == 2)
            {
                if (key is not null)
                {
                    keywords.TryAdd(key, value.Count == 0 ? "true" : string.Join('-', value));
                }

                key = parts[i];
                value.Clear();
            }
            else if (key is not null)
            {
                value.Add(parts[i]);
            }
        }

        if (key is not null)
        {
            keywords.TryAdd(key, value.Count == 0 ? "true" : string.Join('-', value));
        }

        return keywords;
    }

    /// <summary>
    /// ResolveLocale with the lookup matcher (best fit is the same here): the first requested locale .NET knows, or the
    /// default locale, with the Unicode extension keywords of <paramref name="relevantKeys"/> that are supported, the
    /// options' values winning over the tag's (<paramref name="optionValues"/>, null where the option is absent).
    /// </summary>
    public static (string Locale, string DataLocale, Dictionary<string, string?> Keywords) Resolve(List<string> requested, string defaultLocale,
        IReadOnlyDictionary<string, string?> optionValues, Func<string, string, bool> supported)
    {
        string? found = null, foundTag = null;
        foreach (var tag in requested)
        {
            if (BestAvailable(tag) is { } available)
            {
                (found, foundTag) = (available, tag);
                break;
            }
        }

        found ??= BestAvailable(defaultLocale) ?? "en-US";
        var tagKeywords = foundTag is null ? [] : UnicodeKeywords(foundTag);
        var resolved = new Dictionary<string, string?>(StringComparer.Ordinal);
        var supportedExtension = new StringBuilder();
        foreach (var (key, option) in optionValues)
        {
            string? value = null;
            if (tagKeywords.TryGetValue(key, out var fromTag) && supported(key, fromTag))
            {
                value = fromTag;
                supportedExtension.Append('-').Append(key).Append(fromTag == "true" ? string.Empty : "-" + fromTag);
            }

            if (option is not null && supported(key, option))
            {
                if (option != value && value is not null)
                {
                    var marker = "-" + key + (value == "true" ? string.Empty : "-" + value);
                    supportedExtension.Replace(marker, string.Empty);
                }

                value = option;
            }

            resolved[key] = value;
        }

        var locale = supportedExtension.Length > 0 ? found + "-u" + supportedExtension : found;
        return (locale, found, resolved);
    }

    /// <summary>SupportedLocales: the requested locales .NET knows, as an array.</summary>
    public static List<string> Supported(List<string> requested) => requested.Where(tag => BestAvailable(tag) is not null).ToList();

    /// <summary>The .NET culture of a resolved data locale (en-US when it has none).</summary>
    public static CultureInfo Culture(string dataLocale)
    {
        if (Invariant)
        {
            return EnUsWithoutIcu.Value;
        }

        try
        {
            return CultureInfo.GetCultureInfo(dataLocale);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.GetCultureInfo("en-US");
        }
    }

    /// <summary>en-US without ICU: the invariant culture with en-US's patterns (12-hour clock, M/d/yyyy, "12%", "$1.00").</summary>
    private static readonly Lazy<CultureInfo> EnUsWithoutIcu = new(() =>
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        var dates = culture.DateTimeFormat;
        dates.ShortDatePattern = "M/d/yyyy";
        dates.LongDatePattern = "dddd, MMMM d, yyyy";
        dates.ShortTimePattern = "h:mm tt";
        dates.LongTimePattern = "h:mm:ss tt";
        var numbers = culture.NumberFormat;
        numbers.PercentPositivePattern = 1;
        numbers.PercentNegativePattern = 1;
        numbers.CurrencyPositivePattern = 0;
        numbers.CurrencyNegativePattern = 1;
        numbers.CurrencySymbol = "$";
        return culture;
    });

    public static string Language(string locale) => locale.Split('-')[0];

    // ----- Options -----

    /// <summary>CoerceOptionsToObject: undefined is an empty object.</summary>
    public static JsObject CoerceOptions(object options) => options is Undefined ? new JsObject(null) : ToObject(options);

    /// <summary>GetOptionsObject: undefined is an empty object, any other non-object a TypeError.</summary>
    public static JsObject OptionsObject(object options) => options switch
    {
        Undefined => new JsObject(null),
        JsObject o => o,
        _ => throw TypeError("Options must be an object"),
    };

    public static string? GetString(JsObject options, string name, string[]? values, string? fallback)
    {
        var value = Get(options, name);
        if (value is Undefined)
        {
            return fallback;
        }

        var s = Operations.ToString(value);
        if (values is not null && !values.Contains(s))
        {
            throw new JsThrow(CurrentRealm!.MakeError("RangeError", $"Value {s} out of range for Intl options property {name}"));
        }

        return s;
    }

    public static bool? GetBool(JsObject options, string name, bool? fallback)
    {
        var value = Get(options, name);
        return value is Undefined ? fallback : ToBoolean(value);
    }

    /// <summary>GetNumberOption / DefaultNumberOption.</summary>
    public static int? GetNumber(JsObject options, string name, int min, int max, int? fallback) => DefaultNumber(Get(options, name), min, max, fallback, name);

    public static int? DefaultNumber(object value, int min, int max, int? fallback, string name)
    {
        if (value is Undefined)
        {
            return fallback;
        }

        var d = ToNumber(value);
        if (double.IsNaN(d) || d < min || d > max)
        {
            throw new JsThrow(CurrentRealm!.MakeError("RangeError", $"{name} value is out of range."));
        }

        return (int)Math.Floor(d);
    }

    /// <summary>A Unicode extension type (3 to 8 alphanumerics, dash separated), as numberingSystem and calendar must be.</summary>
    public static bool IsUnicodeType(string value) => value.Split('-').All(part => part.Length is >= 3 and <= 8 && part.All(char.IsAsciiLetterOrDigit));
}
