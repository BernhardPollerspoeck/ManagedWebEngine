using System.Numerics;
using static ManagedWebEngine.Script.IL.Operations;
using static ManagedWebEngine.Script.IL.TemporalMath;

namespace ManagedWebEngine.Script.IL;

internal sealed class JsTemporalDuration(JsObject? prototype, double[] fields) : JsObject(prototype)
{
    public readonly double[] F = fields;
}

internal sealed class JsTemporalInstant(JsObject? prototype, BigInteger ns) : JsObject(prototype)
{
    public readonly BigInteger Ns = ns;
}

internal sealed class JsPlainDate(JsObject? prototype, IsoDate date, string calendar) : JsObject(prototype)
{
    public readonly IsoDate Date = date;
    public readonly string Calendar = calendar;
}

internal sealed class JsPlainTime(JsObject? prototype, IsoTime time) : JsObject(prototype)
{
    public readonly IsoTime Time = time;
}

internal sealed class JsPlainDateTime(JsObject? prototype, IsoDate date, IsoTime time, string calendar) : JsObject(prototype)
{
    public readonly IsoDate Date = date;
    public readonly IsoTime Time = time;
    public readonly string Calendar = calendar;
}

internal sealed class JsPlainYearMonth(JsObject? prototype, IsoDate date, string calendar) : JsObject(prototype)
{
    public readonly IsoDate Date = date;
    public readonly string Calendar = calendar;
}

internal sealed class JsPlainMonthDay(JsObject? prototype, IsoDate date, string calendar) : JsObject(prototype)
{
    public readonly IsoDate Date = date;
    public readonly string Calendar = calendar;
}

/// <summary>
/// Temporal, part 1 (#1471): the namespace object, options, property bags, calendar and time zone identifiers shared by
/// Duration, Instant, the Plain types and Now (TemporalDurationBuiltins.cs, TemporalInstantBuiltins.cs,
/// TemporalPlainBuiltins.cs). The ISO 8601 calendar only; time zones are UTC, offsets and the system's named zones.
/// </summary>
internal sealed partial class Realm
{
    private JsObject _durationPrototype = null!;
    private JsObject _instantPrototype = null!;
    private JsObject _plainDatePrototype = null!;
    private JsObject _plainTimePrototype = null!;
    private JsObject _plainDateTimePrototype = null!;
    private JsObject _plainYearMonthPrototype = null!;
    private JsObject _plainMonthDayPrototype = null!;

    private void SetUpTemporal()
    {
        var temporal = new JsObject(ObjectPrototype);
        GlobalObject.DefineOwn("Temporal", new PropertySlot(temporal, PropertyFlags.Writable | PropertyFlags.Configurable));
        temporal.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Temporal", PropertyFlags.Configurable));
        SetUpTemporalDuration(temporal);
        SetUpTemporalInstant(temporal);
        SetUpPlainDate(temporal);
        SetUpPlainTime(temporal);
        SetUpPlainDateTime(temporal);
        SetUpPlainYearMonth(temporal);
        SetUpPlainMonthDay(temporal);
        SetUpZonedDateTime(temporal);
        SetUpTemporalNow(temporal);
    }

    private NativeFunction TemporalConstructor(JsObject temporal, string name, int length, JsObject prototype, Func<object[], JsFunction, object> construct)
    {
        var constructor = new NativeFunction(this, name, length,
            (_, _) => throw TypeError($"Constructor Temporal.{name} requires 'new'"), construct);
        constructor.DefineOwn("prototype", new PropertySlot(prototype, PropertyFlags.None));
        prototype.DefineOwn("constructor", new PropertySlot(constructor, PropertyFlags.Writable | PropertyFlags.Configurable));
        temporal.DefineOwn(name, new PropertySlot(constructor, PropertyFlags.Writable | PropertyFlags.Configurable));
        prototype.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Temporal." + name, PropertyFlags.Configurable));
        Method(prototype, "valueOf", 0, (_, _) =>
            throw TypeError($"Do not use Temporal.{name}.prototype.valueOf; use compare or equals instead"));
        return constructor;
    }

    private static T This<T>(object thisValue, string method) where T : JsObject =>
        thisValue as T ?? throw TypeError($"{method} called on an incompatible receiver");

    // ---- Number conversions ----

    private static double ToIntegerWithTruncation(object value)
    {
        var n = ToNumber(value);
        return double.IsFinite(n) ? Math.Truncate(n) + 0.0 : throw RangeError("Infinity or NaN is not an integer");
    }

    private static double ToPositiveIntegerWithTruncation(object value)
    {
        var n = ToIntegerWithTruncation(value);
        return n > 0 ? n : throw RangeError("value must be a positive integer");
    }

