using System.Globalization;
using System.Numerics;
using System.Text;

namespace ManagedWebEngine.Script.IL;

/// <summary>A formatted part (formatToParts): its type and text.</summary>
internal readonly record struct Part(string Type, string Value, string? Source = null);

/// <summary>
/// The number formatting of Intl.NumberFormat (ECMA-402 section 15): rounding on the shortest decimal digits of the number,
/// the separators and percent and currency patterns of the locale's .NET <see cref="NumberFormatInfo"/>, and own small tables
/// for what .NET lacks: currency symbols and minor units, unit names, compact notation (en, de, ja; others as en) and the
/// digits of the numbering systems.
/// </summary>
internal sealed class NumberFormatter
{
    public string Locale = "en-US";
    public string DataLocale = "en-US";
    public string NumberingSystem = "latn";
    public string Style = "decimal";
    public string? Currency;
    public string CurrencyDisplay = "symbol";
    public string CurrencySign = "standard";
    public string? Unit;
    public string UnitDisplay = "short";
    public int MinimumIntegerDigits = 1;
    public int? MinimumFractionDigits;
    public int? MaximumFractionDigits;
    public int? MinimumSignificantDigits;
    public int? MaximumSignificantDigits;
    public object UseGrouping = "auto";
    public string Notation = "standard";
    public string CompactDisplay = "short";
    public string SignDisplay = "auto";
    public string RoundingMode = "halfExpand";
    public string RoundingPriority = "auto";
    public int RoundingIncrement = 1;
    public string TrailingZeroDisplay = "auto";

    /// <summary>The exact decimal value to format instead of the double's digits (DurationFormat's seconds with their fraction, #1588).</summary>
    public string? ExactValue;

    /// <summary>While the ends of a range are formatted: they take the plural form "other", not the singular (formatRange).</summary>
    public bool RangePlural;

    /// <summary>The rounding type: "fractionDigits", "significantDigits", "morePrecision" or "lessPrecision".</summary>
    public string RoundingType = "fractionDigits";

    private NumberFormatInfo Info => IntlLocales.Culture(DataLocale).NumberFormat;

    private string Language => IntlLocales.Language(DataLocale);

    /// <summary>
    /// The key of every own CLDR table of the formatter (#1604): zh-Hant for Traditional Chinese (the Hant script, or Taiwan,
    /// Hong Kong and Macao without a script; zh-Hans-HK stays zh), en-IN for Indian English, the language otherwise.
    /// </summary>
    private string DataKey
    {
        get
        {
            var subtags = DataLocale.Split('-');
            return subtags[0] switch
            {
                "zh" when subtags.Contains("Hant") || (!subtags.Contains("Hans") && subtags.Any(t => t is "TW" or "HK" or "MO")) => "zh-Hant",
                "en" when subtags.Contains("IN") => "en-IN",
                var language => language,
            };
        }
    }

    // ----- Digits -----

    /// <summary>The decimal digits of |x| in its shortest round-trip form: value = 0.digits × 10^exponent.</summary>
    private static (List<int> Digits, int Exponent) Decompose(double x) => Decompose(Math.Abs(x).ToString("R", CultureInfo.InvariantCulture));

    /// <summary>The decimal digits of a decimal string without sign (an exact mathematical value, as DurationFormat passes).</summary>
    private static (List<int> Digits, int Exponent) Decompose(string text)
    {
        var exponent = 0;
        var e = text.IndexOf('E');
        if (e >= 0)
        {
            exponent = int.Parse(text[(e + 1)..], CultureInfo.InvariantCulture);
            text = text[..e];
        }

        var point = text.IndexOf('.');
        var integerDigits = point < 0 ? text.Length : point;
        var all = text.Replace(".", string.Empty, StringComparison.Ordinal);
        var digits = all.Select(c => c - '0').ToList();
        exponent += integerDigits;
        while (digits.Count > 0 && digits[0] == 0)
        {
            digits.RemoveAt(0);
            exponent--;
        }

        while (digits.Count > 0 && digits[^1] == 0)
        {
            digits.RemoveAt(digits.Count - 1);
        }

        return digits.Count == 0 ? ([], 1) : (digits, exponent);
    }

    /// <summary>Rounds to <paramref name="keep"/> leading digits (keep may be ≤ 0) with the rounding mode.</summary>
    private (List<int> Digits, int Exponent) Round(List<int> digits, int exponent, int keep, bool negative)
    {
        if (keep >= digits.Count)
        {
            return (digits, exponent);
        }

        var kept = keep > 0 ? digits.Take(keep).ToList() : [];
        var rest = keep >= 0 ? digits.Skip(keep).ToList() : [.. Enumerable.Repeat(0, -keep), .. digits];
        var nonZero = rest.Any(d => d != 0);
        var half = rest.Count == 0 ? -1 : rest[0] > 5 || (rest[0] == 5 && rest.Skip(1).Any(d => d != 0)) ? 1 : rest[0] == 5 ? 0 : -1;
        var lastOdd = kept.Count > 0 && kept[^1] % 2 == 1;
        var up = RoundsUp(nonZero, half, lastOdd, negative);
        var newExponent = exponent;
        if (keep <= 0)
        {
            // Everything is rounded away: zero, or one unit of the last kept position.
            return up ? ([1], exponent - keep + 1) : ([], 1);
        }

        if (up)
        {
            var i = kept.Count - 1;
            while (i >= 0 && kept[i] == 9)
            {
                kept[i] = 0;
                i--;
            }

            if (i < 0)
            {
                kept.Insert(0, 1);
                newExponent++;
            }
            else
            {
                kept[i]++;
            }
        }

        while (kept.Count > 0 && kept[^1] == 0)
        {
            kept.RemoveAt(kept.Count - 1);
        }

        return kept.Count == 0 ? ([], 1) : (kept, newExponent);
    }

