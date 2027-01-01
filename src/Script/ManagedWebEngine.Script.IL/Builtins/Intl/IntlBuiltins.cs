using System.Globalization;
using System.Numerics;
using static ManagedWebEngine.Script.IL.IntlLocales;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>An Intl service object (Collator, NumberFormat, …): its kind, its resolved state and its bound format or compare.</summary>
internal sealed class IntlObject(JsObject? prototype, string kind, object state) : JsObject(prototype)
{
    public string Kind { get; } = kind;

    public object State { get; } = state;

    public JsFunction? Bound;
}

/// <summary>An Intl.Locale: its canonical tag.</summary>
internal sealed class JsLocale(JsObject? prototype, string tag) : JsObject(prototype)
{
    public string Tag { get; } = tag;
}

internal sealed class CollatorState
{
    public string Locale = "en-US", Usage = "sort", Sensitivity = "variant", Collation = "default", CaseFirst = "false";
    public bool IgnorePunctuation, Numeric;
    public CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;

    public int CompareStrings(string x, string y)
    {
        var options = Sensitivity switch
        {
            "base" => CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth,
            "accent" => CompareOptions.IgnoreCase | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth,
            "case" => CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth,
            _ => CompareOptions.None,
        };
        if (IgnorePunctuation)
        {
            options |= CompareOptions.IgnoreSymbols;
        }

        if (Numeric && !IntlLocales.Invariant)
        {
            options |= CompareOptions.NumericOrdering;
        }

        return Math.Sign(IntlLocales.Invariant ? string.CompareOrdinal(x, y) : Compare.Compare(x, y, options));
    }
}

internal sealed class PluralRulesState
{
    public string Type = "cardinal";
    public NumberFormatter Digits = new();
}

internal sealed class RelativeTimeState
{
    public string Locale = "en-US", Style = "long", Numeric = "always", NumberingSystem = "latn";
    public NumberFormatter Number = new();
}

internal sealed class ListFormatState
{
    public string Locale = "en-US", Type = "conjunction", Style = "long";
}

internal sealed class DisplayNamesState
{
    public string Locale = "en-US", Style = "long", Type = "language", Fallback = "code";
    public string? LanguageDisplay;
}

/// <summary>Intl (ECMA-402) on .NET globalization: the namespace, its constructors and the locale-aware methods of the built-ins.</summary>
internal sealed partial class Realm
{
    private JsObject _collatorPrototype = null!, _numberFormatPrototype = null!, _dateTimeFormatPrototype = null!, _pluralRulesPrototype = null!,
        _relativeTimePrototype = null!, _listFormatPrototype = null!, _displayNamesPrototype = null!, _localePrototype = null!;

    /// <summary>
    /// The default locale: the host's UI culture (the engine's language list once bindings exist), en-US without ICU or
    /// when the UI culture is the invariant one.
    /// </summary>
    internal string DefaultLocale { get; set; } = Invariant || CultureInfo.CurrentUICulture.Name.Length == 0
        ? "en-US"
        : Canonicalize(CultureInfo.CurrentUICulture.Name) ?? "en-US";

    private void Accessor(JsObject target, string name, Func<object, object> getter)
    {
        var function = new NativeFunction(this, "get " + name, 0, (t, _) => getter(t));
        target.DefineOwn(name, new PropertySlot(Undefined.Value, PropertyFlags.Accessor | PropertyFlags.Configurable) { Getter = function });
    }

    private static IntlObject This(object thisValue, string kind, string method) =>
        thisValue is IntlObject o && o.Kind == kind ? o : throw TypeError($"Method Intl.{kind}.prototype.{method} called on incompatible receiver {SafeDescribe(thisValue)}");

    private static string SafeDescribe(object value) => value switch
    {
        JsObject => "#<Object>",
        string s => s,
        _ => Operations.ToString(value),
    };

    /// <param name="chain">For a call without new: what it returns, from the this value and the new object (ECMA-402's ChainNumberFormat).</param>
    private JsObject IntlConstructor(JsObject intl, string name, int length, bool callable, Func<object[], JsObject, object> create,
        Func<object, object, object>? chain = null)
    {
        var prototype = new JsObject(ObjectPrototype);
        var constructor = new NativeFunction(this, name, length,
            (t, a) => !callable ? throw TypeError($"Constructor Intl.{name} requires 'new'")
                : chain is null ? create(a, prototype) : chain(t, create(a, prototype)),
            (a, nt) => create(a, PrototypeFrom(nt, prototype)));
        constructor.DefineOwn("prototype", new PropertySlot(prototype, PropertyFlags.None));
        prototype.DefineOwn("constructor", new PropertySlot(constructor, PropertyFlags.Writable | PropertyFlags.Configurable));
        intl.DefineOwn(name, new PropertySlot(constructor, PropertyFlags.Writable | PropertyFlags.Configurable));
        Method(constructor, "supportedLocalesOf", 1, (_, a) =>
        {
            var requested = CanonicalizeList(A(a, 0));
            var options = CoerceOptions(A(a, 1));
            GetString(options, "localeMatcher", ["lookup", "best fit"], "best fit");
            return MakeArray(Supported(requested).Cast<object>());
        });
        return prototype;
    }

    private JsObject ResolvedObject(params (string Key, object? Value)[] entries)
    {
        var o = new JsObject(ObjectPrototype);
        foreach (var (key, value) in entries)
        {
            if (value is not null)
            {
                o.DefineOwn(key, new PropertySlot(value is int i ? (double)i : value, PropertyFlags.All));
            }
        }

        return o;
    }

    private void SetUpIntl()
    {
        var intl = new JsObject(ObjectPrototype);
        GlobalObject.DefineOwn("Intl", new PropertySlot(intl, PropertyFlags.Writable | PropertyFlags.Configurable));
        Method(intl, "getCanonicalLocales", 1, (_, a) => MakeArray(CanonicalizeList(A(a, 0)).Cast<object>()));
        Method(intl, "supportedValuesOf", 1, (_, a) =>
        {
            var key = Operations.ToString(A(a, 0));
            IEnumerable<string> values = key switch
            {
                // Only what the own constructors accept: DateTimeFormat takes the ca values gregory and iso8601, the Collator the root collations.
                "calendar" => ["gregory", "iso8601"],
                "collation" => RootCollations,
                "currency" => SupportedCurrencies.Value,
                "numberingSystem" => ["latn"],
                "timeZone" => SupportedTimeZones.Value,
                "unit" => NumberFormatter.SanctionedUnits,
                _ => throw new JsThrow(MakeError("RangeError", "Invalid key : " + key)),
            };
            return MakeArray(values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Cast<object>());
        });
        SetUpCollator(intl);
        SetUpNumberFormat(intl);
        SetUpDateTimeFormat(intl);
        SetUpPluralRules(intl);
        SetUpRelativeTimeFormat(intl);
        SetUpListFormat(intl);
        SetUpDisplayNames(intl);
        SetUpLocale(intl);
        SetUpDurationFormat(intl);

        Method(StringPrototype, "localeCompare", 1, (t, a) =>
        {
            var s = ThisString(t, "localeCompare");
            var that = Operations.ToString(A(a, 0));
            var collator = (CollatorState)CreateCollator(A(a, 1), A(a, 2), _collatorPrototype).State;
            return (double)collator.CompareStrings(s, that);
        });
        Method(NumberPrototype, "toLocaleString", 0, (t, a) =>
        {
            var x = t switch
            {
                double d => d,
                JsObject { Internal: double d } => d,
                _ => throw TypeError("Number.prototype.toLocaleString requires that 'this' be a Number"),
            };
            return ((NumberFormatter)CreateNumberFormat(A(a, 0), A(a, 1), _numberFormatPrototype).State).Format(x);
        });
        Method(ArrayPrototype, "toLocaleString", 0, (t, a) =>
        {
            var o = ToObject(t);
            var length = ToLength(Get(o, "length"));
            var parts = new List<string>();
            for (var k = 0; k < length; k++)
            {
                var element = Get(o, k.ToString(CultureInfo.InvariantCulture));
                parts.Add(element is null or Undefined ? string.Empty : Operations.ToString(CallMember(element, "toLocaleString", [A(a, 0), A(a, 1)], "toLocaleString")));
            }

            return string.Join(",", parts);
        });
    }

