using System.Numerics;
using static ManagedWebEngine.Script.IL.Operations;
using static ManagedWebEngine.Script.IL.TemporalMath;

namespace ManagedWebEngine.Script.IL;

/// <summary>Temporal.PlainDate, PlainTime, PlainDateTime, PlainYearMonth and PlainMonthDay in the ISO 8601 calendar (#1471).</summary>
internal sealed partial class Realm
{
    private static IsoDate ConstructorDate(object year, object month, object day)
    {
        var y = ToIntegerWithTruncation(year);
        var m = ToIntegerWithTruncation(month);
        var d = ToIntegerWithTruncation(day);
        return (y, m, d) switch
        {
            _ when !IsValidDate(y, m, d) => throw RangeError("invalid ISO date"),
            _ => new IsoDate((long)y, (int)m, (int)d),
        };
    }

    private static string ConstructorCalendar(object value) =>
        value switch
        {
            Undefined => "iso8601",
            string s => CanonicalizeCalendar(s),
            _ => throw TypeError("calendar must be a string"),
        };

    private static IsoTime ConstructorTime(object[] a, int start)
    {
        var v = new double[6];
        for (var i = 0; i < 6; i++)
        {
            v[i] = A(a, start + i) is Undefined ? 0 : ToIntegerWithTruncation(A(a, start + i));
        }

        return IsValidTime(v[0], v[1], v[2], v[3], v[4], v[5])
            ? new IsoTime((int)v[0], (int)v[1], (int)v[2], (int)v[3], (int)v[4], (int)v[5])
            : throw RangeError("invalid time");
    }

    private static void CheckSameCalendar(string a, string b)
    {
        if (a != b)
        {
            throw RangeError("calendars must be the same");
        }
    }

    private static double[] DateDifferenceResult(InternalDuration duration, bool since)
    {
        var result = FromInternal(duration, TemporalUnit.Day);
        return since ? Negated(result) : result;
    }

    private void SetUpPlainDate(JsObject temporal)
    {
        var p = _plainDatePrototype = new JsObject(ObjectPrototype);
        var ctor = TemporalConstructor(temporal, "PlainDate", 3, p, (a, nt) =>
        {
            var y = ToIntegerWithTruncation(A(a, 0));
            var m = ToIntegerWithTruncation(A(a, 1));
            var d = ToIntegerWithTruncation(A(a, 2));
            var calendar = ConstructorCalendar(A(a, 3));
            if (!IsValidDate(y, m, d))
            {
                throw RangeError("invalid ISO date");
            }

            return NewPlainDate(new IsoDate((long)y, (int)m, (int)d), calendar, PrototypeFrom(nt, _plainDatePrototype));
        });
        Method(ctor, "from", 1, (_, a) => ToPlainDate(A(a, 0), A(a, 1)));
        Method(ctor, "compare", 2, (_, a) =>
        {
            var one = ToPlainDate(A(a, 0), Undefined.Value);
            var two = ToPlainDate(A(a, 1), Undefined.Value);
            return (double)CompareDate(one.Date, two.Date);
        });

        JsPlainDate Self(object t, string name) => This<JsPlainDate>(t, $"Temporal.PlainDate.prototype.{name}");
        CalendarGetters<JsPlainDate>(p, "PlainDate", d => d.Date, d => d.Calendar, true, true);
        Method(p, "toPlainYearMonth", 0, (t, _) =>
        {
            var self = Self(t, "toPlainYearMonth");
            return NewPlainYearMonth(YearMonthFromFields(DateToFields(self.Date, "year-month"), false), self.Calendar);
        });
        Method(p, "toPlainMonthDay", 0, (t, _) =>
        {
            var self = Self(t, "toPlainMonthDay");
            return NewPlainMonthDay(MonthDayFromFields(DateToFields(self.Date, "month-day"), false), self.Calendar);
        });
        Method(p, "toPlainDateTime", 0, (t, a) =>
        {
            var self = Self(t, "toPlainDateTime");
            return NewPlainDateTime(self.Date, TimeOrMidnight(A(a, 0)), self.Calendar);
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

                var dateDuration = DateDurationWithoutTime(duration);
                var reject = OverflowReject(OptionsObject(A(a, 1)));
                return NewPlainDate(AddDate(self.Date, dateDuration, reject), self.Calendar);
            });
        }