    /// <summary>Whether the rounding mode rounds away from zero: the rest is non-zero, above (1), at (0) or below (-1) the half.</summary>
    private bool RoundsUp(bool nonZero, int half, bool lastOdd, bool negative) => RoundingMode switch
    {
        "ceil" => nonZero && !negative,
        "floor" => nonZero && negative,
        "expand" => nonZero,
        "trunc" => false,
        "halfCeil" => half > 0 || (half == 0 && !negative),
        "halfFloor" => half > 0 || (half == 0 && negative),
        "halfTrunc" => half > 0,
        "halfEven" => half > 0 || (half == 0 && lastOdd),
        _ => half >= 0,
    };

    /// <summary>
    /// Rounds to a multiple of the rounding increment in units of 10^-fractionDigits, on the exact digits (ECMA-402
    /// ToRawFixed with roundingIncrement), so 1.15 with increment 10 at two digits is 1.20, not 1.10 of the double 1.1499….
    /// </summary>
    private (List<int> Digits, int Exponent) RoundToIncrement(List<int> digits, int exponent, int fractionDigits, bool negative)
    {
        if (digits.Count == 0)
        {
            return ([], 1);
        }

        var mantissa = BigInteger.Parse(string.Concat(digits), CultureInfo.InvariantCulture);
        var shift = exponent - digits.Count + fractionDigits;
        var numerator = shift >= 0 ? mantissa * BigInteger.Pow(10, shift) : mantissa;
        var denominator = (shift >= 0 ? BigInteger.One : BigInteger.Pow(10, -shift)) * RoundingIncrement;
        var quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
        var twice = remainder * 2;
        var half = twice > denominator ? 1 : twice == denominator ? 0 : -1;
        if (RoundsUp(!remainder.IsZero, half, !quotient.IsEven, negative))
        {
            quotient++;
        }

        var units = (quotient * RoundingIncrement).ToString(CultureInfo.InvariantCulture);
        if (units == "0")
        {
            return ([], 1);
        }

        var (d, e) = Decompose(units);
        return (d, e - fractionDigits);
    }

    /// <summary>The integer and fraction digits of |x| rounded as the options say (ECMA-402 FormatNumericToString).</summary>
    public (string Integer, string Fraction) ToDigits(double x)
    {
        var (digits, exponent) = ExactValue is { } exact ? Decompose(exact.TrimStart('-')) : Decompose(x);
        var negative = x < 0;
        var type = RoundingType;
        int minFrac = MinimumFractionDigits ?? 0, maxFrac = MaximumFractionDigits ?? 3;
        int minSig = MinimumSignificantDigits ?? 1, maxSig = MaximumSignificantDigits ?? 21;
        (List<int>, int, int MinFrac) BySignificant()
        {
            var (d, e) = Round(digits, exponent, maxSig, negative);
            var fractionDigits = Math.Max(0, minSig - e);
            return (d, e, fractionDigits);
        }

        (List<int>, int, int MinFrac) ByFraction()
        {
            var (d, e) = RoundingIncrement > 1
                ? RoundToIncrement(digits, exponent, maxFrac, negative)
                : Round(digits, exponent, exponent + maxFrac, negative);

            return (d, e, minFrac);
        }

        // ECMA-402 FormatNumericToString: more precision is the result rounded at the smaller magnitude.
        var sigFirst = digits.Count == 0 || exponent - maxSig <= -maxFrac;
        var (resultDigits, resultExponent, minFractionDigits) = type switch
        {
            "significantDigits" => BySignificant(),
            "morePrecision" => sigFirst ? BySignificant() : ByFraction(),
            "lessPrecision" => sigFirst ? ByFraction() : BySignificant(),
            _ => ByFraction(),
        };

        var integer = new StringBuilder();
        var fraction = new StringBuilder();
        for (var i = 0; i < Math.Max(resultExponent, 0); i++)
        {
            integer.Append(i < resultDigits.Count ? (char)('0' + resultDigits[i]) : '0');
        }

        for (var i = resultExponent; i < resultDigits.Count; i++)
        {
            fraction.Append(i < 0 ? '0' : (char)('0' + resultDigits[i]));
        }

        if (resultExponent < 0)
        {
            fraction.Clear();
            fraction.Append('0', -resultExponent);
            foreach (var d in resultDigits)
            {
                fraction.Append((char)('0' + d));
            }
        }

        while (fraction.Length < minFractionDigits)
        {
            fraction.Append('0');
        }

        if (TrailingZeroDisplay == "stripIfInteger" && fraction.ToString().All(c => c == '0'))
        {
            fraction.Clear();
        }

        var integerText = integer.Length == 0 ? "0" : integer.ToString();
        if (integerText.Length < MinimumIntegerDigits)
        {
            integerText = integerText.PadLeft(MinimumIntegerDigits, '0');
        }

        return (integerText, fraction.ToString());
    }

    // ----- Formatting -----

    public string Format(double x) => string.Concat(FormatToParts(x).Select(p => p.Value));

