using System.Globalization;

namespace ManagedWebEngine.Script.IL;

/// <summary>A Date object: its [[DateValue]], a time value in milliseconds since the epoch (UTC) or NaN.</summary>
internal sealed class JsDate(JsObject? prototype, double time) : JsObject(prototype)
{
    public double Time = time;
}

/// <summary>
/// The time value arithmetic of ECMA-262 section 21.4.1 (days, years, months, MakeTime/MakeDay/MakeDate, TimeClip), the
/// conversion between UTC and local time through a <see cref="TimeZoneInfo"/>, the formats of Chrome's toString family and
/// the parser of the date time string format and of the forms Chrome accepts commonly.
/// </summary>
internal static class DateMath
{
    public const double MsPerDay = 86400000;
    private const double MsPerHour = 3600000;
    private const double MsPerMinute = 60000;
    private const double MsPerSecond = 1000;
    private static readonly string[] DayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
    private static readonly string[] MonthNames = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    // ----- Section 21.4.1 -----

    public static double Day(double t) => Math.Floor(t / MsPerDay);

    public static double TimeWithinDay(double t) => Mod(t, MsPerDay);

    private static double Mod(double a, double b)
    {
        var r = a % b;
        return r < 0 ? r + b : r == 0 ? 0 : r;
    }

    public static double DaysInYear(double y) => y % 4 != 0 ? 365 : y % 100 != 0 ? 366 : y % 400 != 0 ? 365 : 366;

    public static double DayFromYear(double y) =>
        365 * (y - 1970) + Math.Floor((y - 1969) / 4) - Math.Floor((y - 1901) / 100) + Math.Floor((y - 1601) / 400);

    public static double TimeFromYear(double y) => MsPerDay * DayFromYear(y);

    public static double YearFromTime(double t)
    {
        var y = Math.Floor(t / (MsPerDay * 365.2425)) + 1970;
        while (TimeFromYear(y) > t)
        {
            y--;
        }

        while (TimeFromYear(y + 1) <= t)
        {
            y++;
        }

        return y;
    }

    private static bool InLeapYear(double t) => DaysInYear(YearFromTime(t)) == 366;

    private static double DayWithinYear(double t) => Day(t) - DayFromYear(YearFromTime(t));

    private static readonly int[] MonthStarts = [0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334, 365];

    private static double MonthStart(int month, bool leap) => MonthStarts[month] + (leap && month >= 2 ? 1 : 0);

    public static double MonthFromTime(double t)
    {
        var day = DayWithinYear(t);
        var leap = InLeapYear(t);
        var month = 0;
        while (month < 11 && day >= MonthStart(month + 1, leap))
        {
            month++;
        }

        return month;
    }

    public static double DateFromTime(double t) => DayWithinYear(t) - MonthStart((int)MonthFromTime(t), InLeapYear(t)) + 1;

    public static double WeekDay(double t) => Mod(Day(t) + 4, 7);

    public static double HourFromTime(double t) => Mod(Math.Floor(t / MsPerHour), 24);

    public static double MinFromTime(double t) => Mod(Math.Floor(t / MsPerMinute), 60);

    public static double SecFromTime(double t) => Mod(Math.Floor(t / MsPerSecond), 60);

    public static double MsFromTime(double t) => Mod(t, MsPerSecond);

    private static double ToIntegerOrInfinity(double d) => double.IsNaN(d) ? 0 : Math.Truncate(d) + 0.0;

    public static double MakeTime(double hour, double min, double sec, double ms)
    {
        if (!double.IsFinite(hour) || !double.IsFinite(min) || !double.IsFinite(sec) || !double.IsFinite(ms))
        {
            return double.NaN;
        }

        return ToIntegerOrInfinity(hour) * MsPerHour + ToIntegerOrInfinity(min) * MsPerMinute + ToIntegerOrInfinity(sec) * MsPerSecond
            + ToIntegerOrInfinity(ms);
    }

    public static double MakeDay(double year, double month, double date)
    {
        if (!double.IsFinite(year) || !double.IsFinite(month) || !double.IsFinite(date))
        {
            return double.NaN;
        }

        double y = ToIntegerOrInfinity(year), m = ToIntegerOrInfinity(month), dt = ToIntegerOrInfinity(date);
        var ym = y + Math.Floor(m / 12);
        if (Math.Abs(ym) > 400000)
        {
            return double.NaN;
        }

        var mn = (int)Mod(m, 12);
        var day = DayFromYear(ym) + MonthStart(mn, DaysInYear(ym) == 366);
        return day + dt - 1;
    }

