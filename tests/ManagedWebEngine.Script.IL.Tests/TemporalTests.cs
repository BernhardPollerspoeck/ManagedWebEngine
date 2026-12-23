namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// Temporal part 1 (#1471): Duration, Instant, the Plain types and Now in the ISO 8601 calendar; part 2 (#1472): ZonedDateTime
/// and the time zones under it.
/// </summary>
public sealed class TemporalTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public TemporalTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    private string Run(string script)
    {
        _host.Lines.Clear();
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    private string? ErrorName(string script) => _realm.Evaluate(new ScriptSource(script, "error.js")).Error?.Name;

    [Fact]
    public void PlainDateArithmeticConstrainsTheMonthEndAndDifferencesBalanceToTheLargestUnit()
    {
        Assert.Equal("""
            2024-02-29 2023-02-28
            P1Y1M3D P399D
            -P1Y1M5D
            2024-02-29T13:45:00.5[u-ca=iso8601]
            2024-02 03-31
            4 60 9 true
            """, Run("""
            var d = Temporal.PlainDate.from('2024-01-31');
            console.log(d.add({ months: 1 }).toString(), d.subtract({ years: 1 }).add({ months: 1 }).toString());
            var a = new Temporal.PlainDate(2023, 1, 28), b = new Temporal.PlainDate(2024, 3, 2);
            console.log(a.until(b, { largestUnit: 'years' }).toString(), a.until(b).toString());
            console.log(b.since(a, { largestUnit: 'year' }).negated().toString());
            console.log(Temporal.PlainDateTime.from({ year: 2024, month: 2, day: 29, hour: 13, minute: 45, second: 0, millisecond: 500 }).toString({ calendarName: 'always' }));
            console.log(d.toPlainYearMonth().add({ months: 1 }).toString(), Temporal.PlainMonthDay.from('--03-31').toString());
            var date = new Temporal.PlainDate(2024, 2, 29);
            console.log(date.dayOfWeek, date.dayOfYear, date.weekOfYear, date.inLeapYear);
            """));
    }

    [Fact]
    public void DurationsRoundAndTotalRelativeToAPlainDateAndBalanceTimeWithoutOne()
    {
        Assert.Equal("""
            PT1H30M P1DT1H
            P2Y
            P1M 1.5
            PT1.235S
            2 -1
            true true
            """, Run("""
            console.log(Temporal.Duration.from('PT1.5H').toString(), Temporal.Duration.from({ hours: 25 }).round({ largestUnit: 'day' }).toString());
            console.log(Temporal.Duration.from({ years: 1, months: 7 }).round({ smallestUnit: 'years', relativeTo: '2020-01-01' }).toString());
            console.log(Temporal.Duration.from({ days: 31 }).round({ largestUnit: 'months', relativeTo: '2024-01-01' }).toString(),
              Temporal.Duration.from({ hours: 36 }).total('days'));
            console.log(Temporal.Duration.from({ seconds: 1, milliseconds: 234, microseconds: 567 }).toString({ fractionalSecondDigits: 3, roundingMode: 'halfExpand' }));
            console.log(Temporal.Duration.compare({ days: 2 }, { hours: 47 }) + 1, Temporal.Duration.from('-P1D').sign);
            // total divides exactly and rounds once, also for tiny quotients.
            console.log(Temporal.Duration.from({ nanoseconds: 1 }).total('days') === 1 / 86400e9,
              Temporal.Duration.from({ seconds: 2 ** 51, milliseconds: 250 }).total('seconds') === 2 ** 51);
            """));
    }

    [Fact]
    public void InstantsParseOffsetsRoundAndPrintInAnOffsetTimeZone()
    {
        Assert.Equal("""
            2020-01-01T10:00:00Z 1577872800000
            2020-01-01T11:30:00+01:30
            2020-01-01T10:00:01Z PT1H
            2020-01-01T11:00:00+01:00 2020-01-01T10:00:00+00:00
            """, Run("""
            var i = Temporal.Instant.from('2020-01-01T12:00+02:00');
            console.log(i.toString(), i.epochMilliseconds);
            console.log(i.toString({ timeZone: '+01:30', smallestUnit: 'second' }));
            console.log(i.add({ nanoseconds: 999999999 }).round({ smallestUnit: 'second', roundingMode: 'ceil' }).toString(),
              i.until(Temporal.Instant.fromEpochMilliseconds(1577876400000), { largestUnit: 'hours' }).toString());
            // A time zone may also be given as a time, month-day or year-month string with an offset or annotation.
            console.log(i.toString({ timeZone: '12:00+01:00' }), i.toString({ timeZone: '2020-01[UTC]' }));
            """));
    }

    [Fact]
    public void InvalidInputThrowsTheSpecifiedErrors()
    {
        Assert.Equal("RangeError", ErrorName("Temporal.PlainDate.from('2021-02-29')"));
        Assert.Equal("RangeError", ErrorName("Temporal.PlainDate.from({ year: 2021, month: 2, day: 29 }, { overflow: 'reject' })"));
        Assert.Equal("TypeError", ErrorName("Temporal.PlainDate.from({ year: 2021, day: 1 })"));
        Assert.Equal("RangeError", ErrorName("Temporal.PlainTime.from('2021-01-01T10:00Z')"));
        Assert.Equal("RangeError", ErrorName("new Temporal.Duration(1, -1)"));
        Assert.Equal("RangeError", ErrorName("Temporal.Duration.from({ years: 1 }).round({ smallestUnit: 'days' })"));
        Assert.Equal("TypeError", ErrorName("Temporal.PlainDate.prototype.toString.call({})"));
        Assert.Equal("TypeError", ErrorName("Temporal.PlainDate(2020, 1, 1)"));
        Assert.Equal("TypeError", ErrorName("new Temporal.Instant(0n) < 1"));
        // A PlainYearMonth adds years and months only: any smaller unit is a RangeError, also next to months.
        Assert.Equal("RangeError", ErrorName("Temporal.PlainYearMonth.from('2019-11').add({ months: 1, days: 31 })"));
        Assert.Equal("RangeError", ErrorName("Temporal.PlainYearMonth.from('2019-11').subtract({ years: 1, hours: 5 })"));
    }

    /// <summary>
    /// Temporal.Now is the clock itself and the engine has no clock to inject (it reads the system clock as Date.now
    /// does), so this test checks ranges around the real time, never fixed instants.
    /// </summary>
    [Fact]
    public void NowGivesTheCurrentTimeInUtcAndOffsetTimeZones()
    {
        Assert.Equal("true true true", Run("""
            var before = Date.now();
            var now = Temporal.Now.instant().epochMilliseconds;
            var utc = Temporal.Now.plainDateTimeISO('UTC');
            var shifted = Temporal.Now.plainDateTimeISO('+05:00');
            var hours = utc.until(shifted).total('hours');
            console.log(now >= before && now - before < 60000, hours > 4.9 && hours < 5.1, Temporal.Now.plainDateISO('T12:00[UTC]') instanceof Temporal.PlainDate);
            """));
    }

    /// <summary>
    /// The named zones come from the system's IANA data (tzdata on Linux, ICU and the Windows zones on Windows); the Windows
    /// job of ci.yml runs this test too, so both give the same 2024 rules of Vienna and New York.
    /// </summary>
    [Fact]
    public void ZonedDateTimesResolveGapsAndOverlapsOfNamedZonesTheSameOnEverySystem()
    {
        Assert.Equal("""
            2024-03-31T03:30:00+02:00[Europe/Vienna] 2024-03-31T01:30:00+01:00[Europe/Vienna] RangeError
            2024-10-27T02:30:00+02:00[Europe/Vienna] 2024-10-27T02:30:00+01:00[Europe/Vienna] RangeError
            23 25 24
            2024-03-31T03:00:00+02:00[Europe/Vienna] 2024-03-31T03:00:00+02:00[Europe/Vienna]
            2024-03-10T03:30:00-04:00[America/New_York] -04:00 -14400000000000
            2024-03-31T12:00:00+02:00[Europe/Vienna] 2024-03-31T13:00:00+02:00[Europe/Vienna]
            P1D PT23H PT24H
            P1DT1H 1.0416666666666667 -1
            2024-03-30T01:00:00+01:00[Europe/Vienna] 2024-03-31T00:00:00+01:00[Europe/Vienna]
            """, Run("""
            var Z = Temporal.ZonedDateTime;
            function error(f) { try { f(); return 'none'; } catch (e) { return e.name; } }
            console.log(Z.from('2024-03-31T02:30[Europe/Vienna]').toString(), Z.from('2024-03-31T02:30[Europe/Vienna]', { disambiguation: 'earlier' }).toString(),
              error(() => Z.from('2024-03-31T02:30[Europe/Vienna]', { disambiguation: 'reject' })));
            console.log(Z.from('2024-10-27T02:30[Europe/Vienna]').toString(), Z.from('2024-10-27T02:30[Europe/Vienna]', { disambiguation: 'later' }).toString(),
              error(() => Z.from('2024-10-27T02:30+03:00[Europe/Vienna]')));
            var spring = Z.from('2024-03-31T12:00[Europe/Vienna]'), fall = Z.from('2024-10-27T12:00[Europe/Vienna]');
            console.log(spring.hoursInDay, fall.hoursInDay, Z.from('2024-06-01T12:00[Europe/Vienna]').hoursInDay);
            console.log(Z.from('2024-01-01T00:00[Europe/Vienna]').getTimeZoneTransition('next').toString(),
              Z.from('2024-06-01T00:00[Europe/Vienna]').getTimeZoneTransition({ direction: 'previous' }).toString());
            var ny = Z.from('2024-03-10T02:30[America/New_York]');
            console.log(ny.toString(), ny.offset, ny.offsetNanoseconds);
            var before = Z.from('2024-03-30T12:00[Europe/Vienna]');
            console.log(before.add({ days: 1 }).toString(), before.add({ hours: 24 }).toString());
            console.log(before.until(before.add({ days: 1 }), { largestUnit: 'days' }).toString(), before.until(before.add({ days: 1 })).toString(),
              before.until(before.add({ hours: 24 })).toString());
            var day = Temporal.Duration.from({ hours: 24 });
            console.log(day.round({ largestUnit: 'days', relativeTo: before }).toString(), day.total({ unit: 'days', relativeTo: '2024-03-30T12:00[Europe/Vienna]' }),
              Temporal.Duration.compare({ days: 1 }, { hours: 24 }, { relativeTo: before }));
            console.log(Z.from('2024-03-30T00:30[Europe/Vienna]').round({ smallestUnit: 'hour' }).toString(), spring.startOfDay().toString());
            """));
    }

    /// <summary>
    /// TimeZoneInfo cuts offsets to whole minutes, so the zones' TZif files give the offsets with seconds (#1472); a file
    /// built here: local mean time -00:44:30, a type change without an offset change, then three offset changes.
    /// </summary>
    [Fact]
    public void TzifFilesGiveOffsetsWithSecondsAndOnlyTheTransitionsThatChangeTheOffset()
    {
        static byte[] Int32(long v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
        static byte[] Int64(long v) => [.. Int32(v >> 32), .. Int32(v)];
        static byte[] Header(int times, int types, int chars) =>
            [.. "TZif2"u8.ToArray(), .. new byte[15], .. Int32(0), .. Int32(0), .. Int32(0), .. Int32(times), .. Int32(types), .. Int32(chars)];
        static byte[] Type(long offset, byte dst) => [.. Int32(offset), dst, 0];
        long[] times = [-1_577_923_200, 63_072_000, 315_532_800, 631_152_000];
        byte[] file =
        [
            .. Header(0, 1, 4), .. Type(0, 0), .. "LMT\0"u8.ToArray(),
            .. Header(times.Length, 3, 4), .. times.SelectMany(Int64), 1, 2, 0, 2,
            .. Type(-2670, 0), .. Type(-2670, 1), .. Type(0, 0), .. "LMT\0"u8.ToArray(),
        ];

        var transitions = IanaTimeZones.Parse(file)!;

        Assert.Equal([63_072_000L, 315_532_800L, 631_152_000L], transitions.Times);
        Assert.Equal([0L, -2670L, 0L], transitions.Offsets);
        Assert.Equal(-2670L, transitions.OffsetAt(0));
        Assert.Equal(0L, transitions.OffsetAt(100_000_000));
        Assert.Equal(-2670L, transitions.OffsetAt(400_000_000));
        Assert.Null(transitions.OffsetAt(700_000_000));
        Assert.Null(IanaTimeZones.Parse("TZif1"u8.ToArray()));
    }

    /// <summary>
    /// The sub-minute offsets of the system's data in the engine: Monrovia's -00:44:30 until 1972. Windows has no TZif files
    /// and no such history (its data has whole minutes since 1970 at most), so there the test has nothing to check.
    /// </summary>
    [Fact]
    public void NamedZonesKeepTheSecondsOfTheirOffsets()
    {
        if (IanaTimeZones.TransitionsOf("Africa/Monrovia") is null)
        {
            Assert.Skip("no TZif files on this system (Windows)");
        }

        Assert.Equal("""
            -00:44:30 1960-01-01T00:00:00-00:45[Africa/Monrovia] true
            1972-01-07T00:44:30+00:00[Africa/Monrovia] 1972-01-07T00:44:30+00:00[Africa/Monrovia]
            """, Run("""
            var Z = Temporal.ZonedDateTime;
            var old = Z.from('1960-01-01T00:00[Africa/Monrovia]');
            console.log(old.offset, old.toString(), old.epochNanoseconds === Temporal.Instant.from('1960-01-01T00:44:30Z').epochNanoseconds);
            var change = old.getTimeZoneTransition('next');
            console.log(change.toString(), change.startOfDay().toString());
            """));
    }

    /// <summary>
    /// The transitions from TimeZoneInfo's rules alone, the way on Windows (no TZif files): a zone that abolished daylight
    /// saving time after 2018 (as Windows maps Brazil 2019 or Mexico 2022) keeps both changes of its last rule's year.
    /// </summary>
    [Fact]
    public void RulesOfAZoneThatAbolishedDaylightSavingTimeKeepTheirLastYearsTransitions()
    {
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2018, 1, 1), new DateTime(2018, 12, 31),
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test/Abolished", TimeSpan.FromHours(1), "Test", "Test", "Test Summer", [rule]);
        static long Second(int year, int month, int day, int hour) => new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var spring = Second(2018, 3, 25, 1);
        var autumn = Second(2018, 10, 28, 1);

        Assert.Equal(spring, Realm.RuleTransition(zone, Second(2018, 1, 10, 0), true));
        Assert.Equal(autumn, Realm.RuleTransition(zone, Second(2018, 4, 1, 0), true));
        Assert.Null(Realm.RuleTransition(zone, Second(2019, 1, 1, 0), true));
        Assert.Equal(autumn, Realm.RuleTransition(zone, Second(2024, 6, 1, 0), false));
        Assert.Equal(spring, Realm.RuleTransition(zone, Second(2018, 6, 1, 0), false));
    }
}
