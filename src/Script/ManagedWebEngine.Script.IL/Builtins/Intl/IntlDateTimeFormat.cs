using System.Globalization;
using System.Text;
using static ManagedWebEngine.Script.IL.DateMath;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The date formatting of Intl.DateTimeFormat (ECMA-402 section 11): the pattern is taken from the locale's .NET
/// <see cref="DateTimeFormatInfo"/> (short and long date and time patterns, month and day names, AM/PM) and reduced to the
/// requested components; the fields come from the own time value arithmetic in the formatter's time zone.
/// </summary>
internal sealed class DateTimeFormatter
{
    public string Locale = "en-US";
    public string DataLocale = "en-US";
    public string Calendar = "gregory";
    public string NumberingSystem = "latn";
    public string TimeZoneId = "UTC";
    public TimeZoneInfo Zone = TimeZoneInfo.Utc;

    /// <summary>The offset of an offset time zone ("+15:30") in minutes; null for a named zone, which <see cref="Zone"/> holds.</summary>
    public int? OffsetMinutes;
    public string? HourCycle;
    public string? Weekday, Era, Year, Month, Day, DayPeriod, Hour, Minute, Second, TimeZoneName;
    public int? FractionalSecondDigits;
    public string? DateStyle, TimeStyle;

    private List<(char Field, int Count, string Text)>? _pattern;

    private CultureInfo Culture => IntlLocales.Culture(DataLocale);

    private string Language => IntlLocales.Language(DataLocale);

    /// <summary>The default hour cycle of the locale: h12 where its short time pattern has an AM/PM marker.</summary>
    public string DefaultHourCycle() => Culture.DateTimeFormat.ShortTimePattern.Contains('h') ? (Language == "ja" ? "h11" : "h12") : "h23";

    // ----- Patterns -----

    /// <summary>The tokens of a .NET custom date and time format: a field letter with its count, or a literal (field '\0').</summary>
    private static List<(char Field, int Count, string Text)> Tokenize(string pattern)
    {
        var tokens = new List<(char, int, string)>();
        var literal = new StringBuilder();
        for (var i = 0; i < pattern.Length;)
        {
            var c = pattern[i];
            if (c is '\'' or '"')
            {
                var end = pattern.IndexOf(c, i + 1);
                end = end < 0 ? pattern.Length : end;
                literal.Append(pattern, i + 1, end - i - 1);
                i = end + 1;
                continue;
            }

            if (c == '\\' && i + 1 < pattern.Length)
            {
                literal.Append(pattern[i + 1]);
                i += 2;
                continue;
            }

            if ("dMyhHmstgfFzK".Contains(c))
            {
                if (literal.Length > 0)
                {
                    tokens.Add(('\0', 0, literal.ToString()));
                    literal.Clear();
                }

                var count = 1;
                while (i + count < pattern.Length && pattern[i + count] == c)
                {
                    count++;
                }

                tokens.Add((c, count, string.Empty));
                i += count;
                continue;
            }

            literal.Append(c);
            i++;
        }

        if (literal.Length > 0)
        {
            tokens.Add(('\0', 0, literal.ToString()));
        }

        return tokens;
    }

    /// <summary>
    /// Keeps the fields <paramref name="keep"/> accepts: a literal with letters (年, Uhr) stays with the field before it, a
    /// separator stays between two kept fields.
    /// </summary>
    private static List<(char Field, int Count, string Text)> Reduce(List<(char Field, int Count, string Text)> tokens, Func<char, int, bool> keep)
    {
        var result = new List<(char, int, string)>();
        string? separator = null;
        var lastKept = false;
        foreach (var token in tokens)
        {
            if (token.Field == '\0')
            {
                var suffix = token.Text.Trim().Length > 0 && token.Text.Trim().Any(c => char.IsLetter(c) && c is not ('h' or 'T'))
                    && !token.Text.StartsWith(' ') && !token.Text.Trim().StartsWith("de", StringComparison.Ordinal);
                if (suffix && lastKept)
                {
                    result.Add(token);
                    separator = null;
                }
                else if (!suffix)
                {
                    separator = separator is null || !lastKept ? token.Text : separator + token.Text;
                }

                continue;
            }

            if (!keep(token.Field, token.Count))
            {
                lastKept = false;
                continue;
            }

            if (separator is not null && result.Count > 0)
            {
                result.Add(('\0', 0, separator));
            }

            separator = null;
            result.Add(token);
            lastKept = true;
        }

        return result;
    }

