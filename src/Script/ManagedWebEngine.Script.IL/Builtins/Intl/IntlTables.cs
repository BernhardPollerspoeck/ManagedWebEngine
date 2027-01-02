using System.Globalization;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The own tables of what .NET globalization does not expose: the CLDR plural rules of the common languages, the relative
/// time and list patterns of en, de and ja (other languages fall back to en), likely subtags and script names, and the date
/// format data of en and de that .NET lacks (day periods, interval formats, #1605).
/// </summary>
internal static class IntlTables
{
    // ----- Plural rules (CLDR plurals.xml, operands n, i, v, f) -----

    public static string PluralCategory(string language, bool ordinal, double n, string integer, string fraction)
    {
        var i = double.TryParse(integer, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        var v = fraction.Length;
        var i10 = i % 10;
        var i100 = i % 100;
        if (ordinal)
        {
            return language switch
            {
                "en" => n % 10 == 1 && n % 100 != 11 ? "one" : n % 10 == 2 && n % 100 != 12 ? "two" : n % 10 == 3 && n % 100 != 13 ? "few" : "other",
                "fr" => n == 1 ? "one" : "other",
                "it" => n is 11 or 8 or 80 or 800 ? "many" : "other",
                "sv" => n % 10 is 1 or 2 && n % 100 is not (11 or 12) ? "one" : "other",
                _ => "other",
            };
        }

        return language switch
        {
            "ja" or "zh" or "ko" or "th" or "vi" or "id" or "ms" or "lo" or "my" => "other",
            "fr" => i is 0 or 1 ? "one" : i != 0 && i % 1000000 == 0 && v == 0 ? "many" : "other",
            "pt" => i is 0 or 1 ? "one" : i != 0 && i % 1000000 == 0 && v == 0 ? "many" : "other",
            "es" or "it" or "ca" => n == 1 && v == 0 ? "one" : i != 0 && i % 1000000 == 0 && v == 0 ? "many" : "other",
            "ru" or "uk" or "be" => v != 0 ? "other"
                : i10 == 1 && i100 != 11 ? "one"
                : i10 is >= 2 and <= 4 && i100 is < 12 or > 14 ? "few"
                : "many",
            "pl" => v != 0 ? "other"
                : i == 1 ? "one"
                : i10 is >= 2 and <= 4 && i100 is < 12 or > 14 ? "few"
                : "many",
            "cs" or "sk" => v != 0 ? "many" : i == 1 ? "one" : i is >= 2 and <= 4 ? "few" : "other",
            "ar" => n == 0 ? "zero" : n == 1 ? "one" : n == 2 ? "two" : n % 100 is >= 3 and <= 10 ? "few" : n % 100 is >= 11 and <= 99 ? "many" : "other",
            "he" => i == 1 && v == 0 || i == 0 && v != 0 ? "one" : i == 2 && v == 0 ? "two" : "other",
            "hi" or "bn" or "fa" or "am" or "zu" => i == 0 || n == 1 ? "one" : "other",
            "tr" or "el" or "hu" or "nb" or "no" or "da" or "fi" or "et" or "sv" or "nl" or "de" or "en" or "bg" or "ka" or "sw" or "ur" =>
                language is "tr" or "el" or "hu" or "nb" or "no" or "bg" or "ka" ? (n == 1 ? "one" : "other") : (i == 1 && v == 0 ? "one" : "other"),
            _ => i == 1 && v == 0 ? "one" : "other",
        };
    }

    public static string[] PluralCategories(string language, bool ordinal)
    {
        if (ordinal)
        {
            return language switch
            {
                "en" => ["few", "one", "other", "two"],
                "fr" or "sv" => ["one", "other"],
                "it" => ["many", "other"],
                _ => ["other"],
            };
        }

        return language switch
        {
            "ja" or "zh" or "ko" or "th" or "vi" or "id" or "ms" or "lo" or "my" => ["other"],
            "fr" or "pt" or "es" or "it" or "ca" => ["many", "one", "other"],
            "ru" or "uk" or "be" or "pl" => ["few", "many", "one", "other"],
            "cs" or "sk" => ["few", "many", "one", "other"],
            "ar" => ["few", "many", "one", "other", "two", "zero"],
            "he" => ["one", "other", "two"],
            _ => ["one", "other"],
        };
    }

    // ----- Relative time (CLDR dateFields) -----

    public static readonly string[] RelativeUnits = ["second", "minute", "hour", "day", "week", "month", "quarter", "year"];

    /// <summary>The words of a relative time: the "auto" phrase for -1, 0, 1 (and ±2 where the language has one) or the pattern.</summary>
    public static string? AutoPhrase(string language, string unit, double value)
    {
        var key = value == 0 && double.IsNegative(value) ? "0" : value.ToString(CultureInfo.InvariantCulture);
        return language switch
        {
            "de" => (unit, key) switch
            {
                ("day", "-2") => "vorgestern", ("day", "-1") => "gestern", ("day", "0") => "heute", ("day", "1") => "morgen", ("day", "2") => "übermorgen",
                ("second", "0") => "jetzt", ("minute", "0") => "in dieser Minute", ("hour", "0") => "in dieser Stunde",
                ("week", "-1") => "letzte Woche", ("week", "0") => "diese Woche", ("week", "1") => "nächste Woche",
                ("month", "-1") => "letzten Monat", ("month", "0") => "diesen Monat", ("month", "1") => "nächsten Monat",
                ("quarter", "-1") => "letztes Quartal", ("quarter", "0") => "dieses Quartal", ("quarter", "1") => "nächstes Quartal",
                ("year", "-1") => "letztes Jahr", ("year", "0") => "dieses Jahr", ("year", "1") => "nächstes Jahr",
                _ => null,
            },
            "ja" => (unit, key) switch
            {
                ("day", "-2") => "一昨日", ("day", "-1") => "昨日", ("day", "0") => "今日", ("day", "1") => "明日", ("day", "2") => "明後日",
                ("second", "0") => "今", ("minute", "0") => "1 分以内", ("hour", "0") => "1 時間以内",
                ("week", "-1") => "先週", ("week", "0") => "今週", ("week", "1") => "来週",
                ("month", "-1") => "先月", ("month", "0") => "今月", ("month", "1") => "来月",
                ("quarter", "-1") => "前四半期", ("quarter", "0") => "今四半期", ("quarter", "1") => "翌四半期",
                ("year", "-1") => "昨年", ("year", "0") => "今年", ("year", "1") => "来年",
                _ => null,
            },
            _ => (unit, key) switch
            {
                ("day", "-1") => "yesterday", ("day", "0") => "today", ("day", "1") => "tomorrow",
                ("second", "0") => "now", ("minute", "0") => "this minute", ("hour", "0") => "this hour",
                (_, "-1") when unit is "week" or "month" or "quarter" or "year" => "last " + unit,
                (_, "0") when unit is "week" or "month" or "quarter" or "year" => "this " + unit,
                (_, "1") when unit is "week" or "month" or "quarter" or "year" => "next " + unit,
                _ => null,
            },
        };
    }

    /// <summary>The text before and after the number of a relative time.</summary>
    public static (string Before, string After) RelativePattern(string language, string style, string unit, bool past, string plural)
    {
        var one = plural == "one";
        switch (language)
        {
            case "de":
            {
                var (singular, dative) = style == "long"
                    ? unit switch
                    {
                        "second" => ("Sekunde", "Sekunden"), "minute" => ("Minute", "Minuten"), "hour" => ("Stunde", "Stunden"),
                        "day" => ("Tag", "Tagen"), "week" => ("Woche", "Wochen"), "month" => ("Monat", "Monaten"),
                        "quarter" => ("Quartal", "Quartalen"), _ => ("Jahr", "Jahren"),
                    }
                    : unit switch
                    {
                        "second" => ("Sek.", "Sek."), "minute" => ("Min.", "Min."), "hour" => ("Std.", "Std."),
                        "day" => ("Tag", "Tagen"), "week" => ("Woche", "Wochen"), "month" => ("Monat", "Monaten"),
                        "quarter" => ("Quart.", "Quart."), _ => ("Jahr", "Jahren"),
                    };
                return (past ? "vor " : "in ", " " + (one ? singular : dative));
            }

            case "ja":
            {
                var word = unit switch
                {
                    "second" => "秒", "minute" => "分", "hour" => "時間", "day" => "日", "week" => "週間", "month" => "か月", "quarter" => "四半期", _ => "年",
                };
                return (string.Empty, " " + word + (past ? "前" : "後"));
            }

            default:
            {
                var name = style == "long"
                    ? unit + (one ? string.Empty : "s")
                    : unit switch
                    {
                        "second" => "sec.", "minute" => "min.", "hour" => "hr.", "day" => one ? "day" : "days", "week" => "wk.", "month" => "mo.",
                        "quarter" => one ? "qtr." : "qtrs.", _ => "yr.",
                    };
                return past ? (string.Empty, " " + name + " ago") : ("in ", " " + name);
            }
        }
    }

    // ----- Lists (CLDR listPatterns) -----

    /// <summary>The separator between two middle elements and before the last one (and for exactly two).</summary>
    public static (string Middle, string End, string Pair) ListPattern(string language, string type, string style)
    {
        return language switch
        {
            "de" => type switch
            {
                "disjunction" => (", ", " oder ", " oder "),
                "unit" => style == "narrow" ? (" ", " ", " ") : (", ", " und ", " und "),
                _ => (", ", " und ", " und "),
            },
            "ja" => type switch
            {
                "disjunction" => ("、", "、または", "または"),
                "unit" => style == "long" ? (" ", " ", " ") : (" ", " ", " "),
                _ => ("、", "、", "、"),
            },
            _ => type switch
            {
                "disjunction" => (", ", ", or ", " or "),
                "unit" => style == "narrow" ? (" ", " ", " ") : (", ", ", ", ", "),
                _ => style switch
                {
                    "short" => (", ", ", & ", " & "),
                    "narrow" => (", ", ", ", ", "),
                    _ => (", ", ", and ", " and "),
                },
            },
        };
    }

    // ----- Likely subtags (a small part of CLDR likelySubtags) -----

    private static readonly Dictionary<string, string> Likely = new(StringComparer.Ordinal)
    {
        ["en"] = "en-Latn-US", ["de"] = "de-Latn-DE", ["fr"] = "fr-Latn-FR", ["es"] = "es-Latn-ES", ["it"] = "it-Latn-IT", ["ja"] = "ja-Jpan-JP",
        ["zh"] = "zh-Hans-CN", ["ko"] = "ko-Kore-KR", ["ru"] = "ru-Cyrl-RU", ["ar"] = "ar-Arab-EG", ["pt"] = "pt-Latn-BR", ["nl"] = "nl-Latn-NL",
        ["pl"] = "pl-Latn-PL", ["sv"] = "sv-Latn-SE", ["tr"] = "tr-Latn-TR", ["he"] = "he-Hebr-IL", ["hi"] = "hi-Deva-IN", ["und"] = "en-Latn-US",
        ["sr"] = "sr-Cyrl-RS", ["uk"] = "uk-Cyrl-UA", ["cs"] = "cs-Latn-CZ", ["el"] = "el-Grek-GR", ["th"] = "th-Thai-TH", ["fa"] = "fa-Arab-IR", ["bn"] = "bn-Beng-BD",
        ["zh-TW"] = "zh-Hant-TW", ["zh-HK"] = "zh-Hant-HK", ["zh-Hant"] = "zh-Hant-TW",
    };

    public static (string Language, string? Script, string? Region) Maximize(string language, string? script, string? region)
    {
        string? found = null;
        foreach (var key in new[] { $"{language}-{script}", $"{language}-{region}", language })
        {
            if (Likely.TryGetValue(key, out found))
            {
                break;
            }
        }

        if (found is null)
        {
            return (language, script, region);
        }

        var parts = found.Split('-');
        return (language == "und" ? parts[0] : language, script ?? parts[1], region ?? parts[2]);
    }

    public static (string Language, string? Script, string? Region) Minimize(string language, string? script, string? region)
    {
        var max = Maximize(language, script, region);
        foreach (var (s, r) in new[] { ((string?)null, (string?)null), (null, max.Region), (max.Script, null) })
        {
            if (Maximize(max.Language, s, r) == max)
            {
                return (max.Language, s, r);
            }
        }

        return max;
    }

    // ----- Date format data of en and de that .NET does not have (CLDR gregorian calendar, #1605) -----

    /// <summary>
    /// The flexible day period (CLDR dayPeriods, format context) of en and de at an hour, as ICU formats it (no midnight; noon
    /// only at 12:00 sharp); null for other languages, which show .NET's AM/PM.
    /// </summary>
    public static string? DayPeriod(string language, string style, int hour, bool sharp) => language switch
    {
        "en" when hour == 12 && sharp => style == "narrow" ? "n" : "noon",
        "en" => hour switch { >= 6 and < 12 => "in the morning", >= 12 and < 18 => "in the afternoon", >= 18 and < 21 => "in the evening", _ => "at night" },
        "de" => hour switch
        {
            >= 5 and < 10 => "morgens",
            >= 10 and < 12 => style == "long" ? "vormittags" : "vorm.",
            12 => "mittags",
            >= 13 and < 18 => style == "long" ? "nachmittags" : "nachm.",
            >= 18 => "abends",
            _ => "nachts",
        },
        _ => null,
    };

    /// <summary>The abbreviated weekday of CLDR's format context where .NET's differs: German's ends with a full stop ("Sa.").</summary>
    public static string AbbreviatedWeekday(string language, string name) => language == "de" && !name.EndsWith('.') ? name + "." : name;

    /// <summary>
    /// Whether a date range of the language shows the fields both ends share once (CLDR intervalFormats of en and de:
    /// "Jan 3 – 5, 2019"); other languages repeat the whole format.
    /// </summary>
    public static bool SharesRangeFields(string language) => language is "en" or "de";

    /// <summary>
    /// The dash between the ends of a date range: de writes it without spaces where only the day (without a weekday) or the
    /// time differs ("3.–5. März", "03:00–03:30"), every other range and language with spaces.
    /// </summary>
    public static string RangeSeparator(string language, bool compact) => language == "de" && compact ? "–" : " – ";

    /// <summary>What stays with a numeric day on both ends of a range: de's full stop ("3.–5."); null for other languages.</summary>
    public static string? DaySuffix(string language) => language == "de" ? "." : null;

    // ----- Regional preferences of Intl Locale Info (a small part of CLDR's supplemental data, #1588) -----

    /// <summary>The calendars a region uses, the preferred first (CLDR calendarPreferenceData).</summary>
    public static string[] RegionCalendars(string region) => region switch
    {
        "TH" => ["buddhist", "gregory"],
        "JP" => ["gregory", "japanese"],
        "IN" => ["gregory", "indian"],
        "TW" => ["gregory", "roc", "chinese"],
        "IL" => ["gregory", "hebrew", "islamic", "islamic-civil", "islamic-tbla"],
        "IR" or "AF" => ["persian", "gregory", "islamic", "islamic-civil", "islamic-tbla"],
        "SA" => ["islamic-umalqura", "gregory", "islamic", "islamic-rgsa"],
        _ => ["gregory"],
    };

    /// <summary>The hour cycle a language uses in a region (CLDR timeData's preferred hour format).</summary>
    public static string HourCycle(string language, string region) => (language, region) switch
    {
        ("fr", "CA") => "h23",
        (_, "US" or "CA" or "AU" or "NZ" or "IN" or "PH" or "EG" or "SA" or "PK" or "BD" or "CO" or "MY") => "h12",
        _ => "h23",
    };

    /// <summary>The first day of the week and the weekend days of a region, 1 Monday to 7 Sunday (CLDR weekData).</summary>
    public static (int FirstDay, int[] Weekend) WeekData(string region)
    {
        var firstDay = region switch
        {
            "AE" or "AF" or "BH" or "DJ" or "DZ" or "EG" or "IQ" or "IR" or "JO" or "KW" or "LY" or "OM" or "QA" or "SD" or "SY" => 6,
            "MV" => 5,
            "AG" or "AS" or "BD" or "BR" or "BS" or "BT" or "BW" or "BZ" or "CA" or "CO" or "DM" or "DO" or "ET" or "GT" or "GU" or "HK" or "HN"
                or "ID" or "IL" or "IN" or "JM" or "JP" or "KE" or "KH" or "KR" or "LA" or "MH" or "MM" or "MO" or "MT" or "MX" or "MZ" or "NI"
                or "NP" or "PA" or "PE" or "PH" or "PK" or "PR" or "PT" or "PY" or "SA" or "SG" or "SV" or "TH" or "TT" or "TW" or "UM" or "US"
                or "VE" or "VI" or "WS" or "YE" or "ZA" or "ZW" => 7,
            _ => 1,
        };
        int[] weekend = region switch
        {
            "AE" or "BH" or "DZ" or "EG" or "IL" or "IQ" or "JO" or "KW" or "LY" or "OM" or "QA" or "SA" or "SD" or "SY" or "YE" => [5, 6],
            "AF" => [4, 5],
            "IR" => [5],
            "IN" or "UG" => [7],
            _ => [6, 7],
        };
        return (firstDay, weekend);
    }

    /// <summary>The writing direction of a script (Unicode's script metadata), null for a script this table does not know.</summary>
    public static string? ScriptDirection(string script) => script switch
    {
        "Adlm" or "Arab" or "Aran" or "Hebr" or "Mand" or "Mend" or "Nkoo" or "Rohg" or "Samr" or "Syrc" or "Thaa" or "Yezi" => "rtl",
        "Latn" or "Cyrl" or "Grek" or "Armn" or "Geor" or "Hani" or "Hans" or "Hant" or "Jpan" or "Kore" or "Hang" or "Hira" or "Kana"
            or "Deva" or "Beng" or "Guru" or "Gujr" or "Orya" or "Taml" or "Telu" or "Knda" or "Mlym" or "Sinh" or "Thai" or "Laoo"
            or "Tibt" or "Mymr" or "Khmr" or "Ethi" or "Mong" or "Cher" => "ltr",
        _ => null,
    };

    public static string? ScriptName(string code) => code switch
    {
        "Latn" => "Latin", "Cyrl" => "Cyrillic", "Arab" => "Arabic", "Grek" => "Greek", "Hebr" => "Hebrew", "Hans" => "Simplified Han",
        "Hant" => "Traditional Han", "Jpan" => "Japanese", "Kore" => "Korean", "Deva" => "Devanagari", "Thai" => "Thai", "Hira" => "Hiragana",
        "Kana" => "Katakana", "Hani" => "Han", "Armn" => "Armenian", "Geor" => "Georgian", "Beng" => "Bangla",
        _ => null,
    };
}