    /// <summary>The ISO 4217 codes of the regions .NET knows, and those of the formats' own table without ICU.</summary>
    private static readonly Lazy<string[]> SupportedCurrencies = new(() =>
    {
        var codes = new HashSet<string>(StringComparer.Ordinal) { "EUR", "USD", "JPY", "GBP", "CHF", "CNY" };
        if (!Invariant)
        {
            foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
            {
                try
                {
                    var code = new RegionInfo(culture.Name).ISOCurrencySymbol;
                    if (code.Length == 3 && code.All(char.IsAsciiLetterUpper))
                    {
                        codes.Add(code);
                    }
                }
                catch (ArgumentException)
                {
                }
            }
        }

        return [.. codes];
    });

    /// <summary>The canonical IANA ids of the system's time zones and the Etc/GMT offsets that DateTimeFormat accepts, and UTC.</summary>
    private static readonly Lazy<string[]> SupportedTimeZones = new(() =>
    {
        var ids = new HashSet<string>(StringComparer.Ordinal) { "UTC" };
        var candidates = TimeZoneInfo.GetSystemTimeZones()
            .Select(zone => TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id)
            .Concat(Enumerable.Range(-14, 27).Where(h => h != 0).Select(h => FormattableString.Invariant($"Etc/GMT{h:+0;-0}")));
        foreach (var id in candidates)
        {
            if (id.Contains('/', StringComparison.Ordinal) && DateTimeFormatter.FindZone(id) is { } found && found.Id == id)
            {
                ids.Add(id);
            }
        }

        return [.. ids];
    });

    // ----- Collator -----

    private void SetUpCollator(JsObject intl)
    {
        var p = _collatorPrototype = IntlConstructor(intl, "Collator", 0, true, (a, proto) => CreateCollator(A(a, 0), A(a, 1), proto));
        Accessor(p, "compare", t =>
        {
            var o = This(t, "Collator", "compare");
            var state = (CollatorState)o.State;
            return o.Bound ??= new NativeFunction(this, string.Empty, 2, (_, a) => (double)state.CompareStrings(Operations.ToString(A(a, 0)), Operations.ToString(A(a, 1))));
        });
        Method(p, "resolvedOptions", 0, (t, _) =>
        {
            var s = (CollatorState)This(t, "Collator", "resolvedOptions").State;
            return ResolvedObject(("locale", s.Locale), ("usage", s.Usage), ("sensitivity", s.Sensitivity), ("ignorePunctuation", s.IgnorePunctuation),
                ("collation", s.Collation), ("numeric", s.Numeric), ("caseFirst", s.CaseFirst));
        });
    }

    private IntlObject CreateCollator(object locales, object optionsValue, JsObject prototype)
    {
        var requested = CanonicalizeList(locales);
        var options = CoerceOptions(optionsValue);
        var state = new CollatorState { Usage = GetString(options, "usage", ["sort", "search"], "sort")! };
        GetString(options, "localeMatcher", ["lookup", "best fit"], "best fit");
        var collation = GetString(options, "collation", null, null);
        if (collation is not null && !IsUnicodeType(collation))
        {
            throw new JsThrow(MakeError("RangeError", "Invalid collation : " + collation));
        }

        var numeric = GetBool(options, "numeric", null);
        var caseFirst = GetString(options, "caseFirst", ["upper", "lower", "false"], null);
        var (locale, dataLocale, keywords) = Resolve(requested, DefaultLocale,
            new Dictionary<string, string?> { ["co"] = collation, ["kf"] = caseFirst, ["kn"] = numeric is { } n ? (n ? "true" : "false") : null },
            (key, value) => key switch
            {
                "kn" => value is "true" or "false",
                "kf" => value is "upper" or "lower" or "false",
                "co" => RootCollations.Contains(value),
                _ => false,
            });
        state.Locale = locale;
        state.Collation = keywords["co"] ?? "default";
        state.Numeric = keywords["kn"] == "true";
        state.CaseFirst = keywords["kf"] ?? "false";
        state.Sensitivity = GetString(options, "sensitivity", ["base", "accent", "case", "variant"], null) ?? "variant";
        state.IgnorePunctuation = GetBool(options, "ignorePunctuation", null) ?? Language(dataLocale) == "th";
        state.Compare = Culture(dataLocale).CompareInfo;
        return new IntlObject(prototype, "Collator", state);
    }

    // ----- NumberFormat -----

    private void SetUpNumberFormat(JsObject intl)
    {
        var p = _numberFormatPrototype = IntlConstructor(intl, "NumberFormat", 0, true, (a, proto) => CreateNumberFormat(A(a, 0), A(a, 1), proto),
            (t, numberFormat) =>
            {
                // ChainNumberFormat (ECMA-402 normative optional 15.1.1): a call on an object that inherits from NumberFormat keeps the
                // new object under the fallback symbol and returns the object.
                if (t is JsObject o && Operations.OrdinaryHasInstance(_numberFormatConstructor, o))
                {
                    // DefinePropertyOrThrow: a second call on the same object or a non-extensible object is a TypeError.
                    if (!o.DefineOwnProperty(IntlFallbackSymbol, PropertyDescriptor.Data(numberFormat, PropertyFlags.None)))
                    {
                        throw TypeError("Cannot redefine property: Symbol(IntlLegacyConstructedSymbol)");
                    }

                    return o;
                }

                return numberFormat;
            });
        _numberFormatConstructor = Get(p, "constructor");
        p.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Intl.NumberFormat", PropertyFlags.Configurable));
        Accessor(p, "format", t =>
        {
            var o = UnwrapNumberFormat(t, "format");
            var f = (NumberFormatter)o.State;
            return o.Bound ??= new NativeFunction(this, string.Empty, 1, (_, a) => string.Concat(NumberParts(f, A(a, 0)).Select(part => part.Value)));
        });
        Method(p, "formatToParts", 1, (t, a) => PartsArray(NumberParts((NumberFormatter)This(t, "NumberFormat", "formatToParts").State, A(a, 0)), null));
        Method(p, "resolvedOptions", 0, (t, _) =>
        {
            var f = (NumberFormatter)UnwrapNumberFormat(t, "resolvedOptions").State;
            var significant = f.RoundingType is "significantDigits" or "morePrecision" or "lessPrecision";
            var fraction = f.RoundingType is "fractionDigits" or "morePrecision" or "lessPrecision";
            return ResolvedObject(("locale", f.Locale), ("numberingSystem", f.NumberingSystem), ("style", f.Style), ("currency", f.Currency),
                ("currencyDisplay", f.Style == "currency" ? f.CurrencyDisplay : null), ("currencySign", f.Style == "currency" ? f.CurrencySign : null),
                ("unit", f.Unit), ("unitDisplay", f.Style == "unit" ? f.UnitDisplay : null), ("minimumIntegerDigits", f.MinimumIntegerDigits),
                ("minimumFractionDigits", fraction ? f.MinimumFractionDigits : null), ("maximumFractionDigits", fraction ? f.MaximumFractionDigits : null),
                ("minimumSignificantDigits", significant ? f.MinimumSignificantDigits : null),
                ("maximumSignificantDigits", significant ? f.MaximumSignificantDigits : null), ("useGrouping", f.UseGrouping), ("notation", f.Notation),
                ("compactDisplay", f.Notation == "compact" ? f.CompactDisplay : null), ("signDisplay", f.SignDisplay),
                ("roundingIncrement", f.RoundingIncrement), ("roundingMode", f.RoundingMode),
                ("roundingPriority", f.RoundingType is "morePrecision" or "lessPrecision" ? f.RoundingType : "auto"),
                ("trailingZeroDisplay", f.TrailingZeroDisplay));
        });
        Method(p, "formatRange", 2, (t, a) =>
        {
            var f = (NumberFormatter)This(t, "NumberFormat", "formatRange").State;
            return string.Concat(NumberRangeParts(f, A(a, 0), A(a, 1)).Select(part => part.Value));
        });
        Method(p, "formatRangeToParts", 2, (t, a) =>
            PartsArray(NumberRangeParts((NumberFormatter)This(t, "NumberFormat", "formatRangeToParts").State, A(a, 0), A(a, 1)), null));
    }

    /// <summary>%Intl%.[[FallbackSymbol]]: where a NumberFormat or DateTimeFormat called on an object that inherits from it keeps itself.</summary>
    private JsSymbol IntlFallbackSymbol => _intlFallbackSymbol ??= new JsSymbol("IntlLegacyConstructedSymbol");

    private JsSymbol? _intlFallbackSymbol;

    /// <summary>%Intl.NumberFormat%, whatever the page later puts into its prototype's constructor.</summary>
    private object _numberFormatConstructor = null!;