    private List<(char Field, int Count, string Text)> DatePattern()
    {
        var info = Culture.DateTimeFormat;
        if (DateStyle is not null)
        {
            return DateStyle switch
            {
                "full" => Tokenize(info.LongDatePattern),
                "long" => Reduce(Tokenize(info.LongDatePattern), (f, n) => !(f == 'd' && n >= 3)),
                "medium" when Language == "en" => Tokenize(info.LongDatePattern.Replace("MMMM", "MMM", StringComparison.Ordinal))
                    is var t ? Reduce(t, (f, n) => !(f == 'd' && n >= 3)) : [],
                "medium" => Tokenize(Language == "de" ? "dd.MM.yyyy" : info.ShortDatePattern),
                // CLDR's short date of en-US and de has a two-digit year (M/d/yy, dd.MM.yy); .NET's has four.
                // Only where CLDR's is: every de locale, and en with the US order (en-GB, en-CA keep four digits).
                _ when Language == "de" || info.ShortDatePattern == "M/d/yyyy" => Tokenize(info.ShortDatePattern.Replace("yyyy", "yy", StringComparison.Ordinal)),
                _ => Tokenize(info.ShortDatePattern),
            };
        }

        var textual = Month is "short" or "long" or "narrow" || Weekday is not null || Era is not null && Month is not null;
        var tokens = Tokenize(textual ? info.LongDatePattern : info.ShortDatePattern);
        if (Weekday is not null && !tokens.Any(t => t.Field == 'd' && t.Count >= 3))
        {
            tokens.InsertRange(0, [('d', 4, string.Empty), ('\0', 0, Language is "ja" or "zh" ? " " : ", ")]);
        }

        var reduced = Reduce(tokens, (f, n) => f switch
        {
            'd' => n >= 3 ? Weekday is not null : Day is not null,
            'M' => Month is not null,
            'y' => Year is not null,
            _ => false,
        });
        return reduced.Select(t => t.Field switch
        {
            'd' when t.Count < 3 => ('d', Day == "2-digit" ? 2 : 1, t.Text),
            'd' => ('d', Weekday == "long" ? 4 : Weekday == "short" ? 3 : 5, t.Text),
            // In ja and zh the pattern's 月 follows the month, whose names are only the number with 月 (CLDR: "3月" is M月).
            'M' when Language is "ja" or "zh" && Month is not "2-digit" => ('M', 1, t.Text),
            'M' => ('M', Month switch { "2-digit" => 2, "short" => 3, "long" => 4, "narrow" => 5, _ => 1 }, t.Text),
            'y' => ('y', Year == "2-digit" ? 2 : 4, t.Text),
            _ => t,
        }).ToList();
    }

