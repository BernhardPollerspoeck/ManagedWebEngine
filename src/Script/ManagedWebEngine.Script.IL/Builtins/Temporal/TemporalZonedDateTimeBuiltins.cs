using System.Numerics;
using static ManagedWebEngine.Script.IL.Operations;
using static ManagedWebEngine.Script.IL.TemporalMath;

namespace ManagedWebEngine.Script.IL;

internal sealed class JsZonedDateTime(JsObject? prototype, BigInteger ns, string timeZone, string calendar) : JsObject(prototype)
{
    public readonly BigInteger Ns = ns;
    public readonly string TimeZone = timeZone;
    public readonly string Calendar = calendar;
}

/// <summary>
/// Temporal, part 2 (#1472): Temporal.ZonedDateTime and the time zone operations under it (possible instants of a wall-clock
/// time, disambiguation, offsets, start of day, transitions), the ZonedDateTime relativeTo of Duration and the conversions
/// of the other types to and from it. Named time zones come from the system's IANA data (TemporalTimeZones.cs): on Linux
/// the zone's TZif file and tzdata.zi (IanaTimeZones.cs), then TimeZoneInfo; the ISO 8601 calendar only.
/// </summary>
internal sealed partial class Realm
{
    private JsObject _zonedDateTimePrototype = null!;

    private JsZonedDateTime NewZonedDateTime(BigInteger ns, string timeZone, string calendar, JsObject? prototype = null) =>
        IsValidEpochNanoseconds(ns)
            ? new JsZonedDateTime(prototype ?? _zonedDateTimePrototype, ns, timeZone, calendar)
            : throw RangeError("instant outside the supported range");

    private static (IsoDate Date, IsoTime Time) LocalOf(JsZonedDateTime z) => DateTimeFor(z.TimeZone, z.Ns);

    private static string DisambiguationOption(JsObject options) =>
        StringOption(options, "disambiguation", ["compatible", "earlier", "later", "reject"], "compatible")!;

    private static string OffsetOption(JsObject options, string fallback) =>
        StringOption(options, "offset", ["prefer", "use", "ignore", "reject"], fallback)!;

    /// <summary>ParseTimeZoneIdentifier for the constructor: an offset of minute precision or an available name.</summary>
    private static string ParseTimeZoneIdentifier(object value)
    {
        if (value is not string s)
        {
            throw TypeError("time zone must be a string");
        }

        if (TemporalParser.TryOffsetOnly(s, false, out var offset))
        {
            return FormatOffsetIdentifier(offset);
        }

        return TemporalParser.IsTimeZoneName(s) && NamedTimeZone(s) is { } name ? name : throw RangeError($"Invalid time zone: {s}");
    }

    /// <summary>The offset nanoseconds of a string that ParseDateTimeUTCOffset accepts (validated when the field was read).</summary>
    private static long ParseOffset(string text)
    {
        TemporalParser.TryOffsetOnly(text, true, out var ns);
        return ns;
    }

    /// <summary>Whether an offset string has a seconds part ("+01:00:00" matches exactly, "+01:00" to the minute).</summary>
    private static bool OffsetHasSeconds(string text) =>
        text[1..].Split('.', ',')[0].Replace(":", string.Empty, StringComparison.Ordinal).Length > 4;

    private enum OffsetBehaviour
    {
        Option,
        Exact,
        Wall,
    }

    /// <summary>InterpretISODateTimeOffset; a null <paramref name="time"/> is the start of the day.</summary>
    private static BigInteger InterpretDateTimeOffset(IsoDate date, IsoTime? time, OffsetBehaviour behaviour, long offsetNs,
        string timeZone, string disambiguation, string offsetOption, bool matchMinutes)
    {
        if (time is not { } t)
        {
            return StartOfDay(timeZone, date);
        }

        if (behaviour == OffsetBehaviour.Wall || (behaviour == OffsetBehaviour.Option && offsetOption == "ignore"))
        {
            return EpochNanosecondsFor(timeZone, date, t, disambiguation);
        }

        if (behaviour == OffsetBehaviour.Exact || offsetOption == "use")
        {
            var (balancedDate, balancedTime) = FromEpochNanoseconds(EpochNanoseconds(date, t) - offsetNs);
            CheckDateTimeWithinLimits(balancedDate, balancedTime);

            var ns = EpochNanoseconds(balancedDate, balancedTime);
            return IsValidEpochNanoseconds(ns) ? ns : throw RangeError("instant outside the supported range");
        }

        if (Math.Abs(EpochDays(date)) > 100_000_000)
        {
            throw RangeError("date outside the supported range");
        }

        var utc = EpochNanoseconds(date, t);
        var possible = PossibleEpochNanoseconds(timeZone, date, t);
        foreach (var candidate in possible)
        {
            var candidateOffset = utc - candidate;
            if (candidateOffset == offsetNs)
            {
                return candidate;
            }

            if (matchMinutes && RoundToIncrement(candidateOffset, 60_000_000_000L, RoundingMode.HalfExpand) == offsetNs)
            {
                return candidate;
            }
        }

        if (offsetOption == "reject")
        {
            throw RangeError($"the offset {OffsetString(offsetNs, true)} is not valid for {DateString(date)}T{TimeString(t, null)} in {timeZone}");
        }

        return Disambiguate(possible, timeZone, date, t, disambiguation);
    }