    /// <summary>UnwrapNumberFormat (ECMA-402 15.5.2): a NumberFormat, or the one an object inheriting from it keeps under the fallback symbol.</summary>
    private IntlObject UnwrapNumberFormat(object thisValue, string method)
    {
        if (thisValue is not IntlObject { Kind: "NumberFormat" } && thisValue is JsObject o
            && Operations.OrdinaryHasInstance(_numberFormatConstructor, o))
        {
            thisValue = Get(o, IntlFallbackSymbol);
        }

        return This(thisValue, "NumberFormat", method);
    }

    /// <summary>The parts of formatRange and formatRangeToParts (ECMA-402 15.5.6 and 15.5.7).</summary>
    private List<Part> NumberRangeParts(NumberFormatter f, object start, object end)
    {
        if (start is Undefined || end is Undefined)
        {
            throw TypeError("start and end must be defined");
        }

        var x = ToPrimitive(start, "number");
        var y = ToPrimitive(end, "number");
        if ((x is not BigInteger && double.IsNaN(ToNumber(x))) || (y is not BigInteger && double.IsNaN(ToNumber(y))))
        {
            throw new JsThrow(MakeError("RangeError", "Invalid number range: NaN"));
        }

        // The ends of a range take the plural form "other" (CLDR's pluralRanges in the languages of the own tables: "1–3 Stunden");
        // the same number at both ends is one number with its own plural form ("≈1 Stunde").
        List<Part> startParts, endParts;
        f.RangePlural = true;
        try
        {
            (startParts, endParts) = (NumberParts(f, x), NumberParts(f, y));
        }
        finally
        {
            f.RangePlural = false;
        }

        if (string.Concat(startParts.Select(p => p.Value)) == string.Concat(endParts.Select(p => p.Value)))
        {
            startParts = endParts = NumberParts(f, x);
        }

        return f.RangeParts(startParts, endParts);
    }

    /// <summary>
    /// The largest decimal exponent a string keeps its exact digits up to; beyond it the string is its Number (∞ or 0) as
    /// before, so a short string such as "1e1500000000" cannot make the formatter write a billion digits.
    /// </summary>
    private const int MaxExactExponent = 1000;

    private static double ToIntlNumber(object value) => ToNumber(ToPrimitive(value, "number"));