    public static double MakeDate(double day, double time) =>
        !double.IsFinite(day) || !double.IsFinite(time) ? double.NaN : day * MsPerDay + time is var tv && double.IsFinite(tv) ? tv : double.NaN;

    public static double TimeClip(double time) =>
        !double.IsFinite(time) || Math.Abs(time) > 8.64e15 ? double.NaN : Math.Truncate(time) + 0.0;

    public static double MakeFullYear(double year)
    {
        if (double.IsNaN(year))
        {
            return double.NaN;
        }

        var truncated = ToIntegerOrInfinity(year);
        return truncated is >= 0 and <= 99 ? 1900 + truncated : truncated;
    }

    // ----- Local time -----

    private const double MinClr = -62135596800000; // 0001-01-01T00:00:00Z
    private const double MaxClr = 253402300799999; // 9999-12-31T23:59:59.999Z

    /// <summary>The offset of <paramref name="zone"/> from UTC at the UTC time value <paramref name="utc"/>, in milliseconds.</summary>
    public static double OffsetAt(TimeZoneInfo zone, double utc)
    {
        if (double.IsNaN(utc))
        {
            return 0;
        }

        var clamped = Math.Clamp(utc, MinClr + MsPerDay, MaxClr - MsPerDay);
        var instant = new DateTime(DateTime.UnixEpoch.Ticks + (long)clamped * TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
        return zone.GetUtcOffset(instant).TotalMilliseconds;
    }

    /// <summary>LocalTime(t).</summary>
    public static double LocalTime(TimeZoneInfo zone, double utc) => utc + OffsetAt(zone, utc);

    /// <summary>
    /// UTC(t) of a local time value: a time that exists twice (the clocks go back) is the first of the two, one skipped
    /// (the clocks go forward) is read with the offset before the change, as ECMA-262 and Chrome do.
    /// </summary>
    public static double Utc(TimeZoneInfo zone, double local)
    {
        if (!double.IsFinite(local))
        {
            return double.NaN;
        }

        var before = OffsetAt(zone, local - MsPerDay);
        var after = OffsetAt(zone, local + MsPerDay);
        var best = double.NaN;
        foreach (var offset in new[] { before, after })
        {
            var utc = local - offset;
            if (OffsetAt(zone, utc) == offset && (double.IsNaN(best) || utc < best))
            {
                best = utc;
            }
        }

        return double.IsNaN(best) ? local - before : best;
    }

    // ----- Formats -----

    private static string Pad(double value, int width) => ((long)value).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');

    private static string Year(double year) => year >= 0 ? Pad(year, 4) : "-" + Pad(-year, 4);

    public static string DateString(double local) =>
        $"{DayNames[(int)WeekDay(local)]} {MonthNames[(int)MonthFromTime(local)]} {Pad(DateFromTime(local), 2)} {Year(YearFromTime(local))}";

    private static string TimeOnly(double t) => $"{Pad(HourFromTime(t), 2)}:{Pad(MinFromTime(t), 2)}:{Pad(SecFromTime(t), 2)}";

    public static string TimeZoneString(TimeZoneInfo zone, double utc)
    {
        var offset = OffsetAt(zone, utc);
        var minutes = (long)Math.Abs(offset / MsPerMinute);
        var name = ZoneName(zone, utc);
        return $"GMT{(offset >= 0 ? "+" : "-")}{minutes / 60:00}{minutes % 60:00}" + (name.Length > 0 ? $" ({name})" : string.Empty);
    }

    private static string ZoneName(TimeZoneInfo zone, double utc)
    {
        if (zone == TimeZoneInfo.Utc || zone.Id is "UTC" or "Etc/UTC")
        {
            return "Coordinated Universal Time";
        }

        var clamped = Math.Clamp(utc, MinClr + MsPerDay, MaxClr - MsPerDay);
        var instant = new DateTime(DateTime.UnixEpoch.Ticks + (long)clamped * TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
        return zone.IsDaylightSavingTime(instant) ? zone.DaylightName : zone.StandardName;
    }

    public static string ToDateString(TimeZoneInfo zone, double tv) =>
        double.IsNaN(tv) ? "Invalid Date" : $"{DateString(LocalTime(zone, tv))} {TimeOnly(LocalTime(zone, tv))} {TimeZoneString(zone, tv)}";

    public static string ToDateOnlyString(TimeZoneInfo zone, double tv) => double.IsNaN(tv) ? "Invalid Date" : DateString(LocalTime(zone, tv));

    public static string ToTimeString(TimeZoneInfo zone, double tv) =>
        double.IsNaN(tv) ? "Invalid Date" : $"{TimeOnly(LocalTime(zone, tv))} {TimeZoneString(zone, tv)}";

    public static string ToUtcString(double tv) => double.IsNaN(tv)
        ? "Invalid Date"
        : $"{DayNames[(int)WeekDay(tv)]}, {Pad(DateFromTime(tv), 2)} {MonthNames[(int)MonthFromTime(tv)]} {Year(YearFromTime(tv))} {TimeOnly(tv)} GMT";

    public static string ToIsoString(double tv)
    {
        var year = YearFromTime(tv);
        var y = year is >= 0 and <= 9999 ? Pad(year, 4) : (year < 0 ? "-" : "+") + Pad(Math.Abs(year), 6);
        return $"{y}-{Pad(MonthFromTime(tv) + 1, 2)}-{Pad(DateFromTime(tv), 2)}T{TimeOnly(tv)}.{Pad(MsFromTime(tv), 3)}Z";
    }

    // ----- Parsing -----

    /// <summary>Date.parse: the date time string format of ECMA-262 21.4.1.32 first, then the forms Chrome accepts.</summary>
    public static double Parse(TimeZoneInfo zone, string text)
    {
        var iso = ParseIso(zone, text.Trim());
        return iso is { } value ? value : ParseLegacy(zone, text);
    }

    private static double? ParseIso(TimeZoneInfo zone, string s)
    {
        var i = 0;
        bool Digits(int count, out int value)
        {
            value = 0;
            if (i + count > s.Length)
            {
                return false;
            }

            for (var k = 0; k < count; k++)
            {
                if (!char.IsAsciiDigit(s[i + k]))
                {
                    return false;
                }

                value = value * 10 + (s[i + k] - '0');
            }

            i += count;
            return true;
        }

        int year;
        if (i < s.Length && s[i] is '+' or '-')
        {
            var negative = s[i] == '-';
            i++;
            if (!Digits(6, out year) || (negative && year == 0))
            {
                return null;
            }

            year = negative ? -year : year;
        }
        else if (!Digits(4, out year))
        {
            return null;
        }

        int month = 1, day = 1, hour = 0, minute = 0, second = 0, ms = 0;
        if (i < s.Length && s[i] == '-')
        {
            i++;
            if (!Digits(2, out month))
            {
                return null;
            }

            if (i < s.Length && s[i] == '-')
            {
                i++;
                if (!Digits(2, out day))
                {
                    return null;
                }
            }
        }

        var hasTime = false;
        double? offset = null;
        if (i < s.Length && s[i] == 'T')
        {
            hasTime = true;
            i++;
            if (!Digits(2, out hour) || i >= s.Length || s[i] != ':')
            {
                return null;
            }

            i++;
            if (!Digits(2, out minute))
            {
                return null;
            }

            if (i < s.Length && s[i] == ':')
            {
                i++;
                if (!Digits(2, out second))
                {
                    return null;
                }

                if (i < s.Length && s[i] == '.')
                {
                    i++;
                    var start = i;
                    double fraction = 0, scale = 100;
                    while (i < s.Length && char.IsAsciiDigit(s[i]))
                    {
                        fraction += (s[i] - '0') * scale;
                        scale /= 10;
                        i++;
                    }

                    if (i == start)
                    {
                        return null;
                    }

                    ms = (int)Math.Floor(fraction);
                }
            }

            if (i < s.Length && s[i] == 'Z')
            {
                i++;
                offset = 0;
            }
            else if (i < s.Length && s[i] is '+' or '-')
            {
                var sign = s[i] == '-' ? -1 : 1;
                i++;
                if (!Digits(2, out var oh) || i >= s.Length || s[i] != ':')
                {
                    return null;
                }

                i++;
                if (!Digits(2, out var om) || oh > 23 || om > 59)
                {
                    return null;
                }

                offset = sign * (oh * MsPerHour + om * MsPerMinute);
            }
        }
        else if (i < s.Length && s[i] == 'Z')
        {
            return null;
        }

        if (i != s.Length || month is < 1 or > 12 || day < 1 || day > DaysInMonth(year, month - 1) || hour > 24 || minute > 59 || second > 59
            || (hour == 24 && (minute != 0 || second != 0 || ms != 0)))
        {
            return i == s.Length ? double.NaN : null;
        }

        var local = MakeDate(MakeDay(year, month - 1, day), MakeTime(hour, minute, second, ms));
        var tv = offset is { } o ? local - o : hasTime ? Utc(zone, local) : local;
        return TimeClip(tv);
    }

    private static double DaysInMonth(double year, int month) => MonthStart(month + 1, DaysInYear(year) == 366) - MonthStart(month, DaysInYear(year) == 366);

    private static readonly string[] MonthWords = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>
    /// The forms outside the ISO format that Chrome reads: toString, toUTCString and toISOString output, "Feb 1 2000",
    /// "1 February 2000 10:00", "2000/02/01 10:00:00", "02/01/2000", "Feb 1, 2000 10:00 PM GMT+0100", with a time zone
    /// (Z, UTC, GMT, +hh:mm, +hhmm, US zone abbreviations) or in local time; parenthesized text is a comment.
    /// </summary>
    private static double ParseLegacy(TimeZoneInfo zone, string text)
    {
        var numbers = new List<(int Value, int Digits, char After)>();
        int? month = null, hour = null, minute = null, second = null, ms = null;
        double? offset = null;
        var pm = (bool?)null;
        var negativeYear = false;
        var i = 0;
        var s = text;
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '(')
            {
                var depth = 0;
                do
                {
                    depth += s[i] == '(' ? 1 : s[i] == ')' ? -1 : 0;
                    i++;
                }
                while (i < s.Length && depth > 0);
                continue;
            }

            if (char.IsAsciiDigit(c))
            {
                var start = i;
                var value = 0L;
                while (i < s.Length && char.IsAsciiDigit(s[i]))
                {
                    value = Math.Min(value * 10 + (s[i] - '0'), int.MaxValue);
                    i++;
                }

                var digits = i - start;
                if (i < s.Length && s[i] == ':' && hour is null)
                {
                    hour = (int)value;
                    i++;
                    minute = ReadNumber(s, ref i);
                    if (minute is null)
                    {
                        return double.NaN;
                    }

                    if (i < s.Length && s[i] == ':')
                    {
                        i++;
                        second = ReadNumber(s, ref i);
                        if (i < s.Length && s[i] == '.')
                        {
                            i++;
                            var fracStart = i;
                            var fraction = ReadNumber(s, ref i) ?? 0;
                            var fracDigits = i - fracStart;
                            ms = fracDigits switch
                            {
                                0 => 0,
                                1 => fraction * 100,
                                2 => fraction * 10,
                                3 => fraction,
                                _ => int.Parse(s.AsSpan(fracStart, 3), CultureInfo.InvariantCulture),
                            };
                        }
                    }

                    continue;
                }

                numbers.Add(((int)value, digits, i < s.Length ? s[i] : ' '));
                if (i < s.Length && s[i] is '/' or '-' or '.' or ',')
                {
                    i++;
                }

                continue;
            }

            if (c is '+' or '-' && (hour is not null || (i + 1 < s.Length && char.IsAsciiDigit(s[i + 1]) && numbers.Count >= 2 && offset is null && month is not null)))
            {
                if (hour is null && c == '-')
                {
                    // A date separator after a month name ("Feb-01-2000").
                    i++;
                    continue;
                }

                var sign = c == '-' ? -1 : 1;
                i++;
                var start = i;
                var value = ReadNumber(s, ref i);
                if (value is null)
                {
                    return double.NaN;
                }

                int hours, minutes;
                if (i < s.Length && s[i] == ':')
                {
                    i++;
                    hours = value.Value;
                    minutes = ReadNumber(s, ref i) ?? 0;
                }
                else if (i - start <= 2)
                {
                    hours = value.Value;
                    minutes = 0;
                }
                else
                {
                    hours = value.Value / 100;
                    minutes = value.Value % 100;
                }

                offset = (offset ?? 0) + sign * (hours * MsPerHour + minutes * MsPerMinute);
                continue;
            }

            if (c == '-' && numbers.Count == 0 && month is null && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1]))
            {
                negativeYear = true;
                i++;
                continue;
            }

