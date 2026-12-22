using System.Numerics;
using static ManagedWebEngine.Script.IL.Operations;
using static ManagedWebEngine.Script.IL.TemporalMath;

namespace ManagedWebEngine.Script.IL;

/// <summary>Temporal.Duration, Temporal.Instant and Temporal.Now (#1471).</summary>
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

    /// <summary>GetTemporalRelativeToOption for plain relative-to values: the date, or null without one.</summary>
    private IsoDate? RelativeToOption(JsObject options, out string calendar)
    {
        calendar = "iso8601";
        var value = Get(options, "relativeTo");
        switch (value)
        {
            case Undefined:
                return null;
            case JsPlainDate d:
                calendar = d.Calendar;
                return d.Date;
            case JsPlainDateTime dt:
                calendar = dt.Calendar;
                return dt.Date;
            case JsObject o:
                calendar = CalendarWithIsoDefault(o);
                var fields = PrepareFields(o, [.. DateTimeFieldNames, "offset", "timeZone"], false);
                var date = DateFromFields(fields, false);
                TimeFromFields(fields, false);
                if (fields.ContainsKey("timeZone"))
                {
                    throw RangeError("a ZonedDateTime relativeTo is not supported yet");
                }

                return date;
            case string s:
                var parsed = ParseOrThrow(s, TemporalStringKind.Zoned);
                calendar = CalendarOfParse(parsed);
                if (parsed.TimeZone is not null)
                {
                    throw RangeError("a ZonedDateTime relativeTo is not supported yet");
                }

                var result = new IsoDate(parsed.Year, parsed.Month, parsed.Day);
                return DateWithinLimits(result) ? result : throw RangeError("date outside the supported range");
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
            var relativeTo = RelativeToOption(options, out var _);
            if (one.SequenceEqual(two))
            {
                return 0.0;
            }

            var largest1 = DefaultLargestUnit(one);
            var largest2 = DefaultLargestUnit(two);
            var d1 = ToInternal(one);
            var d2 = ToInternal(two);
            double days1, days2;
            if (IsCalendarUnit(largest1) || IsCalendarUnit(largest2))
            {
                if (relativeTo is not { } date)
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
            var roundTo = A(a, 0) switch
            {
                Undefined => throw TypeError("round requires an options object or a unit"),
                string s => StringOptions("smallestUnit", s),
                var other => OptionsObject(other),
            };
            var largest = UnitOption(roundTo, "largestUnit");
            var relativeTo = RelativeToOption(roundTo, out var _);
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

            if (relativeTo is { } date)
            {
                var internalDuration = ToInternalWith24HourDays(duration);
                var target = BigInteger.DivRem(internalDuration.Time, NsPerDay, out var rest);
                if (rest.Sign < 0)
                {
                    target -= 1;
                    rest += NsPerDay;
                }

                var dateDuration = internalDuration.Date with { Days = (double)target };
                CheckDateDuration(dateDuration);
                var targetDate = AddDate(date, dateDuration, false);
                var targetTime = IsoTime.FromNanoseconds((long)rest);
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
            var totalOf = A(a, 0) switch
            {
                Undefined => throw TypeError("total requires an options object or a unit"),
                string s => StringOptions("unit", s),
                var other => OptionsObject(other),
            };
            var relativeTo = RelativeToOption(totalOf, out var _);
            var unit = UnitOption(totalOf, "unit", required: true);
            ValidateUnit(unit, "datetime");
            if (relativeTo is { } date)
            {
                var internalDuration = ToInternalWith24HourDays(duration);
                var target = BigInteger.DivRem(internalDuration.Time, NsPerDay, out var rest);
                if (rest.Sign < 0)
                {
                    target -= 1;
                    rest += NsPerDay;
                }

                var dateDuration = internalDuration.Date with { Days = (double)target };
                CheckDateDuration(dateDuration);
                var targetDate = AddDate(date, dateDuration, false);
                return DifferenceDateTimeWithTotal(date, IsoTime.Midnight, targetDate, IsoTime.FromNanoseconds((long)rest), unit);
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
        ToLocaleStringLike(this, p, t => DurationString(Self(t, "toJSON"), null));
    }

    private static JsObject StringOptions(string key, string value)
    {
        var options = new JsObject(null);
        options.DefineOwn(key, new PropertySlot(value, PropertyFlags.All));
        return options;
    }

    private void SetUpTemporalInstant(JsObject temporal)
    {
        var p = _instantPrototype = new JsObject(ObjectPrototype);
        var ctor = TemporalConstructor(temporal, "Instant", 1, p, (a, nt) =>
        {
            var ns = ToBigInt(A(a, 0));
            if (!IsValidEpochNanoseconds(ns))
            {
                throw RangeError("instant outside the supported range");
            }

            return NewInstant(ns, PrototypeFrom(nt, _instantPrototype));
        });
        Method(ctor, "from", 1, (_, a) => NewInstant(ToInstantNs(A(a, 0))));
        Method(ctor, "fromEpochMilliseconds", 1, (_, a) =>
        {
            var ms = ToNumber(A(a, 0));
            return NewInstant(NumberToBigInt(ms) * 1_000_000);
        });
        Method(ctor, "fromEpochNanoseconds", 1, (_, a) => NewInstant(ToBigInt(A(a, 0))));
        Method(ctor, "compare", 2, (_, a) =>
        {
            var one = ToInstantNs(A(a, 0));
            var two = ToInstantNs(A(a, 1));
            return (double)one.CompareTo(two);
        });

        BigInteger Self(object t, string name) => This<JsTemporalInstant>(t, $"Temporal.Instant.prototype.{name}").Ns;
        Getter(p, "epochMilliseconds", "epochMilliseconds", t =>
        {
            var ns = Self(t, "epochMilliseconds");
            var ms = BigInteger.DivRem(ns, 1_000_000, out var rest);
            return (double)(rest.Sign < 0 ? ms - 1 : ms) + 0.0;
        });
        Getter(p, "epochNanoseconds", "epochNanoseconds", t => Self(t, "epochNanoseconds"));
        foreach (var (name, subtract) in new[] { ("add", false), ("subtract", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var ns = Self(t, name);
                var duration = ToDurationRecord(A(a, 0));
                if (subtract)
                {
                    duration = Negated(duration);
                }

                if (IsDateUnit(DefaultLargestUnit(duration)))
                {
                    throw RangeError("an Instant can only add or subtract hours and smaller units");
                }

                return NewInstant(ns + ToInternal(duration).Time);
            });
        }

        foreach (var (name, since) in new[] { ("until", false), ("since", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var ns = Self(t, name);
                var other = ToInstantNs(A(a, 0));
                var settings = DifferenceSettings(since, OptionsObject(A(a, 1)), "time", [], TemporalUnit.Nanosecond, TemporalUnit.Second);
                var time = RoundTimeDuration(other - ns, settings.Increment, settings.Smallest, settings.Mode);
                var result = FromInternal(new InternalDuration(default, time), settings.Largest);
                return NewDuration(since ? Negated(result) : result);
            });
        }

        Method(p, "round", 1, (t, a) =>
        {
            var ns = Self(t, "round");
            var roundTo = A(a, 0) switch
            {
                Undefined => throw TypeError("round requires an options object or a unit"),
                string s => StringOptions("smallestUnit", s),
                var other => OptionsObject(other),
            };
            var increment = RoundingIncrementOption(roundTo);
            var mode = RoundingModeOption(roundTo, RoundingMode.HalfExpand);
            var smallest = UnitOption(roundTo, "smallestUnit", required: true);
            ValidateUnit(smallest, "time");
            var maximum = 86_400_000_000_000.0 / UnitNanoseconds(smallest);
            ValidateIncrement(increment, maximum, true);
            return NewInstant(RoundToIncrementAsIfPositive(ns, new BigInteger(increment) * UnitNanoseconds(smallest), mode));
        });
        Method(p, "equals", 1, (t, a) => Self(t, "equals") == ToInstantNs(A(a, 0)));
        Method(p, "toString", 0, (t, a) =>
        {
            var ns = Self(t, "toString");
            var options = OptionsObject(A(a, 0));
            var digits = FractionalSecondDigitsOption(options);
            var mode = RoundingModeOption(options, RoundingMode.Trunc);
            var smallest = UnitOption(options, "smallestUnit");
            var timeZoneValue = Get(options, "timeZone");
            var precision = CheckToStringUnit(smallest, digits);
            var timeZone = timeZoneValue is Undefined ? null : ToTimeZoneIdentifier(timeZoneValue);
            var rounded = RoundToIncrementAsIfPositive(ns, new BigInteger(precision.Increment) * UnitNanoseconds(precision.Unit), mode);
            return InstantString(rounded, timeZone, precision.Precision);
        });
        ToLocaleStringLike(this, p, t => InstantString(Self(t, "toJSON"), null, null));
    }

    private static string InstantString(BigInteger ns, string? timeZone, int? precision)
    {
        var offset = timeZone is null ? 0 : OffsetNanosecondsFor(timeZone, ns);
        var (date, time) = FromEpochNanoseconds(ns + offset);
        var text = DateString(date) + "T" + TimeString(time, precision);
        if (timeZone is null)
        {
            return text + "Z";
        }

        var minutes = (long)RoundToIncrement(offset, 60_000_000_000L, RoundingMode.HalfExpand);
        return text + OffsetString(minutes, false);
    }

    private void SetUpTemporalNow(JsObject temporal)
    {
        var now = new JsObject(ObjectPrototype);
        temporal.DefineOwn("Now", new PropertySlot(now, PropertyFlags.Writable | PropertyFlags.Configurable));
        now.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Temporal.Now", PropertyFlags.Configurable));
        Method(now, "instant", 0, (_, _) => NewInstant(SystemEpochNanoseconds()));
        Method(now, "timeZoneId", 0, (_, _) => SystemTimeZoneIdentifier());

        (IsoDate Date, IsoTime Time) SystemDateTime(object timeZoneLike)
        {
            var timeZone = timeZoneLike is Undefined ? SystemTimeZoneIdentifier() : ToTimeZoneIdentifier(timeZoneLike);
            var ns = SystemEpochNanoseconds();
            return FromEpochNanoseconds(ns + OffsetNanosecondsFor(timeZone, ns));
        }

        Method(now, "plainDateTimeISO", 0, (_, a) =>
        {
            var (date, time) = SystemDateTime(A(a, 0));
            return NewPlainDateTime(date, time, "iso8601");
        });
        Method(now, "plainDateISO", 0, (_, a) => NewPlainDate(SystemDateTime(A(a, 0)).Date, "iso8601"));
        Method(now, "plainTimeISO", 0, (_, a) => NewPlainTime(SystemDateTime(A(a, 0)).Time));
    }
}