    /// <summary>ToTemporalZonedDateTime.</summary>
    private JsZonedDateTime ToZonedDateTime(object item, object options)
    {
        string timeZone;
        string calendar;
        IsoDate date;
        IsoTime? time;
        OffsetBehaviour behaviour;
        long offsetNs = 0;
        var matchMinutes = false;
        string disambiguation;
        string offsetOption;
        if (item is JsObject o)
        {
            if (o is JsZonedDateTime z)
            {
                var zOptions = OptionsObject(options);
                DisambiguationOption(zOptions);
                OffsetOption(zOptions, "reject");
                OverflowReject(zOptions);
                return new JsZonedDateTime(_zonedDateTimePrototype, z.Ns, z.TimeZone, z.Calendar);
            }

            calendar = CalendarWithIsoDefault(o);
            var fields = PrepareFields(o, [.. DateTimeFieldNames, "offset", "timeZone"], false);
            timeZone = fields.TryGetValue("timeZone", out var tz) ? (string)tz : throw TypeError("a time zone is required");
            var opts = OptionsObject(options);
            disambiguation = DisambiguationOption(opts);
            offsetOption = OffsetOption(opts, "reject");
            var reject = OverflowReject(opts);
            date = DateFromFields(fields, reject);
            time = TimeFromFields(fields, reject);
            if (fields.TryGetValue("offset", out var offsetText))
            {
                behaviour = OffsetBehaviour.Option;
                offsetNs = ParseOffset((string)offsetText);
            }
            else
            {
                behaviour = OffsetBehaviour.Wall;
            }
        }
        else
        {
            var parsed = ParseOrThrow(RequireString(item), TemporalStringKind.Zoned);
            if (parsed.TimeZone is not { } annotation)
            {
                throw RangeError("a ZonedDateTime string needs a time zone annotation");
            }

            timeZone = ToTimeZoneIdentifier(annotation);
            calendar = CalendarOfParse(parsed);
            behaviour = parsed.Z ? OffsetBehaviour.Exact : parsed.OffsetText is null ? OffsetBehaviour.Wall : OffsetBehaviour.Option;
            if (parsed.OffsetText is { } text)
            {
                offsetNs = ParseOffset(text);
                matchMinutes = !OffsetHasSeconds(text);
            }

            var opts = OptionsObject(options);
            disambiguation = DisambiguationOption(opts);
            offsetOption = OffsetOption(opts, "reject");
            OverflowReject(opts);
            date = new IsoDate(parsed.Year, parsed.Month, parsed.Day);
            time = parsed.HasTime ? parsed.Time : null;
            if (!DateWithinLimits(date))
            {
                throw RangeError("date outside the supported range");
            }
        }

        var ns = InterpretDateTimeOffset(date, time, behaviour, offsetNs, timeZone, disambiguation, offsetOption, matchMinutes);
        return NewZonedDateTime(ns, timeZone, calendar);
    }

    /// <summary>The ZonedDateTime relativeTo of a property bag or a string, or null when it names no time zone.</summary>
    private JsZonedDateTime? ZonedRelativeTo(IsoDate date, IsoTime? time, string? timeZone, string calendar, OffsetBehaviour behaviour,
        long offsetNs, bool matchMinutes)
    {
        if (timeZone is null)
        {
            return null;
        }

        var ns = InterpretDateTimeOffset(date, time, behaviour, offsetNs, timeZone, "compatible", "reject", matchMinutes);
        return NewZonedDateTime(ns, timeZone, calendar);
    }

