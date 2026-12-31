using System.Globalization;
using System.Numerics;
using static ManagedWebEngine.Script.IL.IntlLocales;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>An Intl.DurationFormat's resolved options: the style and display of each unit, years to nanoseconds.</summary>
internal sealed class DurationFormatState
{
    public string Locale = "en-US", DataLocale = "en-US", NumberingSystem = "latn", Style = "short";
    public readonly string[] Styles = new string[10], Displays = new string[10];
    public int? FractionalDigits;
}

/// <summary>Intl.DurationFormat (ECMA-402 13, #1588): the units formatted by the own NumberFormat and joined by the unit list pattern.</summary>
internal sealed partial class Realm
{
    private static readonly string[] DurationUnits =
        ["years", "months", "weeks", "days", "hours", "minutes", "seconds", "milliseconds", "microseconds", "nanoseconds"];

    private JsObject _durationFormatPrototype = null!;

    private void SetUpDurationFormat(JsObject intl)
    {
        var p = _durationFormatPrototype = IntlConstructor(intl, "DurationFormat", 0, false, (a, proto) => CreateDurationFormat(A(a, 0), A(a, 1), proto));
        p.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Intl.DurationFormat", PropertyFlags.Configurable));
        Method(p, "format", 1, (t, a) =>
            string.Concat(DurationParts((DurationFormatState)This(t, "DurationFormat", "format").State, A(a, 0)).Select(x => x.Value)));
        Method(p, "formatToParts", 1, (t, a) =>
        {
            var array = new JsArray(ArrayPrototype);
            foreach (var (type, value, unit) in DurationParts((DurationFormatState)This(t, "DurationFormat", "formatToParts").State, A(a, 0)))
            {
                var o = new JsObject(ObjectPrototype);
                o.DefineOwn("type", new PropertySlot(type, PropertyFlags.All));
                o.DefineOwn("value", new PropertySlot(value, PropertyFlags.All));
                if (unit is not null)
                {
                    o.DefineOwn("unit", new PropertySlot(unit, PropertyFlags.All));
                }

                array.Items.Add(o);
            }

            return array;
        });
        Method(p, "resolvedOptions", 0, (t, _) =>
        {
            var s = (DurationFormatState)This(t, "DurationFormat", "resolvedOptions").State;
            var entries = new List<(string, object?)> { ("locale", s.Locale), ("numberingSystem", s.NumberingSystem), ("style", s.Style) };
            for (var i = 0; i < DurationUnits.Length; i++)
            {
                entries.Add((DurationUnits[i], s.Styles[i] == "fractional" ? "numeric" : s.Styles[i]));
                entries.Add((DurationUnits[i] + "Display", s.Displays[i]));
            }

            entries.Add(("fractionalDigits", s.FractionalDigits));
            return ResolvedObject([.. entries]);
        });
    }

    private IntlObject CreateDurationFormat(object locales, object optionsValue, JsObject prototype)
    {
        var requested = CanonicalizeList(locales);
        var options = OptionsObject(optionsValue);
        GetString(options, "localeMatcher", ["lookup", "best fit"], "best fit");
        var numberingSystem = GetString(options, "numberingSystem", null, null);
        if (numberingSystem is not null && !IsUnicodeType(numberingSystem))
        {
            throw new JsThrow(MakeError("RangeError", "Invalid numberingSystem : " + numberingSystem));
        }

        var (locale, dataLocale, keywords) = Resolve(requested, DefaultLocale, new Dictionary<string, string?> { ["nu"] = numberingSystem },
            (_, value) => NumberFormatter.DigitZeros.ContainsKey(value));
        var state = new DurationFormatState
        {
            Locale = locale,
            DataLocale = dataLocale,
            NumberingSystem = keywords["nu"] ?? NumberFormatter.DefaultNumberingSystem(dataLocale),
            Style = GetString(options, "style", ["long", "short", "narrow", "digital"], "short")!,
        };

        // GetDurationUnitOptions for each unit, in the table's order (ECMA-402 13.5.6).
        var prevStyle = string.Empty;
        for (var i = 0; i < DurationUnits.Length; i++)
        {
            var unit = DurationUnits[i];
            string[] styles = i < 4 ? ["long", "short", "narrow"] : i < 7 ? ["long", "short", "narrow", "numeric", "2-digit"] : ["long", "short", "narrow", "numeric"];
            var style = GetString(options, unit, styles, null);
            var displayDefault = "always";
            if (style is null)
            {
                if (state.Style == "digital")
                {
                    style = i < 4 ? "short" : "numeric";
                    if (i is not (4 or 5 or 6))
                    {
                        displayDefault = "auto";
                    }
                }
                else if (prevStyle is "fractional" or "numeric" or "2-digit")
                {
                    style = "numeric";
                    if (i is not (5 or 6))
                    {
                        displayDefault = "auto";
                    }
                }
                else
                {
                    style = state.Style;
                    displayDefault = "auto";
                }
            }

            if (style == "numeric" && i >= 7)
            {
                style = "fractional";
                displayDefault = "auto";
            }

            var display = GetString(options, unit + "Display", ["auto", "always"], displayDefault)!;
            if (display == "always" && style == "fractional")
            {
                throw new JsThrow(MakeError("RangeError", $"{unit}Display \"always\" cannot be combined with a fractional {unit} style"));
            }

            if (prevStyle == "fractional" && style != "fractional")
            {
                throw new JsThrow(MakeError("RangeError", $"{unit} style \"{style}\" cannot follow a fractional unit"));
            }

            if (prevStyle is "numeric" or "2-digit")
            {
                if (style is not ("fractional" or "numeric" or "2-digit"))
                {
                    throw new JsThrow(MakeError("RangeError", $"{unit} style \"{style}\" cannot follow a numeric unit"));
                }

                if (i is 5 or 6)
                {
                    style = "2-digit";
                }
            }

            state.Styles[i] = style;
            state.Displays[i] = display;
            prevStyle = style;
        }

        state.FractionalDigits = GetNumber(options, "fractionalDigits", 0, 9, null);
        return new IntlObject(prototype, "DurationFormat", state);
    }

