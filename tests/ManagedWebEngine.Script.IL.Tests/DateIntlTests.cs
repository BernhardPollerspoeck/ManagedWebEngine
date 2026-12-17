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
}