    /// <summary>AddZonedDateTime.</summary>
    private static BigInteger AddZoned(BigInteger ns, string timeZone, InternalDuration duration, bool reject)
    {
        if (duration.Date.Sign != 0)
        {
            var (date, time) = DateTimeFor(timeZone, ns);
            var added = AddDate(date, duration.Date, reject);
            CheckDateTimeWithinLimits(added, time);

            ns = EpochNanosecondsFor(timeZone, added, time, "compatible");
        }

        var result = ns + duration.Time;
        return IsValidEpochNanoseconds(result) ? result : throw RangeError("instant outside the supported range");
    }

    /// <summary>DifferenceZonedDateTime: the date part counted in wall-clock days of the zone, the rest exact.</summary>
    private static InternalDuration DifferenceZoned(BigInteger ns1, BigInteger ns2, string timeZone, TemporalUnit largestUnit)
    {
        if (ns1 == ns2)
        {
            return default;
        }

        var (startDate, startTime) = DateTimeFor(timeZone, ns1);
        var (endDate, endTime) = DateTimeFor(timeZone, ns2);
        if (CompareDate(startDate, endDate) == 0)
        {
            return new InternalDuration(default, ns2 - ns1);
        }

        var sign = ns2 < ns1 ? -1 : 1;
        var maxDayCorrection = sign == 1 ? 2 : 1;
        var dayCorrection = 0;
        var timeDuration = new BigInteger(endTime.TotalNanoseconds - startTime.TotalNanoseconds);
        if (timeDuration.Sign == -sign)
        {
            dayCorrection++;
        }

        var intermediateDate = endDate;
        var success = false;
        while (dayCorrection <= maxDayCorrection && !success)
        {
            intermediateDate = BalanceDate(endDate.Year, endDate.Month, endDate.Day - dayCorrection * sign);
            var intermediateNs = EpochNanosecondsFor(timeZone, intermediateDate, startTime, "compatible");
            timeDuration = ns2 - intermediateNs;
            if (sign != -timeDuration.Sign)
            {
                success = true;
            }

            dayCorrection++;
        }

        if (!success)
        {
            throw RangeError("the time zone's offsets do not allow this difference");
        }

        var dateDifference = DateUntil(startDate, intermediateDate, Larger(largestUnit, TemporalUnit.Day));
        return new InternalDuration(dateDifference, timeDuration);
    }

    private static Func<IsoDate, IsoTime, BigInteger> ZoneEpoch(string timeZone) =>
        (date, time) => EpochNanosecondsFor(timeZone, date, time, "compatible");

    /// <summary>DifferenceZonedDateTimeWithRounding.</summary>
    private static InternalDuration DifferenceZonedWithRounding(BigInteger ns1, BigInteger ns2, string timeZone, TemporalUnit largestUnit,
        double increment, TemporalUnit smallestUnit, RoundingMode mode)
    {
        if (!IsDateUnit(largestUnit))
        {
            return new InternalDuration(default, RoundTimeDuration(ns2 - ns1, increment, smallestUnit, mode));
        }

        var difference = DifferenceZoned(ns1, ns2, timeZone, largestUnit);
        if (smallestUnit == TemporalUnit.Nanosecond && increment == 1)
        {
            return difference;
        }

        var (date, time) = DateTimeFor(timeZone, ns1);
        return RoundRelative(difference, ns2, date, time, largestUnit, increment, smallestUnit, mode, ZoneEpoch(timeZone));
    }

    /// <summary>DifferenceZonedDateTimeWithTotal.</summary>
    private static double DifferenceZonedWithTotal(BigInteger ns1, BigInteger ns2, string timeZone, TemporalUnit unit)
    {
        if (!IsDateUnit(unit))
        {
            return TotalTimeDuration(ns2 - ns1, unit);
        }

        var difference = DifferenceZoned(ns1, ns2, timeZone, unit);
        var (date, time) = DateTimeFor(timeZone, ns1);
        return TotalRelative(difference, ns2, date, time, unit, ZoneEpoch(timeZone));
    }