    /// <summary>PartitionDurationFormatPattern (ECMA-402 13.5.11): the parts of each unit, then the unit list pattern around them.</summary>
    private List<(string Type, string Value, string? Unit)> DurationParts(DurationFormatState s, object input)
    {
        var f = ToDurationRecord(input);
        var negative = f.Any(v => v < 0);
        var groups = new List<List<(string Type, string Value, string? Unit)>>();
        bool needSeparator = false, displayNegativeSign = true;
        for (var i = 0; i < DurationUnits.Length; i++)
        {
            var value = f[i];
            string? exact = null;
            var style = s.Styles[i];
            var nf = new NumberFormatter
            {
                Locale = s.Locale, DataLocale = s.DataLocale, NumberingSystem = s.NumberingSystem, MinimumFractionDigits = 0, MaximumFractionDigits = 3,
            };
            var done = false;
            if (i is 6 or 7 or 8 && s.Styles[i + 1] == "fractional")
            {
                // The seconds (or milli-, microseconds) with the smaller units as their exact decimal fraction.
                exact = DurationFraction(f, i);
                if (exact is not null)
                {
                    value = double.Parse(exact, CultureInfo.InvariantCulture);
                }

                nf.MaximumFractionDigits = s.FractionalDigits ?? 9;
                nf.MinimumFractionDigits = s.FractionalDigits ?? 0;
                nf.RoundingMode = "trunc";
                done = true;
            }

            // Zero numeric minutes show when seconds follow.
            var displayRequired = i == 5 && needSeparator && (s.Displays[6] == "always" || f[6] != 0 || f[7] != 0 || f[8] != 0 || f[9] != 0);
            if (value != 0 || s.Displays[i] != "auto" || displayRequired)
            {
                // Only the first unit shown carries the sign, as -0 when it is zero.
                if (displayNegativeSign)
                {
                    displayNegativeSign = false;
                    if (value == 0 && negative)
                    {
                        value = -0.0;
                        exact = null;
                    }
                }
                else
                {
                    nf.SignDisplay = "never";
                }

                if (style == "2-digit")
                {
                    nf.MinimumIntegerDigits = 2;
                }

                if (style is not ("numeric" or "2-digit" or "fractional"))
                {
                    nf.Style = "unit";
                    nf.Unit = DurationUnits[i][..^1];
                    nf.UnitDisplay = style;
                }
                else
                {
                    nf.UseGrouping = false;
                }

                nf.ExactValue = exact;
                var unit = DurationUnits[i][..^1];
                var list = needSeparator ? groups[^1] : [];
                if (needSeparator)
                {
                    list.Add(("literal", ":", null));
                }

                list.AddRange(nf.FormatToParts(value).Select(part => (part.Type, part.Value, (string?)unit)));
                if (!needSeparator)
                {
                    needSeparator = style is "2-digit" or "numeric";
                    groups.Add(list);
                }
            }

            if (done)
            {
                break;
            }
        }

        var (middle, end, pair) = IntlTables.ListPattern(Language(BaseName(s.Locale)), "unit", s.Style == "digital" ? "short" : s.Style);
        var result = new List<(string Type, string Value, string? Unit)>();
        for (var i = 0; i < groups.Count; i++)
        {
            if (i > 0)
            {
                result.Add(("literal", groups.Count == 2 ? pair : i == groups.Count - 1 ? end : middle, null));
            }

            result.AddRange(groups[i]);
        }

        return result;
    }

    /// <summary>
    /// The seconds (unit 6), milliseconds (7) or microseconds (8) of a duration with the smaller units as the exact decimal
    /// fraction, or null when they are all zero and the unit's own value is the number.
    /// </summary>
    private static string? DurationFraction(double[] f, int unit)
    {
        if (f.Skip(unit + 1).Take(9 - unit).All(v => v == 0))
        {
            return null;
        }

        var exponent = (9 - unit) * 3;
        var ns = new BigInteger(f[9]);
        if (unit <= 6)
        {
            ns += new BigInteger(f[6]) * 1_000_000_000;
        }

        if (unit <= 7)
        {
            ns += new BigInteger(f[7]) * 1_000_000;
        }

        ns += new BigInteger(f[8]) * 1_000;
        var e = BigInteger.Pow(10, exponent);
        var q = BigInteger.Divide(ns, e);
        var r = BigInteger.Abs(BigInteger.Remainder(ns, e)).ToString(CultureInfo.InvariantCulture).PadLeft(exponent, '0').TrimEnd('0');
        var sign = ns.Sign < 0 && q.IsZero ? "-" : string.Empty;
        return r.Length == 0 ? sign + q.ToString(CultureInfo.InvariantCulture) : $"{sign}{q.ToString(CultureInfo.InvariantCulture)}.{r}";
    }
}
