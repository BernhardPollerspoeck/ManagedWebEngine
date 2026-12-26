using System.Globalization;
using System.Numerics;
using System.Text;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>The Temporal units in the order of Table 21 of the Temporal proposal, largest first.</summary>
internal enum TemporalUnit
{
    Unset = -2,
    Auto = -1,
    Year = 0,
    Month,
    Week,
    Day,
    Hour,
    Minute,
    Second,
    Millisecond,
    Microsecond,
    Nanosecond,
}

/// <summary>The rounding modes of Temporal (and Intl.NumberFormat v3).</summary>
internal enum RoundingMode
{
    Ceil,
    Floor,
    Expand,
    Trunc,
    HalfCeil,
    HalfFloor,
    HalfExpand,
    HalfTrunc,
    HalfEven,
}

/// <summary>An ISO 8601 calendar date; the year is wide enough for the intermediate values of the arithmetic.</summary>
internal readonly record struct IsoDate(long Year, int Month, int Day);

/// <summary>A wall-clock time of day.</summary>
internal readonly record struct IsoTime(int Hour, int Minute, int Second, int Millisecond, int Microsecond, int Nanosecond)
{
    public static readonly IsoTime Midnight = new(0, 0, 0, 0, 0, 0);

    public long TotalNanoseconds =>
        ((((Hour * 60L + Minute) * 60L + Second) * 1000L + Millisecond) * 1000L + Microsecond) * 1000L + Nanosecond;

    public static IsoTime FromNanoseconds(long ns) => new(
        (int)(ns / 3_600_000_000_000L), (int)(ns / 60_000_000_000L % 60), (int)(ns / 1_000_000_000L % 60),
        (int)(ns / 1_000_000L % 1000), (int)(ns / 1000L % 1000), (int)(ns % 1000));
}

/// <summary>The date part of a duration (Date Duration Record).</summary>
internal readonly record struct DateDuration(double Years, double Months, double Weeks, double Days)
{
    public int Sign => Years != 0 ? Math.Sign(Years) : Months != 0 ? Math.Sign(Months) : Weeks != 0 ? Math.Sign(Weeks) : Math.Sign(Days);
}

/// <summary>Internal Duration Record: a date duration and a time duration in nanoseconds.</summary>
internal readonly record struct InternalDuration(DateDuration Date, BigInteger Time)
{
    public int Sign => Date.Sign != 0 ? Date.Sign : Time.Sign;
}

/// <summary>The ISO 8601 calendar arithmetic, limits, rounding and formats of Temporal (part 1, #1471).</summary>
internal static class TemporalMath
{
    public static readonly BigInteger NsPerDay = 86_400_000_000_000L;
    public static readonly BigInteger MaxInstant = BigInteger.Parse("8640000000000000000000", CultureInfo.InvariantCulture);
    public static readonly BigInteger MaxTimeDuration = (BigInteger.One << 53) * 1_000_000_000 - 1;

    private static readonly string[] Singular =
        ["year", "month", "week", "day", "hour", "minute", "second", "millisecond", "microsecond", "nanosecond"];

    public static string UnitName(TemporalUnit unit) => Singular[(int)unit];

    public static TemporalUnit? ParseUnit(string s)
    {
        for (var i = 0; i < Singular.Length; i++)
        {
            if (s == Singular[i] || s == Singular[i] + "s")
            {
                return (TemporalUnit)i;
            }
        }

        return s == "auto" ? TemporalUnit.Auto : null;
    }

    public static bool IsCalendarUnit(TemporalUnit unit) => unit is TemporalUnit.Year or TemporalUnit.Month or TemporalUnit.Week;

    public static bool IsDateUnit(TemporalUnit unit) => unit <= TemporalUnit.Day;

    public static TemporalUnit Larger(TemporalUnit a, TemporalUnit b) => a <= b ? a : b;

    public static long UnitNanoseconds(TemporalUnit unit) => unit switch
    {
        TemporalUnit.Day => 86_400_000_000_000L,
        TemporalUnit.Hour => 3_600_000_000_000L,
        TemporalUnit.Minute => 60_000_000_000L,
        TemporalUnit.Second => 1_000_000_000L,
        TemporalUnit.Millisecond => 1_000_000L,
        TemporalUnit.Microsecond => 1000L,
        _ => 1L,
    };

    /// <summary>MaximumTemporalDurationRoundingIncrement: null for the date units.</summary>
    public static int? MaximumIncrement(TemporalUnit unit) => unit switch
    {
        TemporalUnit.Hour => 24,
        TemporalUnit.Minute or TemporalUnit.Second => 60,
        TemporalUnit.Millisecond or TemporalUnit.Microsecond or TemporalUnit.Nanosecond => 1000,
        _ => null,
    };

    public static void ValidateIncrement(double increment, double dividend, bool inclusive)
    {
        var maximum = inclusive ? dividend : dividend - 1;
        if (increment > maximum)
        {
            throw RangeError($"roundingIncrement value is out of range");
        }

        if (dividend % increment != 0)
        {
            throw RangeError("roundingIncrement must divide the next larger unit evenly");
        }
    }

