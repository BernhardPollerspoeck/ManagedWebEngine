using System.Globalization;
using System.Numerics;

namespace ManagedWebEngine.Script.IL;

/// <summary>The productions of the Temporal ISO 8601 / RFC 9557 grammar a string is parsed as.</summary>
internal enum TemporalStringKind
{
    DateTime,
    Instant,
    Time,
    YearMonth,
    MonthDay,
    /// <summary>TemporalDateTimeString[+Zoned]: a Z is allowed together with a time zone annotation.</summary>
    Zoned,
}

/// <summary>The result of ParseISODateTime.</summary>
internal sealed class TemporalParseResult
{
    public long Year;
    public int Month;
    public int Day = 1;
    public bool HasYear = true;
    public bool HasDay = true;
    public bool HasTime;
    public IsoTime Time;
    public bool Z;
    public long? OffsetNs;
    public string? OffsetText;
    public string? TimeZone;
    public string? Calendar;
}

/// <summary>A hand-written parser of the Temporal string grammar (Temporal proposal, 13.x), part 1 (#1471).</summary>
internal ref struct TemporalParser(string text)
{
    private readonly string _s = text;
    private int _i;

    private readonly bool End => _i >= _s.Length;

    private readonly char Peek(int offset = 0) => _i + offset < _s.Length ? _s[_i + offset] : '\0';

    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    private bool Digits(int count, out int value)
    {
        value = 0;
        for (var k = 0; k < count; k++)
        {
            if (!IsDigit(Peek(k)))
            {
                return false;
            }

            value = value * 10 + (Peek(k) - '0');
        }

        _i += count;
        return true;
    }

    public static TemporalParseResult? Parse(string s, TemporalStringKind kind)
    {
        // Only ASCII is allowed anywhere; a non-ASCII minus sign is no longer accepted.
        var parser = new TemporalParser(s);
        var result = new TemporalParseResult();
        if (parser.DateTime(result, kind) && parser.End)
        {
            return result;
        }

        if (kind == TemporalStringKind.Time)
        {
            parser = new TemporalParser(s);
            result = new TemporalParseResult();
            if (parser.TimeOnly(result) && parser.End)
            {
                return result;
            }
        }
        else if (kind == TemporalStringKind.YearMonth)
        {
            parser = new TemporalParser(s);
            result = new TemporalParseResult();
            if (parser.YearMonthOnly(result) && parser.End)
            {
                return result;
            }
        }
        else if (kind == TemporalStringKind.MonthDay)
        {
            parser = new TemporalParser(s);
            result = new TemporalParseResult();
            if (parser.MonthDayOnly(result) && parser.End)
            {
                return result;
            }
        }

        return null;
    }

    private bool Year(out long year)
    {
        year = 0;
        if (Peek() is '+' or '-')
        {
            var negative = Peek() == '-';
            _i++;
            if (!Digits(6, out var y) || (negative && y == 0))
            {
                return false;
            }

            year = negative ? -y : y;
            return true;
        }

        if (!Digits(4, out var four))
        {
            return false;
        }

        year = four;
        return true;
    }

    private bool Month(out int month) => Digits(2, out month) && month is >= 1 and <= 12;

    private bool Day(out int day) => Digits(2, out day) && day is >= 1 and <= 31;

    private bool Date(TemporalParseResult r)
    {
        if (!Year(out r.Year))
        {
            return false;
        }

        if (Peek() == '-')
        {
            _i++;
            return Month(out r.Month) && Peek() == '-' && ++_i > 0 && Day(out r.Day) && TemporalMath.IsValidDate(r.Year, r.Month, r.Day);
        }

        return Month(out r.Month) && Day(out r.Day) && TemporalMath.IsValidDate(r.Year, r.Month, r.Day);
    }

    private bool Fraction(out long ns)
    {
        ns = 0;
        if (Peek() is not ('.' or ','))
        {
            return true;
        }

        _i++;
        var count = 0;
        while (IsDigit(Peek()))
        {
            if (count == 9)
            {
                return false;
            }

            ns = ns * 10 + (Peek() - '0');
            count++;
            _i++;
        }

        if (count == 0)
        {
            return false;
        }

        for (var k = count; k < 9; k++)
        {
            ns *= 10;
        }

        return true;
    }

    private bool Time(TemporalParseResult r)
    {
        if (!Digits(2, out var hour) || hour > 23)
        {
            return false;
        }

        int minute = 0, second = 0;
        long fraction = 0;
        if (Peek() == ':')
        {
            _i++;
            if (!Digits(2, out minute) || minute > 59)
            {
                return false;
            }

            if (Peek() == ':')
            {
                _i++;
                if (!Digits(2, out second) || second > 60 || !Fraction(out fraction))
                {
                    return false;
                }
            }
        }
        else if (IsDigit(Peek()))
        {
            if (!Digits(2, out minute) || minute > 59)
            {
                return false;
            }

            if (IsDigit(Peek()))
            {
                if (!Digits(2, out second) || second > 60 || !Fraction(out fraction))
                {
                    return false;
                }
            }
        }

        r.HasTime = true;
        r.Time = new IsoTime(hour, minute, Math.Min(second, 59), (int)(fraction / 1_000_000), (int)(fraction / 1000 % 1000), (int)(fraction % 1000));
        return true;
    }

    /// <summary>A UTC offset: sign, hours and optional minutes, seconds and fraction (extended or basic, not mixed).</summary>
    private bool Offset(out long ns, bool subMinute)
    {
        ns = 0;
        if (Peek() is not ('+' or '-'))
        {
            return false;
        }

        var sign = Peek() == '-' ? -1 : 1;
        _i++;
        if (!Digits(2, out var h) || h > 23)
        {
            return false;
        }

        int m = 0, s = 0;
        long f = 0;
        if (Peek() == ':')
        {
            _i++;
            if (!Digits(2, out m) || m > 59)
            {
                return false;
            }

            if (Peek() == ':')
            {
                if (!subMinute)
                {
                    return false;
                }

                _i++;
                if (!Digits(2, out s) || s > 59 || !Fraction(out f))
                {
                    return false;
                }
            }
        }
        else if (IsDigit(Peek()))
        {
            if (!Digits(2, out m) || m > 59)
            {
                return false;
            }

            if (IsDigit(Peek()))
            {
                if (!subMinute || !Digits(2, out s) || s > 59 || !Fraction(out f))
                {
                    return false;
                }
            }
        }

        ns = sign * (((h * 60L + m) * 60L + s) * 1_000_000_000L + f);
        return true;
    }

    private bool DateTimeOffset(TemporalParseResult r)
    {
        if (Peek() is 'Z' or 'z')
        {
            _i++;
            r.Z = true;
            return true;
        }

        if (Peek() is '+' or '-')
        {
            var start = _i;
            if (!Offset(out var ns, true))
            {
                return false;
            }

            r.OffsetNs = ns;
            r.OffsetText = _s[start.._i];
        }

        return true;
    }

    private static bool IsKeyLead(char c) => c is (>= 'a' and <= 'z') or '_';

    private static bool IsKeyChar(char c) => IsKeyLead(c) || IsDigit(c) || c == '-';

    private static bool IsAlnum(char c) => char.IsAsciiLetterOrDigit(c);

    private static bool IsValidTimeZoneName(string id)
    {
        if (id.Length == 0)
        {
            return false;
        }

        if (id[0] is '+' or '-')
        {
            var p = new TemporalParser(id);
            return p.Offset(out _, false) && p.End;
        }

        foreach (var part in id.Split('/'))
        {
            if (part.Length == 0 || part is "." or ".." || !(char.IsAsciiLetter(part[0]) || part[0] is '.' or '_'))
            {
                return false;
            }

            foreach (var c in part)
            {
                if (!(IsAlnum(c) || c is '.' or '_' or '-' or '+'))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsAnnotationValue(string value)
    {
        foreach (var part in value.Split('-'))
        {
            if (part.Length == 0 || !part.All(IsAlnum))
            {
                return false;
            }
        }

        return true;
    }

    private bool Annotations(TemporalParseResult r)
    {
        var first = true;
        var calendarCount = 0;
        var calendarCritical = false;
        while (Peek() == '[')
        {
            var close = _s.IndexOf(']', _i);
            if (close < 0)
            {
                return false;
            }

            var content = _s[(_i + 1)..close];
            _i = close + 1;
            var critical = content.StartsWith('!');
            if (critical)
            {
                content = content[1..];
            }

            var eq = content.IndexOf('=');
            if (eq < 0)
            {
                if (!first || !IsValidTimeZoneName(content))
                {
                    return false;
                }

                r.TimeZone = content;
                first = false;
                continue;
            }

            first = false;
            var key = content[..eq];
            var value = content[(eq + 1)..];
            if (key.Length == 0 || !IsKeyLead(key[0]) || !key.All(IsKeyChar) || !IsAnnotationValue(value))
            {
                return false;
            }

            if (key == "u-ca")
            {
                calendarCount++;
                calendarCritical |= critical;
                if (calendarCount == 1)
                {
                    r.Calendar = value;
                }
            }
            else if (critical)
            {
                return false;
            }
        }

        return !(calendarCount > 1 && calendarCritical);
    }

    private bool DateTime(TemporalParseResult r, TemporalStringKind kind)
    {
        if (!Date(r))
        {
            return false;
        }

        if (Peek() is 'T' or 't' or ' ')
        {
            _i++;
            if (!Time(r) || !DateTimeOffset(r))
            {
                return false;
            }
        }
        else if (kind is TemporalStringKind.Instant or TemporalStringKind.Time)
        {
            return false;
        }

        if (!Annotations(r))
        {
            return false;
        }

        return kind switch
        {
            TemporalStringKind.Instant => r.Z || r.OffsetNs is not null,
            TemporalStringKind.Zoned => !r.Z || r.TimeZone is not null,
            _ => !r.Z,
        };
    }

    private bool TimeOnly(TemporalParseResult r)
    {
        var designator = Peek() is 'T' or 't';
        if (designator)
        {
            _i++;
        }

        var start = _i;
        if (!Time(r) || !DateTimeOffset(r) || r.Z)
        {
            return false;
        }

        var plain = _s[start.._i];
        if (!Annotations(r))
        {
            return false;
        }

        if (designator)
        {
            return true;
        }

        // A time without the designator must not also read as a month-day or a year-month.
        var md = new TemporalParser(plain);
        var probe = new TemporalParseResult();
        if (md.MonthDaySpec(probe) && md.End)
        {
            return false;
        }

        var ym = new TemporalParser(plain);
        probe = new TemporalParseResult();
        return !(ym.YearMonthSpec(probe) && ym.End);
    }

    private bool YearMonthSpec(TemporalParseResult r)
    {
        if (!Year(out r.Year))
        {
            return false;
        }

        if (Peek() == '-')
        {
            _i++;
        }

        return Month(out r.Month);
    }

    private bool MonthDaySpec(TemporalParseResult r)
    {
        if (Peek() == '-' && Peek(1) == '-')
        {
            _i += 2;
        }

        if (!Month(out r.Month))
        {
            return false;
        }

        if (Peek() == '-')
        {
            _i++;
        }

        return Day(out r.Day) && TemporalMath.IsValidDate(1972, r.Month, r.Day);
    }

    private bool YearMonthOnly(TemporalParseResult r)
    {
        r.HasDay = false;
        return YearMonthSpec(r) && Annotations(r);
    }

    private bool MonthDayOnly(TemporalParseResult r)
    {
        r.HasYear = false;
        return MonthDaySpec(r) && Annotations(r);
    }

    /// <summary>A time zone identifier as Temporal accepts it as a string: an offset of minute precision or a name.</summary>
    public static bool TryOffsetOnly(string s, bool subMinute, out long ns)
    {
        var p = new TemporalParser(s);
        return p.Offset(out ns, subMinute) && p.End;
    }

    public static bool IsTimeZoneName(string s) => IsValidTimeZoneName(s);

    /// <summary>ParseTemporalDurationString: the fields, or null for a syntax error.</summary>
    public static double[]? ParseDuration(string s)
    {
        var i = 0;
        var sign = 1;
        if (i < s.Length && s[i] is '+' or '-')
        {
            sign = s[i] == '-' ? -1 : 1;
            i++;
        }

        if (i >= s.Length || s[i] is not ('P' or 'p'))
        {
            return null;
        }

        i++;
        var f = new double[10];
        var any = false;
        var dateUnits = "YMWD";
        var lastDate = -1;
        while (i < s.Length && s[i] is not ('T' or 't'))
        {
            var start = i;
            while (i < s.Length && IsDigit(s[i]))
            {
                i++;
            }

            if (i == start || i >= s.Length)
            {
                return null;
            }

            var unit = dateUnits.IndexOf(char.ToUpperInvariant(s[i]));
            if (unit <= lastDate)
            {
                return null;
            }

            f[unit] = double.Parse(s[start..i], CultureInfo.InvariantCulture);
            lastDate = unit;
            any = true;
            i++;
        }

        if (i < s.Length)
        {
            i++;
            var timeUnits = "HMS";
            var lastTime = -1;
            var anyTime = false;
            var fractionSeen = false;
            BigInteger fractionNs = 0;
            while (i < s.Length)
            {
                if (fractionSeen)
                {
                    return null;
                }

                var start = i;
                while (i < s.Length && IsDigit(s[i]))
                {
                    i++;
                }

                if (i == start || i >= s.Length)
                {
                    return null;
                }

                var whole = double.Parse(s[start..i], CultureInfo.InvariantCulture);
                long fraction = 0;
                var digits = 0;
                if (s[i] is '.' or ',')
                {
                    i++;
                    while (i < s.Length && IsDigit(s[i]))
                    {
                        if (digits == 9)
                        {
                            return null;
                        }

                        fraction = fraction * 10 + (s[i] - '0');
                        digits++;
                        i++;
                    }

                    if (digits == 0 || i >= s.Length)
                    {
                        return null;
                    }

                    fractionSeen = true;
                    for (var k = digits; k < 9; k++)
                    {
                        fraction *= 10;
                    }
                }

                var unit = timeUnits.IndexOf(char.ToUpperInvariant(s[i]));
                if (unit <= lastTime)
                {
                    return null;
                }

                lastTime = unit;
                anyTime = true;
                i++;
                f[4 + unit] = whole;
                if (digits > 0)
                {
                    // The fraction of an hour or minute, in nanoseconds; it fills the smaller units.
                    fractionNs = unit switch
                    {
                        0 => fraction * (BigInteger)3600,
                        1 => fraction * (BigInteger)60,
                        _ => fraction,
                    };
                }
            }

            if (!anyTime)
            {
                return null;
            }

            if (!fractionNs.IsZero)
            {
                var ns = fractionNs;
                if (lastTime == 0)
                {
                    f[5] = (double)BigInteger.DivRem(ns, 60_000_000_000L, out ns);
                }

                if (lastTime <= 1)
                {
                    f[6] = (double)BigInteger.DivRem(ns, 1_000_000_000L, out ns);
                }

                f[7] = (double)BigInteger.DivRem(ns, 1_000_000L, out ns);
                f[8] = (double)BigInteger.DivRem(ns, 1000, out ns);
                f[9] = (double)ns;
            }

            any = true;
        }

        if (!any)
        {
            return null;
        }

        for (var k = 0; k < 10; k++)
        {
            f[k] = f[k] * sign + 0.0;
        }

        return f;
    }
}