    private void SetUpZonedDateTime(JsObject temporal)
    {
        var p = _zonedDateTimePrototype = new JsObject(ObjectPrototype);
        var ctor = TemporalConstructor(temporal, "ZonedDateTime", 2, p, (a, nt) =>
        {
            var ns = ToBigInt(A(a, 0));
            if (!IsValidEpochNanoseconds(ns))
            {
                throw RangeError("instant outside the supported range");
            }

            var timeZone = ParseTimeZoneIdentifier(A(a, 1));
            var calendar = ConstructorCalendar(A(a, 2));
            return NewZonedDateTime(ns, timeZone, calendar, PrototypeFrom(nt, _zonedDateTimePrototype));
        });
        Method(ctor, "from", 1, (_, a) => ToZonedDateTime(A(a, 0), A(a, 1)));
        Method(ctor, "compare", 2, (_, a) =>
        {
            var one = ToZonedDateTime(A(a, 0), Undefined.Value);
            var two = ToZonedDateTime(A(a, 1), Undefined.Value);
            return (double)one.Ns.CompareTo(two.Ns);
        });

        JsZonedDateTime Self(object t, string name) => This<JsZonedDateTime>(t, $"Temporal.ZonedDateTime.prototype.{name}");
        CalendarGetters<JsZonedDateTime>(p, "ZonedDateTime", z => LocalOf(z).Date, z => z.Calendar, true, true);
        TimeGetters(p, t => LocalOf(Self(t, "time")).Time);
        Getter(p, "timeZoneId", "timeZoneId", t => Self(t, "timeZoneId").TimeZone);
        Getter(p, "epochMilliseconds", "epochMilliseconds", t =>
        {
            var ms = BigInteger.DivRem(Self(t, "epochMilliseconds").Ns, 1_000_000, out var rest);
            return (double)(rest.Sign < 0 ? ms - 1 : ms) + 0.0;
        });
        Getter(p, "epochNanoseconds", "epochNanoseconds", t => Self(t, "epochNanoseconds").Ns);
        Getter(p, "offsetNanoseconds", "offsetNanoseconds", t =>
        {
            var self = Self(t, "offsetNanoseconds");
            return (double)OffsetNanosecondsFor(self.TimeZone, self.Ns);
        });
        Getter(p, "offset", "offset", t =>
        {
            var self = Self(t, "offset");
            return OffsetString(OffsetNanosecondsFor(self.TimeZone, self.Ns), true);
        });
        Getter(p, "hoursInDay", "hoursInDay", t =>
        {
            var self = Self(t, "hoursInDay");
            var today = LocalOf(self).Date;
            var tomorrow = BalanceDate(today.Year, today.Month, today.Day + 1);
            var start = StartOfDay(self.TimeZone, today);
            var end = StartOfDay(self.TimeZone, tomorrow);
            return TotalTimeDuration(end - start, TemporalUnit.Hour);
        });
        Method(p, "toInstant", 0, (t, _) => NewInstant(Self(t, "toInstant").Ns));
        Method(p, "toPlainDate", 0, (t, _) =>
        {
            var self = Self(t, "toPlainDate");
            return NewPlainDate(LocalOf(self).Date, self.Calendar);
        });
        Method(p, "toPlainTime", 0, (t, _) => NewPlainTime(LocalOf(Self(t, "toPlainTime")).Time));
        Method(p, "toPlainDateTime", 0, (t, _) =>
        {
            var self = Self(t, "toPlainDateTime");
            var (date, time) = LocalOf(self);
            return NewPlainDateTime(date, time, self.Calendar);
        });
        Method(p, "startOfDay", 0, (t, _) =>
        {
            var self = Self(t, "startOfDay");
            return NewZonedDateTime(StartOfDay(self.TimeZone, LocalOf(self).Date), self.TimeZone, self.Calendar);
        });
        Method(p, "withTimeZone", 1, (t, a) =>
        {
            var self = Self(t, "withTimeZone");
            return NewZonedDateTime(self.Ns, ToTimeZoneIdentifier(A(a, 0)), self.Calendar);
        });
        Method(p, "withCalendar", 1, (t, a) =>
        {
            var self = Self(t, "withCalendar");
            if (A(a, 0) is Undefined)
            {
                throw TypeError("a calendar is required");
            }

            return NewZonedDateTime(self.Ns, self.TimeZone, ToCalendarIdentifier(A(a, 0)));
        });
        Method(p, "withPlainTime", 0, (t, a) =>
        {
            var self = Self(t, "withPlainTime");
            var date = LocalOf(self).Date;
            var ns = A(a, 0) is Undefined
                ? StartOfDay(self.TimeZone, date)
                : EpochNanosecondsFor(self.TimeZone, date, ToPlainTime(A(a, 0), Undefined.Value).Time, "compatible");
            return NewZonedDateTime(ns, self.TimeZone, self.Calendar);
        });
        Method(p, "with", 1, (t, a) =>
        {
            var self = Self(t, "with");
            var like = PartialTemporalObject(A(a, 0));
            var (date, time) = LocalOf(self);
            var offsetNs = OffsetNanosecondsFor(self.TimeZone, self.Ns);
            var fields = DateToFields(date, "date");
            AddTimeFields(fields, time);
            fields["offset"] = OffsetString(offsetNs, true);
            var partial = PrepareFields(like, [.. DateTimeFieldNames, "offset"], true);
            var merged = MergeFields(fields, partial);
            var options = OptionsObject(A(a, 1));
            var disambiguation = DisambiguationOption(options);
            var offsetOption = OffsetOption(options, "prefer");
            var reject = OverflowReject(options);
            var newDate = DateFromFields(merged, reject);
            var newTime = TimeFromFields(merged, reject);
            var newOffset = ParseOffset((string)merged["offset"]);
            var ns = InterpretDateTimeOffset(newDate, newTime, OffsetBehaviour.Option, newOffset, self.TimeZone, disambiguation,
                offsetOption, false);
            return NewZonedDateTime(ns, self.TimeZone, self.Calendar);
        });
        foreach (var (name, subtract) in new[] { ("add", false), ("subtract", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var self = Self(t, name);
                var duration = ToDurationRecord(A(a, 0));
                if (subtract)
                {
                    duration = Negated(duration);
                }

                var reject = OverflowReject(OptionsObject(A(a, 1)));
                return NewZonedDateTime(AddZoned(self.Ns, self.TimeZone, ToInternal(duration), reject), self.TimeZone, self.Calendar);
            });
        }

        foreach (var (name, since) in new[] { ("until", false), ("since", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var self = Self(t, name);
                var other = ToZonedDateTime(A(a, 0), Undefined.Value);
                CheckSameCalendar(self.Calendar, other.Calendar);
                var settings = DifferenceSettings(since, OptionsObject(A(a, 1)), "datetime", [], TemporalUnit.Nanosecond, TemporalUnit.Hour);
                double[] result;
                if (!IsDateUnit(settings.Largest))
                {
                    var time = RoundTimeDuration(other.Ns - self.Ns, settings.Increment, settings.Smallest, settings.Mode);
                    result = FromInternal(new InternalDuration(default, time), settings.Largest);
                }
                else
                {
                    if (!TimeZoneEquals(self.TimeZone, other.TimeZone))
                    {
                        throw RangeError("differences in days or larger units need the same time zone");
                    }

                    if (self.Ns == other.Ns)
                    {
                        return NewDuration(new double[10]);
                    }

                    var duration = DifferenceZonedWithRounding(self.Ns, other.Ns, self.TimeZone, settings.Largest, settings.Increment,
                        settings.Smallest, settings.Mode);
                    result = FromInternal(duration, TemporalUnit.Hour);
                }

                return NewDuration(since ? Negated(result) : result);
            });
        }

        Method(p, "round", 1, (t, a) =>
        {
            var self = Self(t, "round");
            var roundTo = RoundToOptions(A(a, 0), "round", "smallestUnit");
            var increment = RoundingIncrementOption(roundTo);
            var mode = RoundingModeOption(roundTo, RoundingMode.HalfExpand);
            var smallest = UnitOption(roundTo, "smallestUnit", required: true);
            ValidateUnit(smallest, "time", TemporalUnit.Day);
            if (smallest == TemporalUnit.Day)
            {
                ValidateIncrement(increment, 1, true);
            }
            else
            {
                ValidateIncrement(increment, MaximumIncrement(smallest)!.Value, false);
            }

            if (smallest == TemporalUnit.Nanosecond && increment == 1)
            {
                return NewZonedDateTime(self.Ns, self.TimeZone, self.Calendar);
            }

            var (date, time) = LocalOf(self);
            BigInteger ns;
            if (smallest == TemporalUnit.Day)
            {
                var start = StartOfDay(self.TimeZone, date);
                var end = StartOfDay(self.TimeZone, BalanceDate(date.Year, date.Month, date.Day + 1));
                ns = RoundToIncrementAsIfPositive(self.Ns - start, end - start, mode) + start;
            }
            else
            {
                var (roundedTime, days) = RoundTime(time, increment, smallest, mode);
                var roundedDate = BalanceDate(date.Year, date.Month, date.Day + days);
                var offsetNs = OffsetNanosecondsFor(self.TimeZone, self.Ns);
                ns = InterpretDateTimeOffset(roundedDate, roundedTime, OffsetBehaviour.Option, offsetNs, self.TimeZone, "compatible",
                    "prefer", false);
            }

            return NewZonedDateTime(ns, self.TimeZone, self.Calendar);
        });
        Method(p, "equals", 1, (t, a) =>
        {
            var self = Self(t, "equals");
            var other = ToZonedDateTime(A(a, 0), Undefined.Value);
            return self.Ns == other.Ns && TimeZoneEquals(self.TimeZone, other.TimeZone) && self.Calendar == other.Calendar;
        });
        Method(p, "getTimeZoneTransition", 1, (t, a) =>
        {
            var self = Self(t, "getTimeZoneTransition");
            var directionParam = A(a, 0);
            if (directionParam is Undefined)
            {
                throw TypeError("a direction is required");
            }

            var options = directionParam is string s ? StringOptions("direction", s) : OptionsObject(directionParam);
            var direction = StringOption(options, "direction", ["next", "previous"], null)
                ?? throw RangeError("direction must be next or previous");
            var transition = TimeZoneTransition(self.TimeZone, self.Ns, direction == "next");
            return transition is { } ns ? NewZonedDateTime(ns, self.TimeZone, self.Calendar) : null!;
        });
        Method(p, "toString", 0, (t, a) =>
        {
            var self = Self(t, "toString");
            var options = OptionsObject(A(a, 0));
            var show = ShowCalendarOption(options);
            var digits = FractionalSecondDigitsOption(options);
            var showOffset = StringOption(options, "offset", ["auto", "never"], "auto")!;
            var mode = RoundingModeOption(options, RoundingMode.Trunc);
            var smallest = UnitOption(options, "smallestUnit");
            var showTimeZone = StringOption(options, "timeZoneName", ["auto", "never", "critical"], "auto")!;
            var precision = CheckToStringUnit(smallest, digits);
            return ZonedString(self, precision.Precision, show, showTimeZone, showOffset,
                new BigInteger(precision.Increment) * UnitNanoseconds(precision.Unit), mode);
        });
        ToLocaleStringAndJson(this, p, t => ZonedString(Self(t, "toJSON"), null, "auto", "auto", "auto", 1, RoundingMode.Trunc));
    }

