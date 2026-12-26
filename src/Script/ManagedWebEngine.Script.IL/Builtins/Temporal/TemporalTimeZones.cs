using System.Numerics;
using static ManagedWebEngine.Script.IL.Operations;
using static ManagedWebEngine.Script.IL.TemporalMath;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The time zone operations of Temporal (#1472): offsets, the possible instants of a wall-clock time and their
/// disambiguation, the start of a day and the offset transitions. Offset zones and UTC are computed; named zones come from
/// the system's IANA data: on Linux the zone's TZif file up to its last offset change (exact to the second) and
/// TimeZoneInfo after it (the TZ string's rules), on Windows TimeZoneInfo (ICU's mapping to the Windows zones), which has
/// whole minutes and Windows' history only. TimeZoneInfo covers the years 1 to 9999; after them a zone keeps the offset
/// it has at the edge.
/// </summary>
internal sealed partial class Realm
{
    private const long SecondsPerDay = 86_400;

    private static readonly long FirstSecond = (long)(new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalSeconds;
    private static readonly long LastSecond = (long)(new DateTime(9999, 12, 31, 0, 0, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalSeconds;

    /// <summary>The earliest second searched for transitions without a TZif file (Windows).</summary>
    private static readonly long EarliestTransitionSecond = (long)(new DateTime(1700, 1, 1, 0, 0, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalSeconds;

    /// <summary>The span within which a zone with rules changes its offset at least once (yearly daylight saving time).</summary>
    private const long RuleSpan = 400 * SecondsPerDay;

    private static readonly HashSet<string> UtcAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "UTC", "Etc/UTC", "Etc/GMT", "GMT", "Etc/UCT", "UCT", "Etc/Zulu", "Zulu", "Etc/Universal", "Universal", "Etc/Greenwich",
        "Greenwich", "GMT0", "Etc/GMT0", "Etc/GMT+0", "Etc/GMT-0", "GMT+0", "GMT-0",
    };

    private static bool IsOffsetZone(string timeZone) => timeZone[0] is '+' or '-';

    private static bool IsUtcZone(string timeZone) => timeZone is "UTC" or "Etc/UTC" or "Etc/GMT";

    private static TimeZoneInfo SystemZone(string timeZone) =>
        IanaTimeZones.Find(timeZone) ?? throw RangeError($"Invalid time zone: {timeZone}");

    /// <summary>The zone a name is or links to in the IANA data (tzdata.zi; the name itself without it), UTC for UTC's aliases.</summary>
    private static string PrimaryZone(string timeZone)
    {
        var target = IanaTimeZones.Names.Value.TryGetValue(timeZone, out var name) ? name.Target : timeZone;
        return UtcAliases.Contains(target) || UtcAliases.Contains(timeZone) ? "UTC" : target;
    }

    private static long OffsetSecondsAt(TimeZoneInfo zone, long second)
    {
        var clamped = Math.Clamp(second, FirstSecond, LastSecond);
        return zone.GetUtcOffset(DateTime.UnixEpoch.AddSeconds(clamped)).Ticks / TimeSpan.TicksPerSecond;
    }

    /// <summary>A named zone's offset in seconds: from its TZif file up to the last change, else from TimeZoneInfo.</summary>
    private static long OffsetSecondsAt(string timeZone, long second) =>
        IanaTimeZones.TransitionsOf(timeZone)?.OffsetAt(second) ?? OffsetSecondsAt(SystemZone(timeZone), second);

    private static long FloorSeconds(BigInteger ns)
    {
        var seconds = BigInteger.DivRem(ns, 1_000_000_000, out var rest);
        if (rest.Sign < 0)
        {
            seconds--;
        }

        return (long)BigInteger.Clamp(seconds, long.MinValue / 2, long.MaxValue / 2);
    }

    /// <summary>GetOffsetNanosecondsFor.</summary>
    private static long OffsetNanosecondsFor(string timeZone, BigInteger epochNs)
    {
        if (IsOffsetZone(timeZone))
        {
            TemporalParser.TryOffsetOnly(timeZone, false, out var ns);
            return ns;
        }

        if (IsUtcZone(timeZone))
        {
            return 0;
        }

        return OffsetSecondsAt(timeZone, FloorSeconds(epochNs)) * 1_000_000_000L;
    }

    /// <summary>GetISODateTimeFor: the wall-clock date and time of an instant in a zone.</summary>
    private static (IsoDate Date, IsoTime Time) DateTimeFor(string timeZone, BigInteger ns) =>
        FromEpochNanoseconds(ns + OffsetNanosecondsFor(timeZone, ns));

    /// <summary>GetPossibleEpochNanoseconds: none in a gap, two in an overlap, else one; each within the instant range.</summary>
    private static List<BigInteger> PossibleEpochNanoseconds(string timeZone, IsoDate date, IsoTime time)
    {
        var local = EpochNanoseconds(date, time);
        var result = new List<BigInteger>(2);
        if (IsOffsetZone(timeZone) || IsUtcZone(timeZone))
        {
            result.Add(local - OffsetNanosecondsFor(timeZone, local));
        }
        else
        {
            var before = OffsetNanosecondsFor(timeZone, local - NsPerDay);
            var after = OffsetNanosecondsFor(timeZone, local + NsPerDay);
            foreach (var offset in before == after ? [before] : new[] { before, after })
            {
                var candidate = local - offset;
                if (OffsetNanosecondsFor(timeZone, candidate) == offset && !result.Contains(candidate))
                {
                    result.Add(candidate);
                }
            }

            result.Sort();
        }

        foreach (var ns in result)
        {
            if (!IsValidEpochNanoseconds(ns))
            {
                throw RangeError("instant outside the supported range");
            }
        }

        return result;
    }

    /// <summary>DisambiguatePossibleEpochNanoseconds.</summary>
    private static BigInteger Disambiguate(List<BigInteger> possible, string timeZone, IsoDate date, IsoTime time, string disambiguation)
    {
        if (possible.Count == 1)
        {
            return possible[0];
        }

        if (possible.Count > 1)
        {
            return disambiguation switch
            {
                "earlier" or "compatible" => possible[0],
                "later" => possible[^1],
                _ => throw RangeError($"{DateString(date)}T{TimeString(time, null)} is ambiguous in {timeZone}"),
            };
        }

        if (disambiguation == "reject")
        {
            throw RangeError($"{DateString(date)}T{TimeString(time, null)} does not exist in {timeZone}");
        }

        var epochNs = EpochNanoseconds(date, time);
        var dayBefore = epochNs - NsPerDay;
        var dayAfter = epochNs + NsPerDay;
        if (!IsValidEpochNanoseconds(dayBefore) || !IsValidEpochNanoseconds(dayAfter))
        {
            throw RangeError("instant outside the supported range");
        }

        var gap = OffsetNanosecondsFor(timeZone, dayAfter) - OffsetNanosecondsFor(timeZone, dayBefore);
        var shifted = FromEpochNanoseconds(epochNs + (disambiguation == "earlier" ? -gap : gap));
        CheckDateTimeWithinLimits(shifted.Date, shifted.Time);

        var candidates = PossibleEpochNanoseconds(timeZone, shifted.Date, shifted.Time);
        if (candidates.Count == 0)
        {
            throw RangeError($"{DateString(date)}T{TimeString(time, null)} does not exist in {timeZone}");
        }

        return disambiguation == "earlier" ? candidates[0] : candidates[^1];
    }

    /// <summary>GetEpochNanosecondsFor.</summary>
    private static BigInteger EpochNanosecondsFor(string timeZone, IsoDate date, IsoTime time, string disambiguation) =>
        Disambiguate(PossibleEpochNanoseconds(timeZone, date, time), timeZone, date, time, disambiguation);

    /// <summary>GetStartOfDay: midnight, or the end of a gap that swallows it.</summary>
    private static BigInteger StartOfDay(string timeZone, IsoDate date)
    {
        var possible = PossibleEpochNanoseconds(timeZone, date, IsoTime.Midnight);
        if (possible.Count > 0)
        {
            return possible[0];
        }

        var dayBefore = EpochNanoseconds(date, IsoTime.Midnight) - NsPerDay;
        return TimeZoneTransition(timeZone, dayBefore, true) ?? throw RangeError($"no start of day in {timeZone}");
    }

    /// <summary>
    /// GetNamedTimeZoneNextTransition and GetNamedTimeZonePreviousTransition: the first instant after (or the last before)
    /// <paramref name="ns"/> at which the zone's offset changes, null when there is none. Up to the TZif file's last offset
    /// change the file's list answers; after it (and on Windows) TimeZoneInfo is sampled day by day and the change found to
    /// the second, within one rule span past the last explicit change when the rules go on, so a call stays short.
    /// </summary>
    private static BigInteger? TimeZoneTransition(string timeZone, BigInteger ns, bool next)
    {
        if (IsOffsetZone(timeZone) || IsUtcZone(timeZone))
        {
            return null;
        }

        var zone = SystemZone(timeZone);
        var second = next ? FloorSeconds(ns) : FloorSeconds(ns - 1);
        long? result;
        if (IanaTimeZones.TransitionsOf(timeZone) is { } file)
        {
            var times = file.Times;
            var last = times.Length > 0 ? times[^1] : EarliestTransitionSecond;
            if (next)
            {
                var index = Array.BinarySearch(times, second);
                index = index >= 0 ? index + 1 : ~index;
                var from = Math.Max(second, last);
                result = index < times.Length ? times[index]
                    : from < LastSecond ? Scan(zone, from, Math.Min(from + RuleSpan, LastSecond))
                    : null;
            }
            else
            {
                var from = Math.Min(second, LastSecond);
                result = from > last ? Scan(zone, from, Math.Max(last, from - RuleSpan)) : null;
                if (result is null)
                {
                    var index = Array.BinarySearch(times, second);
                    index = index >= 0 ? index : ~index - 1;
                    result = index >= 0 ? times[index] : null;
                }
            }
        }
        else
        {
            result = RuleTransition(zone, second, next);
        }

        return result is { } r && IsValidEpochNanoseconds(new BigInteger(r) * 1_000_000_000)
            ? new BigInteger(r) * 1_000_000_000
            : null;
    }

    /// <summary>
    /// The transition after (or at or before) <paramref name="second"/> from TimeZoneInfo's adjustment rules alone, the
    /// way without TZif files (Windows): sampled from the first rule on, within one rule span past the last rule's start
    /// when its daylight saving time goes on, else up to the end of the last rule with daylight saving time (zones that
    /// abolished it) or the start of the last rule without.
    /// </summary>
    internal static long? RuleTransition(TimeZoneInfo zone, long second, bool next)
    {
        var rules = zone.GetAdjustmentRules();
        if (rules.Length == 0)
        {
            return null;
        }

        static long Seconds(DateTime date) => (long)(DateTime.SpecifyKind(date, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalSeconds;
        var first = Math.Max(Seconds(rules[0].DateStart) - 2 * SecondsPerDay, EarliestTransitionSecond);
        var lastRule = rules[^1];
        var lastStart = Seconds(lastRule.DateStart);
        var rulesGoOn = lastRule.DaylightDelta != TimeSpan.Zero && lastRule.DateEnd.Year >= 9999;
        // The end of the changes when the rules stop: a last rule with daylight saving time changes until its end (the
        // last year with it, for zones that abolished it), one without changes the offset only where it starts.
        var lastChange = lastRule.DaylightDelta != TimeSpan.Zero ? Seconds(lastRule.DateEnd) : lastStart;
        var end = lastChange + 2 * SecondsPerDay;
        if (next)
        {
            var from = Math.Max(second, first);
            var to = rulesGoOn ? Math.Max(from, lastStart) + RuleSpan : end;
            return from < to ? Scan(zone, from, Math.Min(to, LastSecond)) : null;
        }
        else
        {
            var from = rulesGoOn ? Math.Min(second, LastSecond) : Math.Min(second, end);
            return from > first ? Scan(zone, from, first) : null;
        }
    }

    /// <summary>
    /// The offset change of a zone nearest to <paramref name="from"/> towards <paramref name="to"/> (later or earlier), in
    /// steps of a day, as the second at which the new offset starts; null when the offset stays the same.
    /// </summary>
    private static long? Scan(TimeZoneInfo zone, long from, long to)
    {
        var forward = to > from;
        var a = from;
        var offsetA = OffsetSecondsAt(zone, a);
        while (forward ? a < to : a > to)
        {
            var b = forward ? Math.Min(a + SecondsPerDay, to) : Math.Max(a - SecondsPerDay, to);
            if (OffsetSecondsAt(zone, b) != offsetA)
            {
                // The first second in (lo, hi] with another offset than lo: one change per day at most.
                var lo = Math.Min(a, b);
                var hi = Math.Max(a, b);
                var offsetLo = OffsetSecondsAt(zone, lo);
                while (hi - lo > 1)
                {
                    var mid = lo + (hi - lo) / 2;
                    if (OffsetSecondsAt(zone, mid) != offsetLo)
                    {
                        hi = mid;
                    }
                    else
                    {
                        lo = mid;
                    }
                }

                return hi;
            }

            a = b;
        }

        return null;
    }

    /// <summary>
    /// TimeZoneEquals: the same identifier, UTC's aliases, or names of the same zone in the IANA data (tzdata.zi's links).
    /// Without tzdata.zi (Windows) only the name decides: TimeZoneInfo maps different IANA zones to one Windows zone.
    /// </summary>
    private static bool TimeZoneEquals(string one, string two)
    {
        if (one == two)
        {
            return true;
        }

        if (IsOffsetZone(one) || IsOffsetZone(two))
        {
            return false;
        }

        return string.Equals(PrimaryZone(one), PrimaryZone(two), StringComparison.OrdinalIgnoreCase);
    }
}