    /// <summary>
    /// The parts of a value as ToIntlMathematicalValue reads it: a decimal string keeps its exact digits (in the standard
    /// notation, not as a percent), any other value is its Number.
    /// </summary>
    private static List<Part> NumberParts(NumberFormatter f, object value)
    {
        var primitive = ToPrimitive(value, "number");
        var x = primitive is BigInteger big ? (double)big : ToNumber(primitive);
        var exact = f.Notation == "standard" && f.Style != "percent";
        // The exact digits also of a value beyond the double's range (10n ** 400n, "1e400"): the formatter takes them, not ∞.
        // A BigInt's digits are as many as the page already holds; a string's exponent is limited (MaxExactExponent).
        f.ExactValue = primitive switch
        {
            BigInteger b when exact => BigInteger.Abs(b).ToString(CultureInfo.InvariantCulture),
            string s when exact && DecimalLiteral().Match(s) is { Success: true } m
                && (!m.Groups[2].Success || (int.TryParse(m.Groups[2].Value, CultureInfo.InvariantCulture, out var e) && Math.Abs(e) <= MaxExactExponent))
                => m.Groups[1].Value.ToUpperInvariant(),
            _ => null,
        };
        try
        {
            return f.FormatToParts(x);
        }
        finally
        {
            f.ExactValue = null;
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*[+-]?((?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE]([+-]?[0-9]+))?)\s*$")]
    private static partial System.Text.RegularExpressions.Regex DecimalLiteral();

    private JsArray PartsArray(List<Part> parts, string? unit)
    {
        var array = new JsArray(ArrayPrototype);
        foreach (var part in parts)
        {
            var o = new JsObject(ObjectPrototype);
            o.DefineOwn("type", new PropertySlot(part.Type, PropertyFlags.All));
            o.DefineOwn("value", new PropertySlot(part.Value, PropertyFlags.All));
            if (part.Source is not null)
            {
                o.DefineOwn("source", new PropertySlot(part.Source, PropertyFlags.All));
            }

            if (unit is not null && part.Type is "integer" or "group" or "decimal" or "fraction" or "minusSign" or "plusSign" or "nan" or "infinity")
            {
                o.DefineOwn("unit", new PropertySlot(unit, PropertyFlags.All));
            }

            array.Items.Add(o);
        }

        return array;
    }

    private IntlObject CreateNumberFormat(object locales, object optionsValue, JsObject prototype)
    {
        var f = new NumberFormatter();
        var requested = CanonicalizeList(locales);
        var options = CoerceOptions(optionsValue);
        GetString(options, "localeMatcher", ["lookup", "best fit"], "best fit");
        var numberingSystem = GetString(options, "numberingSystem", null, null);
        if (numberingSystem is not null && !IsUnicodeType(numberingSystem))
        {
            throw new JsThrow(MakeError("RangeError", "Invalid numberingSystem : " + numberingSystem));
        }

        var (locale, dataLocale, keywords) = Resolve(requested, DefaultLocale, new Dictionary<string, string?> { ["nu"] = numberingSystem },
            (_, value) => NumberFormatter.DigitZeros.ContainsKey(value));
        f.Locale = locale;
        f.DataLocale = dataLocale;
        f.NumberingSystem = keywords["nu"] ?? NumberFormatter.DefaultNumberingSystem(dataLocale);
        f.Style = GetString(options, "style", ["decimal", "percent", "currency", "unit"], "decimal")!;
        // SetNumberFormatUnitOptions: each of currency and unit is checked for its form, then for being there, before the next option is read.
        var currency = GetString(options, "currency", null, null);
        if (currency is not null && !(currency.Length == 3 && currency.All(char.IsAsciiLetter)))
        {
            throw new JsThrow(MakeError("RangeError", "Invalid currency code : " + currency));
        }

        if (f.Style == "currency")
        {
            f.Currency = currency?.ToUpperInvariant() ?? throw TypeError("Currency code is required with currency style.");
        }

        f.CurrencyDisplay = GetString(options, "currencyDisplay", ["code", "symbol", "narrowSymbol", "name"], "symbol")!;
        f.CurrencySign = GetString(options, "currencySign", ["standard", "accounting"], "standard")!;
        var unit = GetString(options, "unit", null, null);
        if (unit is not null && !NumberFormatter.IsWellFormedUnit(unit))
        {
            throw new JsThrow(MakeError("RangeError", "Invalid unit argument for Intl.NumberFormat() '" + unit + "'"));
        }

        if (f.Style == "unit")
        {
            f.Unit = unit ?? throw TypeError("Unit is required with unit style.");
        }

        f.UnitDisplay = GetString(options, "unitDisplay", ["short", "narrow", "long"], "short")!;

        f.Notation = GetString(options, "notation", ["standard", "scientific", "engineering", "compact"], "standard")!;
        var (minFracDefault, maxFracDefault) = f.Style switch
        {
            "currency" when f.Notation == "standard" => (NumberFormatter.CurrencyDigits(f.Currency!), NumberFormatter.CurrencyDigits(f.Currency!)),
            "percent" => (0, 0),
            _ => (0, 3),
        };
        SetDigitOptions(f, options, minFracDefault, maxFracDefault, f.Notation);
        f.CompactDisplay = GetString(options, "compactDisplay", ["short", "long"], "short")!;
        var groupingDefault = f.Notation == "compact" ? "min2" : "auto";
        var grouping = Get(options, "useGrouping");
        f.UseGrouping = grouping switch
        {
            Undefined => groupingDefault,
            bool b => b ? "always" : false,
            _ when !ToBoolean(grouping) => false,
            _ => Operations.ToString(grouping) is var g && g is "min2" or "auto" or "always" ? g
                : g is "true" or "false" ? groupingDefault
                : throw new JsThrow(MakeError("RangeError", $"Value {g} out of range for Intl.NumberFormat options property useGrouping")),
        };
        f.SignDisplay = GetString(options, "signDisplay", ["auto", "never", "always", "exceptZero", "negative"], "auto")!;
        return new IntlObject(prototype, "NumberFormat", f);
    }

    /// <summary>SetNumberFormatDigitOptions (ECMA-402 15.1.3).</summary>
    private void SetDigitOptions(NumberFormatter f, JsObject options, int minFracDefault, int maxFracDefault, string notation)
    {
        f.MinimumIntegerDigits = GetNumber(options, "minimumIntegerDigits", 1, 21, 1)!.Value;
        var mnfd = Get(options, "minimumFractionDigits");
        var mxfd = Get(options, "maximumFractionDigits");
        var mnsd = Get(options, "minimumSignificantDigits");
        var mxsd = Get(options, "maximumSignificantDigits");
        f.RoundingIncrement = GetNumber(options, "roundingIncrement", 1, 5000, 1)!.Value;
        if (Array.IndexOf([1, 2, 5, 10, 20, 25, 50, 100, 200, 250, 500, 1000, 2000, 2500, 5000], f.RoundingIncrement) < 0)
        {
            throw new JsThrow(MakeError("RangeError", "roundingIncrement value is out of range."));
        }

        f.RoundingMode = GetString(options, "roundingMode", ["ceil", "floor", "expand", "trunc", "halfCeil", "halfFloor", "halfExpand", "halfTrunc", "halfEven"], "halfExpand")!;
        var priority = GetString(options, "roundingPriority", ["auto", "morePrecision", "lessPrecision"], "auto")!;
        f.TrailingZeroDisplay = GetString(options, "trailingZeroDisplay", ["auto", "stripIfInteger"], "auto")!;
        if (f.RoundingIncrement != 1)
        {
            maxFracDefault = minFracDefault;
        }

        var hasSd = mnsd is not Undefined || mxsd is not Undefined;
        var hasFd = mnfd is not Undefined || mxfd is not Undefined;
        bool needSd = true, needFd = true;
        if (priority == "auto")
        {
            needSd = hasSd;
            if (needSd || (!hasFd && notation == "compact"))
            {
                needFd = false;
            }
        }

        if (needSd)
        {
            if (hasSd)
            {
                f.MinimumSignificantDigits = DefaultNumber(mnsd, 1, 21, 1, "minimumSignificantDigits");
                f.MaximumSignificantDigits = DefaultNumber(mxsd, f.MinimumSignificantDigits!.Value, 21, 21, "maximumSignificantDigits");
            }
            else
            {
                (f.MinimumSignificantDigits, f.MaximumSignificantDigits) = (1, 21);
            }
        }

        if (needFd)
        {
            if (hasFd)
            {
                var min = DefaultNumber(mnfd, 0, 100, null, "minimumFractionDigits");
                var max = DefaultNumber(mxfd, 0, 100, null, "maximumFractionDigits");
                if (min is null)
                {
                    min = Math.Min(minFracDefault, max!.Value);
                }
                else if (max is null)
                {
                    max = Math.Max(maxFracDefault, min.Value);
                }
                else if (min > max)
                {
                    throw new JsThrow(MakeError("RangeError", "maximumFractionDigits value is out of range."));
                }

                (f.MinimumFractionDigits, f.MaximumFractionDigits) = (min, max);
            }
            else
            {
                (f.MinimumFractionDigits, f.MaximumFractionDigits) = (minFracDefault, maxFracDefault);
            }
        }

        if (!needSd && !needFd)
        {
            (f.MinimumFractionDigits, f.MaximumFractionDigits, f.MinimumSignificantDigits, f.MaximumSignificantDigits) = (0, 0, 1, 2);
            f.RoundingType = "morePrecision";
        }
        else
        {
            f.RoundingType = priority == "auto" ? hasSd ? "significantDigits" : "fractionDigits" : priority;
        }

        if (f.RoundingIncrement != 1)
        {
            if (f.RoundingType != "fractionDigits")
            {
                throw TypeError("roundingIncrement requires fraction digits rounding");
            }

            if (f.MaximumFractionDigits != f.MinimumFractionDigits)
            {
                throw new JsThrow(MakeError("RangeError", "maximumFractionDigits must equal minimumFractionDigits with a roundingIncrement"));
            }
        }
    }

    // ----- DateTimeFormat -----

    private void SetUpDateTimeFormat(JsObject intl)
    {
        var p = _dateTimeFormatPrototype = IntlConstructor(intl, "DateTimeFormat", 0, true, (a, proto) => CreateDateTimeFormat(A(a, 0), A(a, 1), "any", "date", proto),
            (t, dateTimeFormat) =>
            {
                // ChainDateTimeFormat (ECMA-402 normative optional 11.1.1): a call on an object that inherits from DateTimeFormat keeps
                // the new object under the fallback symbol and returns the object.
                if (t is JsObject o && Operations.OrdinaryHasInstance(_dateTimeFormatConstructor, o))
                {
                    // DefinePropertyOrThrow: a second call on the same object or a non-extensible object is a TypeError.
                    if (!o.DefineOwnProperty(IntlFallbackSymbol, PropertyDescriptor.Data(dateTimeFormat, PropertyFlags.None)))
                    {
                        throw TypeError("Cannot redefine property: Symbol(IntlLegacyConstructedSymbol)");
                    }

                    return o;
                }

                return dateTimeFormat;
            });
        _dateTimeFormatConstructor = Get(p, "constructor");
        p.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Intl.DateTimeFormat", PropertyFlags.Configurable));
        Accessor(p, "format", t =>
        {
            var o = UnwrapDateTimeFormat(t, "format");
            var f = (DateTimeFormatter)o.State;
            return o.Bound ??= new NativeFunction(this, string.Empty, 1, (_, a) => f.Format(DateArgument(A(a, 0))));
        });
        Method(p, "formatToParts", 1, (t, a) => PartsArray(((DateTimeFormatter)This(t, "DateTimeFormat", "formatToParts").State).FormatToParts(DateArgument(A(a, 0))), null));
        Method(p, "formatRange", 2, (t, a) =>
        {
            var f = (DateTimeFormatter)This(t, "DateTimeFormat", "formatRange").State;
            var (start, end) = RangeArguments(a);
            return string.Concat(f.FormatRangeToParts(start, end).Select(part => part.Value));
        });
        Method(p, "formatRangeToParts", 2, (t, a) =>
        {
            var f = (DateTimeFormatter)This(t, "DateTimeFormat", "formatRangeToParts").State;
            var (start, end) = RangeArguments(a);
            return PartsArray(f.FormatRangeToParts(start, end), null);
        });
        Method(p, "resolvedOptions", 0, (t, _) =>
        {
            var f = (DateTimeFormatter)UnwrapDateTimeFormat(t, "resolvedOptions").State;
            var hasHour = f.Hour is not null || f.TimeStyle is not null;
            var cycle = hasHour ? f.HourCycle ?? f.DefaultHourCycle() : null;
            return ResolvedObject(("locale", f.Locale), ("calendar", f.Calendar), ("numberingSystem", f.NumberingSystem), ("timeZone", f.TimeZoneId),
                ("hourCycle", cycle), ("hour12", cycle is null ? null : cycle is "h11" or "h12"), ("weekday", f.Weekday), ("era", f.Era), ("year", f.Year),
                ("month", f.Month), ("day", f.Day), ("dayPeriod", f.DayPeriod), ("hour", f.Hour), ("minute", f.Minute), ("second", f.Second),
                ("fractionalSecondDigits", f.FractionalSecondDigits), ("timeZoneName", f.TimeZoneName), ("dateStyle", f.DateStyle), ("timeStyle", f.TimeStyle));
        });
    }

    /// <summary>%Intl.DateTimeFormat%, whatever the page later puts into its prototype's constructor.</summary>
    private object _dateTimeFormatConstructor = null!;

    /// <summary>
    /// UnwrapDateTimeFormat (ECMA-402 11.5.6), only in the format getter and resolvedOptions: a DateTimeFormat, or the one an
    /// object inheriting from it keeps under the fallback symbol.
    /// </summary>
    private IntlObject UnwrapDateTimeFormat(object thisValue, string method)
    {
        if (thisValue is not IntlObject { Kind: "DateTimeFormat" } && thisValue is JsObject o
            && Operations.OrdinaryHasInstance(_dateTimeFormatConstructor, o))
        {
            thisValue = Get(o, IntlFallbackSymbol);
        }

        return This(thisValue, "DateTimeFormat", method);
    }

    private double DateArgument(object value)
    {
        var x = value is Undefined ? Now() : ToNumber(value);
        var tv = DateMath.TimeClip(x);
        return double.IsNaN(tv) ? throw new JsThrow(MakeError("RangeError", "Invalid time value")) : tv;
    }

    private (double, double) RangeArguments(object[] a)
    {
        if (A(a, 0) is Undefined || A(a, 1) is Undefined)
        {
            throw TypeError("startDate and endDate are required");
        }

        var x = ToNumber(A(a, 0));
        var y = ToNumber(A(a, 1));
        return (DateArgument(x), DateArgument(y));
    }

    /// <summary>Date.prototype.toLocaleString and friends: "Invalid Date" for NaN, else a DateTimeFormat with the defaults.</summary>
    private string FormatDateLocale(double tv, object locales, object options, string required, string defaults)
    {
        if (double.IsNaN(tv))
        {
            return "Invalid Date";
        }

        return ((DateTimeFormatter)CreateDateTimeFormat(locales, options, required, defaults, _dateTimeFormatPrototype).State).Format(tv);
    }

    private IntlObject CreateDateTimeFormat(object locales, object optionsValue, string required, string defaults, JsObject prototype)
    {
        var f = new DateTimeFormatter();
        var requested = CanonicalizeList(locales);
        var options = CoerceOptions(optionsValue);
        GetString(options, "localeMatcher", ["lookup", "best fit"], "best fit");
        var calendar = GetString(options, "calendar", null, null);
        if (calendar is not null && !IsUnicodeType(calendar))
        {
            throw new JsThrow(MakeError("RangeError", "Invalid calendar : " + calendar));
        }

        var numberingSystem = GetString(options, "numberingSystem", null, null);
        if (numberingSystem is not null && !IsUnicodeType(numberingSystem))
        {
            throw new JsThrow(MakeError("RangeError", "Invalid numberingSystem : " + numberingSystem));
        }

        var hour12 = GetBool(options, "hour12", null);
        var hourCycle = GetString(options, "hourCycle", ["h11", "h12", "h23", "h24"], null);
        if (hour12 is not null)
        {
            hourCycle = null;
        }

        var (locale, dataLocale, keywords) = Resolve(requested, DefaultLocale,
            new Dictionary<string, string?> { ["ca"] = calendar, ["hc"] = hourCycle, ["nu"] = numberingSystem },
            (key, value) => key switch
            {
                "ca" => value is "gregory" or "iso8601",
                "hc" => value is "h11" or "h12" or "h23" or "h24",
                _ => NumberFormatter.DigitZeros.ContainsKey(value),
            });
        f.Locale = locale;
        f.DataLocale = dataLocale;
        f.Calendar = keywords["ca"] ?? "gregory";
        f.NumberingSystem = keywords["nu"] ?? NumberFormatter.DefaultNumberingSystem(dataLocale);
        var zoneName = Get(options, "timeZone");
        if (zoneName is Undefined)
        {
            f.Zone = TimeZone;
            f.TimeZoneId = DateTimeFormatter.IanaId(TimeZone);
        }
        else
        {
            var name = Operations.ToString(zoneName);
            if (DateTimeFormatter.ParseOffset(name) is { } offset)
            {
                // An offset zone (ECMA-402 11.1.2 step 33): any offset below 24 hours, .NET's zones stop at ±14:00.
                (f.TimeZoneId, f.OffsetMinutes, f.Zone) = (offset.Id, offset.Minutes, TimeZoneInfo.Utc);
            }
            else
            {
                var found = DateTimeFormatter.FindZone(name) ?? throw new JsThrow(MakeError("RangeError", "Invalid time zone specified: " + name));
                (f.TimeZoneId, f.Zone) = found;
                if (found.Id == "UTC")
                {
                    // The available name as given, in its case: UTC's links (Etc/UCT, Etc/GMT, ...) are not canonicalised (11.1.2 step 32).
                    f.TimeZoneId = DateTimeFormatter.UtcNames.First(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
                }
            }
        }

        string[] textual = ["narrow", "short", "long"], numeric = ["2-digit", "numeric"], all = ["2-digit", "numeric", "narrow", "short", "long"];
        f.Weekday = GetString(options, "weekday", textual, null);
        f.Era = GetString(options, "era", textual, null);
        f.Year = GetString(options, "year", numeric, null);
        f.Month = GetString(options, "month", all, null);
        f.Day = GetString(options, "day", numeric, null);
        f.DayPeriod = GetString(options, "dayPeriod", textual, null);
        f.Hour = GetString(options, "hour", numeric, null);
        f.Minute = GetString(options, "minute", numeric, null);
        f.Second = GetString(options, "second", numeric, null);
        f.FractionalSecondDigits = GetNumber(options, "fractionalSecondDigits", 1, 3, null);
        f.TimeZoneName = GetString(options, "timeZoneName", ["short", "long", "shortOffset", "longOffset", "shortGeneric", "longGeneric"], null);
        GetString(options, "formatMatcher", ["basic", "best fit"], "best fit");
        f.DateStyle = GetString(options, "dateStyle", ["full", "long", "medium", "short"], null);
        f.TimeStyle = GetString(options, "timeStyle", ["full", "long", "medium", "short"], null);
        var anyComponent = f.Weekday ?? f.Era ?? f.Year ?? f.Month ?? f.Day ?? f.DayPeriod ?? f.Hour ?? f.Minute ?? f.Second ?? f.TimeZoneName
            ?? f.FractionalSecondDigits?.ToString(CultureInfo.InvariantCulture);
        if (f.DateStyle is not null || f.TimeStyle is not null)
        {
            if (anyComponent is not null)
            {
                throw TypeError("Can't set option " + (f.DateStyle is not null ? "dateStyle" : "timeStyle") + " when other date or time options are set");
            }

            if ((required == "date" && f.TimeStyle is not null && f.DateStyle is null) || (required == "time" && f.DateStyle is not null && f.TimeStyle is null))
            {
                throw TypeError("Invalid option : " + (required == "date" ? "timeStyle" : "dateStyle"));
            }
        }
        else
        {
            var needDefaults = true;
            if (required is "date" or "any" && (f.Weekday ?? f.Year ?? f.Month ?? f.Day) is not null)
            {
                needDefaults = false;
            }

            if (required is "time" or "any" && ((f.DayPeriod ?? f.Hour ?? f.Minute ?? f.Second) is not null || f.FractionalSecondDigits is not null))
            {
                needDefaults = false;
            }

            if (needDefaults && defaults is "date" or "all")
            {
                (f.Year, f.Month, f.Day) = ("numeric", "numeric", "numeric");
            }

            if (needDefaults && defaults is "time" or "all")
            {
                (f.Hour, f.Minute, f.Second) = ("numeric", "numeric", "numeric");
            }

            if (f.Hour is not null && f.Minute is not null)
            {
                f.Minute = "2-digit";
            }

            if (f.Minute is not null && f.Second is not null)
            {
                f.Second = "2-digit";
            }
        }

        var tagCycle = keywords["hc"];
        if (hour12 is not null && tagCycle is not null)
        {
            // hour12 sets hourCycle to null (11.1.2 step 14), which differs from the tag's hc: ResolveLocale drops it.
            f.Locale = locale.Replace("-hc-" + tagCycle, string.Empty, StringComparison.Ordinal);
            if (f.Locale.EndsWith("-u", StringComparison.Ordinal))
            {
                f.Locale = f.Locale[..^2];
            }

            tagCycle = null;
        }

        if (f.Hour is not null || f.TimeStyle is not null)
        {
            f.HourCycle = hour12 switch
            {
                true => Language(dataLocale) == "ja" ? "h11" : "h12",
                false => "h23",
                _ => hourCycle ?? tagCycle,
            };
        }

        return new IntlObject(prototype, "DateTimeFormat", f);
    }

    // ----- PluralRules -----

    private void SetUpPluralRules(JsObject intl)
    {
        var p = _pluralRulesPrototype = IntlConstructor(intl, "PluralRules", 0, false, (a, proto) =>
        {
            var requested = CanonicalizeList(A(a, 0));
            var options = CoerceOptions(A(a, 1));
            GetString(options, "localeMatcher", ["lookup", "best fit"], "best fit");
            var state = new PluralRulesState { Type = GetString(options, "type", ["cardinal", "ordinal"], "cardinal")! };
            var notation = GetString(options, "notation", ["standard", "scientific", "engineering", "compact"], "standard")!;
            SetDigitOptions(state.Digits, options, 0, 3, notation);
            state.Digits.Notation = notation;
            var (locale, dataLocale, _) = Resolve(requested, DefaultLocale, new Dictionary<string, string?>(), (_, _) => false);
            (state.Digits.Locale, state.Digits.DataLocale) = (locale, dataLocale);
            return new IntlObject(proto, "PluralRules", state);
        });
        string Select(PluralRulesState s, double n)
        {
            if (!double.IsFinite(n))
            {
                return "other";
            }

            var (integer, fraction) = s.Digits.ToDigits(n);
            return IntlTables.PluralCategory(Language(s.Digits.DataLocale), s.Type == "ordinal", Math.Abs(n), integer, fraction.TrimEnd('0').Length == 0 && fraction.Length == 0 ? string.Empty : fraction);
        }

        Method(p, "select", 1, (t, a) => Select((PluralRulesState)This(t, "PluralRules", "select").State, ToNumber(A(a, 0))));
        Method(p, "selectRange", 2, (t, a) =>
        {
            var s = (PluralRulesState)This(t, "PluralRules", "selectRange").State;
            if (A(a, 0) is Undefined || A(a, 1) is Undefined)
            {
                throw TypeError("start and end are required");
            }

            var x = ToNumber(A(a, 0));
            var y = ToNumber(A(a, 1));
            return double.IsNaN(x) || double.IsNaN(y) ? throw new JsThrow(MakeError("RangeError", "Invalid number")) : Select(s, y);
        });
        Method(p, "resolvedOptions", 0, (t, _) =>
        {
            var s = (PluralRulesState)This(t, "PluralRules", "resolvedOptions").State;
            var f = s.Digits;
            var significant = f.RoundingType is "significantDigits" or "morePrecision" or "lessPrecision";
            var fraction = f.RoundingType is "fractionDigits" or "morePrecision" or "lessPrecision";
            return ResolvedObject(("locale", f.Locale), ("type", s.Type), ("notation", f.Notation), ("minimumIntegerDigits", f.MinimumIntegerDigits),
                ("minimumFractionDigits", fraction ? f.MinimumFractionDigits : null), ("maximumFractionDigits", fraction ? f.MaximumFractionDigits : null),
                ("minimumSignificantDigits", significant ? f.MinimumSignificantDigits : null),
                ("maximumSignificantDigits", significant ? f.MaximumSignificantDigits : null),
                ("pluralCategories", MakeArray(IntlTables.PluralCategories(Language(f.DataLocale), s.Type == "ordinal").Cast<object>())),
                ("roundingIncrement", f.RoundingIncrement), ("roundingMode", f.RoundingMode),
                ("roundingPriority", f.RoundingType is "morePrecision" or "lessPrecision" ? f.RoundingType : "auto"), ("trailingZeroDisplay", f.TrailingZeroDisplay));
        });
    }

    // ----- RelativeTimeFormat -----

    private void SetUpRelativeTimeFormat(JsObject intl)
    {
        var p = _relativeTimePrototype = IntlConstructor(intl, "RelativeTimeFormat", 0, false, (a, proto) =>
        {
            var requested = CanonicalizeList(A(a, 0));
            var options = CoerceOptions(A(a, 1));
            GetString(options, "localeMatcher", ["lookup", "best fit"], "best fit");
            var numberingSystem = GetString(options, "numberingSystem", null, null);
            if (numberingSystem is not null && !IsUnicodeType(numberingSystem))
            {
                throw new JsThrow(MakeError("RangeError", "Invalid numberingSystem : " + numberingSystem));
            }

            var (locale, dataLocale, keywords) = Resolve(requested, DefaultLocale, new Dictionary<string, string?> { ["nu"] = numberingSystem },
                (_, value) => NumberFormatter.DigitZeros.ContainsKey(value));
            var state = new RelativeTimeState
            {
                Locale = locale,
                NumberingSystem = keywords["nu"] ?? NumberFormatter.DefaultNumberingSystem(dataLocale),
                Style = GetString(options, "style", ["long", "short", "narrow"], "long")!,
                Numeric = GetString(options, "numeric", ["always", "auto"], "always")!,
            };
            state.Number = new NumberFormatter { Locale = locale, DataLocale = dataLocale, NumberingSystem = state.NumberingSystem, MinimumFractionDigits = 0, MaximumFractionDigits = 3 };
            return new IntlObject(proto, "RelativeTimeFormat", state);
        });
        Method(p, "format", 2, (t, a) => string.Concat(RelativeParts((RelativeTimeState)This(t, "RelativeTimeFormat", "format").State, A(a, 0), A(a, 1)).Select(x => x.Value)));
        Method(p, "formatToParts", 2, (t, a) =>
        {
            var s = (RelativeTimeState)This(t, "RelativeTimeFormat", "formatToParts").State;
            var parts = RelativeParts(s, A(a, 0), A(a, 1), out var unit);
            return PartsArray(parts, unit);
        });
        Method(p, "resolvedOptions", 0, (t, _) =>
        {
            var s = (RelativeTimeState)This(t, "RelativeTimeFormat", "resolvedOptions").State;
            return ResolvedObject(("locale", s.Locale), ("style", s.Style), ("numeric", s.Numeric), ("numberingSystem", s.NumberingSystem));
        });
    }

    private List<Part> RelativeParts(RelativeTimeState s, object valueArg, object unitArg) => RelativeParts(s, valueArg, unitArg, out _);

    private List<Part> RelativeParts(RelativeTimeState s, object valueArg, object unitArg, out string? unitName)
    {
        var value = ToNumber(valueArg);
        var unit = Operations.ToString(unitArg);
        if (!double.IsFinite(value))
        {
            throw new JsThrow(MakeError("RangeError", "Invalid value"));
        }

        var singular = unit.EndsWith('s') && IntlTables.RelativeUnits.Contains(unit[..^1]) ? unit[..^1] : unit;
        if (!IntlTables.RelativeUnits.Contains(singular))
        {
            throw new JsThrow(MakeError("RangeError", "Invalid unit argument for format() '" + unit + "'"));
        }

        unitName = singular;
        var language = Language(s.Number.DataLocale);
        if (s.Numeric == "auto" && IntlTables.AutoPhrase(language, singular, value) is { } phrase)
        {
            unitName = null;
            return [new Part("literal", phrase)];
        }

        var past = value < 0 || (value == 0 && double.IsNegative(value));
        var number = s.Number.FormatToParts(Math.Abs(value));
        var (integer, fraction) = s.Number.ToDigits(Math.Abs(value));
        var plural = IntlTables.PluralCategory(language, false, Math.Abs(value), integer, fraction);
        var (before, after) = IntlTables.RelativePattern(language, s.Style, singular, past, plural);
        var parts = new List<Part>();
        if (before.Length > 0)
        {
            parts.Add(new Part("literal", before));
        }

        parts.AddRange(number);
        parts.Add(new Part("literal", after));
        return parts;
    }

    // ----- ListFormat -----

    private void SetUpListFormat(JsObject intl)
    {
        var p = _listFormatPrototype = IntlConstructor(intl, "ListFormat", 0, false, (a, proto) =>
        {
            var requested = CanonicalizeList(A(a, 0));
            var options = OptionsObject(A(a, 1));
            GetString(options, "localeMatcher", ["lookup", "best fit"], "best fit");
            var (locale, _, _) = Resolve(requested, DefaultLocale, new Dictionary<string, string?>(), (_, _) => false);
            var state = new ListFormatState
            {
                Locale = locale,
                Type = GetString(options, "type", ["conjunction", "disjunction", "unit"], "conjunction")!,
                Style = GetString(options, "style", ["long", "short", "narrow"], "long")!,
            };
            return new IntlObject(proto, "ListFormat", state);
        });
        Method(p, "format", 1, (t, a) => string.Concat(ListParts((ListFormatState)This(t, "ListFormat", "format").State, A(a, 0)).Select(x => x.Value)));
        Method(p, "formatToParts", 1, (t, a) => PartsArray(ListParts((ListFormatState)This(t, "ListFormat", "formatToParts").State, A(a, 0)), null));
        Method(p, "resolvedOptions", 0, (t, _) =>
        {
            var s = (ListFormatState)This(t, "ListFormat", "resolvedOptions").State;
            return ResolvedObject(("locale", s.Locale), ("type", s.Type), ("style", s.Style));
        });
    }

    /// <summary>StringListFromIterable for arrays and array-likes (the engine has no iterators yet) and the list pattern.</summary>
    private List<Part> ListParts(ListFormatState s, object list)
    {
        var items = new List<string>();
        if (list is not Undefined)
        {
            if (list is string text)
            {
                items.AddRange(text.Select(c => c.ToString()));
            }
            else
            {
                var o = list as JsObject ?? throw TypeError("The list is not iterable");
                var length = ToLength(Get(o, "length"));
                for (var k = 0; k < length; k++)
                {
                    items.Add(Get(o, k.ToString(CultureInfo.InvariantCulture)) as string ?? throw TypeError("Iterable yielded a value that is not a string"));
                }
            }
        }

        if (items.Any(i => i is null))
        {
            throw TypeError("Iterable yielded a value that is not a string");
        }

        var (middle, end, pair) = IntlTables.ListPattern(Language(BaseName(s.Locale)), s.Type, s.Style);
        var parts = new List<Part>();
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                parts.Add(new Part("literal", items.Count == 2 ? pair : i == items.Count - 1 ? end : middle));
            }

            parts.Add(new Part("element", items[i]));
        }

        return parts;
    }