    /// <summary>TemporalZonedDateTimeToString.</summary>
    private static string ZonedString(JsZonedDateTime z, int? precision, string showCalendar, string showTimeZone, string showOffset,
        BigInteger increment, RoundingMode mode)
    {
        var ns = RoundToIncrementAsIfPositive(z.Ns, increment, mode);
        var offsetNs = OffsetNanosecondsFor(z.TimeZone, ns);
        var (date, time) = FromEpochNanoseconds(ns + offsetNs);
        var text = DateString(date) + "T" + TimeString(time, precision);
        if (showOffset != "never")
        {
            text += OffsetString((long)RoundToIncrement(offsetNs, 60_000_000_000L, RoundingMode.HalfExpand), false);
        }

        if (showTimeZone != "never")
        {
            text += "[" + (showTimeZone == "critical" ? "!" : string.Empty) + z.TimeZone + "]";
        }

        return text + CalendarAnnotation(z.Calendar, showCalendar);
    }

    /// <summary>The toZonedDateTime of PlainDate: a time zone, or an object with timeZone and plainTime.</summary>
    private JsZonedDateTime PlainDateToZoned(JsPlainDate self, object item)
    {
        string timeZone;
        object plainTime = Undefined.Value;
        if (item is JsObject o && o is not JsZonedDateTime)
        {
            var timeZoneLike = Get(o, "timeZone");
            if (timeZoneLike is Undefined)
            {
                timeZone = ToTimeZoneIdentifier(item);
            }
            else
            {
                timeZone = ToTimeZoneIdentifier(timeZoneLike);
                plainTime = Get(o, "plainTime");
            }
        }
        else
        {
            timeZone = ToTimeZoneIdentifier(item);
        }

        BigInteger ns;
        if (plainTime is Undefined)
        {
            ns = StartOfDay(timeZone, self.Date);
        }
        else
        {
            var time = ToPlainTime(plainTime, Undefined.Value).Time;
            CheckDateTimeWithinLimits(self.Date, time);

            ns = EpochNanosecondsFor(timeZone, self.Date, time, "compatible");
        }

        return NewZonedDateTime(ns, timeZone, self.Calendar);
    }
}