    public List<Part> FormatToParts(double x)
    {
        var parts = new List<Part>();
        var info = Info;
        if (Style == "percent")
        {
            x *= 100;
        }

        var negative = x < 0 || (x == 0 && double.IsNegative(x));
        var number = new List<Part>();
        var exponentParts = new List<Part>();
        string? compactSuffix = null;
        var isZero = x == 0;
        if (double.IsNaN(x))
        {
            number.Add(new Part("nan", info.NaNSymbol));
            negative = false;
        }
        else if (double.IsInfinity(x) && ExactValue is null)
        {
            number.Add(new Part("infinity", "∞"));
        }
        else
        {
            var value = Math.Abs(x);
            string integer, fraction;
            if (Notation is "scientific" or "engineering" && value != 0)
            {
                var magnitude = (int)Math.Floor(Math.Log10(value));
                if (Math.Pow(10, magnitude + 1) <= value)
                {
                    magnitude++;
                }

                var exponent = Notation == "engineering" ? (int)Math.Floor(magnitude / 3.0) * 3 : magnitude;
                var mantissa = value / Math.Pow(10, exponent);
                (integer, fraction) = ToDigits(negative ? -mantissa : mantissa);
                if (integer.Length > (Notation == "engineering" ? 3 : 1))
                {
                    exponent += Notation == "engineering" ? 3 : 1;
                    (integer, fraction) = ToDigits((negative ? -1 : 1) * value / Math.Pow(10, exponent));
                }

                exponentParts.Add(new Part("exponentSeparator", "E"));
                if (exponent < 0)
                {
                    exponentParts.Add(new Part("exponentMinusSign", "-"));
                }

                exponentParts.Add(new Part("exponentInteger", Transliterate(Math.Abs(exponent).ToString(CultureInfo.InvariantCulture))));
            }
            else if (Notation == "scientific" || Notation == "engineering")
            {
                (integer, fraction) = ToDigits(0);
                exponentParts.Add(new Part("exponentSeparator", "E"));
                exponentParts.Add(new Part("exponentInteger", Transliterate("0")));
            }
            else if (Notation == "compact")
            {
                (integer, fraction, compactSuffix) = Compact(value, negative);
            }
            else
            {
                (integer, fraction) = ToDigits(negative ? -value : value);
            }

            isZero = integer.All(c => c == '0') && fraction.All(c => c == '0');
            AddInteger(number, integer, info);
            if (fraction.Length > 0)
            {
                number.Add(new Part("decimal", Style == "currency" ? info.CurrencyDecimalSeparator : info.NumberDecimalSeparator));
                number.Add(new Part("fraction", Transliterate(fraction)));
            }

            number.AddRange(exponentParts);
            if (compactSuffix is not null)
            {
                var literalSpace = compactSuffix.StartsWith(' ') || compactSuffix.StartsWith(' ');
                if (literalSpace)
                {
                    number.Add(new Part("literal", compactSuffix[..1]));
                }

                number.Add(new Part("compact", literalSpace ? compactSuffix[1..] : compactSuffix));
            }
        }

        var sign = SignDisplay switch
        {
            "never" => null,
            "always" => negative ? "-" : "+",
            "exceptZero" => isZero || double.IsNaN(x) ? null : negative ? "-" : "+",
            "negative" => negative && !isZero ? "-" : null,
            _ => negative ? "-" : null,
        };
        if (double.IsNaN(x) && SignDisplay is "always")
        {
            sign = "+";
        }

        var accounting = Style == "currency" && CurrencySign == "accounting" && sign == "-" && DataKey is "en" or "en-IN" or "ja" or "ko" or "zh" or "zh-Hant";
        if (sign is not null && !accounting)
        {
            parts.Add(new Part(sign == "-" ? "minusSign" : "plusSign", sign == "-" ? info.NegativeSign : info.PositiveSign));
        }

        if (accounting)
        {
            parts.Add(new Part("literal", "("));
        }

        switch (Style)
        {
            case "percent":
                var percentAfter = info.PercentPositivePattern is 0 or 1;
                var percentSpace = info.PercentPositivePattern is 0 or 3 ? " " : null;
                if (!percentAfter)
                {
                    parts.Add(new Part("percentSign", info.PercentSymbol));
                    AddLiteral(parts, percentSpace);
                }

                parts.AddRange(number);
                if (percentAfter)
                {
                    AddLiteral(parts, percentSpace);
                    parts.Add(new Part("percentSign", info.PercentSymbol));
                }

                break;
            case "currency":
                var symbol = CurrencySymbol();
                var pattern = info.CurrencyPositivePattern;
                if (CurrencyDisplay == "name")
                {
                    parts.AddRange(number);
                    parts.Add(new Part("literal", " "));
                    parts.Add(new Part("currency", symbol));
                    break;
                }

                var before = pattern is 0 or 2;
                var space = pattern is 2 or 3 || (symbol.Length > 0 && char.IsLetter(before ? symbol[^1] : symbol[0])) ? " " : null;
                if (before)
                {
                    parts.Add(new Part("currency", symbol));
                    AddLiteral(parts, space);
                }

                parts.AddRange(number);
                if (!before)
                {
                    AddLiteral(parts, space);
                    parts.Add(new Part("currency", symbol));
                }

                break;
            case "unit":
                AddUnit(parts, number, x);
                break;
            default:
                parts.AddRange(number);
                break;
        }

        if (accounting)
        {
            parts.Add(new Part("literal", ")"));
        }

        return parts;
    }

