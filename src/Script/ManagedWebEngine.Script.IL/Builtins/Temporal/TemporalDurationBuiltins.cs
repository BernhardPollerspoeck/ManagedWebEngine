using System.Numerics;
using static ManagedWebEngine.Script.IL.Operations;
using static ManagedWebEngine.Script.IL.TemporalMath;

namespace ManagedWebEngine.Script.IL;

/// <summary>Temporal.Duration (#1471).</summary>
internal sealed partial class Realm
{
    private static readonly string[] DurationFieldNames =
        ["years", "months", "weeks", "days", "hours", "minutes", "seconds", "milliseconds", "microseconds", "nanoseconds"];

    private static TemporalUnit DefaultLargestUnit(double[] f)
    {
        for (var i = 0; i < 10; i++)
        {
            if (f[i] != 0)
            {
                return (TemporalUnit)i;
            }
        }

        return TemporalUnit.Nanosecond;
    }

    private static int DurationSign(double[] f)
    {
        foreach (var v in f)
        {
            if (v != 0)
            {
                return Math.Sign(v);
            }
        }

        return 0;
    }

    private static InternalDuration ToInternal(double[] f) =>
        new(new DateDuration(f[0], f[1], f[2], f[3]), TimeDurationFromComponents(f[4], f[5], f[6], f[7], f[8], f[9]));

    private static InternalDuration ToInternalWith24HourDays(double[] f) =>
        new(new DateDuration(f[0], f[1], f[2], 0), Add24HourDays(TimeDurationFromComponents(f[4], f[5], f[6], f[7], f[8], f[9]), f[3]));

    /// <summary>ToDateDurationRecordWithoutTime.</summary>
    private static DateDuration DateDurationWithoutTime(double[] f)
    {
        var internalDuration = ToInternalWith24HourDays(f);
        var days = (double)BigInteger.Divide(internalDuration.Time, NsPerDay);
        var result = internalDuration.Date with { Days = days };
        CheckDateDuration(result);
        return result;
    }

    private static double[] Negated(double[] f) => f.Select(v => -v + 0.0).ToArray();

    /// <summary>GetTemporalRelativeToOption: a plain date, a ZonedDateTime, or neither without one.</summary>
    private (IsoDate? Plain, JsZonedDateTime? Zoned) RelativeToOption(JsObject options)
    {
        var value = Get(options, "relativeTo");
        switch (value)
        {
            case Undefined:
                return (null, null);
            case JsZonedDateTime z:
                return (null, z);
            case JsPlainDate d:
                return (d.Date, null);
            case JsPlainDateTime dt:
                return (dt.Date, null);
            case JsObject o:
            {
                var calendar = CalendarWithIsoDefault(o);
                var fields = PrepareFields(o, [.. DateTimeFieldNames, "offset", "timeZone"], false);
                var date = DateFromFields(fields, false);
                var time = TimeFromFields(fields, false);
                var timeZone = fields.TryGetValue("timeZone", out var tz) ? (string)tz : null;
                var hasOffset = fields.TryGetValue("offset", out var offsetText);
                var zoned = ZonedRelativeTo(date, time, timeZone, calendar, hasOffset ? OffsetBehaviour.Option : OffsetBehaviour.Wall,
                    hasOffset ? ParseOffset((string)offsetText!) : 0, false);
                return zoned is null ? (date, null) : (null, zoned);
            }
            case string s:
            {
                var parsed = ParseOrThrow(s, TemporalStringKind.Zoned);
                var calendar = CalendarOfParse(parsed);
                var result = new IsoDate(parsed.Year, parsed.Month, parsed.Day);
                if (!DateWithinLimits(result))
                {
                    throw RangeError("date outside the supported range");
                }

                if (parsed.TimeZone is not { } annotation)
                {
                    return (result, null);
                }

                var timeZone = ToTimeZoneIdentifier(annotation);
                var behaviour = parsed.Z ? OffsetBehaviour.Exact : parsed.OffsetText is null ? OffsetBehaviour.Wall : OffsetBehaviour.Option;
                var offsetNs = parsed.OffsetText is { } text ? ParseOffset(text) : 0;
                var zoned = ZonedRelativeTo(result, parsed.HasTime ? parsed.Time : null, timeZone, calendar, behaviour, offsetNs,
                    !(parsed.OffsetText is { } offsetText && OffsetHasSeconds(offsetText)));
                return (null, zoned);
            }
            default:
                throw TypeError("relativeTo must be a Temporal object, a property bag or a string");
        }
    }