        Method(p, "with", 1, (t, a) =>
        {
            var self = Self(t, "with");
            var like = PartialTemporalObject(A(a, 0));
            var fields = DateToFields(self.Date, "date");
            var partial = PrepareFields(like, DateFieldNames, true);
            var merged = MergeFields(fields, partial);
            var reject = OverflowReject(OptionsObject(A(a, 1)));
            return NewPlainDate(DateFromFields(merged, reject), self.Calendar);
        });
        Method(p, "withCalendar", 1, (t, a) =>
        {
            var self = Self(t, "withCalendar");
            if (A(a, 0) is Undefined)
            {
                throw TypeError("a calendar is required");
            }

            return NewPlainDate(self.Date, ToCalendarIdentifier(A(a, 0)));
        });
        foreach (var (name, since) in new[] { ("until", false), ("since", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var self = Self(t, name);
                var other = ToPlainDate(A(a, 0), Undefined.Value);
                CheckSameCalendar(self.Calendar, other.Calendar);
                var settings = DifferenceSettings(since, OptionsObject(A(a, 1)), "date", [], TemporalUnit.Day, TemporalUnit.Day);
                if (CompareDate(self.Date, other.Date) == 0)
                {
                    return NewDuration(new double[10]);
                }

                var duration = new InternalDuration(DateUntil(self.Date, other.Date, settings.Largest), 0);
                if (settings.Smallest != TemporalUnit.Day || settings.Increment != 1)
                {
                    duration = RoundRelative(duration, EpochNanoseconds(other.Date, IsoTime.Midnight), self.Date, IsoTime.Midnight,
                        settings.Largest, settings.Increment, settings.Smallest, settings.Mode);
                }

                return NewDuration(DateDifferenceResult(duration, since));
            });
        }