    // ----- DisplayNames -----

    private void SetUpDisplayNames(JsObject intl)
    {
        var p = _displayNamesPrototype = IntlConstructor(intl, "DisplayNames", 2, false, (a, proto) =>
        {
            var requested = CanonicalizeList(A(a, 0));
            var options = OptionsObject(A(a, 1));
            GetString(options, "localeMatcher", ["lookup", "best fit"], "best fit");
            var (locale, _, _) = Resolve(requested, DefaultLocale, new Dictionary<string, string?>(), (_, _) => false);
            var state = new DisplayNamesState
            {
                Locale = locale,
                Style = GetString(options, "style", ["narrow", "short", "long"], "long")!,
                Type = GetString(options, "type", ["language", "region", "script", "currency", "calendar", "dateTimeField"], null)
                    ?? throw TypeError("Required option 'type' is missing"),
                Fallback = GetString(options, "fallback", ["code", "none"], "code")!,
            };
            var languageDisplay = GetString(options, "languageDisplay", ["dialect", "standard"], "dialect");
            if (state.Type == "language")
            {
                state.LanguageDisplay = languageDisplay;
            }

            return new IntlObject(proto, "DisplayNames", state);
        });
        Method(p, "of", 1, (t, a) =>
        {
            var s = (DisplayNamesState)This(t, "DisplayNames", "of").State;
            var code = Operations.ToString(A(a, 0));
            return DisplayName(s, code) is { } name ? name : s.Fallback == "code" ? CanonicalCode(s.Type, code) : Undefined.Value;
        });
        Method(p, "resolvedOptions", 0, (t, _) =>
        {
            var s = (DisplayNamesState)This(t, "DisplayNames", "resolvedOptions").State;
            return ResolvedObject(("locale", s.Locale), ("style", s.Style), ("type", s.Type), ("fallback", s.Fallback), ("languageDisplay", s.LanguageDisplay));
        });
    }