    private List<(char Field, int Count, string Text)> TimePattern()
    {
        var info = Culture.DateTimeFormat;
        var withSeconds = TimeStyle is "medium" or "long" or "full" || (TimeStyle is null && Second is not null);
        var tokens = Tokenize(withSeconds ? info.LongTimePattern : info.ShortTimePattern);
        var cycle = HourCycle ?? DefaultHourCycle();
        var twelve = cycle is "h11" or "h12";
        var hasMarker = tokens.Any(t => t.Field == 't');
        if (twelve && !hasMarker)
        {
            tokens.Add(('\0', 0, " "));
            tokens.Add(('t', 2, string.Empty));
        }

        // With dayPeriod a 12-hour clock shows the flexible day period ("at night") in place of AM/PM, after a plain space (CLDR's "h B").
        var flexible = DayPeriod is not null && twelve;
        tokens = tokens.Select(t => t.Field is 'h' or 'H' ? (twelve ? 'h' : 'H', t.Count, t.Text) : t.Field == 't' && flexible ? ('B', t.Count, t.Text)
            : t.Field == '\0' && flexible ? (t.Field, t.Count, t.Text.Replace('\u202F', ' ')) : t).ToList();
        var reduced = Reduce(tokens, (f, _) => f switch
        {
            'h' or 'H' => TimeStyle is not null || Hour is not null,
            'm' => TimeStyle is not null || Minute is not null,
            's' => TimeStyle is not null || Second is not null,
            't' or 'B' => twelve && (TimeStyle is not null || Hour is not null),
            _ => false,
        });
        var result = new List<(char Field, int Count, string Text)>();
        foreach (var token in reduced)
        {
            result.Add(token.Field switch
            {
                'h' or 'H' when Hour == "2-digit" => (token.Field, 2, token.Text),
                'h' or 'H' when Hour == "numeric" && Minute is null => (token.Field, 1, token.Text),
                'm' or 's' => (token.Field, 2, token.Text),
                _ => token,
            });
            if (token.Field == 's' && FractionalSecondDigits is { } digits)
            {
                // The decimal separator of the numbering system: arab and arabext have their own (CLDR's symbols).
                result.Add(('\0', 0, NumberingSystem is "arab" or "arabext" ? "\u066B" : NumberingSystem == "latn" ? Culture.NumberFormat.NumberDecimalSeparator : "."));
                result.Add(('f', digits, string.Empty));
            }
        }

        if (TimeStyle is "long" or "full" || TimeZoneName is not null)
        {
            result.Add(('\0', 0, " "));
            result.Add(('z', TimeStyle == "full" ? 4 : 1, string.Empty));
        }

        return result;
    }

    private List<(char Field, int Count, string Text)> Pattern()
    {
        if (_pattern is not null)
        {
            return _pattern;
        }

        var hasDate = DateStyle is not null || Weekday is not null || Year is not null || Month is not null || Day is not null;
        var hasTime = TimeStyle is not null || Hour is not null || Minute is not null || Second is not null || FractionalSecondDigits is not null;
        var pattern = new List<(char, int, string)>();
        if (hasDate)
        {
            pattern.AddRange(DatePattern());
        }

        if (hasTime || (TimeZoneName is not null))
        {
            if (hasDate)
            {
                var connector = Language is "ja" or "zh" or "ko" ? " "
                    : DateStyle is "full" or "long" && TimeStyle is not null ? Language switch { "en" => " at ", "de" => " um ", _ => ", " }
                    : ", ";
                pattern.Add(('\0', 0, connector));
            }

            if (hasTime)
            {
                pattern.AddRange(TimePattern());
            }
            else
            {
                pattern.Add(('z', 1, string.Empty));
            }
        }
        else if (DayPeriod is not null)
        {
            // dayPeriod without an hour: the day period alone.
            if (hasDate)
            {
                pattern.Add(('\0', 0, ", "));
            }

            pattern.Add(('B', 1, string.Empty));
        }

        if (Era is not null)
        {
            pattern.Add(('\0', 0, " "));
            pattern.Add(('g', 1, string.Empty));
        }

        _pattern = pattern;
        return pattern;
    }

    // ----- Formatting -----

    public string Format(double tv) => string.Concat(FormatToParts(tv).Select(p => p.Value));