        Method(p, "equals", 1, (t, a) =>
        {
            var self = Self(t, "equals");
            var other = ToPlainDate(A(a, 0), Undefined.Value);
            return CompareDate(self.Date, other.Date) == 0 && self.Calendar == other.Calendar;
        });
        Method(p, "toString", 0, (t, a) =>
        {
            var self = Self(t, "toString");
            var show = ShowCalendarOption(OptionsObject(A(a, 0)));
            return DateString(self.Date) + CalendarAnnotation(self.Calendar, show);
        });
        ToLocaleStringLike(this, p, t =>
        {
            var self = Self(t, "toJSON");
            return DateString(self.Date) + CalendarAnnotation(self.Calendar, "auto");
        });
    }

    private void SetUpPlainTime(JsObject temporal)
    {
        var p = _plainTimePrototype = new JsObject(ObjectPrototype);
        var ctor = TemporalConstructor(temporal, "PlainTime", 0, p, (a, nt) => NewPlainTime(ConstructorTime(a, 0), PrototypeFrom(nt, _plainTimePrototype)));
        Method(ctor, "from", 1, (_, a) => ToPlainTime(A(a, 0), A(a, 1)));
        Method(ctor, "compare", 2, (_, a) =>
        {
            var one = ToPlainTime(A(a, 0), Undefined.Value);
            var two = ToPlainTime(A(a, 1), Undefined.Value);
            return (double)one.Time.TotalNanoseconds.CompareTo(two.Time.TotalNanoseconds);
        });

        IsoTime Self(object t, string name) => This<JsPlainTime>(t, $"Temporal.PlainTime.prototype.{name}").Time;
        TimeGetters(p, t => Self(t, "time"));
        foreach (var (name, subtract) in new[] { ("add", false), ("subtract", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var time = Self(t, name);
                var duration = ToDurationRecord(A(a, 0));
                if (subtract)
                {
                    duration = Negated(duration);
                }

                var ns = (time.TotalNanoseconds + ToInternal(duration).Time) % NsPerDay;
                if (ns.Sign < 0)
                {
                    ns += NsPerDay;
                }

                return NewPlainTime(IsoTime.FromNanoseconds((long)ns));
            });
        }

        Method(p, "with", 1, (t, a) =>
        {
            var time = Self(t, "with");
            var like = PartialTemporalObject(A(a, 0));
            var partial = PrepareFields(like, TimeFieldNames, true);
            var fields = new Dictionary<string, object>();
            AddTimeFields(fields, time);
            var merged = MergeFields(fields, partial);
            var reject = OverflowReject(OptionsObject(A(a, 1)));
            return NewPlainTime(TimeFromFields(merged, reject));
        });
        foreach (var (name, since) in new[] { ("until", false), ("since", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var time = Self(t, name);
                var other = ToPlainTime(A(a, 0), Undefined.Value);
                var settings = DifferenceSettings(since, OptionsObject(A(a, 1)), "time", [], TemporalUnit.Nanosecond, TemporalUnit.Hour);
                var diff = RoundTimeDuration(other.Time.TotalNanoseconds - time.TotalNanoseconds, settings.Increment, settings.Smallest, settings.Mode);
                var result = FromInternal(new InternalDuration(default, diff), settings.Largest);
                return NewDuration(since ? Negated(result) : result);
            });
        }

        Method(p, "round", 1, (t, a) =>
        {
            var time = Self(t, "round");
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
            ValidateIncrement(increment, MaximumIncrement(smallest)!.Value, false);
            return NewPlainTime(RoundTime(time, increment, smallest, mode).Time);
        });
        Method(p, "equals", 1, (t, a) => Self(t, "equals") == ToPlainTime(A(a, 0), Undefined.Value).Time);
        Method(p, "toString", 0, (t, a) =>
        {
            var time = Self(t, "toString");
            var (precision, mode) = ToStringPrecision(OptionsObject(A(a, 0)));
            return TimeString(RoundTime(time, precision.Increment, precision.Unit, mode).Time, precision.Precision);
        });
        ToLocaleStringLike(this, p, t => TimeString(Self(t, "toJSON"), null));
    }

    private void TimeGetters(JsObject p, Func<object, IsoTime> time)
    {
        Getter(p, "hour", "hour", t => (double)time(t).Hour);
        Getter(p, "minute", "minute", t => (double)time(t).Minute);
        Getter(p, "second", "second", t => (double)time(t).Second);
        Getter(p, "millisecond", "millisecond", t => (double)time(t).Millisecond);
        Getter(p, "microsecond", "microsecond", t => (double)time(t).Microsecond);
        Getter(p, "nanosecond", "nanosecond", t => (double)time(t).Nanosecond);
    }

    /// <summary>RoundTime: the rounded time and the days it carried over.</summary>
    private static (IsoTime Time, long Days) RoundTime(IsoTime time, double increment, TemporalUnit unit, RoundingMode mode)
    {
        var rounded = RoundToIncrement(time.TotalNanoseconds, new BigInteger(increment) * UnitNanoseconds(unit), mode);
        var days = (long)BigInteger.Divide(rounded, NsPerDay);
        return (IsoTime.FromNanoseconds((long)(rounded - days * NsPerDay)), days);
    }

    private void SetUpPlainDateTime(JsObject temporal)
    {
        var p = _plainDateTimePrototype = new JsObject(ObjectPrototype);
        var ctor = TemporalConstructor(temporal, "PlainDateTime", 3, p, (a, nt) =>
        {
            var y = ToIntegerWithTruncation(A(a, 0));
            var m = ToIntegerWithTruncation(A(a, 1));
            var d = ToIntegerWithTruncation(A(a, 2));
            var v = new double[6];
            for (var i = 0; i < 6; i++)
            {
                v[i] = A(a, 3 + i) is Undefined ? 0 : ToIntegerWithTruncation(A(a, 3 + i));
            }

            var calendar = ConstructorCalendar(A(a, 9));
            if (!IsValidDate(y, m, d))
            {
                throw RangeError("invalid ISO date");
            }

            if (!IsValidTime(v[0], v[1], v[2], v[3], v[4], v[5]))
            {
                throw RangeError("invalid time");
            }

            var time = new IsoTime((int)v[0], (int)v[1], (int)v[2], (int)v[3], (int)v[4], (int)v[5]);
            return NewPlainDateTime(new IsoDate((long)y, (int)m, (int)d), time, calendar, PrototypeFrom(nt, _plainDateTimePrototype));
        });
        Method(ctor, "from", 1, (_, a) => ToPlainDateTime(A(a, 0), A(a, 1)));
        Method(ctor, "compare", 2, (_, a) =>
        {
            var one = ToPlainDateTime(A(a, 0), Undefined.Value);
            var two = ToPlainDateTime(A(a, 1), Undefined.Value);
            return (double)CompareDateTime(one.Date, one.Time, two.Date, two.Time);
        });

        JsPlainDateTime Self(object t, string name) => This<JsPlainDateTime>(t, $"Temporal.PlainDateTime.prototype.{name}");
        CalendarGetters<JsPlainDateTime>(p, "PlainDateTime", d => d.Date, d => d.Calendar, true, true);
        TimeGetters(p, t => Self(t, "time").Time);
        Method(p, "toPlainDate", 0, (t, _) =>
        {
            var self = Self(t, "toPlainDate");
            return NewPlainDate(self.Date, self.Calendar);
        });
        Method(p, "toPlainTime", 0, (t, _) => NewPlainTime(Self(t, "toPlainTime").Time));
        Method(p, "withPlainTime", 0, (t, a) =>
        {
            var self = Self(t, "withPlainTime");
            return NewPlainDateTime(self.Date, TimeOrMidnight(A(a, 0)), self.Calendar);
        });
        Method(p, "withCalendar", 1, (t, a) =>
        {
            var self = Self(t, "withCalendar");
            if (A(a, 0) is Undefined)
            {
                throw TypeError("a calendar is required");
            }

            return NewPlainDateTime(self.Date, self.Time, ToCalendarIdentifier(A(a, 0)));
        });
        Method(p, "with", 1, (t, a) =>
        {
            var self = Self(t, "with");
            var like = PartialTemporalObject(A(a, 0));
            var fields = DateToFields(self.Date, "date");
            AddTimeFields(fields, self.Time);
            var partial = PrepareFields(like, DateTimeFieldNames, true);
            var merged = MergeFields(fields, partial);
            var reject = OverflowReject(OptionsObject(A(a, 1)));
            return NewPlainDateTime(DateFromFields(merged, reject), TimeFromFields(merged, reject), self.Calendar);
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
                var internalDuration = ToInternalWith24HourDays(duration);
                var total = self.Time.TotalNanoseconds + internalDuration.Time;
                var days = BigInteger.DivRem(total, NsPerDay, out var rest);
                if (rest.Sign < 0)
                {
                    days -= 1;
                    rest += NsPerDay;
                }

                var dateDuration = internalDuration.Date with { Days = (double)days };
                CheckDateDuration(dateDuration);
                var date = AddDate(self.Date, dateDuration, reject);
                return NewPlainDateTime(date, IsoTime.FromNanoseconds((long)rest), self.Calendar);
            });
        }

        foreach (var (name, since) in new[] { ("until", false), ("since", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var self = Self(t, name);
                var other = ToPlainDateTime(A(a, 0), Undefined.Value);
                CheckSameCalendar(self.Calendar, other.Calendar);
                var settings = DifferenceSettings(since, OptionsObject(A(a, 1)), "datetime", [], TemporalUnit.Nanosecond, TemporalUnit.Day);
                if (CompareDateTime(self.Date, self.Time, other.Date, other.Time) == 0)
                {
                    return NewDuration(new double[10]);
                }

                var duration = DifferenceDateTimeWithRounding(self.Date, self.Time, other.Date, other.Time, settings.Largest,
                    settings.Increment, settings.Smallest, settings.Mode);
                var result = FromInternal(duration, settings.Largest);
                return NewDuration(since ? Negated(result) : result);
            });
        }

        Method(p, "round", 1, (t, a) =>
        {
            var self = Self(t, "round");
            var roundTo = A(a, 0) switch
            {
                Undefined => throw TypeError("round requires an options object or a unit"),
                string s => StringOptions("smallestUnit", s),
                var other => OptionsObject(other),
            };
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

            var (time, days) = RoundTime(self.Time, increment, smallest, mode);
            var date = BalanceDate(self.Date.Year, self.Date.Month, self.Date.Day + days);
            return NewPlainDateTime(date, time, self.Calendar);
        });
        Method(p, "equals", 1, (t, a) =>
        {
            var self = Self(t, "equals");
            var other = ToPlainDateTime(A(a, 0), Undefined.Value);
            return CompareDateTime(self.Date, self.Time, other.Date, other.Time) == 0 && self.Calendar == other.Calendar;
        });
        Method(p, "toString", 0, (t, a) =>
        {
            var self = Self(t, "toString");
            var options = OptionsObject(A(a, 0));
            var show = ShowCalendarOption(options);
            var (precision, mode) = ToStringPrecision(options);
            var (time, days) = RoundTime(self.Time, precision.Increment, precision.Unit, mode);
            var date = BalanceDate(self.Date.Year, self.Date.Month, self.Date.Day + days);
            if (!DateTimeWithinLimits(date, time))
            {
                throw RangeError("date-time outside the supported range");
            }

            return DateString(date) + "T" + TimeString(time, precision.Precision) + CalendarAnnotation(self.Calendar, show);
        });
        ToLocaleStringLike(this, p, t =>
        {
            var self = Self(t, "toJSON");
            return DateString(self.Date) + "T" + TimeString(self.Time, null) + CalendarAnnotation(self.Calendar, "auto");
        });
    }

    private static string YearMonthString(JsPlainYearMonth ym, string show)
    {
        var text = $"{PadYear(ym.Date.Year)}-{ym.Date.Month:D2}";
        if (show is "always" or "critical" || ym.Calendar != "iso8601")
        {
            text += $"-{ym.Date.Day:D2}";
        }

        return text + CalendarAnnotation(ym.Calendar, show);
    }

    private static string MonthDayString(JsPlainMonthDay md, string show)
    {
        var text = $"{md.Date.Month:D2}-{md.Date.Day:D2}";
        if (show is "always" or "critical" || md.Calendar != "iso8601")
        {
            text = PadYear(md.Date.Year) + "-" + text;
        }

        return text + CalendarAnnotation(md.Calendar, show);
    }

    private void SetUpPlainYearMonth(JsObject temporal)
    {
        var p = _plainYearMonthPrototype = new JsObject(ObjectPrototype);
        var ctor = TemporalConstructor(temporal, "PlainYearMonth", 2, p, (a, nt) =>
        {
            var y = ToIntegerWithTruncation(A(a, 0));
            var m = ToIntegerWithTruncation(A(a, 1));
            var calendar = ConstructorCalendar(A(a, 2));
            var day = A(a, 3) is Undefined ? 1 : ToIntegerWithTruncation(A(a, 3));
            if (!IsValidDate(y, m, day))
            {
                throw RangeError("invalid ISO date");
            }

            return NewPlainYearMonth(new IsoDate((long)y, (int)m, (int)day), calendar, PrototypeFrom(nt, _plainYearMonthPrototype));
        });
        Method(ctor, "from", 1, (_, a) => ToPlainYearMonth(A(a, 0), A(a, 1)));
        Method(ctor, "compare", 2, (_, a) =>
        {
            var one = ToPlainYearMonth(A(a, 0), Undefined.Value);
            var two = ToPlainYearMonth(A(a, 1), Undefined.Value);
            return (double)CompareDate(one.Date, two.Date);
        });

        JsPlainYearMonth Self(object t, string name) => This<JsPlainYearMonth>(t, $"Temporal.PlainYearMonth.prototype.{name}");
        CalendarGetters<JsPlainYearMonth>(p, "PlainYearMonth", d => d.Date, d => d.Calendar, true, false);
        Method(p, "with", 1, (t, a) =>
        {
            var self = Self(t, "with");
            var like = PartialTemporalObject(A(a, 0));
            var fields = DateToFields(self.Date, "year-month");
            var partial = PrepareFields(like, ["year", "month", "monthCode"], true);
            var merged = MergeFields(fields, partial);
            var reject = OverflowReject(OptionsObject(A(a, 1)));
            return NewPlainYearMonth(YearMonthFromFields(merged, reject), self.Calendar);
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

                OverflowReject(OptionsObject(A(a, 1)));
                if (DurationSign(duration) != 0 && DefaultLargestUnit(duration) > TemporalUnit.Month)
                {
                    throw RangeError("a PlainYearMonth can only add or subtract years and months");
                }

                var fields = DateToFields(self.Date, "year-month");
                fields["day"] = 1.0;
                DateFromFields(fields, false);

                // The ISO calendar: years and months move the year and month; the overflow option has nothing to constrain.
                var dateDuration = DateDurationWithoutTime(duration);
                var added = BalanceYearMonth(self.Date.Year + (long)dateDuration.Years, self.Date.Month + (long)dateDuration.Months);
                return NewPlainYearMonth(new IsoDate(added.Year, added.Month, 1), self.Calendar);
            });
        }

        foreach (var (name, since) in new[] { ("until", false), ("since", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var self = Self(t, name);
                var other = ToPlainYearMonth(A(a, 0), Undefined.Value);
                CheckSameCalendar(self.Calendar, other.Calendar);
                var settings = DifferenceSettings(since, OptionsObject(A(a, 1)), "date", [TemporalUnit.Week, TemporalUnit.Day],
                    TemporalUnit.Month, TemporalUnit.Year);
                if (CompareDate(self.Date, other.Date) == 0)
                {
                    return NewDuration(new double[10]);
                }

                var thisFields = DateToFields(self.Date, "year-month");
                thisFields["day"] = 1.0;
                var thisDate = DateFromFields(thisFields, false);
                var otherFields = DateToFields(other.Date, "year-month");
                otherFields["day"] = 1.0;
                var otherDate = DateFromFields(otherFields, false);
                var difference = DateUntil(thisDate, otherDate, settings.Largest) with { Weeks = 0, Days = 0 };
                var duration = new InternalDuration(difference, 0);
                if (settings.Smallest != TemporalUnit.Month || settings.Increment != 1)
                {
                    duration = RoundRelative(duration, EpochNanoseconds(otherDate, IsoTime.Midnight), thisDate, IsoTime.Midnight,
                        settings.Largest, settings.Increment, settings.Smallest, settings.Mode);
                }

                return NewDuration(DateDifferenceResult(duration, since));
            });
        }

        Method(p, "equals", 1, (t, a) =>
        {
            var self = Self(t, "equals");
            var other = ToPlainYearMonth(A(a, 0), Undefined.Value);
            return CompareDate(self.Date, other.Date) == 0 && self.Calendar == other.Calendar;
        });
        Method(p, "toPlainDate", 1, (t, a) =>
        {
            var self = Self(t, "toPlainDate");
            if (A(a, 0) is not JsObject item)
            {
                throw TypeError("argument must be an object");
            }

            var fields = DateToFields(self.Date, "year-month");
            var input = PrepareFields(item, ["day"], false);
            return NewPlainDate(DateFromFields(MergeFields(fields, input), false), self.Calendar);
        });
        Method(p, "toString", 0, (t, a) =>
        {
            var self = Self(t, "toString");
            return YearMonthString(self, ShowCalendarOption(OptionsObject(A(a, 0))));
        });
        ToLocaleStringLike(this, p, t => YearMonthString(Self(t, "toJSON"), "auto"));
    }

    private void SetUpPlainMonthDay(JsObject temporal)
    {
        var p = _plainMonthDayPrototype = new JsObject(ObjectPrototype);
        TemporalConstructor(temporal, "PlainMonthDay", 2, p, (a, nt) =>
        {
            var m = ToIntegerWithTruncation(A(a, 0));
            var d = ToIntegerWithTruncation(A(a, 1));
            var calendar = ConstructorCalendar(A(a, 2));
            var year = A(a, 3) is Undefined ? 1972 : ToIntegerWithTruncation(A(a, 3));
            if (!IsValidDate(year, m, d))
            {
                throw RangeError("invalid ISO date");
            }

            return NewPlainMonthDay(new IsoDate((long)year, (int)m, (int)d), calendar, PrototypeFrom(nt, _plainMonthDayPrototype));
        });
        var ctor = (JsObject)Get(temporal, "PlainMonthDay");
        Method(ctor, "from", 1, (_, a) => ToPlainMonthDay(A(a, 0), A(a, 1)));

        JsPlainMonthDay Self(object t, string name) => This<JsPlainMonthDay>(t, $"Temporal.PlainMonthDay.prototype.{name}");
        CalendarGetters<JsPlainMonthDay>(p, "PlainMonthDay", d => d.Date, d => d.Calendar, false, true);
        Method(p, "with", 1, (t, a) =>
        {
            var self = Self(t, "with");
            var like = PartialTemporalObject(A(a, 0));
            var fields = DateToFields(self.Date, "month-day");
            var partial = PrepareFields(like, DateFieldNames, true);
            var merged = MergeFields(fields, partial);
            var reject = OverflowReject(OptionsObject(A(a, 1)));
            return NewPlainMonthDay(MonthDayFromFields(merged, reject), self.Calendar);
        });
        Method(p, "equals", 1, (t, a) =>
        {
            var self = Self(t, "equals");
            var other = ToPlainMonthDay(A(a, 0), Undefined.Value);
            return CompareDate(self.Date, other.Date) == 0 && self.Calendar == other.Calendar;
        });
        Method(p, "toPlainDate", 1, (t, a) =>
        {
            var self = Self(t, "toPlainDate");
            if (A(a, 0) is not JsObject item)
            {
                throw TypeError("argument must be an object");
            }

            var fields = DateToFields(self.Date, "month-day");
            var input = PrepareFields(item, ["year"], false);
            return NewPlainDate(DateFromFields(MergeFields(fields, input), false), self.Calendar);
        });
        Method(p, "toString", 0, (t, a) =>
        {
            var self = Self(t, "toString");
            return MonthDayString(self, ShowCalendarOption(OptionsObject(A(a, 0))));
        });
        ToLocaleStringLike(this, p, t => MonthDayString(Self(t, "toJSON"), "auto"));
    }
}