    /// <summary>
    /// The parts of a range (ECMA-402 PartitionNumberRangePattern) from the parts of its two ends: the same text both times
    /// is the approximately sign before the one number; otherwise ICU's collapse heuristic: the unit is shared when both
    /// ends have the same, the sign, currency and percent too when they are the same and longer than one character
    /// ("+$2.90–3.10", "3–5m", but "$3 – $5" and "-10 – -5°C"), and the range separator gets spaces when one of them repeats.
    /// </summary>
    public List<Part> RangeParts(List<Part> start, List<Part> end)
    {
        if (string.Concat(start.Select(p => p.Value)) == string.Concat(end.Select(p => p.Value)))
        {
            // CLDR's approximatelySign: ≈ in German, 約 in Japanese, ~ otherwise.
            var approximately = DataKey switch { "de" => "≈", "ja" => "約", _ => "~" };
            return [new Part("approximatelySign", approximately, "shared"), .. start.Select(p => p with { Source = "shared" })];
        }

        // The compact affix belongs to the pattern (ICU's middle modifier), not to the number: "3K – 5K", "3–5 Mio.".
        static bool IsNumber(Part p) => p.Type is "integer" or "group" or "decimal" or "fraction" or "nan" or "infinity"
            or "exponentSeparator" or "exponentMinusSign" or "exponentInteger";

        // ICU's modifiers: the outer one is the unit (or the currency's long name) with the space beside it, the middle one the
        // rest of the affixes (sign, currency symbol, percent, compact, the accounting parentheses). The unit before the number
        // comes first, the one after it last. Both ends take the plural form "other" (RangePlural), so the same unit has the
        // same text at both ends, as ICU treats unit patterns that differ only in their plural form as the same.
        var longCurrency = Style == "currency" && CurrencyDisplay == "name";
        bool IsOuter(Part p) => p.Type == "unit" || (longCurrency && p.Type == "currency");
        Sides Split(List<Part> parts)
        {
            var first = parts.FindIndex(IsNumber);
            var last = parts.FindLastIndex(IsNumber);
            var prefix = parts[..first];
            var suffix = parts[(last + 1)..];
            var outerPrefixEnd = prefix.FindLastIndex(IsOuter) + 1;
            if (outerPrefixEnd > 0 && outerPrefixEnd < prefix.Count && prefix[outerPrefixEnd].Type == "literal")
            {
                outerPrefixEnd++;
            }

            var outerSuffixStart = suffix.FindIndex(IsOuter);
            if (outerSuffixStart < 0)
            {
                outerSuffixStart = suffix.Count;
            }
            else if (outerSuffixStart > 0 && suffix[outerSuffixStart - 1].Type == "literal")
            {
                outerSuffixStart--;
            }

            return new Sides(prefix[..outerPrefixEnd], prefix[outerPrefixEnd..], parts[first..(last + 1)], suffix[..outerSuffixStart], suffix[outerSuffixStart..]);
        }

        static string Text(List<Part> parts) => string.Concat(parts.Select(p => p.Value));
        var x = Split(start);
        var y = Split(end);
        var collapseOuter = Text(x.OuterPrefix) == Text(y.OuterPrefix) && Text(x.OuterSuffix) == Text(y.OuterSuffix);
        var middle = Text(x.MiddlePrefix) + Text(x.MiddleSuffix);
        // ICU's heuristic (UNUM_RANGE_COLLAPSE_AUTO): the middle one only when the outer one is shared and it is longer than
        // one character ("+$2.90–3.10", but "$3 – $5" and "-10 – -5°C").
        var collapseMiddle = collapseOuter && Text(x.MiddlePrefix) == Text(y.MiddlePrefix) && Text(x.MiddleSuffix) == Text(y.MiddleSuffix)
            && middle.EnumerateRunes().Count() > 1;
        var outer = Text(x.OuterPrefix) + Text(x.OuterSuffix);
        // CLDR's range pattern: "{0} - {1}" in Portuguese, "{0}～{1}" in Japanese, "{0}–{1}" otherwise; spaces around it when a
        // modifier repeats.
        var separator = DataKey switch { "pt" => " - ", "ja" => "～", _ => "–" };
        var repeats = (!collapseMiddle && (middle.Length > 0 || Text(y.MiddlePrefix).Length + Text(y.MiddleSuffix).Length > 0))
            || (!collapseOuter && (outer.Length > 0 || Text(y.OuterPrefix).Length + Text(y.OuterSuffix).Length > 0));
        if (repeats && !separator.StartsWith(' '))
        {
            separator = " " + separator + " ";
        }

        static IEnumerable<Part> As(IEnumerable<Part> parts, string source) => parts.Select(p => p with { Source = source });
        var result = new List<Part>();
        if (!collapseOuter)
        {
            result.AddRange(As(start, "startRange"));
            result.Add(new Part("literal", separator, "shared"));
            result.AddRange(As(end, "endRange"));
            return result;
        }

        result.AddRange(As(x.OuterPrefix, "shared"));
        if (collapseMiddle)
        {
            result.AddRange(As(x.MiddlePrefix, "shared"));
            result.AddRange(As(x.Number, "startRange"));
            result.Add(new Part("literal", separator, "shared"));
            result.AddRange(As(y.Number, "endRange"));
            result.AddRange(As(x.MiddleSuffix, "shared"));
        }
        else
        {
            result.AddRange(As([.. x.MiddlePrefix, .. x.Number, .. x.MiddleSuffix], "startRange"));
            result.Add(new Part("literal", separator, "shared"));
            result.AddRange(As([.. y.MiddlePrefix, .. y.Number, .. y.MiddleSuffix], "endRange"));
        }

        result.AddRange(As(x.OuterSuffix, "shared"));
        return result;
    }

    /// <summary>The parts of one end of a range: the outer affixes (the unit), the middle ones and the number between them.</summary>
    private readonly record struct Sides(List<Part> OuterPrefix, List<Part> MiddlePrefix, List<Part> Number, List<Part> MiddleSuffix, List<Part> OuterSuffix);

    private static void AddLiteral(List<Part> parts, string? text)
    {
        if (text is not null)
        {
            parts.Add(new Part("literal", text));
        }
    }