            if (char.IsAsciiLetter(c))
            {
                var start = i;
                while (i < s.Length && char.IsAsciiLetter(s[i]))
                {
                    i++;
                }

                var word = s[start..i].ToLowerInvariant();
                if (word is "am" or "pm")
                {
                    pm = word == "pm";
                }
                else if (word is "z" or "utc" or "gmt" or "ut")
                {
                    offset ??= 0;
                }
                else if (word is "t" && hour is null)
                {
                }
                else if (UsZone(word) is { } zoneOffset)
                {
                    offset = zoneOffset;
                }
                else if (word.Length >= 3 && Array.FindIndex(MonthWords, m => word.StartsWith(m, StringComparison.Ordinal)) is var index and >= 0)
                {
                    if (month is not null)
                    {
                        return double.NaN;
                    }

                    month = index;
                }
                else if (word.Length >= 3 && new[] { "sun", "mon", "tue", "wed", "thu", "fri", "sat" }.Any(d => word.StartsWith(d, StringComparison.Ordinal)))
                {
                }
                else
                {
                    return double.NaN;
                }

                continue;
            }

            if (c is ' ' or ',' or '\t' or '\n' or '\r' or '/' or '.' or '-')
            {
                i++;
                continue;
            }

            return double.NaN;
        }

        int year, day;
        if (month is { } m)
        {
            // "Feb 1 2000", "1 Feb 2000", "2000 Feb 1"
            if (numbers.Count < 2 && !(numbers.Count == 1 && numbers[0].Digits >= 3))
            {
                return double.NaN;
            }

            if (numbers.Count == 1)
            {
                (year, day) = (numbers[0].Value, 1);
            }
            else if (numbers[0].Digits >= 3)
            {
                (year, day) = (numbers[0].Value, numbers[1].Value);
            }
            else
            {
                (day, year) = (numbers[0].Value, numbers[1].Value);
                if (numbers[1].Digits <= 2 && year <= 31 && numbers[0].Value > 31)
                {
                    (day, year) = (numbers[1].Value, numbers[0].Value);
                }
            }

            if (numbers.Count > 2)
            {
                return double.NaN;
            }

            month = m;
        }
        else
        {
            if (numbers.Count != 3)
            {
                return double.NaN;
            }

            if (numbers[0].Digits >= 3)
            {
                // "2000/02/01"
                (year, month, day) = (numbers[0].Value, numbers[1].Value - 1, numbers[2].Value);
            }
            else
            {
                // "02/01/2000": month, day, year
                (month, day, year) = (numbers[0].Value - 1, numbers[1].Value, numbers[2].Value);
            }
        }

        if (negativeYear)
        {
            year = -year;
        }
        else if (year is >= 0 and <= 49 && numbers.All(n => n.Digits <= 2))
        {
            year += 2000;
        }
        else if (year is >= 50 and <= 99 && numbers.All(n => n.Digits <= 2))
        {
            year += 1900;
        }

        var h = hour ?? 0;
        if (pm is { } isPm)
        {
            if (h > 12)
            {
                return double.NaN;
            }

            h = isPm ? (h % 12) + 12 : h % 12;
        }

        if (month is < 0 or > 11 || day < 1 || day > DaysInMonth(year, month!.Value) || h > 24 || (minute ?? 0) > 59 || (second ?? 0) > 59)
        {
            return double.NaN;
        }

        var local = MakeDate(MakeDay(year, month!.Value, day), MakeTime(h, minute ?? 0, second ?? 0, ms ?? 0));
        return TimeClip(offset is { } o ? local - o : Utc(zone, local));
    }

    private static int? ReadNumber(string s, ref int i)
    {
        var start = i;
        var value = 0L;
        while (i < s.Length && char.IsAsciiDigit(s[i]))
        {
            value = Math.Min(value * 10 + (s[i] - '0'), int.MaxValue);
            i++;
        }

        return i == start ? null : (int)value;
    }

    private static double? UsZone(string word) => word switch
    {
        "est" => -5 * MsPerHour,
        "edt" => -4 * MsPerHour,
        "cst" => -6 * MsPerHour,
        "cdt" => -5 * MsPerHour,
        "mst" => -7 * MsPerHour,
        "mdt" => -6 * MsPerHour,
        "pst" => -8 * MsPerHour,
        "pdt" => -7 * MsPerHour,
        _ => null,
    };
}