    private static double ToIntegerIfIntegral(object value)
    {
        var n = ToNumber(value);
        return double.IsFinite(n) && Math.Truncate(n) == n ? n + 0.0 : throw RangeError("value must be an integer");
    }

    // ---- Options ----

    private static JsObject OptionsObject(object options) => options switch
    {
        Undefined => new JsObject(null),
        JsObject o => o,
        _ => throw TypeError("options must be an object or undefined"),
    };

    private static string? StringOption(JsObject options, string name, string[] values, string? fallback)
    {
        var value = Get(options, name);
        if (value is Undefined)
        {
            return fallback;
        }

        var s = Operations.ToString(value);
        return values.Contains(s) ? s : throw RangeError($"{s} is not a valid value for {name}");
    }

    private static bool OverflowReject(JsObject options) =>
        StringOption(options, "overflow", ["constrain", "reject"], "constrain") == "reject";

    private static double RoundingIncrementOption(JsObject options)
    {
        var value = Get(options, "roundingIncrement");
        if (value is Undefined)
        {
            return 1;
        }

        var n = ToNumber(value);
        if (!double.IsFinite(n))
        {
            throw RangeError("roundingIncrement must be finite");
        }

        var increment = Math.Truncate(n);
        return increment is < 1 or > 1e9 ? throw RangeError("roundingIncrement is out of range") : increment;
    }

    private static readonly string[] RoundingModes =
        ["ceil", "floor", "expand", "trunc", "halfCeil", "halfFloor", "halfExpand", "halfTrunc", "halfEven"];

    private static RoundingMode RoundingModeOption(JsObject options, RoundingMode fallback)
    {
        var s = StringOption(options, "roundingMode", RoundingModes, null);
        return s is null ? fallback : (RoundingMode)Array.IndexOf(RoundingModes, s);
    }

    private static RoundingMode Negate(RoundingMode mode) => mode switch
    {
        RoundingMode.Ceil => RoundingMode.Floor,
        RoundingMode.Floor => RoundingMode.Ceil,
        RoundingMode.HalfCeil => RoundingMode.HalfFloor,
        RoundingMode.HalfFloor => RoundingMode.HalfCeil,
        _ => mode,
    };

    /// <summary>GetTemporalUnitValuedOption: Unset when absent (or a RangeError when required).</summary>
    private static TemporalUnit UnitOption(JsObject options, string key, bool required = false)
    {
        var value = Get(options, key);
        if (value is Undefined)
        {
            return required ? throw RangeError($"{key} is required") : TemporalUnit.Unset;
        }

        var s = Operations.ToString(value);
        return ParseUnit(s) ?? throw RangeError($"{s} is not a valid value for {key}");
    }

    /// <summary>ValidateTemporalUnitValue: group is "date", "time" or "datetime".</summary>
    private static void ValidateUnit(TemporalUnit unit, string group, params TemporalUnit[] extra)
    {
        if (unit == TemporalUnit.Unset || extra.Contains(unit))
        {
            return;
        }

        if (unit == TemporalUnit.Auto || (group == "date" && !IsDateUnit(unit)) || (group == "time" && IsDateUnit(unit)))
        {
            throw RangeError($"{(unit == TemporalUnit.Auto ? "auto" : UnitName(unit))} is not a valid unit here");
        }
    }

    private static int? FractionalSecondDigitsOption(JsObject options)
    {
        var value = Get(options, "fractionalSecondDigits");
        if (value is Undefined)
        {
            return null;
        }

        if (value is not double d)
        {
            return Operations.ToString(value) == "auto" ? null : throw RangeError("fractionalSecondDigits must be auto or 0 to 9");
        }

        if (!double.IsFinite(d))
        {
            throw RangeError("fractionalSecondDigits must be finite");
        }

        var digits = Math.Floor(d);
        return digits is < 0 or > 9 ? throw RangeError("fractionalSecondDigits must be 0 to 9") : (int)digits;
    }

    /// <summary>ToSecondsStringPrecisionRecord: precision null is auto, -1 minute.</summary>
    private static (int? Precision, TemporalUnit Unit, double Increment) SecondsPrecision(TemporalUnit smallestUnit, int? digits) =>
        smallestUnit switch
        {
            TemporalUnit.Minute => (-1, TemporalUnit.Minute, 1),
            TemporalUnit.Second => (0, TemporalUnit.Second, 1),
            TemporalUnit.Millisecond => (3, TemporalUnit.Millisecond, 1),
            TemporalUnit.Microsecond => (6, TemporalUnit.Microsecond, 1),
            TemporalUnit.Nanosecond => (9, TemporalUnit.Nanosecond, 1),
            _ => digits switch
            {
                null => (null, TemporalUnit.Nanosecond, 1),
                0 => (0, TemporalUnit.Second, 1),
                <= 3 => (digits, TemporalUnit.Millisecond, Math.Pow(10, 3 - digits.Value)),
                <= 6 => (digits, TemporalUnit.Microsecond, Math.Pow(10, 6 - digits.Value)),
                _ => (digits, TemporalUnit.Nanosecond, Math.Pow(10, 9 - digits.Value)),
            },
        };