    /// <summary>DateDurationDays: the days of a date duration's years, months and weeks from a plain date on.</summary>
    private static double DateDurationDays(DateDuration duration, IsoDate relativeTo)
    {
        var ymw = duration with { Days = 0 };
        if (ymw.Sign == 0)
        {
            return duration.Days;
        }

        var later = AddDate(relativeTo, ymw, false);
        return duration.Days + (EpochDays(later) - EpochDays(relativeTo));
    }

    private void SetUpTemporalDuration(JsObject temporal)
    {
        var p = _durationPrototype = new JsObject(ObjectPrototype);
        var ctor = TemporalConstructor(temporal, "Duration", 0, p, (a, nt) =>
        {
            var f = new double[10];
            for (var i = 0; i < 10; i++)
            {
                f[i] = A(a, i) is Undefined ? 0 : ToIntegerIfIntegral(A(a, i));
            }

            return NewDuration(f, PrototypeFrom(nt, _durationPrototype));
        });
        Method(ctor, "from", 1, (_, a) => ToDuration(A(a, 0)));
        Method(ctor, "compare", 2, (_, a) =>
        {
            var one = ToDurationRecord(A(a, 0));
            var two = ToDurationRecord(A(a, 1));
            var options = OptionsObject(A(a, 2));
            var relativeTo = RelativeToOption(options);
            if (one.SequenceEqual(two))
            {
                return 0.0;
            }

            var largest1 = DefaultLargestUnit(one);
            var largest2 = DefaultLargestUnit(two);
            var d1 = ToInternal(one);
            var d2 = ToInternal(two);
            if (relativeTo.Zoned is { } zoned && (IsDateUnit(largest1) || IsDateUnit(largest2)))
            {
                var after1 = AddZoned(zoned.Ns, zoned.TimeZone, d1, false);
                var after2 = AddZoned(zoned.Ns, zoned.TimeZone, d2, false);
                return (double)after1.CompareTo(after2);
            }

            double days1, days2;
            if (IsCalendarUnit(largest1) || IsCalendarUnit(largest2))
            {
                if (relativeTo.Plain is not { } date)
                {
                    throw RangeError("relativeTo is required to compare durations with years, months or weeks");
                }

                days1 = DateDurationDays(d1.Date, date);
                days2 = DateDurationDays(d2.Date, date);
            }
            else
            {
                days1 = one[3];
                days2 = two[3];
            }

            var t1 = Add24HourDays(d1.Time, days1);
            var t2 = Add24HourDays(d2.Time, days2);
            return (double)t1.CompareTo(t2);
        });

        double[] Self(object t, string name) => This<JsTemporalDuration>(t, $"Temporal.Duration.prototype.{name}").F;
        for (var i = 0; i < 10; i++)
        {
            var index = i;
            var name = DurationFieldNames[i];
            Getter(p, name, name, t => Self(t, name)[index]);
        }

        Getter(p, "sign", "sign", t => (double)DurationSign(Self(t, "sign")));
        Getter(p, "blank", "blank", t => DurationSign(Self(t, "blank")) == 0);
        Method(p, "with", 1, (t, a) =>
        {
            var f = (double[])Self(t, "with").Clone();
            var partial = PartialDuration(A(a, 0) as JsObject ?? throw TypeError("argument must be an object"));
            for (var i = 0; i < 10; i++)
            {
                f[i] = partial[i] ?? f[i];
            }

            return NewDuration(f);
        });
        Method(p, "negated", 0, (t, _) => NewDuration(Negated(Self(t, "negated"))));
        Method(p, "abs", 0, (t, _) => NewDuration(Self(t, "abs").Select(Math.Abs).ToArray()));
        foreach (var (name, subtract) in new[] { ("add", false), ("subtract", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var duration = Self(t, name);
                var other = ToDurationRecord(A(a, 0));
                if (subtract)
                {
                    other = Negated(other);
                }

                var largest = Larger(DefaultLargestUnit(duration), DefaultLargestUnit(other));
                if (IsCalendarUnit(largest))
                {
                    throw RangeError("adding durations with years, months or weeks needs a relativeTo; use a date instead");
                }

                var time = AddTimeDuration(ToInternalWith24HourDays(duration).Time, ToInternalWith24HourDays(other).Time);
                return NewDuration(FromInternal(new InternalDuration(default, time), largest));
            });
        }

        Method(p, "round", 1, (t, a) =>
        {
            var duration = Self(t, "round");
            var roundTo = RoundToOptions(A(a, 0), "round", "smallestUnit");
            var largest = UnitOption(roundTo, "largestUnit");
            var relativeTo = RelativeToOption(roundTo);
            var increment = RoundingIncrementOption(roundTo);
            var mode = RoundingModeOption(roundTo, RoundingMode.HalfExpand);
            var smallest = UnitOption(roundTo, "smallestUnit");
            ValidateUnit(largest, "datetime", TemporalUnit.Auto);
            ValidateUnit(smallest, "datetime");
            var smallestPresent = smallest != TemporalUnit.Unset;
            if (!smallestPresent)
            {
                smallest = TemporalUnit.Nanosecond;
            }

            var existingLargest = DefaultLargestUnit(duration);
            var defaultLargest = Larger(existingLargest, smallest);
            var largestPresent = largest != TemporalUnit.Unset;
            if (!largestPresent || largest == TemporalUnit.Auto)
            {
                largest = defaultLargest;
            }

            if (!smallestPresent && !largestPresent)
            {
                throw RangeError("smallestUnit or largestUnit is required");
            }

            if (Larger(largest, smallest) != largest)
            {
                throw RangeError("smallestUnit must not be larger than largestUnit");
            }

            if (MaximumIncrement(smallest) is { } maximum)
            {
                ValidateIncrement(increment, maximum, false);
            }

            if (increment > 1 && largest != smallest && IsDateUnit(smallest))
            {
                throw RangeError("a roundingIncrement above 1 with a date smallestUnit needs largestUnit equal to it");
            }

            if (relativeTo.Zoned is { } zoned)
            {
                var target = AddZoned(zoned.Ns, zoned.TimeZone, ToInternal(duration), false);
                var roundedZoned = DifferenceZonedWithRounding(zoned.Ns, target, zoned.TimeZone, largest, increment, smallest, mode);
                return NewDuration(FromInternal(roundedZoned, IsDateUnit(largest) ? TemporalUnit.Hour : largest));
            }

            if (relativeTo.Plain is { } date)
            {
                var (targetDate, targetTime) = RelativeTarget(date, duration);
                var rounded = DifferenceDateTimeWithRounding(date, IsoTime.Midnight, targetDate, targetTime, largest, increment, smallest, mode);
                return NewDuration(FromInternal(rounded, largest));
            }

            if (IsCalendarUnit(existingLargest) || IsCalendarUnit(largest))
            {
                throw RangeError("a relativeTo is required to round durations with years, months or weeks");
            }

            var internalTime = ToInternalWith24HourDays(duration);
            InternalDuration result;
            if (smallest == TemporalUnit.Day)
            {
                var days = RoundToIncrement(internalTime.Time, new BigInteger(increment) * NsPerDay, mode) / NsPerDay;
                var dateDuration = new DateDuration(0, 0, 0, (double)days);
                CheckDateDuration(dateDuration);
                result = new InternalDuration(dateDuration, 0);
            }
            else
            {
                result = new InternalDuration(default, RoundTimeDuration(internalTime.Time, increment, smallest, mode));
            }

            return NewDuration(FromInternal(result, largest));
        });
        Method(p, "total", 1, (t, a) =>
        {
            var duration = Self(t, "total");
            var totalOf = RoundToOptions(A(a, 0), "total", "unit");
            var relativeTo = RelativeToOption(totalOf);
            var unit = UnitOption(totalOf, "unit", required: true);
            ValidateUnit(unit, "datetime");
            if (relativeTo.Zoned is { } zoned)
            {
                var target = AddZoned(zoned.Ns, zoned.TimeZone, ToInternal(duration), false);
                return DifferenceZonedWithTotal(zoned.Ns, target, zoned.TimeZone, unit);
            }

            if (relativeTo.Plain is { } date)
            {
                var (targetDate, targetTime) = RelativeTarget(date, duration);
                return DifferenceDateTimeWithTotal(date, IsoTime.Midnight, targetDate, targetTime, unit);
            }

            if (IsCalendarUnit(DefaultLargestUnit(duration)) || IsCalendarUnit(unit))
            {
                throw RangeError("a relativeTo is required for the total of years, months or weeks");
            }

            return TotalTimeDuration(ToInternalWith24HourDays(duration).Time, unit);
        });
        Method(p, "toString", 0, (t, a) =>
        {
            var duration = Self(t, "toString");
            var options = OptionsObject(A(a, 0));
            var digits = FractionalSecondDigitsOption(options);
            var mode = RoundingModeOption(options, RoundingMode.Trunc);
            var smallest = UnitOption(options, "smallestUnit");
            ValidateUnit(smallest, "time");
            if (smallest is TemporalUnit.Hour or TemporalUnit.Minute)
            {
                throw RangeError("smallestUnit must be second or smaller");
            }

            var precision = SecondsPrecision(smallest, digits);
            if (precision.Unit == TemporalUnit.Nanosecond && precision.Increment == 1)
            {
                return DurationString(duration, precision.Precision);
            }

            var largest = DefaultLargestUnit(duration);
            var internalDuration = ToInternal(duration);
            var time = RoundTimeDuration(internalDuration.Time, precision.Increment, precision.Unit, mode);
            var rounded = FromInternal(internalDuration with { Time = time }, Larger(largest, TemporalUnit.Second));
            return DurationString(rounded, precision.Precision);
        });
        Method(p, "toLocaleString", 0, (t, a) =>
        {
            Self(t, "toLocaleString");
            var format = (DurationFormatState)CreateDurationFormat(A(a, 0), A(a, 1), _durationFormatPrototype).State;
            return string.Concat(DurationParts(format, t).Select(x => x.Value));
        });
        Method(p, "toJSON", 0, (t, _) => DurationString(Self(t, "toJSON"), null));
    }