    private string CanonicalCode(string type, string code) => type switch
    {
        "region" => code.ToUpperInvariant(),
        "currency" => code.ToUpperInvariant(),
        "script" => char.ToUpperInvariant(code[0]) + code[1..].ToLowerInvariant(),
        "language" => Canonicalize(code)!,
        _ => code,
    };

    private string? DisplayName(DisplayNamesState s, string code)
    {
        JsThrow Invalid() => new(MakeError("RangeError", $"invalid_argument"));
        var english = Language(BaseName(s.Locale)) == "en" || Invariant;
        switch (s.Type)
        {
            case "language":
                if (Canonicalize(code) is not { } tag || tag.Contains("-u-") || tag.Contains("-x-") || tag.Split('-').Skip(1).Any(p => p.Length == 1))
                {
                    throw Invalid();
                }

                if (Invariant)
                {
                    return null;
                }

                try
                {
                    var culture = CultureInfo.GetCultureInfo(tag);
                    return culture.Name.Length == 0 || culture.EnglishName.StartsWith("Unknown", StringComparison.Ordinal) ? null
                        : english ? culture.EnglishName
                        : Language(tag) == Language(BaseName(s.Locale)) ? culture.NativeName : culture.EnglishName;
                }
                catch (CultureNotFoundException)
                {
                    return null;
                }

            case "region":
                if (!(code.Length == 2 && code.All(char.IsAsciiLetter) || code.Length == 3 && code.All(char.IsAsciiDigit)))
                {
                    throw Invalid();
                }

                if (Invariant || code.Length == 3)
                {
                    return null;
                }

                try
                {
                    var region = new RegionInfo(code.ToUpperInvariant());
                    return english ? region.EnglishName : region.NativeName == region.EnglishName ? region.EnglishName : region.DisplayName;
                }
                catch (ArgumentException)
                {
                    return null;
                }

            case "script":
                if (!(code.Length == 4 && code.All(char.IsAsciiLetter)))
                {
                    throw Invalid();
                }

                return english ? IntlTables.ScriptName(CanonicalCode("script", code)) : null;
            case "currency":
                if (!(code.Length == 3 && code.All(char.IsAsciiLetter)))
                {
                    throw Invalid();
                }

                if (Invariant)
                {
                    return null;
                }

                var upper = code.ToUpperInvariant();
                foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
                {
                    try
                    {
                        var region = new RegionInfo(culture.Name);
                        if (region.ISOCurrencySymbol == upper)
                        {
                            return region.CurrencyEnglishName;
                        }
                    }
                    catch (ArgumentException)
                    {
                        // Not every specific culture has a region.
                    }
                }

                return null;
            case "calendar":
                if (!IsUnicodeType(code))
                {
                    throw Invalid();
                }

                return code switch
                {
                    "gregory" => "Gregorian Calendar", "iso8601" => "ISO-8601 Calendar", "japanese" => "Japanese Calendar", "buddhist" => "Buddhist Calendar",
                    "chinese" => "Chinese Calendar", "hebrew" => "Hebrew Calendar", "islamic" => "Hijri Calendar", "persian" => "Persian Calendar",
                    _ => null,
                };
            default:
                return code switch
                {
                    "era" or "year" or "quarter" or "month" or "weekOfYear" or "weekday" or "day" or "dayPeriod" or "hour" or "minute" or "second" or "timeZoneName" =>
                        code switch { "weekOfYear" => "week", "dayPeriod" => "AM/PM", "timeZoneName" => "time zone", _ => code },
                    _ => throw Invalid(),
                };
        }
    }