    /// <summary>The options of the toString methods that print seconds: digits, rounding mode and smallest unit, in that order.</summary>
    private static ((int? Precision, TemporalUnit Unit, double Increment) Precision, RoundingMode Mode) ToStringPrecision(JsObject options)
    {
        var digits = FractionalSecondDigitsOption(options);
        var mode = RoundingModeOption(options, RoundingMode.Trunc);
        var smallest = UnitOption(options, "smallestUnit");
        return (CheckToStringUnit(smallest, digits), mode);
    }

    private static (int? Precision, TemporalUnit Unit, double Increment) CheckToStringUnit(TemporalUnit smallest, int? digits)
    {
        ValidateUnit(smallest, "time");
        if (smallest == TemporalUnit.Hour)
        {
            throw RangeError("smallestUnit must not be hour");
        }

        return SecondsPrecision(smallest, digits);
    }

    private static string ShowCalendarOption(JsObject options) =>
        StringOption(options, "calendarName", ["auto", "always", "never", "critical"], "auto")!;

    /// <summary>GetDifferenceSettings.</summary>
    private static (TemporalUnit Largest, TemporalUnit Smallest, double Increment, RoundingMode Mode) DifferenceSettings(bool since,
        JsObject options, string group, TemporalUnit[] disallowed, TemporalUnit fallbackSmallest, TemporalUnit smallestLargestDefault)
    {
        var largest = UnitOption(options, "largestUnit");
        var increment = RoundingIncrementOption(options);
        var mode = RoundingModeOption(options, RoundingMode.Trunc);
        var smallest = UnitOption(options, "smallestUnit");
        ValidateUnit(largest, group, TemporalUnit.Auto);
        ValidateUnit(smallest, group);
        if (largest == TemporalUnit.Unset)
        {
            largest = TemporalUnit.Auto;
        }

        if (smallest == TemporalUnit.Unset)
        {
            smallest = fallbackSmallest;
        }

        if (disallowed.Contains(largest) || disallowed.Contains(smallest))
        {
            throw RangeError("unit is not allowed here");
        }

        if (since)
        {
            mode = Negate(mode);
        }

        if (largest == TemporalUnit.Auto)
        {
            largest = Larger(smallestLargestDefault, smallest);
        }

        if (Larger(largest, smallest) != largest)
        {
            throw RangeError("smallestUnit must not be larger than largestUnit");
        }

        if (MaximumIncrement(smallest) is { } maximum)
        {
            ValidateIncrement(increment, maximum, false);
        }

        return (largest, smallest, increment, mode);
    }

    // ---- Calendars and time zones ----

    private static string CanonicalizeCalendar(string id) =>
        id.ToLowerInvariant() == "iso8601" && id.All(char.IsAscii) ? "iso8601" : throw RangeError($"Unknown calendar: {id}");

    private static string? CalendarOf(object value) => value switch
    {
        JsPlainDate d => d.Calendar,
        JsPlainDateTime dt => dt.Calendar,
        JsPlainYearMonth ym => ym.Calendar,
        JsPlainMonthDay md => md.Calendar,
        JsZonedDateTime z => z.Calendar,
        _ => null,
    };

    /// <summary>ToTemporalCalendarIdentifier.</summary>
    private static string ToCalendarIdentifier(object value)
    {
        if (CalendarOf(value) is { } calendar)
        {
            return calendar;
        }

        if (value is not string s)
        {
            throw TypeError("calendar must be a string");
        }

        foreach (var kind in new[] { TemporalStringKind.Zoned, TemporalStringKind.Instant, TemporalStringKind.Time, TemporalStringKind.MonthDay, TemporalStringKind.YearMonth })
        {
            if (TemporalParser.Parse(s, kind) is { } parsed)
            {
                return CanonicalizeCalendar(parsed.Calendar ?? "iso8601");
            }
        }

        return CanonicalizeCalendar(s);
    }

    private static string CalendarWithIsoDefault(JsObject item)
    {
        if (CalendarOf(item) is { } calendar)
        {
            return calendar;
        }

        var value = Get(item, "calendar");
        return value is Undefined ? "iso8601" : ToCalendarIdentifier(value);
    }

    private static string FormatOffsetIdentifier(long ns) => OffsetString(ns, false);