    private void AddInteger(List<Part> number, string integer, NumberFormatInfo info)
    {
        var grouping = UseGrouping switch
        {
            false => false,
            "min2" => integer.Length >= 5,
            "always" => true,
            _ => Notation == "compact" ? integer.Length >= 5 : !(Language is "es" or "pl" or "pt" && integer.Length < 5 && DataLocale != "pt-BR") || integer.Length >= 5,
        };
        var size = info.NumberGroupSizes is { Length: > 0 } sizes && sizes[0] > 0 ? sizes[0] : 3;
        var separator = Style == "currency" ? info.CurrencyGroupSeparator : info.NumberGroupSeparator;
        if (!grouping || integer.Length <= size)
        {
            number.Add(new Part("integer", Transliterate(integer)));
            return;
        }

        var groups = new List<string>();
        var end = integer.Length;
        var secondary = info.NumberGroupSizes is { Length: > 1 } s2 && s2[1] > 0 ? s2[1] : size;
        var current = size;
        while (end > 0)
        {
            var start = Math.Max(0, end - current);
            groups.Insert(0, integer[start..end]);
            end = start;
            current = secondary;
        }

        for (var i = 0; i < groups.Count; i++)
        {
            if (i > 0)
            {
                number.Add(new Part("group", separator));
            }

            number.Add(new Part("integer", Transliterate(groups[i])));
        }
    }

    private (string Integer, string Fraction, string? Suffix) Compact(double value, bool negative)
    {
        var table = CompactTable();
        var magnitude = value == 0 ? 0 : (int)Math.Floor(Math.Log10(value));
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var entry = table.LastOrDefault(t => t.Exponent <= magnitude);
            var scaled = entry.Exponent == 0 ? value : value / Math.Pow(10, entry.Exponent);
            var (integer, fraction) = ToDigits(negative ? -scaled : scaled);

            var next = table.FirstOrDefault(t => t.Exponent > entry.Exponent);
            if (attempt == 0 && next.Suffix is not null && integer.Length + entry.Exponent > next.Exponent)
            {
                magnitude = next.Exponent;
                continue;
            }

            if (entry.Exponent == 0)
            {
                return (integer, fraction, null);
            }

            var one = integer == "1" && fraction.Length == 0;
            return (integer, fraction, one && entry.One is not null ? entry.One : entry.Suffix);
        }