    public List<Part> FormatToParts(double tv)
    {
        var info = Culture.DateTimeFormat;
        var local = tv + Offset(tv);
        var digits = new NumberFormatter { NumberingSystem = NumberingSystem };
        string Number(double value, int width) => digits.Transliterate(((long)value).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0'));
        var parts = new List<Part>();
        var hasDay = Pattern().Any(t => t.Field == 'd' && t.Count < 3);
        foreach (var (field, count, text) in Pattern())
        {
            var month = (int)MonthFromTime(local);
            var weekday = (int)WeekDay(local);
            var hour = HourFromTime(local);
            var cycle = HourCycle ?? DefaultHourCycle();
            parts.Add(field switch
            {
                '\0' => new Part("literal", text),
                'd' when count < 3 => new Part("day", Number(DateFromTime(local), count)),
                'd' => new Part("weekday", count switch
                {
                    3 => IntlTables.AbbreviatedWeekday(Language, info.AbbreviatedDayNames[weekday]),
                    5 => info.DayNames[weekday][..1],
                    _ => info.DayNames[weekday],
                }),
                'M' => new Part("month", count switch
                {
                    1 or 2 => Number(month + 1, count),
                    3 => (hasDay ? info.AbbreviatedMonthGenitiveNames : info.AbbreviatedMonthNames)[month],
                    5 => info.MonthNames[month][..1],
                    _ => (hasDay ? info.MonthGenitiveNames : info.MonthNames)[month],
                }),
                'y' => new Part("year", count == 2 ? Number(((YearFromTime(local) % 100) + 100) % 100, 2)
                    : Number(Era is not null && YearFromTime(local) <= 0 ? 1 - YearFromTime(local) : YearFromTime(local), 1)),
                'h' => new Part("hour", Number(cycle switch { "h11" => hour % 12, _ => hour % 12 == 0 ? 12 : hour % 12 }, count)),
                'H' => new Part("hour", Number(cycle == "h24" && hour == 0 ? 24 : hour, count)),
                'm' => new Part("minute", Number(MinFromTime(local), 2)),
                's' => new Part("second", Number(SecFromTime(local), 2)),
                'f' => new Part("fractionalSecond", Number(MsFromTime(local), 3)[..count]),
                't' => new Part("dayPeriod", hour < 12 ? info.AMDesignator : info.PMDesignator),
                'B' => new Part("dayPeriod", IntlTables.DayPeriod(Language, DayPeriod ?? "short", (int)hour, MinFromTime(local) == 0 && SecFromTime(local) == 0)
                    ?? (hour < 12 ? info.AMDesignator : info.PMDesignator)),
                'g' => new Part("era", YearFromTime(local) > 0 ? (Language == "de" ? "n. Chr." : "AD") : (Language == "de" ? "v. Chr." : "BC")),
                'z' => new Part("timeZoneName", ZoneName(tv, count == 4 ? "long" : TimeZoneName ?? "short")),
                _ => new Part("literal", string.Empty),
            });
        }

        return parts;
    }

    private double Offset(double tv) => OffsetMinutes is { } minutes ? minutes * 60000.0 : OffsetAt(Zone, tv);

    private string ZoneName(double tv, string style)
    {
        var offset = Offset(tv);
        var minutes = (long)Math.Round(offset / 60000);
        var sign = minutes < 0 ? "-" : "+";
        var absolute = Math.Abs(minutes);
        var longOffset = minutes == 0 ? "GMT" : $"GMT{sign}{absolute / 60:00}:{absolute % 60:00}";
        var shortOffset = minutes == 0 ? "GMT" : $"GMT{sign}{absolute / 60}" + (absolute % 60 != 0 ? $":{absolute % 60:00}" : string.Empty);
        if (style == "longOffset" || OffsetMinutes is not null && style is "long" or "longGeneric")
        {
            // An offset zone has no name of its own: its long names are the offset (as Chrome, "GMT+01:00").
            return longOffset;
        }

        if (OffsetMinutes is not null)
        {
            return shortOffset;
        }
        if (IanaId(Zone) == "UTC")
        {
            return style is "long" or "longGeneric" ? "Coordinated Universal Time" : "UTC";
        }

        var instant = new DateTime(DateTime.UnixEpoch.Ticks + (long)Math.Clamp(tv, -62135596800000 + MsPerDay, 253402300799999 - MsPerDay) * TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
        var daylight = Zone.IsDaylightSavingTime(instant);
        switch (style)
        {
            case "long":
                return daylight ? Zone.DaylightName : Zone.StandardName;
            case "longGeneric":
                return Zone.StandardName.Replace(" Standard", string.Empty, StringComparison.Ordinal);
            case "shortOffset":
                return shortOffset;
        }

        if (Language == "en" && DataLocale.EndsWith("US", StringComparison.Ordinal))
        {
            var us = TimeZoneId switch
            {
                "America/New_York" or "America/Detroit" or "America/Toronto" or "US/Eastern" => "E",
                "America/Chicago" or "US/Central" => "C",
                "America/Denver" or "America/Phoenix" or "US/Mountain" => "M",
                "America/Los_Angeles" or "US/Pacific" => "P",
                _ => null,
            };
            if (us is not null)
            {
                return style == "shortGeneric" ? us + "T" : us + (daylight ? "DT" : "ST");
            }
        }

        return shortOffset;
    }

    /// <summary>
    /// formatRange: one text when both format the same. Otherwise both ends joined by an en dash; in en and de (CLDR's
    /// interval formats) the fields larger than the largest one that differs stay shared when they stand before or after
    /// the differing ones ("Jan 3 – 5, 2019", "10:00 – 11:00 AM", "3.–5. März 2019"; a differing time from the hour on), while a numeric date, a differing date with a time, a
    /// time with seconds (CLDR has no interval format for them), the era or the time zone name repeat the whole format.
    /// </summary>
    public List<Part> FormatRangeToParts(double start, double end)
    {
        var first = FormatToParts(start);
        var second = FormatToParts(end);
        if (string.Concat(first.Select(p => p.Value)) == string.Concat(second.Select(p => p.Value)))
        {
            return first.Select(p => p with { Source = "shared" }).ToList();
        }

        var pattern = Pattern().ToList();
        static int Rank(char field) => field switch { 'y' => 6, 'M' => 5, 'd' => 4, 't' or 'B' => 3, 'h' or 'H' => 2, 'm' => 1, 's' or 'f' => 0, _ => -1 };
        var largest = Enumerable.Range(0, pattern.Count).Where(i => first[i].Value != second[i].Value).Max(i => pattern[i].Field is 'g' or 'z' ? 7 : Rank(pattern[i].Field));
        var numericDate = pattern.Any(t => t.Field == 'M' && t.Count < 3) || !pattern.Any(t => t.Field == 'M');
        var full = !IntlTables.SharesRangeFields(Language) || largest == 7 || pattern.Any(t => t.Field == 's') || largest >= 4 && (numericDate || pattern.Any(t => Rank(t.Field) is >= 0 and <= 3));
        // A differing time repeats the clock from the hour on ("3:00 – 3:30 AM"), never a minute alone.
        var threshold = largest == 1 ? 2 : largest;
        var inSpan = Enumerable.Range(0, pattern.Count).Where(i => full || Rank(pattern[i].Field) is >= 0 && Rank(pattern[i].Field) <= threshold).ToList();
        var (from, to) = (inSpan[0], inSpan[^1]);
        if (!full && pattern[to].Field == 'd' && pattern[to].Count < 3 && IntlTables.DaySuffix(Language) is { } suffix
            && to + 1 < pattern.Count && pattern[to + 1].Field == '\0' && first[to + 1].Value.StartsWith(suffix, StringComparison.Ordinal))
        {
            // The day keeps its suffix on both ends ("3.–5. März"): the literal after it is split.
            var rest = first[to + 1].Value[suffix.Length..];
            pattern.Insert(to + 1, ('\0', 0, suffix));
            foreach (var list in new[] { first, second })
            {
                list[to + 1] = new Part("literal", rest);
                list.Insert(to + 1, new Part("literal", suffix));
            }

            to++;
        }

        var weekday = pattern.Any(t => t.Field == 'd' && t.Count >= 3);
        var parts = first.Take(from).Select(p => p with { Source = "shared" }).ToList();
        parts.AddRange(first.Skip(from).Take(to - from + 1).Select(p => p with { Source = "startRange" }));
        parts.Add(new Part("literal", IntlTables.RangeSeparator(Language, compact: !full && (largest <= 3 || largest == 4 && !weekday)), "shared"));
        parts.AddRange(second.Skip(from).Take(to - from + 1).Select(p => p with { Source = "endRange" }));
        parts.AddRange(first.Skip(to + 1).Select(p => p with { Source = "shared" }));
        return parts.Where(p => p.Value.Length > 0).ToList();
    }

    // ----- Time zones -----

    private static readonly Lazy<Dictionary<string, string>> ZoneIds = new(() =>
    {
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var zone in TimeZoneInfo.GetSystemTimeZones())
        {
            ids.TryAdd(zone.Id, zone.Id);
            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana))
            {
                ids.TryAdd(iana, iana);
            }
        }

        return ids;
    });

    /// <summary>UTC and the names that link to it in tzdata, in their spelling.</summary>
    public static readonly string[] UtcNames = ["UTC", "Etc/UTC", "Etc/GMT", "GMT", "Etc/UCT", "UCT", "Etc/Zulu", "Zulu", "Etc/Universal", "Universal",
        "Etc/Greenwich", "Greenwich", "GMT0", "Etc/GMT0", "Etc/GMT+0", "Etc/GMT-0", "GMT+0", "GMT-0"];

    /// <summary>An offset time zone ("+01", "+0130", "-01:30", hours below 24) with its normalised id ("+01:30") and minutes; null otherwise.</summary>
    public static (string Id, int Minutes)? ParseOffset(string name)
    {
        if (name.Length < 3 || name[0] is not ('+' or '-'))
        {
            return null;
        }

        var sign = name[0] == '-' ? -1 : 1;
        var body = name[1..].Replace(":", string.Empty, StringComparison.Ordinal);
        if (body.Length is not (2 or 4) || !body.All(char.IsAsciiDigit) || !(name.Length == 3 || name.Length == 5 && !name.Contains(':') || name.Length == 6 && name[3] == ':'))
        {
            return null;
        }

        var hours = int.Parse(body[..2], CultureInfo.InvariantCulture);
        var minutes = body.Length == 4 ? int.Parse(body[2..], CultureInfo.InvariantCulture) : 0;
        if (hours > 23 || minutes > 59)
        {
            return null;
        }

        var total = sign * (hours * 60 + minutes);
        return ($"{(total < 0 ? "-" : "+")}{hours:00}:{minutes:00}", total);
    }

    /// <summary>The canonical IANA id and the zone of a time zone name or offset ("+01:00"); null when it is not one.</summary>
    public static (string Id, TimeZoneInfo Zone)? FindZone(string name)
    {
        if (name.Length is >= 3 && name[0] is '+' or '-')
        {
            if (ParseOffset(name) is not { } offset)
            {
                return null;
            }

            try
            {
                return (offset.Id, TimeZoneInfo.CreateCustomTimeZone(offset.Id, TimeSpan.FromMinutes(offset.Minutes), offset.Id, offset.Id));
            }
            catch (ArgumentException)
            {
                // .NET takes offsets up to ±14:00 only.
                return null;
            }
        }

        if (UtcNames.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            return ("UTC", TimeZoneInfo.Utc);
        }

        if (!ZoneIds.Value.TryGetValue(name, out var canonical) && IanaTimeZones.Names.Value.TryGetValue(name, out var listed))
        {
            // A name of tzdata.zi the system has no file for (a legacy link, #1472), in the data's spelling.
            canonical = listed.Name;
        }

        if (canonical is null && !name.Contains('/'))
        {
            return null;
        }

        canonical ??= name;
        try
        {
            var zone = IanaTimeZones.Find(canonical) ?? TimeZoneInfo.FindSystemTimeZoneById(canonical);
            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) && !canonical.Contains('/'))
            {
                canonical = iana;
            }

            return (canonical, zone);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
        }
    }

    /// <summary>The IANA id of a zone (the system's local zone has its id on Linux, a Windows id is converted).</summary>
    public static string IanaId(TimeZoneInfo zone)
    {
        if (zone == TimeZoneInfo.Utc || zone.Id is "UTC" or "Etc/UTC" or "Etc/UCT" or "Universal" or "Zulu" or "Coordinated Universal Time")
        {
            return "UTC";
        }

        return zone.HasIanaId ? zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
    }
}