    /// <summary>ToTemporalTimeZoneIdentifier for UTC, offsets and the named zones the system knows.</summary>
    private static string ToTimeZoneIdentifier(object value)
    {
        if (value is JsZonedDateTime zoned)
        {
            return zoned.TimeZone;
        }

        if (value is not string s)
        {
            throw TypeError("time zone must be a string");
        }

        if (TemporalParser.TryOffsetOnly(s, false, out var offset))
        {
            return FormatOffsetIdentifier(offset);
        }

        string? name = null;
        if (TemporalParser.IsTimeZoneName(s) && !(s.Length > 0 && char.IsAsciiDigit(s[0])))
        {
            name = s;
        }
        else
        {
            TemporalParseResult? parsed = null;
            foreach (var kind in new[]
                     {
                         TemporalStringKind.Zoned, TemporalStringKind.Instant, TemporalStringKind.DateTime, TemporalStringKind.Time,
                         TemporalStringKind.MonthDay, TemporalStringKind.YearMonth,
                     })
            {
                parsed ??= TemporalParser.Parse(s, kind);
            }

            if (parsed is null)
            {
                throw RangeError($"Invalid time zone: {s}");
            }

            if (parsed.TimeZone is { } annotation)
            {
                if (TemporalParser.TryOffsetOnly(annotation, false, out offset))
                {
                    return FormatOffsetIdentifier(offset);
                }

                name = annotation;
            }
            else if (parsed.Z)
            {
                return "UTC";
            }
            else if (parsed.OffsetText is { } offsetText)
            {
                return TemporalParser.TryOffsetOnly(offsetText, false, out var ns)
                    ? FormatOffsetIdentifier(ns)
                    : throw RangeError("an offset time zone must not have seconds");
            }
            else
            {
                throw RangeError($"Invalid time zone: {s}");
            }
        }

        return NamedTimeZone(name) ?? throw RangeError($"Invalid time zone: {name}");
    }

    private static string? NamedTimeZone(string name)
    {
        if (name.Equals("UTC", StringComparison.OrdinalIgnoreCase))
        {
            return "UTC";
        }

        if (name.Equals("Etc/UTC", StringComparison.OrdinalIgnoreCase) || name.Equals("Etc/GMT", StringComparison.OrdinalIgnoreCase))
        {
            return name.Equals("Etc/UTC", StringComparison.OrdinalIgnoreCase) ? "Etc/UTC" : "Etc/GMT";
        }

        if (IanaTimeZones.Names.Value.TryGetValue(name, out var listed))
        {
            return listed.Name;
        }

        if (TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone))
        {
            return zone.HasIanaId ? zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
        }