    // ---- ISO calendar ----

    public static bool IsLeapYear(long year) => year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);

    public static int DaysInMonth(long year, int month) => month switch
    {
        2 => IsLeapYear(year) ? 29 : 28,
        4 or 6 or 9 or 11 => 30,
        _ => 31,
    };

    public static bool IsValidDate(double year, double month, double day) =>
        month is >= 1 and <= 12 && day >= 1 && Math.Abs(year) < 1e9 && day <= DaysInMonth((long)year, (int)month);

    public static bool IsValidTime(double h, double mi, double s, double ms, double us, double ns) =>
        h is >= 0 and <= 23 && mi is >= 0 and <= 59 && s is >= 0 and <= 59 && ms is >= 0 and <= 999 && us is >= 0 and <= 999 && ns is >= 0 and <= 999;

    /// <summary>Days since 1970-01-01 (Howard Hinnant's days_from_civil).</summary>
    public static long EpochDays(long year, int month, int day)
    {
        var y = month <= 2 ? year - 1 : year;
        var era = (y >= 0 ? y : y - 399) / 400;
        var yoe = y - era * 400;
        var mp = (month + 9) % 12;
        var doy = (153 * mp + 2) / 5 + day - 1;
        var doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return era * 146097 + doe - 719468;
    }

    public static long EpochDays(IsoDate d) => EpochDays(d.Year, d.Month, d.Day);

    public static IsoDate FromEpochDays(long z)
    {
        z += 719468;
        var era = (z >= 0 ? z : z - 146096) / 146097;
        var doe = z - era * 146097;
        var yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
        var y = yoe + era * 400;
        var doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        var mp = (5 * doy + 2) / 153;
        var d = (int)(doy - (153 * mp + 2) / 5 + 1);
        var m = (int)(mp < 10 ? mp + 3 : mp - 9);
        return new IsoDate(m <= 2 ? y + 1 : y, m, d);
    }

    public static IsoDate BalanceDate(long year, long month, long day)
    {
        var ym = BalanceYearMonth(year, month);
        return FromEpochDays(EpochDays(ym.Year, ym.Month, 1) + day - 1);
    }

    public static (long Year, int Month) BalanceYearMonth(long year, long month)
    {
        var m = month - 1;
        var y = year + (long)Math.Floor(m / 12.0);
        var mm = (int)(((m % 12) + 12) % 12) + 1;
        return (y, mm);
    }

    public static int CompareDate(IsoDate a, IsoDate b) =>
        a.Year != b.Year ? a.Year.CompareTo(b.Year) : a.Month != b.Month ? a.Month.CompareTo(b.Month) : a.Day.CompareTo(b.Day);

    public static int CompareDateTime(IsoDate a, IsoTime at, IsoDate b, IsoTime bt)
    {
        var c = CompareDate(a, b);
        return c != 0 ? c : at.TotalNanoseconds.CompareTo(bt.TotalNanoseconds);
    }

    /// <summary>RegulateISODate: constrain clamps month and day, reject throws a RangeError for an invalid date.</summary>
    public static IsoDate RegulateDate(double year, double month, double day, bool reject)
    {
        if (Math.Abs(year) > 1e9)
        {
            throw RangeError("date outside the supported range");
        }

        if (reject)
        {
            if (!IsValidDate(year, month, day))
            {
                throw RangeError("invalid ISO date");
            }

            return new IsoDate((long)year, (int)month, (int)day);
        }

        var m = (int)Math.Clamp(month, 1, 12);
        var d = (int)Math.Clamp(day, 1, DaysInMonth((long)year, m));
        return new IsoDate((long)year, m, d);
    }

    public static IsoTime RegulateTime(double h, double mi, double s, double ms, double us, double ns, bool reject)
    {
        if (reject)
        {
            if (!IsValidTime(h, mi, s, ms, us, ns))
            {
                throw RangeError("invalid time");
            }

            return new IsoTime((int)h, (int)mi, (int)s, (int)ms, (int)us, (int)ns);
        }

        return new IsoTime((int)Math.Clamp(h, 0, 23), (int)Math.Clamp(mi, 0, 59), (int)Math.Clamp(s, 0, 59),
            (int)Math.Clamp(ms, 0, 999), (int)Math.Clamp(us, 0, 999), (int)Math.Clamp(ns, 0, 999));
    }

    public static BigInteger EpochNanoseconds(IsoDate date, IsoTime time) =>
        (BigInteger)EpochDays(date) * NsPerDay + time.TotalNanoseconds;

    public static (IsoDate Date, IsoTime Time) FromEpochNanoseconds(BigInteger ns)
    {
        var days = (long)BigInteger.Divide(ns - (ns.Sign < 0 ? NsPerDay - 1 : 0), NsPerDay);
        var rest = (long)(ns - days * NsPerDay);
        return (FromEpochDays(days), IsoTime.FromNanoseconds(rest));
    }

    public static bool IsValidEpochNanoseconds(BigInteger ns) => BigInteger.Abs(ns) <= MaxInstant;

    public static bool DateTimeWithinLimits(IsoDate date, IsoTime time)
    {
        if (Math.Abs(date.Year) > 300000)
        {
            return false;
        }

        if (Math.Abs(EpochDays(date)) > 100_000_001)
        {
            return false;
        }

        var ns = EpochNanoseconds(date, time);
        return ns > -MaxInstant - NsPerDay && ns < MaxInstant + NsPerDay;
    }

    public static bool DateWithinLimits(IsoDate date) => DateTimeWithinLimits(date, new IsoTime(12, 0, 0, 0, 0, 0));

    public static bool YearMonthWithinLimits(long year, int month) =>
        year is >= -271821 and <= 275760 && !(year == -271821 && month < 4) && !(year == 275760 && month > 9);

    /// <summary>CalendarDateAdd for the ISO calendar.</summary>
    public static IsoDate AddDate(IsoDate date, DateDuration duration, bool reject)
    {
        var ym = BalanceYearMonth(date.Year + (long)duration.Years, date.Month + (long)duration.Months);
        var regulated = RegulateDate(ym.Year, ym.Month, date.Day, reject);
        var days = (long)duration.Days + 7 * (long)duration.Weeks;
        if (Math.Abs(regulated.Year) > 1_000_000 || Math.Abs((double)days) > 1e12)
        {
            throw RangeError("date outside the supported range");
        }

        var result = FromEpochDays(EpochDays(regulated) + days);
        return DateWithinLimits(result) ? result : throw RangeError("date outside the supported range");
    }

    private static bool Surpasses(int sign, long y1, int m1, int d1, IsoDate two)
    {
        if (y1 != two.Year)
        {
            return sign * (y1 - two.Year) > 0;
        }

        if (m1 != two.Month)
        {
            return sign * (m1 - two.Month) > 0;
        }

        return d1 != two.Day && sign * (d1 - two.Day) > 0;
    }

    /// <summary>CalendarDateUntil for the ISO calendar.</summary>
    public static DateDuration DateUntil(IsoDate one, IsoDate two, TemporalUnit largestUnit)
    {
        var sign = -CompareDate(one, two);
        if (sign == 0)
        {
            return default;
        }

        long years = 0, months = 0;
        if (largestUnit is TemporalUnit.Year or TemporalUnit.Month)
        {
            var total = (two.Year - one.Year) * 12 + (two.Month - one.Month);
            var ym = BalanceYearMonth(one.Year, one.Month + total);
            if (Surpasses(sign, ym.Year, ym.Month, one.Day, two))
            {
                total -= sign;
            }

            if (largestUnit == TemporalUnit.Year)
            {
                years = total / 12;
                months = total % 12;
            }
            else
            {
                months = total;
            }
        }

        var intermediate = BalanceYearMonth(one.Year + years, one.Month + months);
        var constrained = RegulateDate(intermediate.Year, intermediate.Month, one.Day, false);
        var days = EpochDays(two) - EpochDays(constrained);
        long weeks = 0;
        if (largestUnit == TemporalUnit.Week)
        {
            weeks = days / 7;
            days %= 7;
        }

        return new DateDuration(years, months, weeks, days);
    }

    public static int DayOfWeek(IsoDate d) => (int)(((EpochDays(d) + 3) % 7 + 7) % 7) + 1;

    public static int DayOfYear(IsoDate d) => (int)(EpochDays(d) - EpochDays(d.Year, 1, 1)) + 1;

    private static int WeeksInYear(long year)
    {
        var jan1 = DayOfWeek(new IsoDate(year, 1, 1));
        return jan1 == 4 || (jan1 == 3 && IsLeapYear(year)) ? 53 : 52;
    }

    public static (int Week, long Year) WeekOfYear(IsoDate d)
    {
        var week = (DayOfYear(d) - DayOfWeek(d) + 10) / 7;
        if (week < 1)
        {
            return (WeeksInYear(d.Year - 1), d.Year - 1);
        }

        return week > WeeksInYear(d.Year) ? (1, d.Year + 1) : (week, d.Year);
    }

    // ---- Durations ----

    public static BigInteger TimeDurationFromComponents(double h, double mi, double s, double ms, double us, double ns) =>
        new BigInteger(h) * 3_600_000_000_000L + new BigInteger(mi) * 60_000_000_000L + new BigInteger(s) * 1_000_000_000L
        + new BigInteger(ms) * 1_000_000L + new BigInteger(us) * 1000 + new BigInteger(ns);

    public static BigInteger AddTimeDuration(BigInteger a, BigInteger b)
    {
        var result = a + b;
        return BigInteger.Abs(result) > MaxTimeDuration ? throw RangeError("duration out of range") : result;
    }

    public static BigInteger Add24HourDays(BigInteger time, double days) => AddTimeDuration(time, new BigInteger(days) * NsPerDay);

    public static bool IsValidDuration(double[] f)
    {
        var sign = 0;
        foreach (var v in f)
        {
            if (!double.IsFinite(v))
            {
                return false;
            }

            var s = Math.Sign(v);
            if (s != 0)
            {
                if (sign != 0 && s != sign)
                {
                    return false;
                }

                sign = s;
            }
        }

        if (Math.Abs(f[0]) >= 4294967296 || Math.Abs(f[1]) >= 4294967296 || Math.Abs(f[2]) >= 4294967296)
        {
            return false;
        }

        var total = new BigInteger(f[3]) * NsPerDay + TimeDurationFromComponents(f[4], f[5], f[6], f[7], f[8], f[9]);
        return BigInteger.Abs(total) <= MaxTimeDuration;
    }

    public static void CheckDateDuration(DateDuration d)
    {
        if (!IsValidDuration([d.Years, d.Months, d.Weeks, d.Days, 0, 0, 0, 0, 0, 0]))
        {
            throw RangeError("duration out of range");
        }
    }

    /// <summary>TemporalDurationFromInternal: the fields of a duration balanced up to <paramref name="largestUnit"/>.</summary>
    public static double[] FromInternal(InternalDuration d, TemporalUnit largestUnit)
    {
        var sign = d.Time.Sign;
        var ns = BigInteger.Abs(d.Time);
        BigInteger days = 0, hours = 0, minutes = 0, seconds = 0, ms = 0, us = 0;
        switch (largestUnit)
        {
            case <= TemporalUnit.Day:
                days = BigInteger.DivRem(ns, NsPerDay, out ns);
                goto case TemporalUnit.Hour;
            case TemporalUnit.Hour:
                hours = BigInteger.DivRem(ns, 3_600_000_000_000L, out ns);
                goto case TemporalUnit.Minute;
            case TemporalUnit.Minute:
                minutes = BigInteger.DivRem(ns, 60_000_000_000L, out ns);
                goto case TemporalUnit.Second;
            case TemporalUnit.Second:
                seconds = BigInteger.DivRem(ns, 1_000_000_000L, out ns);
                goto case TemporalUnit.Millisecond;
            case TemporalUnit.Millisecond:
                ms = BigInteger.DivRem(ns, 1_000_000L, out ns);
                goto case TemporalUnit.Microsecond;
            case TemporalUnit.Microsecond:
                us = BigInteger.DivRem(ns, 1000, out ns);
                break;
        }

        double D(BigInteger v) => (double)(v * sign) + 0.0;
        var result = new[]
        {
            d.Date.Years + 0.0, d.Date.Months + 0.0, d.Date.Weeks + 0.0, d.Date.Days + D(days),
            D(hours), D(minutes), D(seconds), D(ms), D(us), D(ns),
        };
        return IsValidDuration(result) ? result : throw RangeError("duration out of range");
    }

    // ---- Rounding ----

    private enum Unsigned { Zero, Infinity, HalfZero, HalfInfinity, HalfEven }

    private static Unsigned GetUnsigned(RoundingMode mode, bool negative) => mode switch
    {
        RoundingMode.Ceil => negative ? Unsigned.Zero : Unsigned.Infinity,
        RoundingMode.Floor => negative ? Unsigned.Infinity : Unsigned.Zero,
        RoundingMode.Expand => Unsigned.Infinity,
        RoundingMode.Trunc => Unsigned.Zero,
        RoundingMode.HalfCeil => negative ? Unsigned.HalfZero : Unsigned.HalfInfinity,
        RoundingMode.HalfFloor => negative ? Unsigned.HalfInfinity : Unsigned.HalfZero,
        RoundingMode.HalfExpand => Unsigned.HalfInfinity,
        RoundingMode.HalfTrunc => Unsigned.HalfZero,
        _ => Unsigned.HalfEven,
    };

    /// <summary>ApplyUnsignedRoundingMode for a value r1 + num/den between r1 and r1 + 1 (in steps): true picks r2.</summary>
    private static bool PickUpper(Unsigned mode, BigInteger num, BigInteger den, BigInteger r1)
    {
        if (num.IsZero)
        {
            return false;
        }

        switch (mode)
        {
            case Unsigned.Zero:
                return false;
            case Unsigned.Infinity:
                return true;
        }

        var cmp = (num * 2).CompareTo(den);
        if (cmp != 0)
        {
            return cmp > 0;
        }

        return mode switch
        {
            Unsigned.HalfZero => false,
            Unsigned.HalfInfinity => true,
            _ => !r1.IsEven,
        };
    }

    /// <summary>RoundNumberToIncrement on an exact integer.</summary>
    public static BigInteger RoundToIncrement(BigInteger x, BigInteger increment, RoundingMode mode)
    {
        var negative = x.Sign < 0;
        var q = BigInteger.DivRem(BigInteger.Abs(x), increment, out var r);
        if (PickUpper(GetUnsigned(mode, negative), r, increment, q))
        {
            q += 1;
        }

        return (negative ? -q : q) * increment;
    }

    /// <summary>RoundNumberToIncrementAsIfPositive.</summary>
    public static BigInteger RoundToIncrementAsIfPositive(BigInteger x, BigInteger increment, RoundingMode mode)
    {
        var q = BigInteger.DivRem(x, increment, out var r);
        if (r.Sign < 0)
        {
            q -= 1;
            r += increment;
        }

        if (PickUpper(GetUnsigned(mode, false), r, increment, q))
        {
            q += 1;
        }

        return q * increment;
    }

    public static double RoundDouble(double x, double increment, RoundingMode mode) =>
        (double)RoundToIncrement(new BigInteger(x), new BigInteger(increment), mode);

    public static BigInteger RoundTimeDuration(BigInteger d, double increment, TemporalUnit unit, RoundingMode mode)
    {
        var rounded = RoundToIncrement(d, new BigInteger(increment) * UnitNanoseconds(unit), mode);
        return BigInteger.Abs(rounded) > MaxTimeDuration ? throw RangeError("duration out of range") : rounded;
    }

    public static double TotalTimeDuration(BigInteger d, TemporalUnit unit) => Divide(d, UnitNanoseconds(unit));

    /// <summary>The quotient of two integers as the nearest double.</summary>
    public static double Divide(BigInteger num, BigInteger den)
    {
        var negative = num.Sign * den.Sign < 0;
        num = BigInteger.Abs(num);
        den = BigInteger.Abs(den);

        // Scale by a power of ten so the integer quotient keeps at least about 30 significant digits whatever the
        // magnitudes, mark a nonzero remainder with a sticky digit, and let decimal parsing (correctly rounded) round once.
        var exponent = Math.Max(0, 30 - (int)((num.GetBitLength() - den.GetBitLength()) * 0.30103));
        var scaled = BigInteger.DivRem(num * BigInteger.Pow(10, exponent), den, out var rest);
        var digits = scaled.ToString(CultureInfo.InvariantCulture);
        if (!rest.IsZero)
        {
            digits += "1";
            exponent++;
        }

        var result = double.Parse(digits + "E-" + exponent.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return negative ? -result : result;
    }

    // ---- Relative rounding (RoundRelativeDuration and friends, plain date-times only) ----

    private record struct Nudge(InternalDuration Duration, BigInteger NudgedEpochNs, bool DidExpand, double Total);

    private static DateDuration Adjust(DateDuration d, double days, double? weeks = null, double? months = null)
    {
        var result = new DateDuration(d.Years, months ?? d.Months, weeks ?? d.Weeks, days);
        CheckDateDuration(result);
        return result;
    }

    /// <summary>The epoch nanoseconds of a date and time: in UTC without a time zone, else the zone's (compatible).</summary>
    private static BigInteger Epoch(Func<IsoDate, IsoTime, BigInteger>? zone, IsoDate date, IsoTime time) =>
        zone is null ? EpochNanoseconds(date, time) : zone(date, time);

    private static Nudge NudgeToCalendarUnit(int sign, InternalDuration duration, BigInteger destEpochNs, IsoDate date, IsoTime time,
        double increment, TemporalUnit unit, RoundingMode mode, Func<IsoDate, IsoTime, BigInteger>? zone)
    {
        double r1, r2;
        DateDuration start, end;
        switch (unit)
        {
            case TemporalUnit.Year:
                r1 = RoundDouble(duration.Date.Years, increment, RoundingMode.Trunc);
                r2 = r1 + increment * sign;
                start = new DateDuration(r1, 0, 0, 0);
                end = new DateDuration(r2, 0, 0, 0);
                break;
            case TemporalUnit.Month:
                r1 = RoundDouble(duration.Date.Months, increment, RoundingMode.Trunc);
                r2 = r1 + increment * sign;
                start = Adjust(duration.Date, 0, 0, r1);
                end = Adjust(duration.Date, 0, 0, r2);
                break;
            case TemporalUnit.Week:
                var yearsMonths = Adjust(duration.Date, 0, 0);
                var weeksStart = AddDate(date, yearsMonths, false);
                var weeksEnd = BalanceDate(weeksStart.Year, weeksStart.Month, weeksStart.Day + (long)duration.Date.Days);
                var untilResult = DateUntil(weeksStart, weeksEnd, TemporalUnit.Week);
                r1 = RoundDouble(duration.Date.Weeks + untilResult.Weeks, increment, RoundingMode.Trunc);
                r2 = r1 + increment * sign;
                start = Adjust(duration.Date, 0, r1);
                end = Adjust(duration.Date, 0, r2);
                break;
            default:
                r1 = RoundDouble(duration.Date.Days, increment, RoundingMode.Trunc);
                r2 = r1 + increment * sign;
                start = Adjust(duration.Date, r1);
                end = Adjust(duration.Date, r2);
                break;
        }

        CheckDateDuration(start);
        CheckDateDuration(end);
        var startNs = Epoch(zone, AddDate(date, start, false), time);
        var endNs = Epoch(zone, AddDate(date, end, false), time);

        // A constrained end of month can leave the destination just past the window (the rounding window of
        // years and months, test262 Duration/prototype/round/rounding-window.js): move the window one step on.
        for (var step = 0; step < 2 && (destEpochNs - endNs).Sign == sign; step++)
        {
            r1 = r2;
            r2 = r1 + increment * sign;
            start = end;
            end = unit switch
            {
                TemporalUnit.Year => new DateDuration(r2, 0, 0, 0),
                TemporalUnit.Month => Adjust(duration.Date, 0, 0, r2),
                TemporalUnit.Week => Adjust(duration.Date, 0, r2),
                _ => Adjust(duration.Date, r2),
            };
            CheckDateDuration(end);
            startNs = endNs;
            endNs = Epoch(zone, AddDate(date, end, false), time);
        }

        if (sign == 1 ? !(startNs <= destEpochNs && destEpochNs <= endNs) : !(endNs <= destEpochNs && destEpochNs <= startNs))
        {
            throw RangeError("rounding relative date outside the range");
        }

        var num = destEpochNs - startNs;
        var den = endNs - startNs;
        var total = Divide(new BigInteger(r1) * den + num * (long)increment * sign, den);
        bool expand;
        if (num == den)
        {
            expand = true;
        }
        else
        {
            // |num/den| of one increment past |r1|.
            var a = BigInteger.Abs(num);
            var b = BigInteger.Abs(den);
            var cardinality = new BigInteger(Math.Abs(r1) / increment);
            expand = PickUpper(GetUnsigned(mode, sign < 0), a, b, cardinality);
        }

        return expand
            ? new Nudge(new InternalDuration(end, 0), endNs, true, total)
            : new Nudge(new InternalDuration(start, 0), startNs, false, total);
    }

    private static Nudge NudgeToDayOrTime(InternalDuration duration, BigInteger destEpochNs, TemporalUnit largestUnit, double increment,
        TemporalUnit smallestUnit, RoundingMode mode)
    {
        var time = Add24HourDays(duration.Time, duration.Date.Days);
        var rounded = RoundToIncrement(time, new BigInteger(increment) * UnitNanoseconds(smallestUnit), mode);
        if (BigInteger.Abs(rounded) > MaxTimeDuration)
        {
            throw RangeError("duration out of range");
        }

        var diff = rounded - time;
        var wholeDays = BigInteger.Divide(time, NsPerDay);
        var roundedWholeDays = BigInteger.Divide(rounded, NsPerDay);
        var dayDelta = roundedWholeDays - wholeDays;
        var didExpand = dayDelta.Sign == time.Sign;
        var nudged = diff + destEpochNs;
        double days = 0;
        var remainder = rounded;
        if (IsDateUnit(largestUnit))
        {
            days = (double)roundedWholeDays;
            remainder = rounded - roundedWholeDays * NsPerDay;
        }

        return new Nudge(new InternalDuration(Adjust(duration.Date, days), remainder), nudged, didExpand, 0);
    }

    /// <summary>NudgeToZonedTime: rounds the time part within the day the zone gives it, which need not be 24 hours long.</summary>
    private static Nudge NudgeToZonedTime(int sign, InternalDuration duration, IsoDate date, IsoTime time,
        Func<IsoDate, IsoTime, BigInteger> zone, double increment, TemporalUnit unit, RoundingMode mode)
    {
        var start = AddDate(date, duration.Date, false);
        var end = BalanceDate(start.Year, start.Month, start.Day + sign);
        var startNs = zone(start, time);
        var endNs = zone(end, time);
        var daySpan = endNs - startNs;
        var unitIncrement = new BigInteger(increment) * UnitNanoseconds(unit);
        var roundedTime = RoundToIncrement(duration.Time, unitIncrement, mode);
        var beyondDaySpan = roundedTime - daySpan;
        bool didRoundBeyondDay;
        double dayDelta;
        BigInteger nudged;
        if (beyondDaySpan.Sign != -sign)
        {
            didRoundBeyondDay = true;
            dayDelta = sign;
            roundedTime = RoundToIncrement(beyondDaySpan, unitIncrement, mode);
            nudged = roundedTime + endNs;
        }
        else
        {
            didRoundBeyondDay = false;
            dayDelta = 0;
            nudged = roundedTime + startNs;
        }

        if (BigInteger.Abs(roundedTime) > MaxTimeDuration)
        {
            throw RangeError("duration out of range");
        }

        return new Nudge(new InternalDuration(Adjust(duration.Date, duration.Date.Days + dayDelta), roundedTime), nudged,
            didRoundBeyondDay, 0);
    }

    private static InternalDuration Bubble(int sign, InternalDuration duration, BigInteger nudgedEpochNs, IsoDate date, IsoTime time,
        TemporalUnit largestUnit, TemporalUnit smallestUnit, Func<IsoDate, IsoTime, BigInteger>? zone)
    {
        if (smallestUnit == largestUnit)
        {
            return duration;
        }

        for (var unit = smallestUnit - 1; unit >= largestUnit; unit--)
        {
            if (unit == TemporalUnit.Week && largestUnit != TemporalUnit.Week)
            {
                continue;
            }

            DateDuration end = unit switch
            {
                TemporalUnit.Year => new DateDuration(duration.Date.Years + sign, 0, 0, 0),
                TemporalUnit.Month => Adjust(duration.Date, 0, 0, duration.Date.Months + sign),
                _ => Adjust(duration.Date, 0, duration.Date.Weeks + sign),
            };
            CheckDateDuration(end);
            var endNs = Epoch(zone, AddDate(date, end, false), time);
            var beyond = (nudgedEpochNs - endNs).Sign;
            if (beyond != -sign)
            {
                duration = new InternalDuration(end, 0);
            }
            else
            {
                break;
            }
        }

        return duration;
    }

    /// <summary>
    /// RoundRelativeDuration; <paramref name="zone"/> gives the epoch nanoseconds of a date and time in the time zone of a
    /// ZonedDateTime (null for plain date-times, which count in UTC).
    /// </summary>
    public static InternalDuration RoundRelative(InternalDuration duration, BigInteger destEpochNs, IsoDate date, IsoTime time,
        TemporalUnit largestUnit, double increment, TemporalUnit smallestUnit, RoundingMode mode,
        Func<IsoDate, IsoTime, BigInteger>? zone = null)
    {
        var irregular = IsCalendarUnit(smallestUnit) || (zone is not null && smallestUnit == TemporalUnit.Day);
        var sign = duration.Sign < 0 ? -1 : 1;
        var nudge = irregular
            ? NudgeToCalendarUnit(sign, duration, destEpochNs, date, time, increment, smallestUnit, mode, zone)
            : zone is not null
                ? NudgeToZonedTime(sign, duration, date, time, zone, increment, smallestUnit, mode)
                : NudgeToDayOrTime(duration, destEpochNs, largestUnit, increment, smallestUnit, mode);
        var result = nudge.Duration;
        if (nudge.DidExpand && smallestUnit != TemporalUnit.Week)
        {
            result = Bubble(sign, result, nudge.NudgedEpochNs, date, time, largestUnit, Larger(smallestUnit, TemporalUnit.Day), zone);
        }

        return result;
    }

    public static double TotalRelative(InternalDuration duration, BigInteger destEpochNs, IsoDate date, IsoTime time, TemporalUnit unit,
        Func<IsoDate, IsoTime, BigInteger>? zone = null)
    {
        if (IsCalendarUnit(unit) || (zone is not null && unit == TemporalUnit.Day))
        {
            var sign = duration.Sign < 0 ? -1 : 1;
            return NudgeToCalendarUnit(sign, duration, destEpochNs, date, time, 1, unit, RoundingMode.Trunc, zone).Total;
        }

        return TotalTimeDuration(Add24HourDays(duration.Time, duration.Date.Days), unit);
    }

    /// <summary>DifferenceISODateTime.</summary>
    public static InternalDuration DifferenceDateTime(IsoDate d1, IsoTime t1, IsoDate d2, IsoTime t2, TemporalUnit largestUnit)
    {
        BigInteger time = t2.TotalNanoseconds - t1.TotalNanoseconds;
        var timeSign = time.Sign;
        var dateSign = CompareDate(d1, d2);
        var adjusted = d2;
        if (timeSign == dateSign)
        {
            adjusted = BalanceDate(d2.Year, d2.Month, d2.Day + timeSign);
            time = Add24HourDays(time, -timeSign);
        }

        var dateLargest = Larger(TemporalUnit.Day, largestUnit);
        var dateDifference = DateUntil(d1, adjusted, dateLargest);
        if (largestUnit != dateLargest)
        {
            time = Add24HourDays(time, dateDifference.Days);
            dateDifference = dateDifference with { Days = 0 };
        }

        return new InternalDuration(dateDifference, time);
    }

    /// <summary>A RangeError when a date-time lies outside the range Temporal represents (ISODateTimeWithinLimits).</summary>
    public static void CheckDateTimeWithinLimits(IsoDate date, IsoTime time)
    {
        if (!DateTimeWithinLimits(date, time))
        {
            throw RangeError("date-time outside the supported range");
        }
    }

    public static InternalDuration DifferenceDateTimeWithRounding(IsoDate d1, IsoTime t1, IsoDate d2, IsoTime t2, TemporalUnit largestUnit,
        double increment, TemporalUnit smallestUnit, RoundingMode mode)
    {
        if (CompareDateTime(d1, t1, d2, t2) == 0)
        {
            return default;
        }

        CheckDateTimeWithinLimits(d1, t1);
        CheckDateTimeWithinLimits(d2, t2);
        var diff = DifferenceDateTime(d1, t1, d2, t2, largestUnit);
        if (smallestUnit == TemporalUnit.Nanosecond && increment == 1)
        {
            return diff;
        }

        return RoundRelative(diff, EpochNanoseconds(d2, t2), d1, t1, largestUnit, increment, smallestUnit, mode);
    }

    public static double DifferenceDateTimeWithTotal(IsoDate d1, IsoTime t1, IsoDate d2, IsoTime t2, TemporalUnit unit)
    {
        if (CompareDateTime(d1, t1, d2, t2) == 0)
        {
            return 0;
        }

        CheckDateTimeWithinLimits(d1, t1);
        CheckDateTimeWithinLimits(d2, t2);
        var diff = DifferenceDateTime(d1, t1, d2, t2, unit);
        if (unit == TemporalUnit.Nanosecond)
        {
            return (double)diff.Time;
        }

        return TotalRelative(diff, EpochNanoseconds(d2, t2), d1, t1, unit);
    }

    // ---- Formats ----

    public static string PadYear(long year) =>
        year is >= 0 and <= 9999
            ? year.ToString("D4", CultureInfo.InvariantCulture)
            : (year < 0 ? "-" : "+") + Math.Abs(year).ToString("D6", CultureInfo.InvariantCulture);

    private static string Two(int v) => v.ToString("D2", CultureInfo.InvariantCulture);

    public static string DateString(IsoDate d) => $"{PadYear(d.Year)}-{Two(d.Month)}-{Two(d.Day)}";

    /// <summary>FormatFractionalSeconds; precision null is auto, -1 is minute (no seconds).</summary>
    public static string FractionalSeconds(long subSecondNs, int? precision)
    {
        if (precision is null)
        {
            return subSecondNs == 0 ? string.Empty : "." + subSecondNs.ToString("D9", CultureInfo.InvariantCulture).TrimEnd('0');
        }

        return precision == 0 ? string.Empty : "." + subSecondNs.ToString("D9", CultureInfo.InvariantCulture)[..precision.Value];
    }

    public static string TimeString(IsoTime t, int? precision)
    {
        var result = $"{Two(t.Hour)}:{Two(t.Minute)}";
        if (precision == -1)
        {
            return result;
        }

        return result + ":" + Two(t.Second) + FractionalSeconds(t.Millisecond * 1_000_000L + t.Microsecond * 1000L + t.Nanosecond, precision);
    }

    public static string CalendarAnnotation(string calendar, string show) => show switch
    {
        "never" => string.Empty,
        "auto" => calendar == "iso8601" ? string.Empty : $"[u-ca={calendar}]",
        "critical" => $"[!u-ca={calendar}]",
        _ => $"[u-ca={calendar}]",
    };

    private static string Integer(double v) => new BigInteger(Math.Abs(v)).ToString(CultureInfo.InvariantCulture);

    public static string DurationString(double[] f, int? precision)
    {
        var sign = 0;
        foreach (var v in f)
        {
            if (v != 0)
            {
                sign = Math.Sign(v);
                break;
            }
        }

        var date = new StringBuilder();
        if (f[0] != 0) date.Append(Integer(f[0])).Append('Y');
        if (f[1] != 0) date.Append(Integer(f[1])).Append('M');
        if (f[2] != 0) date.Append(Integer(f[2])).Append('W');
        if (f[3] != 0) date.Append(Integer(f[3])).Append('D');
        var time = new StringBuilder();
        if (f[4] != 0) time.Append(Integer(f[4])).Append('H');
        if (f[5] != 0) time.Append(Integer(f[5])).Append('M');
        var zeroMinutesAndHigher = f[0] == 0 && f[1] == 0 && f[2] == 0 && f[3] == 0 && f[4] == 0 && f[5] == 0;
        var seconds = BigInteger.Abs(TimeDurationFromComponents(0, 0, f[6], f[7], f[8], f[9]));
        if (!seconds.IsZero || zeroMinutesAndHigher || precision is not null)
        {
            var whole = BigInteger.DivRem(seconds, 1_000_000_000, out var sub);
            time.Append(whole.ToString(CultureInfo.InvariantCulture)).Append(FractionalSeconds((long)sub, precision)).Append('S');
        }

        var result = (sign < 0 ? "-" : string.Empty) + "P" + date;
        return time.Length > 0 ? result + "T" + time : result;
    }

    public static string OffsetString(long offsetNs, bool subMinute)
    {
        var sign = offsetNs < 0 ? "-" : "+";
        var abs = Math.Abs(offsetNs);
        var h = abs / 3_600_000_000_000L;
        var m = abs / 60_000_000_000L % 60;
        var s = abs / 1_000_000_000L % 60;
        var sub = abs % 1_000_000_000L;
        var result = $"{sign}{Two((int)h)}:{Two((int)m)}";
        if (subMinute && (s != 0 || sub != 0))
        {
            result += ":" + Two((int)s) + FractionalSeconds(sub, null);
        }

        return result;
    }
}