    private static JsObject StringOptions(string key, string value)
    {
        var options = new JsObject(null);
        options.DefineOwn(key, new PropertySlot(value, PropertyFlags.All));
        return options;
    }

    /// <summary>The argument of round and total: an options object, or a string that is the value of <paramref name="key"/>.</summary>
    private static JsObject RoundToOptions(object value, string method, string key) => value switch
    {
        Undefined => throw TypeError($"{method} requires an options object or a unit"),
        string s => StringOptions(key, s),
        _ => OptionsObject(value),
    };

    /// <summary>Splits nanoseconds into whole days (rounded down) and the nanoseconds of the day left over.</summary>
    private static (BigInteger Days, IsoTime Time) SplitDays(BigInteger ns)
    {
        var days = BigInteger.DivRem(ns, NsPerDay, out var rest);
        if (rest.Sign < 0)
        {
            days -= 1;
            rest += NsPerDay;
        }

        return (days, IsoTime.FromNanoseconds((long)rest));
    }

    /// <summary>The date and time a duration reaches from midnight of a plain relativeTo date (Duration.round and total).</summary>
    private static (IsoDate Date, IsoTime Time) RelativeTarget(IsoDate relativeTo, double[] duration)
    {
        var internalDuration = ToInternalWith24HourDays(duration);
        var (days, time) = SplitDays(internalDuration.Time);
        var dateDuration = internalDuration.Date with { Days = (double)days };
        CheckDateDuration(dateDuration);
        return (AddDate(relativeTo, dateDuration, false), time);
    }
}