    // ----- Locale -----

    private void SetUpLocale(JsObject intl)
    {
        var p = _localePrototype = IntlConstructor(intl, "Locale", 1, false, (a, proto) =>
        {
            var tagArg = A(a, 0);
            if (tagArg is not (string or JsObject))
            {
                throw TypeError("First argument to Intl.Locale constructor can't be empty or missing");
            }

            var tag = tagArg is JsLocale l ? l.Tag : Operations.ToString(tagArg);
            var options = CoerceOptions(A(a, 1));
            var canonical = Canonicalize(tag) ?? throw new JsThrow(MakeError("RangeError", "Incorrect locale information provided"));
            var parts = ParseLocale(canonical);
            string? Subtag(string name, Func<string, bool> valid)
            {
                var value = GetString(options, name, null, null);
                return value is null ? null : valid(value) ? value : throw new JsThrow(MakeError("RangeError", "Incorrect locale information provided"));
            }

            var language = Subtag("language", v => v.Length is 2 or 3 or (>= 5 and <= 8) && v.All(char.IsAsciiLetter));
            var script = Subtag("script", v => v.Length == 4 && v.All(char.IsAsciiLetter));
            var region = Subtag("region", v => v.Length == 2 && v.All(char.IsAsciiLetter) || v.Length == 3 && v.All(char.IsAsciiDigit));
            var variants = Subtag("variants", v =>
            {
                var list = v.ToLowerInvariant().Split('-');
                return list.All(x => x.Length is >= 5 and <= 8 && x.All(char.IsAsciiLetterOrDigit) || x.Length == 4 && char.IsAsciiDigit(x[0]) && x.All(char.IsAsciiLetterOrDigit))
                    && list.Distinct(StringComparer.Ordinal).Count() == list.Length;
            });
            var finalScript = script ?? parts.Script;
            var finalRegion = region ?? parts.Region;
            var baseTag = (language ?? parts.Language) + (finalScript is null ? string.Empty : "-" + finalScript)
                + (finalRegion is null ? string.Empty : "-" + finalRegion) + (variants is null ? parts.Variants : "-" + variants);
            var keywords = UnicodeKeywords(canonical);
            void Keyword(string option, string key, string[]? values)
            {
                var value = option == "numeric" ? GetBool(options, "numeric", null) is { } b ? b ? "true" : "false" : null : GetString(options, option, values, null);
                if (value is null)
                {
                    return;
                }

                if (option == "firstDayOfWeek")
                {
                    // WeekdayToUValue: the numbers 0 to 7 name the days, 0 and 7 both Sunday.
                    value = value switch { "0" or "7" => "sun", "1" => "mon", "2" => "tue", "3" => "wed", "4" => "thu", "5" => "fri", "6" => "sat", _ => value };
                }

                if (values is null && option != "numeric" && !IsUnicodeType(value))
                {
                    throw new JsThrow(MakeError("RangeError", "Incorrect locale information provided"));
                }

                keywords[key] = value;
            }

            Keyword("calendar", "ca", null);
            Keyword("collation", "co", null);
            Keyword("firstDayOfWeek", "fw", null);
            Keyword("hourCycle", "hc", ["h11", "h12", "h23", "h24"]);
            Keyword("caseFirst", "kf", ["upper", "lower", "false"]);
            Keyword("numeric", "kn", null);
            Keyword("numberingSystem", "nu", null);
            var others = OtherExtensions(canonical);
            var unicode = keywords.Count == 0 ? string.Empty : "-u" + string.Concat(keywords.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => "-" + k.Key + (k.Value == "true" ? string.Empty : "-" + k.Value)));
            var full = Canonicalize(baseTag + unicode + others) ?? throw new JsThrow(MakeError("RangeError", "Incorrect locale information provided"));
            return new JsLocale(proto, full);
        });
        JsLocale ThisLocale(object t, string name) => t as JsLocale ?? throw TypeError($"Method Intl.Locale.prototype.{name} called on incompatible receiver");
        p.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Intl.Locale", PropertyFlags.Configurable));
        SetUpLocaleInfo(p, ThisLocale);
        Method(p, "toString", 0, (t, _) => ThisLocale(t, "toString").Tag);
        Method(p, "toJSON", 0, (t, _) => ThisLocale(t, "toJSON").Tag);
        Accessor(p, "baseName", t => BaseName(ThisLocale(t, "baseName").Tag));
        Accessor(p, "language", t => ParseLocale(ThisLocale(t, "language").Tag).Language);
        Accessor(p, "script", t => ParseLocale(ThisLocale(t, "script").Tag).Script ?? (object)Undefined.Value);
        Accessor(p, "region", t => ParseLocale(ThisLocale(t, "region").Tag).Region ?? (object)Undefined.Value);
        Accessor(p, "variants", t => ParseLocale(ThisLocale(t, "variants").Tag).Variants is { Length: > 0 } v ? v[1..] : Undefined.Value);
        foreach (var (name, key) in new[] { ("calendar", "ca"), ("collation", "co"), ("firstDayOfWeek", "fw"), ("hourCycle", "hc"), ("caseFirst", "kf"), ("numberingSystem", "nu") })
        {
            Accessor(p, name, t => UnicodeKeywords(ThisLocale(t, name).Tag).TryGetValue(key, out var v) ? v == "true" ? string.Empty : v : Undefined.Value);
        }

