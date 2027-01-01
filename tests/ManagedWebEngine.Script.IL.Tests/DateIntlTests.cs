namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>Date's local time across daylight saving changes and the Intl formats of de-AT, en-US and ja-JP (#1410).</summary>
public sealed class DateIntlTests
{
    private readonly TestHost _host = new();

    /// <summary>Runs the script in a realm whose local time zone is <paramref name="zone"/> and returns what it logged.</summary>
    private string Run(string script, string zone = "UTC")
    {
        var realm = (Realm)new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));
        realm.TimeZone = TimeZoneInfo.FindSystemTimeZoneById(zone);
        realm.DefaultLocale = "en-US";
        var result = realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        // Chrome and ICU write a narrow no-break space before AM/PM in some versions; the tests compare with a plain one.
        return string.Join("\n", _host.Lines).Replace(' ', ' ');
    }

    [Fact]
    public void LocalTimeAcrossTheDaylightSavingChangesInVienna()
    {
        var output = Run("""
            // 31 March 2024, 02:30 does not exist: read with the offset before the change, it is 03:30 summer time.
            var gap = new Date(2024, 2, 31, 2, 30);
            console.log(gap.toISOString(), gap.getHours(), gap.getTimezoneOffset());
            // 27 October 2024, 02:30 exists twice: the first one (summer time) is taken.
            var twice = new Date(2024, 9, 27, 2, 30);
            console.log(twice.toISOString(), twice.getTimezoneOffset());
            var later = new Date(twice.getTime() + 3600000);
            console.log(later.getHours() + ':' + later.getMinutes(), later.getTimezoneOffset());
            console.log(new Date(2024, 0, 15, 12).toString().slice(0, 33));
            console.log(new Date(2024, 6, 15, 12).toString().slice(0, 33));
            var d = new Date(2024, 2, 30, 12); d.setDate(31); console.log(d.getHours(), d.toISOString());
            """, "Europe/Vienna");
        Assert.Equal("""
            2024-03-31T01:30:00.000Z 3 -120
            2024-10-27T00:30:00.000Z -120
            2:30 -60
            Mon Jan 15 2024 12:00:00 GMT+0100
            Mon Jul 15 2024 12:00:00 GMT+0200
            12 2024-03-31T10:00:00.000Z
            """.ReplaceLineEndings("\n"), output);
    }

    [Fact]
    public void LocalTimeAcrossTheDaylightSavingChangesInNewYork()
    {
        var output = Run("""
            var gap = new Date(2024, 2, 10, 2, 30);
            console.log(gap.toISOString(), gap.getHours(), gap.getTimezoneOffset());
            var twice = new Date(2024, 10, 3, 1, 30);
            console.log(twice.toISOString(), twice.getTimezoneOffset());
            var later = new Date(twice.getTime() + 3600000);
            console.log(later.getHours() + ':' + later.getMinutes(), later.getTimezoneOffset());
            console.log(Date.parse('2024-11-03T01:30:00') === twice.getTime(), Date.parse('2024-11-03') === Date.UTC(2024, 10, 3));
            console.log(new Date(Date.UTC(2024, 0, 2, 15, 4, 5)).toString().slice(0, 33));
            """, "America/New_York");
        Assert.Equal("""
            2024-03-10T07:30:00.000Z 3 240
            2024-11-03T05:30:00.000Z 240
            1:30 300
            true true
            Tue Jan 02 2024 10:04:05 GMT-0500
            """.ReplaceLineEndings("\n"), output);
    }

    [Fact]
    public void DateFormatsAndParsing()
    {
        var output = Run("""
            var d = new Date(Date.UTC(2024, 0, 2, 15, 4, 5, 6));
            console.log(d.toISOString());
            console.log(d.toUTCString());
            console.log(d.toDateString());
            console.log(JSON === undefined ? '' : '', d.toJSON());
            console.log(String(new Date(NaN)), Date.parse('Tue, 02 Jan 2024 15:04:05 GMT') === d.getTime() - 6);
            console.log(Date.parse('Jan 2, 2024 15:04:05 GMT+0100') === Date.UTC(2024, 0, 2, 14, 4, 5));
            console.log(Date.parse('2024/01/02') === Date.UTC(2024, 0, 2), new Date(8.64e15 + 1).getTime());
            """.Replace("JSON === undefined ? '' : '', ", string.Empty, StringComparison.Ordinal));
        Assert.Equal("""
            2024-01-02T15:04:05.006Z
            Tue, 02 Jan 2024 15:04:05 GMT
            Tue Jan 02 2024
            2024-01-02T15:04:05.006Z
            Invalid Date true
            true
            true NaN
            """.ReplaceLineEndings("\n"), output);
    }

    [Fact]
    public void FormatsOfDeAtEnUsAndJaJp()
    {
        var output = Run("""
            var d = new Date(Date.UTC(2024, 0, 2, 15, 4, 5));
            ['de-AT', 'en-US', 'ja-JP'].forEach(function (locale) {
              console.log(locale);
              console.log(d.toLocaleString(locale, { timeZone: 'UTC' }));
              console.log(d.toLocaleDateString(locale, { timeZone: 'UTC' }));
              console.log(d.toLocaleTimeString(locale, { timeZone: 'UTC' }));
              console.log(new Intl.DateTimeFormat(locale, { dateStyle: 'long', timeZone: 'UTC' }).format(d));
              console.log((1234567.891).toLocaleString(locale));
              console.log(new Intl.NumberFormat(locale, { style: 'percent' }).format(0.256));
              console.log(new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' }).format(1234.5));
              console.log(new Intl.PluralRules(locale).select(1), new Intl.PluralRules(locale).select(2));
              console.log(new Intl.RelativeTimeFormat(locale).format(-3, 'day'));
              console.log(new Intl.ListFormat(locale).format(['a', 'b', 'c']));
            });
            """);
        Assert.Equal("""
            de-AT
            2.1.2024, 15:04:05
            2.1.2024
            15:04:05
            2. Jänner 2024
            1 234 567,891
            26 %
            € 1.234,50
            one other
            vor 3 Tagen
            a, b und c
            en-US
            1/2/2024, 3:04:05 PM
            1/2/2024
            3:04:05 PM
            January 2, 2024
            1,234,567.891
            26%
            €1,234.50
            one other
            3 days ago
            a, b, and c
            ja-JP
            2024/1/2 15:04:05
            2024/1/2
            15:04:05
            2024年1月2日
            1,234,567.891
            26%
            €1,234.50
            other other
            3 日前
            a、b、c
            """.ReplaceLineEndings("\n"), output.Replace(' ', ' '));
    }

    [Fact]
    public void IntlServices()
    {
        var output = Run("""
            console.log(Intl.getCanonicalLocales(['EN-us', 'de-at']).join());
            console.log(new Intl.Locale('de-AT', { hourCycle: 'h23' }).toString(), new Intl.Locale('ja').maximize().toString());
            var de = new Intl.Collator('de').compare;
            console.log(de('a', 'ä'), de('ä', 'b'), de('b', 'z'), 'a'.localeCompare('B', 'en'));
            console.log(new Intl.Collator('en', { numeric: true }).compare('item 10', 'item 9'));
            console.log(new Intl.NumberFormat('en-US', { notation: 'compact' }).format(1234), new Intl.NumberFormat('en-US', { notation: 'compact' }).format(1250000));
            console.log(new Intl.NumberFormat('en-US', { style: 'unit', unit: 'kilometer-per-hour' }).format(50));
            console.log(new Intl.NumberFormat('en-US').formatToParts(-1234.5).map(function (p) { return p.type + ':' + p.value; }).join('|'));
            console.log(new Intl.DateTimeFormat('en-US', { timeZone: 'America/New_York', timeZoneName: 'short', hour: 'numeric' }).format(Date.UTC(2024, 6, 1, 16)));
            console.log(new Intl.DateTimeFormat('en-US', { timeZone: 'UTC' }).resolvedOptions().timeZone, new Intl.DateTimeFormat('en-US').resolvedOptions().locale);
            console.log(new Intl.DisplayNames('en', { type: 'region' }).of('AT'), new Intl.RelativeTimeFormat('en', { numeric: 'auto' }).format(1, 'day'));
            console.log(new Intl.DateTimeFormat('en-US', { timeZone: 'UTC' }).formatRange(Date.UTC(2024, 0, 2), Date.UTC(2024, 0, 5)));
            """);
        Assert.Equal("""
            en-US,de-AT
            de-AT-u-hc-h23 ja-Jpan-JP
            -1 -1 -1 -1
            1
            1.2K 1.3M
            50 km/h
            minusSign:-|integer:1|group:,|integer:234|decimal:.|fraction:5
            12 PM EDT
            UTC en-US
            Austria tomorrow
            1/2/2024 – 1/5/2024
            """.ReplaceLineEndings("\n"), output);
    }

    /// <summary>Intl.DurationFormat and Temporal.Duration's toLocaleString on it (#1588).</summary>
    [Fact]
    public void DurationFormat()
    {
        var output = Run("""
            console.log(new Intl.DurationFormat('en', { style: 'long' }).format({ hours: 1, minutes: 2, seconds: 3 }));
            console.log(new Intl.DurationFormat('en').format({ days: 1, hours: 2 }));
            console.log(new Intl.DurationFormat('en', { style: 'digital' }).format({ hours: 1, minutes: 2, seconds: 3, milliseconds: 450 }));
            console.log(new Intl.DurationFormat('en', { style: 'digital' }).format({ hours: -1, minutes: -2 }));
            console.log(new Intl.DurationFormat('en', { style: 'digital', fractionalDigits: 2 }).format({ seconds: 3, milliseconds: 456 }));
            console.log(new Intl.DurationFormat('en', { style: 'digital' }).format({ seconds: 10000000, nanoseconds: 1 }));
            console.log(new Intl.DurationFormat('en', { style: 'short' }).formatToParts({ hours: 1, minutes: 5 })
                .map(function (p) { return p.type + ':' + p.value + (p.unit ? '/' + p.unit : ''); }).join('|'));
            var o = new Intl.DurationFormat('en', { hours: 'numeric' }).resolvedOptions();
            console.log(o.style, o.hours, o.minutes, o.seconds, o.milliseconds, o.minutesDisplay, o.fractionalDigits);
            console.log(Temporal.Duration.from('PT1H30M').toLocaleString('en', { style: 'long' }));
            try { new Intl.DurationFormat('en', { hours: 'numeric', minutes: 'long' }); } catch (e) { console.log(e.name); }
            try { new Intl.DurationFormat().format({ hours: 1, minutes: -1 }); } catch (e) { console.log(e.name); }
            console.log(Object.prototype.toString.call(new Intl.DurationFormat()));
            """);
        Assert.Equal("""
            1 hour, 2 minutes, 3 seconds
            1 day, 2 hr
            1:02:03.45
            -1:02:00
            0:00:03.45
            0:00:10000000.000000001
            integer:1/hour|literal: /hour|unit:hr/hour|literal:, |integer:5/minute|literal: /minute|unit:min/minute
            short numeric 2-digit 2-digit numeric always undefined
            1 hour, 30 minutes
            RangeError
            RangeError
            [object Intl.DurationFormat]
            """.ReplaceLineEndings("\n"), output);
    }

    /// <summary>
    /// A host whose local zone is UTC names it "UTC", as a format with timeZone 'UTC' does (#1605). The zone is Etc/UTC,
    /// an own TimeZoneInfo object like a Linux host's local zone; FindSystemTimeZoneById("UTC") would be TimeZoneInfo.Utc itself.
    /// </summary>
    [Fact]
    public void DateTimeFormatNamesTheLocalUtcZone()
    {
        var output = Run("""
            console.log(new Intl.DateTimeFormat('en-US', { timeZoneName: 'short' }).format(0),
                new Intl.DateTimeFormat('en-US', { timeZoneName: 'short', timeZone: 'Etc/UTC' }).format(0));
            """, "Etc/UTC");
        Assert.Equal("1/1/1970, UTC 1/1/1970, UTC", output);
    }

    /// <summary>The Intl Locale Info methods and the firstDayOfWeek and variants options of Intl.Locale (#1588).</summary>
    [Fact]
    public void LocaleInfo()
    {
        var output = Run("""
            function week(tag) { var w = new Intl.Locale(tag).getWeekInfo(); return w.firstDay + '/' + w.weekend.join(','); }
            console.log(week('en-US'), week('de'), week('fa'), week('en-US-u-rg-dezzzz'), week('en-u-fw-mon'));
            console.log(new Intl.Locale('en-US').getHourCycles().join(), new Intl.Locale('en-GB').getHourCycles().join(), new Intl.Locale('en-u-sd-gbeng').getHourCycles().join());
            console.log(new Intl.Locale('th').getCalendars().join(), new Intl.Locale('en-u-ca-japanese').getCalendars().join());
            console.log(new Intl.Locale('ar').getTextInfo().direction, new Intl.Locale('en').getTextInfo().direction, new Intl.Locale('en-Zzzz').getTextInfo().direction);
            console.log(new Intl.Locale('en').getCollations().join(), new Intl.Locale('de-u-co-phonebk').getCollations().join(), new Intl.Collator('en', { collation: 'eor' }).resolvedOptions().collation);
            console.log(new Intl.Locale('fa').getNumberingSystems().join(), new Intl.Locale('en').getNumberingSystems().join(), new Intl.Locale('en').getTimeZones());
            console.log(new Intl.Locale('en', { firstDayOfWeek: 0, variants: 'Fonipa-1996' }).toString(), new Intl.Locale('en-u-fw-tue').firstDayOfWeek, new Intl.Locale('de-1996').variants);
            try { new Intl.Locale('en', { variants: 'fonipa-fonipa' }); } catch (e) { console.log(e.name); }
            """);
        Assert.Equal("""
            7/6,7 1/6,7 6/5 1/6,7 1/6,7
            h12 h23 h23
            buddhist,gregory japanese
            rtl ltr undefined
            emoji,eor phonebk eor
            arabext latn undefined
            en-1996-fonipa-u-fw-sun tue 1996
            RangeError
            """.ReplaceLineEndings("\n"), output);
    }

    /// <summary>
    /// Intl.DateTimeFormat in de-AT, en-US and ja-JP (#1605): Vienna across both daylight saving changes with the time zone
    /// names, offset zones beyond .NET's ±14:00, UTC's links as given, the hc keyword, the styles, the era, the legacy
    /// constructor, and the en and de data of IntlTables: day periods, the German weekday and the shared fields of a range.
    /// </summary>
    [Fact]
    public void DateTimeFormatAcrossTheDaylightSavingChangesInVienna()
    {
        var output = Run("""
            var before = Date.UTC(2024, 2, 31, 0, 59), after = Date.UTC(2024, 2, 31, 1, 0);
            var back = Date.UTC(2024, 9, 27, 0, 30), again = Date.UTC(2024, 9, 27, 1, 30);
            ['de-AT', 'en-US', 'ja-JP'].forEach(function (tag) {
                var f = new Intl.DateTimeFormat(tag, { timeZone: 'Europe/Vienna', hour: 'numeric', minute: 'numeric', timeZoneName: 'shortOffset' });
                console.log(tag, [before, after, back, again].map(function (t) { return f.format(t); }).join(' | '));
                console.log(tag, new Intl.DateTimeFormat(tag, { timeZone: 'Europe/Vienna', dateStyle: 'short', timeStyle: 'short' }).format(after));
            });
            var parts = new Intl.DateTimeFormat('de-AT', { timeZone: 'Europe/Vienna', hour: '2-digit', minute: '2-digit', second: '2-digit', fractionalSecondDigits: 2 }).formatToParts(after + 450);
            console.log(parts.map(function (p) { return p.type + ':' + p.value; }).join('|'));
            console.log(new Intl.DateTimeFormat('en', { timeZone: '+1412', timeStyle: 'short' }).format(Date.UTC(1995, 11, 17, 3, 24)),
                new Intl.DateTimeFormat('en', { timeZone: '-2100' }).resolvedOptions().timeZone,
                new Intl.DateTimeFormat('en', { timeZone: 'etc/uct' }).resolvedOptions().timeZone);
            console.log(['long', 'longGeneric', 'short'].map(function (style) {
                return new Intl.DateTimeFormat('en', { timeZone: '+01:00', timeZoneName: style, hour: 'numeric' }).format(0); }).join(' | '),
                '|', new Intl.DateTimeFormat('de-AT', { timeZone: '-2130', timeZoneName: 'long', hour: 'numeric' }).format(0));
            console.log(new Intl.DateTimeFormat('en-US-u-hc-h11', { hour: 'numeric', hour12: false }).resolvedOptions().locale,
                new Intl.DateTimeFormat('en-US-u-hc-h11').resolvedOptions().locale,
                new Intl.DateTimeFormat('ja-JP', { hour: 'numeric', hour12: true }).resolvedOptions().hourCycle);
            console.log(new Intl.DateTimeFormat('en-US', { year: 'numeric', era: 'short', timeZone: 'UTC' }).format(-62151602400000),
                new Intl.DateTimeFormat('en-US-u-nu-arab', { second: 'numeric', fractionalSecondDigits: 3 }).format(789));
            var hours = [0, 9, 12, 15, 19].map(function (h) { return Date.UTC(2024, 6, 15, h - 2); });
            console.log(hours.map(function (t) { return new Intl.DateTimeFormat('en', { hour: 'numeric', dayPeriod: 'long' }).format(t); }).join('|'));
            console.log(hours.map(function (t) { return new Intl.DateTimeFormat('de-AT', { dayPeriod: 'short' }).format(t); }).join('|'));
            console.log(new Intl.DateTimeFormat('de-AT', { weekday: 'short', day: 'numeric', month: 'long' }).format(new Date(2022, 11, 24)));
            var range = new Intl.DateTimeFormat('en-US', { year: 'numeric', month: 'short', day: 'numeric' });
            console.log(range.formatRange(before, before + 2 * 86400000), '|', range.formatRange(before, back), '|',
                new Intl.DateTimeFormat('en-US', { hour: 'numeric', minute: 'numeric' }).formatRange(after, after + 3600000), '|',
                new Intl.DateTimeFormat('ja-JP', { year: 'numeric', month: 'short', day: 'numeric' }).formatRange(before, before + 2 * 86400000));
            var clock = { hour: 'numeric', minute: 'numeric' }, days = { day: 'numeric', month: 'long', year: 'numeric' };
            console.log(new Intl.DateTimeFormat('en-US', clock).formatRange(after, after + 1800000), '|',
                new Intl.DateTimeFormat('de-AT', clock).formatRange(after, after + 1800000), '|',
                new Intl.DateTimeFormat('de-AT', days).formatRange(back, back + 2 * 86400000), '|',
                new Intl.DateTimeFormat('de-AT', { weekday: 'short', day: 'numeric', month: 'long', year: 'numeric' }).formatRange(back, back + 2 * 86400000), '|',
                new Intl.DateTimeFormat('de-AT', days).formatRange(before, back));
            console.log(new Intl.DateTimeFormat('en-GB', { dateStyle: 'short' }).format(after), new Intl.DateTimeFormat('en-US', { dateStyle: 'short' }).format(after));
            console.log(range.formatRangeToParts(before, before + 2 * 86400000).map(function (p) { return p.value + ':' + p.source; }).join('|'));
            var legacy = Object.create(Intl.DateTimeFormat.prototype);
            console.log(Intl.DateTimeFormat.call(legacy) === legacy, Intl.DateTimeFormat.prototype.resolvedOptions.call(legacy).locale,
                Object.prototype.toString.call(new Intl.DateTimeFormat()));
            """, "Europe/Vienna");
        Assert.Equal("""
            de-AT 01:59 GMT+1 | 03:00 GMT+2 | 02:30 GMT+2 | 02:30 GMT+1
            de-AT 31.03.24, 03:00
            en-US 1:59 AM GMT+1 | 3:00 AM GMT+2 | 2:30 AM GMT+2 | 2:30 AM GMT+1
            en-US 3/31/24, 3:00 AM
            ja-JP 1:59 GMT+1 | 3:00 GMT+2 | 2:30 GMT+2 | 2:30 GMT+1
            ja-JP 2024/03/31 3:00
            hour:03|literal::|minute:00|literal::|second:00|literal:,|fractionalSecond:45
            5:36 PM -21:00 Etc/UCT
            1 AM GMT+01:00 | 1 AM GMT+01:00 | 1 AM GMT+1 | 2 GMT-21:30
            en-US en-US-u-hc-h11 h11
            1 BC ٠٠٫٧٨٩
            12 at night|9 in the morning|12 noon|3 in the afternoon|7 in the evening
            nachts|morgens|mittags|nachm.|abends
            Sa., 24. Dezember
            Mar 31 – Apr 2, 2024 | Mar 31 – Oct 27, 2024 | 3:00 – 4:00 AM | 2024年3月31日 – 2024年4月2日
            3:00 – 3:30 AM | 03:00–03:30 | 27.–29. Oktober 2024 | So., 27. – Di., 29. Oktober 2024 | 31. März – 27. Oktober 2024
            31/03/2024 3/31/24
            Mar:startRange| :startRange|31:startRange| – :shared|Apr:endRange| :endRange|2:endRange|, :shared|2024:shared
            true en-US [object Intl.DateTimeFormat]
            """.ReplaceLineEndings("\n"), output);
    }
}