        return (ToDigits(value).Integer, ToDigits(value).Fraction, null);
    }

    private List<(int Exponent, string? Suffix, string? One)> CompactTable()
    {
        var longForm = CompactDisplay == "long";
        return DataKey switch
        {
            "de" => longForm
                ? [(0, null, null), (3, " Tausend", null), (6, " Millionen", " Million"), (9, " Milliarden", " Milliarde"), (12, " Billionen", " Billion")]
                : [(0, null, null), (6, " Mio.", null), (9, " Mrd.", null), (12, " Bio.", null)],
            "ja" or "zh" => [(0, null, null), (4, "万", null), (8, DataKey == "ja" ? "億" : "亿", null), (12, "兆", null)],
            "zh-Hant" => [(0, null, null), (4, "萬", null), (8, "億", null), (12, "兆", null)],
            "ko" => [(0, null, null), (3, "천", null), (4, "만", null), (8, "억", null), (12, "조", null)],
            "en-IN" => longForm
                ? [(0, null, null), (3, " thousand", null), (5, " lakh", null), (7, " crore", null)]
                : [(0, null, null), (3, "K", null), (5, "L", null), (7, "Cr", null)],
            _ => longForm
                ? [(0, null, null), (3, " thousand", null), (6, " million", null), (9, " billion", null), (12, " trillion", null)]
                : [(0, null, null), (3, "K", null), (6, "M", null), (9, "B", null), (12, "T", null)],
        };
    }

    // ----- Currency and unit -----

    public static int CurrencyDigits(string code) => code switch
    {
        "BIF" or "CLP" or "DJF" or "GNF" or "ISK" or "JPY" or "KMF" or "KRW" or "PYG" or "RWF" or "UGX" or "UYI" or "VND" or "VUV" or "XAF"
            or "XOF" or "XPF" => 0,
        "BHD" or "IQD" or "JOD" or "KWD" or "LYD" or "OMR" or "TND" => 3,
        "CLF" or "UYW" => 4,
        _ => 2,
    };

    private static readonly Dictionary<string, (string Symbol, string Narrow, string Name)> Currencies = new(StringComparer.Ordinal)
    {
        ["USD"] = ("$", "$", "US dollars"), ["EUR"] = ("€", "€", "euros"), ["JPY"] = ("¥", "¥", "Japanese yen"), ["GBP"] = ("£", "£", "British pounds"),
        ["CNY"] = ("CN¥", "¥", "Chinese yuan"), ["CAD"] = ("CA$", "$", "Canadian dollars"), ["AUD"] = ("A$", "$", "Australian dollars"),
        ["INR"] = ("₹", "₹", "Indian rupees"), ["KRW"] = ("₩", "₩", "South Korean won"), ["BRL"] = ("R$", "R$", "Brazilian reals"),
        ["MXN"] = ("MX$", "$", "Mexican pesos"), ["CHF"] = ("CHF", "CHF", "Swiss francs"), ["HKD"] = ("HK$", "$", "Hong Kong dollars"),
        ["NZD"] = ("NZ$", "$", "New Zealand dollars"), ["TWD"] = ("NT$", "$", "New Taiwan dollars"), ["ILS"] = ("₪", "₪", "Israeli new shekels"),
        ["VND"] = ("₫", "₫", "Vietnamese dong"), ["XAF"] = ("FCFA", "FCFA", "Central African CFA francs"), ["PHP"] = ("₱", "₱", "Philippine pesos"),
        ["RUB"] = ("RUB", "₽", "Russian rubles"), ["SEK"] = ("SEK", "kr", "Swedish kronor"), ["PLN"] = ("PLN", "zł", "Polish zlotys"),
    };

    private string CurrencySymbol()
    {
        var code = Currency!;
        Currencies.TryGetValue(code, out var known);
        switch (CurrencyDisplay)
        {
            case "code":
                return code;
            case "name":
                return known.Name ?? code;
            case "narrowSymbol":
                return known.Narrow ?? code;
        }

        // CLDR's symbol of the US dollar in Korean and Chinese (#1604); .NET knows a currency's symbol only in its own region.
        if (code == "USD" && DataKey is "ko" or "zh" or "zh-Hant")
        {
            return "US$";
        }

        if (!IntlLocales.Invariant)
        {
            try
            {
                var region = new RegionInfo(IntlLocales.Culture(DataLocale).Name);
                if (region.ISOCurrencySymbol == code)
                {
                    return Info.CurrencySymbol;
                }
            }
            catch (ArgumentException)
            {
                // A neutral culture has no region.
            }
        }

        return known.Symbol ?? code;
    }

    public static readonly string[] SanctionedUnits =
    [
        "acre", "bit", "byte", "celsius", "centimeter", "day", "degree", "fahrenheit", "fluid-ounce", "foot", "gallon", "gigabit", "gigabyte",
        "gram", "hectare", "hour", "inch", "kilobit", "kilobyte", "kilogram", "kilometer", "liter", "megabit", "megabyte", "meter", "microsecond",
        "mile", "mile-scandinavian", "milliliter", "millimeter", "millisecond", "minute", "month", "nanosecond", "ounce", "percent", "petabyte",
        "pound", "second", "stone", "terabit", "terabyte", "week", "yard", "year",
    ];

    public static bool IsWellFormedUnit(string unit)
    {
        if (SanctionedUnits.Contains(unit))
        {
            return true;
        }

        var per = unit.IndexOf("-per-", StringComparison.Ordinal);
        return per > 0 && SanctionedUnits.Contains(unit[..per]) && SanctionedUnits.Contains(unit[(per + 5)..]);
    }

    private static readonly Dictionary<string, (string Short, string Narrow, string One, string Other)> Units = new(StringComparer.Ordinal)
    {
        ["acre"] = ("ac", "ac", "acre", "acres"), ["bit"] = ("bit", "bit", "bit", "bits"), ["byte"] = ("byte", "B", "byte", "bytes"),
        ["celsius"] = ("°C", "°C", "degree Celsius", "degrees Celsius"), ["centimeter"] = ("cm", "cm", "centimeter", "centimeters"),
        ["day"] = ("day", "d", "day", "days"), ["degree"] = ("deg", "°", "degree", "degrees"),
        ["fahrenheit"] = ("°F", "°", "degree Fahrenheit", "degrees Fahrenheit"), ["fluid-ounce"] = ("fl oz", "fl oz", "fluid ounce", "fluid ounces"),
        ["foot"] = ("ft", "′", "foot", "feet"), ["gallon"] = ("gal", "gal", "gallon", "gallons"), ["gigabit"] = ("Gb", "Gb", "gigabit", "gigabits"),
        ["gigabyte"] = ("GB", "GB", "gigabyte", "gigabytes"), ["gram"] = ("g", "g", "gram", "grams"), ["hectare"] = ("ha", "ha", "hectare", "hectares"),
        ["hour"] = ("hr", "h", "hour", "hours"), ["inch"] = ("in", "″", "inch", "inches"), ["kilobit"] = ("kb", "kb", "kilobit", "kilobits"),
        ["kilobyte"] = ("kB", "kB", "kilobyte", "kilobytes"), ["kilogram"] = ("kg", "kg", "kilogram", "kilograms"),
        ["kilometer"] = ("km", "km", "kilometer", "kilometers"), ["liter"] = ("L", "L", "liter", "liters"), ["megabit"] = ("Mb", "Mb", "megabit", "megabits"),
        ["megabyte"] = ("MB", "MB", "megabyte", "megabytes"), ["meter"] = ("m", "m", "meter", "meters"),
        ["microsecond"] = ("μs", "μs", "microsecond", "microseconds"), ["mile"] = ("mi", "mi", "mile", "miles"),
        ["mile-scandinavian"] = ("smi", "smi", "mile-scandinavian", "miles-scandinavian"), ["milliliter"] = ("mL", "mL", "milliliter", "milliliters"),
        ["millimeter"] = ("mm", "mm", "millimeter", "millimeters"), ["millisecond"] = ("ms", "ms", "millisecond", "milliseconds"),
        ["minute"] = ("min", "m", "minute", "minutes"), ["month"] = ("mth", "m", "month", "months"), ["nanosecond"] = ("ns", "ns", "nanosecond", "nanoseconds"),
        ["ounce"] = ("oz", "oz", "ounce", "ounces"), ["percent"] = ("%", "%", "percent", "percent"), ["petabyte"] = ("PB", "PB", "petabyte", "petabytes"),
        ["pound"] = ("lb", "lb", "pound", "pounds"), ["second"] = ("sec", "s", "second", "seconds"), ["stone"] = ("st", "st", "stone", "stones"),
        ["terabit"] = ("Tb", "Tb", "terabit", "terabits"), ["terabyte"] = ("TB", "TB", "terabyte", "terabytes"), ["week"] = ("wk", "w", "week", "weeks"),
        ["yard"] = ("yd", "yd", "yard", "yards"), ["year"] = ("yr", "y", "year", "years"),
    };

    /// <summary>
    /// CLDR's unit patterns (short, narrow, long for one and other; {0} is the number) of the locales test262 checks and a few
    /// common units (#1604): German, Japanese, Korean and Traditional Chinese. Other locales and units use the English names.
    /// </summary>
    private static readonly Dictionary<(string Locale, string Unit), (string Short, string Narrow, string LongOne, string LongOther)> LocalUnits = new()
    {
        [("de", "kilometer-per-hour")] = ("{0} km/h", "{0} km/h", "{0} Kilometer pro Stunde", "{0} Kilometer pro Stunde"),
        [("de", "kilometer")] = ("{0} km", "{0} km", "{0} Kilometer", "{0} Kilometer"),
        [("de", "meter")] = ("{0} m", "{0} m", "{0} Meter", "{0} Meter"),
        [("de", "kilogram")] = ("{0} kg", "{0} kg", "{0} Kilogramm", "{0} Kilogramm"),
        [("de", "hour")] = ("{0} Std.", "{0} Std.", "{0} Stunde", "{0} Stunden"),
        [("de", "minute")] = ("{0} Min.", "{0} Min.", "{0} Minute", "{0} Minuten"),
        [("de", "second")] = ("{0} Sek.", "{0} s", "{0} Sekunde", "{0} Sekunden"),
        [("ja", "kilometer-per-hour")] = ("{0} km/h", "{0}km/h", "時速 {0} キロメートル", "時速 {0} キロメートル"),
        [("ja", "kilometer")] = ("{0} km", "{0}km", "{0} キロメートル", "{0} キロメートル"),
        [("ja", "meter")] = ("{0} m", "{0}m", "{0} メートル", "{0} メートル"),
        [("ja", "kilogram")] = ("{0} kg", "{0}kg", "{0} キログラム", "{0} キログラム"),
        [("ja", "hour")] = ("{0} 時間", "{0}時間", "{0} 時間", "{0} 時間"),
        [("ja", "minute")] = ("{0} 分", "{0}分", "{0} 分", "{0} 分"),
        [("ja", "second")] = ("{0} 秒", "{0}秒", "{0} 秒", "{0} 秒"),
        [("ko", "kilometer-per-hour")] = ("{0}km/h", "{0}km/h", "시속 {0}킬로미터", "시속 {0}킬로미터"),
        [("ko", "kilometer")] = ("{0}km", "{0}km", "{0}킬로미터", "{0}킬로미터"),
        [("ko", "meter")] = ("{0}m", "{0}m", "{0}미터", "{0}미터"),
        [("ko", "kilogram")] = ("{0}kg", "{0}kg", "{0}킬로그램", "{0}킬로그램"),
        [("ko", "hour")] = ("{0}시간", "{0}시간", "{0}시간", "{0}시간"),
        [("ko", "minute")] = ("{0}분", "{0}분", "{0}분", "{0}분"),
        [("ko", "second")] = ("{0}초", "{0}초", "{0}초", "{0}초"),
        [("zh-Hant", "kilometer-per-hour")] = ("{0} 公里/小時", "{0}公里/小時", "每小時 {0} 公里", "每小時 {0} 公里"),
        [("zh-Hant", "kilometer")] = ("{0} 公里", "{0}公里", "{0} 公里", "{0} 公里"),
        [("zh-Hant", "meter")] = ("{0} 公尺", "{0}公尺", "{0} 公尺", "{0} 公尺"),
        [("zh-Hant", "kilogram")] = ("{0} 公斤", "{0}公斤", "{0} 公斤", "{0} 公斤"),
        [("zh-Hant", "hour")] = ("{0} 小時", "{0}小時", "{0} 小時", "{0} 小時"),
        [("zh-Hant", "minute")] = ("{0} 分鐘", "{0}分", "{0} 分鐘", "{0} 分鐘"),
        [("zh-Hant", "second")] = ("{0} 秒", "{0}秒", "{0} 秒", "{0} 秒"),
    };

    /// <summary>
    /// The number in a unit pattern of <see cref="LocalUnits"/>: the text before and after {0} is the unit, the spaces at its
    /// edges are literals; the text before goes before the sign (時速 -987 キロメートル).
    /// </summary>
    private static void AddUnitPattern(List<Part> parts, List<Part> number, string pattern)
    {
        static List<Part> Affix(string text)
        {
            var core = text.Trim();
            var start = text.IndexOf(core, StringComparison.Ordinal);
            var result = new List<Part>();
            if (core.Length == 0)
            {
                return text.Length > 0 ? [new Part("literal", text)] : result;
            }

            if (start > 0)
            {
                result.Add(new Part("literal", text[..start]));
            }

            result.Add(new Part("unit", core));
            if (start + core.Length < text.Length)
            {
                result.Add(new Part("literal", text[(start + core.Length)..]));
            }

            return result;
        }

        var at = pattern.IndexOf("{0}", StringComparison.Ordinal);
        parts.InsertRange(0, Affix(pattern[..at]));
        parts.AddRange(number);
        parts.AddRange(Affix(pattern[(at + 3)..]));
    }

    /// <summary>
    /// Whether the number as shown is exactly one, the singular of the unit names: the rounded digits (1.2 with no fraction
    /// digits shows 1), not the raw value; never in a range (<see cref="RangePlural"/>).
    /// </summary>
    private bool ShowsOne(List<Part> number) => !RangePlural
        && string.Concat(number.Where(p => p.Type == "integer").Select(p => p.Value)) == Transliterate("1")
        && !number.Any(p => p.Type is "fraction" or "exponentInteger" or "compact");

    private void AddUnit(List<Part> parts, List<Part> number, double x)
    {
        var unit = Unit!;
        if (LocalUnits.TryGetValue((DataKey, unit), out var local))
        {
            var singular = ShowsOne(number);
            AddUnitPattern(parts, number, UnitDisplay switch
            {
                "narrow" => local.Narrow,
                "long" => singular ? local.LongOne : local.LongOther,
                _ => local.Short,
            });
            return;
        }

        var per = unit.IndexOf("-per-", StringComparison.Ordinal);
        var (first, second) = per > 0 ? (unit[..per], unit[(per + 5)..]) : (unit, (string?)null);
        var one = Language == "en" && ShowsOne(number);
        var names = Units[first];
        string text;
        var space = " ";
        if (UnitDisplay == "long" && Language == "en")
        {
            text = one ? names.One : names.Other;
            if (second is not null)
            {
                text += " per " + Units[second].One;
            }
        }
        else if (UnitDisplay == "narrow")
        {
            text = names.Narrow;
            space = string.Empty;
            if (second is not null)
            {
                text += "/" + Units[second].Narrow;
            }
        }
        else
        {
            text = first switch
            {
                "day" or "month" or "week" or "year" when Language == "en" && !one => names.Short + "s",
                _ => names.Short,
            };
            if (second is not null)
            {
                text = first == "kilometer" && second == "hour" ? "km/h" : text + "/" + Units[second].Short;
            }

            if (first is "percent" || (first is "celsius" or "fahrenheit" && Language != "en"))
            {
                space = first is "percent" && Language != "en" ? " " : string.Empty;
            }
        }

        parts.AddRange(number);
        if (space.Length > 0)
        {
            parts.Add(new Part("literal", space));
        }

        parts.Add(new Part("unit", text));
    }

    // ----- Numbering systems -----

    /// <summary>The numbering systems with simple digits (ECMA-402's table of them, UTS #35): the code point of their zero.</summary>
    public static readonly Dictionary<string, int> DigitZeros = new(StringComparer.Ordinal)
    {
        ["adlm"] = 0x1E950, ["ahom"] = 0x11730, ["arab"] = 0x660, ["arabext"] = 0x6F0, ["bali"] = 0x1B50, ["beng"] = 0x9E6, ["bhks"] = 0x11C50,
        ["brah"] = 0x11066, ["cakm"] = 0x11136, ["cham"] = 0xAA50, ["deva"] = 0x966, ["diak"] = 0x11950, ["fullwide"] = 0xFF10, ["gara"] = 0x10D40,
        ["gong"] = 0x11DA0, ["gonm"] = 0x11D50, ["gujr"] = 0xAE6, ["gukh"] = 0x16130, ["guru"] = 0xA66, ["hmng"] = 0x16B50, ["hmnp"] = 0x1E140,
        ["java"] = 0xA9D0, ["kali"] = 0xA900, ["kawi"] = 0x11F50, ["khmr"] = 0x17E0, ["knda"] = 0xCE6, ["krai"] = 0x16D70, ["lana"] = 0x1A80,
        ["lanatham"] = 0x1A90, ["laoo"] = 0xED0, ["latn"] = '0', ["lepc"] = 0x1C40, ["limb"] = 0x1946, ["mathbold"] = 0x1D7CE, ["mathdbl"] = 0x1D7D8,
        ["mathmono"] = 0x1D7F6, ["mathsanb"] = 0x1D7EC, ["mathsans"] = 0x1D7E2, ["mlym"] = 0xD66, ["modi"] = 0x11650, ["mong"] = 0x1810,
        ["mroo"] = 0x16A60, ["mtei"] = 0xABF0, ["mymr"] = 0x1040, ["mymrepka"] = 0x116DA, ["mymrpao"] = 0x116D0, ["mymrshan"] = 0x1090,
        ["mymrtlng"] = 0xA9F0, ["nagm"] = 0x1E4F0, ["newa"] = 0x11450, ["nkoo"] = 0x7C0, ["olck"] = 0x1C50, ["onao"] = 0x1E5F1, ["orya"] = 0xB66,
        ["osma"] = 0x104A0, ["outlined"] = 0x1CCF0, ["rohg"] = 0x10D30, ["saur"] = 0xA8D0, ["segment"] = 0x1FBF0, ["shrd"] = 0x111D0,
        ["sind"] = 0x112F0, ["sinh"] = 0xDE6, ["sora"] = 0x110F0, ["sund"] = 0x1BB0, ["sunu"] = 0x11BF0, ["takr"] = 0x116C0, ["talu"] = 0x19D0,
        ["tamldec"] = 0xBE6, ["telu"] = 0xC66, ["thai"] = 0xE50, ["tibt"] = 0xF20, ["tirh"] = 0x114D0, ["tnsa"] = 0x16AC0, ["tols"] = 0x11DE0,
        ["vaii"] = 0xA620, ["wara"] = 0x118E0, ["wcho"] = 0x1E2F0, ["hanidec"] = -1,
    };

    private const string Hanidec = "〇一二三四五六七八九";

    public string Transliterate(string digits)
    {
        if (NumberingSystem == "latn" || !DigitZeros.TryGetValue(NumberingSystem, out var zero))
        {
            return digits;
        }

        var builder = new StringBuilder(digits.Length);
        foreach (var c in digits)
        {
            builder.Append(!char.IsAsciiDigit(c) ? c.ToString() : zero < 0 ? Hanidec[c - '0'].ToString() : char.ConvertFromUtf32(zero + (c - '0')));
        }

        return builder.ToString();
    }

    /// <summary>The default numbering system of a locale (CLDR's for Arabic and Persian; latn otherwise).</summary>
    public static string DefaultNumberingSystem(string locale)
    {
        var parts = locale.Split('-');
        var region = parts.Skip(1).FirstOrDefault(p => p.Length == 2 && p.All(char.IsAsciiLetterUpper));
        return parts[0] switch
        {
            "ar" when region is null or "EG" or "SA" or "IQ" or "JO" or "KW" or "LB" or "OM" or "QA" or "SY" or "YE" or "BH" or "SD" => "arab",
            "fa" => "arabext",
            _ => "latn",
        };
    }
}