        Accessor(p, "numeric", t => UnicodeKeywords(ThisLocale(t, "numeric").Tag).TryGetValue("kn", out var v) && v == "true");
        JsLocale WithBase(JsLocale locale, (string Language, string? Script, string? Region) subtags)
        {
            var parts = ParseLocale(locale.Tag);
            var tag = subtags.Language + (subtags.Script is null ? string.Empty : "-" + subtags.Script) + (subtags.Region is null ? string.Empty : "-" + subtags.Region)
                + parts.Variants + locale.Tag[BaseName(locale.Tag).Length..];
            return new JsLocale(_localePrototype, Canonicalize(tag) ?? tag);
        }

        Method(p, "maximize", 0, (t, _) =>
        {
            var locale = ThisLocale(t, "maximize");
            var parts = ParseLocale(locale.Tag);
            return WithBase(locale, IntlTables.Maximize(parts.Language, parts.Script, parts.Region));
        });
        Method(p, "minimize", 0, (t, _) =>
        {
            var locale = ThisLocale(t, "minimize");
            var parts = ParseLocale(locale.Tag);
            return WithBase(locale, IntlTables.Minimize(parts.Language, parts.Script, parts.Region));
        });
    }

    /// <summary>The collations of CLDR's root locale, which getCollations names and the Collator accepts (on the locale's own order).</summary>
    private static readonly string[] RootCollations = ["emoji", "eor"];

    /// <summary>The Intl Locale Info methods (#1588): the locale's preferences from its keywords, else from its region's data.</summary>
    private void SetUpLocaleInfo(JsObject p, Func<object, string, JsLocale> thisLocale)
    {
        // A keyword of the tag wins; "true" (a keyword without value) is the empty string, as the getters give it.
        JsArray FromKeyword(string tag, string key, Func<string[]> data) =>
            MakeArray((UnicodeKeywords(tag).TryGetValue(key, out var value) ? [value == "true" ? string.Empty : value] : data()).Cast<object>());

        Method(p, "getCalendars", 0, (t, _) =>
        {
            var tag = thisLocale(t, "getCalendars").Tag;
            return FromKeyword(tag, "ca", () => IntlTables.RegionCalendars(PreferenceRegion(tag)));
        });
        Method(p, "getCollations", 0, (t, _) => FromKeyword(thisLocale(t, "getCollations").Tag, "co", () => RootCollations));
        Method(p, "getHourCycles", 0, (t, _) =>
        {
            var tag = thisLocale(t, "getHourCycles").Tag;
            return FromKeyword(tag, "hc", () => [IntlTables.HourCycle(ParseLocale(tag).Language, PreferenceRegion(tag))]);
        });
        Method(p, "getNumberingSystems", 0, (t, _) =>
        {
            var tag = thisLocale(t, "getNumberingSystems").Tag;
            return FromKeyword(tag, "nu", () => [NumberFormatter.DefaultNumberingSystem(BaseName(tag))]);
        });
        Method(p, "getTimeZones", 0, (t, _) =>
        {
            // Only the region subtag names the zones; without one there are none to name.
            var region = ParseLocale(thisLocale(t, "getTimeZones").Tag).Region;
            return region is null ? Undefined.Value : MakeArray(IanaTimeZones.ZonesOfRegion(region).Cast<object>());
        });
        Method(p, "getTextInfo", 0, (t, _) =>
        {
            var parts = ParseLocale(thisLocale(t, "getTextInfo").Tag);
            var script = parts.Script ?? IntlTables.Maximize(parts.Language, null, parts.Region).Script;
            var info = new JsObject(ObjectPrototype);
            info.DefineOwn("direction", new PropertySlot(script is null ? Undefined.Value : IntlTables.ScriptDirection(script) ?? (object)Undefined.Value, PropertyFlags.All));
            return info;
        });
        Method(p, "getWeekInfo", 0, (t, _) =>
        {
            var tag = thisLocale(t, "getWeekInfo").Tag;
            var (firstDay, weekend) = IntlTables.WeekData(PreferenceRegion(tag));
            if (UnicodeKeywords(tag).TryGetValue("fw", out var fw) && Array.IndexOf(["mon", "tue", "wed", "thu", "fri", "sat", "sun"], fw) is var day and >= 0)
            {
                firstDay = day + 1;
            }

            return ResolvedObject(("firstDay", firstDay), ("weekend", MakeArray(weekend.Select(d => (object)(double)d))));
        });
    }

    /// <summary>
    /// The region of a locale's regional preferences (Intl Locale Info, the region of a locale): the "rg" override, the
    /// region subtag, the region of the "sd" subdivision, the likely region, and the world (001) without any.
    /// </summary>
    private static string PreferenceRegion(string tag)
    {
        var keywords = UnicodeKeywords(tag);
        if (keywords.TryGetValue("rg", out var rg) && rg.EndsWith("zzzz", StringComparison.Ordinal) && rg.Length is 6 or 7)
        {
            return rg[..^4].ToUpperInvariant();
        }

        var parts = ParseLocale(tag);
        if (parts.Region is { } region)
        {
            return region;
        }

        if (keywords.TryGetValue("sd", out var sd) && sd.Length >= 3)
        {
            return char.IsAsciiDigit(sd[0]) ? sd[..3] : sd[..2].ToUpperInvariant();
        }

        return IntlTables.Maximize(parts.Language, parts.Script, null).Region ?? "001";
    }

    private static (string Language, string? Script, string? Region, string Variants) ParseLocale(string tag)
    {
        var parts = BaseName(tag).Split('-');
        string? script = null, region = null;
        var i = 1;
        if (i < parts.Length && parts[i].Length == 4 && parts[i].All(char.IsAsciiLetter))
        {
            script = parts[i++];
        }

        if (i < parts.Length && (parts[i].Length == 2 || parts[i].Length == 3 && parts[i].All(char.IsAsciiDigit)))
        {
            region = parts[i++];
        }

        var variants = string.Concat(parts.Skip(i).Select(v => "-" + v));
        return (parts[0], script, region, variants);
    }

    /// <summary>The extensions of a canonical tag other than -u- (and the private use part).</summary>
    private static string OtherExtensions(string tag)
    {
        var rest = tag[BaseName(tag).Length..];
        var parts = rest.Split('-', StringSplitOptions.RemoveEmptyEntries);
        var result = new List<string>();
        var skip = false;
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 1)
            {
                skip = parts[i] == "u";
                if (parts[i] == "x")
                {
                    result.AddRange(parts[i..]);
                    break;
                }
            }

            if (!skip)
            {
                result.Add(parts[i]);
            }
        }

        return result.Count == 0 ? string.Empty : "-" + string.Join('-', result);
    }
}