        // The IANA names are case-insensitive: the system's spelling of a name given in other case.
        var known = TimeZoneInfo.GetSystemTimeZones().FirstOrDefault(z => z.HasIanaId && z.Id.Equals(name, StringComparison.OrdinalIgnoreCase));
        return known?.Id;
    }

    private string SystemTimeZoneIdentifier()
    {
        var zone = TimeZone;
        if (zone == TimeZoneInfo.Utc || zone.Id is "UTC" or "Etc/UTC")
        {
            return "UTC";
        }

        if (zone.HasIanaId)
        {
            return zone.Id;
        }

        return TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : "UTC";
    }

    private static BigInteger SystemEpochNanoseconds() => (BigInteger)(DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100;

    // ---- Property bags ----

    private static object ConvertField(string name, object value)
    {
        switch (name)
        {
            case "month":
            case "day":
                return ToPositiveIntegerWithTruncation(value);
            case "monthCode":
                var code = ToPrimitive(value, "string");
                if (code is not string s)
                {
                    throw TypeError("monthCode must be a string");
                }

                return IsWellFormedMonthCode(s) ? s : throw RangeError($"invalid monthCode: {s}");
            case "offset":
                var offset = ToPrimitive(value, "string");
                if (offset is not string o)
                {
                    throw TypeError("offset must be a string");
                }

                return TemporalParser.TryOffsetOnly(o, true, out _) ? o : throw RangeError($"invalid offset: {o}");
            case "timeZone":
                return ToTimeZoneIdentifier(value);
            default:
                return ToIntegerWithTruncation(value);
        }
    }

    private static bool IsWellFormedMonthCode(string s) =>
        s.Length is 3 or 4 && s[0] == 'M' && char.IsAsciiDigit(s[1]) && char.IsAsciiDigit(s[2])
        && (s.Length == 3 ? s[1..3] != "00" : s[3] == 'L');

    /// <summary>PrepareCalendarFields: the names in code unit order, each read and converted right away.</summary>
    private static Dictionary<string, object> PrepareFields(JsObject item, string[] names, bool partial)
    {
        var sorted = names.OrderBy(n => n, StringComparer.Ordinal).ToArray();
        var fields = new Dictionary<string, object>();
        foreach (var name in sorted)
        {
            var value = Get(item, name);
            if (value is not Undefined)
            {
                fields[name] = ConvertField(name, value);
            }
        }

        if (partial && fields.Count == 0)
        {
            throw TypeError("at least one recognized property is required");
        }

        return fields;
    }

    private static readonly string[] DateFieldNames = ["year", "month", "monthCode", "day"];
    private static readonly string[] TimeFieldNames = ["hour", "minute", "second", "millisecond", "microsecond", "nanosecond"];
    private static readonly string[] DateTimeFieldNames = [.. DateFieldNames, .. TimeFieldNames];

    private static double? Field(Dictionary<string, object> fields, string name) => fields.TryGetValue(name, out var v) ? (double)v : null;

    /// <summary>CalendarResolveFields for the ISO calendar: type is "date", "year-month" or "month-day".</summary>
    private static double ResolveMonth(Dictionary<string, object> fields, string type)
    {
        if (type != "month-day" && !fields.ContainsKey("year"))
        {
            throw TypeError("year is required");
        }

        if (type != "year-month" && !fields.ContainsKey("day"))
        {
            throw TypeError("day is required");
        }

        var month = Field(fields, "month");
        if (!fields.TryGetValue("monthCode", out var code))
        {
            return month ?? throw TypeError("month or monthCode is required");
        }

        var monthCode = (string)code;
        var number = int.Parse(monthCode[1..3], System.Globalization.CultureInfo.InvariantCulture);
        if (monthCode.Length == 4 || number is < 1 or > 12)
        {
            throw RangeError($"monthCode {monthCode} is not valid in the ISO calendar");
        }

        return month is { } m && m != number ? throw RangeError("month and monthCode do not agree") : number;
    }

    private static IsoDate DateFromFields(Dictionary<string, object> fields, bool reject)
    {
        var month = ResolveMonth(fields, "date");
        var date = RegulateDate(Field(fields, "year")!.Value, month, Field(fields, "day")!.Value, reject);
        return DateWithinLimits(date) ? date : throw RangeError("date outside the supported range");
    }

    private static IsoDate YearMonthFromFields(Dictionary<string, object> fields, bool reject)
    {
        var month = ResolveMonth(fields, "year-month");
        var date = RegulateDate(Field(fields, "year")!.Value, month, 1, reject);
        return YearMonthWithinLimits(date.Year, date.Month) ? date : throw RangeError("year-month outside the supported range");
    }

    private static IsoDate MonthDayFromFields(Dictionary<string, object> fields, bool reject)
    {
        var month = ResolveMonth(fields, "month-day");
        // The year only decides whether February has 29 days; it is not range-checked.
        var year = Field(fields, "year") ?? 1972;
        var leap = year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);
        var date = RegulateDate(leap ? 1972 : 1971, month, Field(fields, "day")!.Value, reject);
        return new IsoDate(1972, date.Month, date.Day);
    }

    private static IsoTime TimeFromFields(Dictionary<string, object> fields, bool reject) => RegulateTime(
        Field(fields, "hour") ?? 0, Field(fields, "minute") ?? 0, Field(fields, "second") ?? 0,
        Field(fields, "millisecond") ?? 0, Field(fields, "microsecond") ?? 0, Field(fields, "nanosecond") ?? 0, reject);

    /// <summary>ISODateToFields.</summary>
    private static Dictionary<string, object> DateToFields(IsoDate date, string type)
    {
        var fields = new Dictionary<string, object>
        {
            ["month"] = (double)date.Month,
            ["monthCode"] = $"M{date.Month:D2}",
        };
        if (type != "month-day")
        {
            fields["year"] = (double)date.Year;
        }

        if (type != "year-month")
        {
            fields["day"] = (double)date.Day;
        }

        return fields;
    }

    private static void AddTimeFields(Dictionary<string, object> fields, IsoTime time)
    {
        fields["hour"] = (double)time.Hour;
        fields["minute"] = (double)time.Minute;
        fields["second"] = (double)time.Second;
        fields["millisecond"] = (double)time.Millisecond;
        fields["microsecond"] = (double)time.Microsecond;
        fields["nanosecond"] = (double)time.Nanosecond;
    }

    /// <summary>CalendarMergeFields for the ISO calendar: a month or monthCode in the additional fields replaces both.</summary>
    private static Dictionary<string, object> MergeFields(Dictionary<string, object> fields, Dictionary<string, object> additional)
    {
        var merged = new Dictionary<string, object>(fields);
        if (additional.ContainsKey("month") || additional.ContainsKey("monthCode"))
        {
            merged.Remove("month");
            merged.Remove("monthCode");
        }

        foreach (var (key, value) in additional)
        {
            merged[key] = value;
        }

        return merged;
    }

    /// <summary>IsPartialTemporalObject, the check of the with() methods.</summary>
    private static JsObject PartialTemporalObject(object value)
    {
        if (value is not JsObject o)
        {
            throw TypeError("argument must be an object");
        }

        if (o is JsPlainDate or JsPlainDateTime or JsPlainTime or JsPlainYearMonth or JsPlainMonthDay or JsZonedDateTime)
        {
            throw TypeError("argument must be a partial object, not a Temporal object");
        }

        if (Get(o, "calendar") is not Undefined)
        {
            throw TypeError("argument must not have a calendar property");
        }

        if (Get(o, "timeZone") is not Undefined)
        {
            throw TypeError("argument must not have a timeZone property");
        }

        return o;
    }

    private static string RequireString(object item) => item as string ?? throw TypeError("argument must be a string or an object");

    private static TemporalParseResult ParseOrThrow(string s, TemporalStringKind kind) =>
        TemporalParser.Parse(s, kind) ?? throw RangeError($"Invalid ISO 8601 string: {s}");

    // ---- Constructors of the values ----

    private JsTemporalDuration NewDuration(double[] f, JsObject? prototype = null)
    {
        for (var i = 0; i < f.Length; i++)
        {
            f[i] += 0.0;
        }

        return IsValidDuration(f) ? new JsTemporalDuration(prototype ?? _durationPrototype, f) : throw RangeError("invalid duration");
    }

    private JsTemporalInstant NewInstant(BigInteger ns, JsObject? prototype = null) =>
        IsValidEpochNanoseconds(ns) ? new JsTemporalInstant(prototype ?? _instantPrototype, ns) : throw RangeError("instant outside the supported range");

    private JsPlainDate NewPlainDate(IsoDate date, string calendar, JsObject? prototype = null) =>
        DateWithinLimits(date) ? new JsPlainDate(prototype ?? _plainDatePrototype, date, calendar) : throw RangeError("date outside the supported range");

    private JsPlainDateTime NewPlainDateTime(IsoDate date, IsoTime time, string calendar, JsObject? prototype = null) =>
        DateTimeWithinLimits(date, time)
            ? new JsPlainDateTime(prototype ?? _plainDateTimePrototype, date, time, calendar)
            : throw RangeError("date-time outside the supported range");

    private JsPlainYearMonth NewPlainYearMonth(IsoDate date, string calendar, JsObject? prototype = null) =>
        YearMonthWithinLimits(date.Year, date.Month)
            ? new JsPlainYearMonth(prototype ?? _plainYearMonthPrototype, date, calendar)
            : throw RangeError("year-month outside the supported range");

    private JsPlainMonthDay NewPlainMonthDay(IsoDate date, string calendar, JsObject? prototype = null) =>
        DateWithinLimits(date) ? new JsPlainMonthDay(prototype ?? _plainMonthDayPrototype, date, calendar) : throw RangeError("month-day outside the supported range");

    private JsPlainTime NewPlainTime(IsoTime time, JsObject? prototype = null) => new(prototype ?? _plainTimePrototype, time);

    // ---- Conversions (ToTemporal...) ----

    private static double[] ToDurationRecord(object item)
    {
        if (item is JsTemporalDuration d)
        {
            return (double[])d.F.Clone();
        }

        if (item is not JsObject o)
        {
            var s = RequireString(item);
            var parsed = TemporalParser.ParseDuration(s) ?? throw RangeError($"Invalid duration string: {s}");
            return IsValidDuration(parsed) ? parsed : throw RangeError("invalid duration");
        }

        var partial = PartialDuration(o);
        var f = new double[10];
        for (var i = 0; i < 10; i++)
        {
            f[i] = partial[i] ?? 0;
        }

        return IsValidDuration(f) ? f : throw RangeError("invalid duration");
    }

    /// <summary>ToTemporalPartialDurationRecord: the fields read in alphabetical order.</summary>
    private static double?[] PartialDuration(JsObject o)
    {
        var result = new double?[10];
        var any = false;
        foreach (var (name, index) in new[] { ("days", 3), ("hours", 4), ("microseconds", 8), ("milliseconds", 7), ("minutes", 5), ("months", 1), ("nanoseconds", 9), ("seconds", 6), ("weeks", 2), ("years", 0) })
        {
            var value = Get(o, name);
            if (value is not Undefined)
            {
                any = true;
                result[index] = ToIntegerIfIntegral(value);
            }
        }

        return any ? result : throw TypeError("a duration-like object needs at least one duration property");
    }

    private JsTemporalDuration ToDuration(object item) => NewDuration(ToDurationRecord(item));

    private static BigInteger ToInstantNs(object item)
    {
        if (item is JsTemporalInstant instant)
        {
            return instant.Ns;
        }

        if (item is JsZonedDateTime zoned)
        {
            return zoned.Ns;
        }

        if (item is JsObject)
        {
            item = ToPrimitive(item, "string");
        }

        var s = RequireString(item);
        var parsed = ParseOrThrow(s, TemporalStringKind.Instant);

        var date = new IsoDate(parsed.Year, parsed.Month, parsed.Day);
        if (Math.Abs(EpochDays(date)) > 100_000_001)
        {
            throw RangeError("instant outside the supported range");
        }

        var ns = EpochNanoseconds(date, parsed.Time) - (parsed.Z ? 0 : parsed.OffsetNs!.Value);
        return IsValidEpochNanoseconds(ns) ? ns : throw RangeError("instant outside the supported range");
    }

    private static string CalendarOfParse(TemporalParseResult parsed) => CanonicalizeCalendar(parsed.Calendar ?? "iso8601");

    private JsPlainDate ToPlainDate(object item, object options)
    {
        if (item is JsObject o)
        {
            switch (o)
            {
                case JsPlainDate d:
                    OverflowReject(OptionsObject(options));
                    return new JsPlainDate(_plainDatePrototype, d.Date, d.Calendar);
                case JsPlainDateTime dt:
                    OverflowReject(OptionsObject(options));
                    return NewPlainDate(dt.Date, dt.Calendar);
                case JsZonedDateTime z:
                    var zonedDate = LocalOf(z).Date;
                    OverflowReject(OptionsObject(options));
                    return NewPlainDate(zonedDate, z.Calendar);
            }

            var calendar = CalendarWithIsoDefault(o);
            var fields = PrepareFields(o, DateFieldNames, false);
            var reject = OverflowReject(OptionsObject(options));
            return NewPlainDate(DateFromFields(fields, reject), calendar);
        }

        var parsed = ParseOrThrow(RequireString(item), TemporalStringKind.DateTime);
        var cal = CalendarOfParse(parsed);
        OverflowReject(OptionsObject(options));
        return NewPlainDate(new IsoDate(parsed.Year, parsed.Month, parsed.Day), cal);
    }

    private JsPlainDateTime ToPlainDateTime(object item, object options)
    {
        if (item is JsObject o)
        {
            switch (o)
            {
                case JsPlainDateTime dt:
                    OverflowReject(OptionsObject(options));
                    return new JsPlainDateTime(_plainDateTimePrototype, dt.Date, dt.Time, dt.Calendar);
                case JsPlainDate d:
                    OverflowReject(OptionsObject(options));
                    return NewPlainDateTime(d.Date, IsoTime.Midnight, d.Calendar);
                case JsZonedDateTime z:
                    var (zonedDate, zonedTime) = LocalOf(z);
                    OverflowReject(OptionsObject(options));
                    return NewPlainDateTime(zonedDate, zonedTime, z.Calendar);
            }

            var calendar = CalendarWithIsoDefault(o);
            var fields = PrepareFields(o, DateTimeFieldNames, false);
            var reject = OverflowReject(OptionsObject(options));
            var date = DateFromFields(fields, reject);
            var time = TimeFromFields(fields, reject);
            return NewPlainDateTime(date, time, calendar);
        }

        var parsed = ParseOrThrow(RequireString(item), TemporalStringKind.DateTime);
        var cal = CalendarOfParse(parsed);
        OverflowReject(OptionsObject(options));
        return NewPlainDateTime(new IsoDate(parsed.Year, parsed.Month, parsed.Day), parsed.Time, cal);
    }

    private JsPlainTime ToPlainTime(object item, object options)
    {
        if (item is JsObject o)
        {
            switch (o)
            {
                case JsPlainTime t:
                    OverflowReject(OptionsObject(options));
                    return NewPlainTime(t.Time);
                case JsPlainDateTime dt:
                    OverflowReject(OptionsObject(options));
                    return NewPlainTime(dt.Time);
                case JsZonedDateTime z:
                    var zonedTime = LocalOf(z).Time;
                    OverflowReject(OptionsObject(options));
                    return NewPlainTime(zonedTime);
            }

            var fields = PrepareFields(o, TimeFieldNames, true);
            var reject = OverflowReject(OptionsObject(options));
            return NewPlainTime(TimeFromFields(fields, reject));
        }

        var parsed = ParseOrThrow(RequireString(item), TemporalStringKind.Time);

        OverflowReject(OptionsObject(options));
        return NewPlainTime(parsed.Time);
    }

    /// <summary>ToTimeRecordOrMidnight.</summary>
    private IsoTime TimeOrMidnight(object item) => item is Undefined ? IsoTime.Midnight : ToPlainTime(item, Undefined.Value).Time;

    private JsPlainYearMonth ToPlainYearMonth(object item, object options)
    {
        if (item is JsObject o)
        {
            if (o is JsPlainYearMonth ym)
            {
                OverflowReject(OptionsObject(options));
                return new JsPlainYearMonth(_plainYearMonthPrototype, ym.Date, ym.Calendar);
            }

            var calendar = CalendarWithIsoDefault(o);
            var fields = PrepareFields(o, ["year", "month", "monthCode"], false);
            var reject = OverflowReject(OptionsObject(options));
            return NewPlainYearMonth(YearMonthFromFields(fields, reject), calendar);
        }

        var parsed = ParseOrThrow(RequireString(item), TemporalStringKind.YearMonth);
        var cal = CalendarOfParse(parsed);
        OverflowReject(OptionsObject(options));
        if (!YearMonthWithinLimits(parsed.Year, parsed.Month))
        {
            throw RangeError("year-month outside the supported range");
        }

        return NewPlainYearMonth(new IsoDate(parsed.Year, parsed.Month, 1), cal);
    }

    private JsPlainMonthDay ToPlainMonthDay(object item, object options)
    {
        if (item is JsObject o)
        {
            if (o is JsPlainMonthDay md)
            {
                OverflowReject(OptionsObject(options));
                return new JsPlainMonthDay(_plainMonthDayPrototype, md.Date, md.Calendar);
            }

            var calendar = CalendarWithIsoDefault(o);
            var fields = PrepareFields(o, DateFieldNames, false);
            var reject = OverflowReject(OptionsObject(options));
            return NewPlainMonthDay(MonthDayFromFields(fields, reject), calendar);
        }

        var parsed = ParseOrThrow(RequireString(item), TemporalStringKind.MonthDay);
        var cal = CalendarOfParse(parsed);
        OverflowReject(OptionsObject(options));
        return NewPlainMonthDay(new IsoDate(1972, parsed.Month, parsed.Day), cal);
    }

    // ---- Shared getters of the date types ----

    private void CalendarGetters<T>(JsObject prototype, string type, Func<T, IsoDate> date, Func<T, string> calendar, bool year, bool day)
        where T : JsObject
    {
        T Self(object t, string name) => This<T>(t, $"Temporal.{type}.prototype.{name}");
        Getter(prototype, "calendarId", "calendarId", t => calendar(Self(t, "calendarId")));
        if (year)
        {
            Getter(prototype, "era", "era", t =>
            {
                Self(t, "era");
                return Undefined.Value;
            });
            Getter(prototype, "eraYear", "eraYear", t =>
            {
                Self(t, "eraYear");
                return Undefined.Value;
            });
            Getter(prototype, "year", "year", t => (double)date(Self(t, "year")).Year);
            Getter(prototype, "month", "month", t => (double)date(Self(t, "month")).Month);
        }

        Getter(prototype, "monthCode", "monthCode", t => $"M{date(Self(t, "monthCode")).Month:D2}");
        if (day)
        {
            Getter(prototype, "day", "day", t => (double)date(Self(t, "day")).Day);
        }

        if (!year)
        {
            return;
        }

        if (day)
        {
            Getter(prototype, "dayOfWeek", "dayOfWeek", t => (double)DayOfWeek(date(Self(t, "dayOfWeek"))));
            Getter(prototype, "dayOfYear", "dayOfYear", t => (double)DayOfYear(date(Self(t, "dayOfYear"))));
            Getter(prototype, "weekOfYear", "weekOfYear", t => (double)WeekOfYear(date(Self(t, "weekOfYear"))).Week);
            Getter(prototype, "yearOfWeek", "yearOfWeek", t => (double)WeekOfYear(date(Self(t, "yearOfWeek"))).Year);
            Getter(prototype, "daysInWeek", "daysInWeek", t =>
            {
                Self(t, "daysInWeek");
                return 7.0;
            });
        }

        Getter(prototype, "daysInMonth", "daysInMonth", t =>
        {
            var d = date(Self(t, "daysInMonth"));
            return (double)DaysInMonth(d.Year, d.Month);
        });
        Getter(prototype, "daysInYear", "daysInYear", t => IsLeapYear(date(Self(t, "daysInYear")).Year) ? 366.0 : 365.0);
        Getter(prototype, "monthsInYear", "monthsInYear", t =>
        {
            Self(t, "monthsInYear");
            return 12.0;
        });
        Getter(prototype, "inLeapYear", "inLeapYear", t => IsLeapYear(date(Self(t, "inLeapYear")).Year));
    }

    private static void ToLocaleStringAndJson(Realm realm, JsObject prototype, Func<object, string> format)
    {
        realm.Method(prototype, "toLocaleString", 0, (t, _) => format(t));
        realm.Method(prototype, "toJSON", 0, (t, _) => format(t));
    }
}
