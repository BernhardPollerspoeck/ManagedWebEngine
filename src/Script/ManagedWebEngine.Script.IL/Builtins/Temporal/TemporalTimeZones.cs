using System.Numerics;
using static ManagedWebEngine.Script.IL.Operations;
using static ManagedWebEngine.Script.IL.TemporalMath;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The time zone operations of Temporal (#1472): offsets, the possible instants of a wall-clock time and their
/// disambiguation, the start of a day and the offset transitions. Offset zones and UTC are computed; named zones come from
/// the system's IANA data through TimeZoneInfo (tzdata on Linux, ICU's mapping to the Windows zones on Windows), so the
/// same rules give the same answers on both. TimeZoneInfo covers the years 1 to 9999; before and after them a zone keeps
/// the offset it has at the edge.
/// </summary>
internal sealed partial class Realm
{
    private static readonly long FirstSecond = (long)(new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalSeconds;
    private static readonly long LastSecond = (long)(new DateTime(9999, 12, 31, 0, 0, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalSeconds;

    /// <summary>The earliest second searched for transitions: before the first local mean time changes of the IANA data.</summary>
    private static readonly long EarliestTransitionSecond = (long)(new DateTime(1700, 1, 1, 0, 0, 0, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalSeconds;

    private static bool IsOffsetZone(string timeZone) => timeZone[0] is '+' or '-';

    private static bool IsUtcZone(string timeZone) => timeZone is "UTC" or "Etc/UTC" or "Etc/GMT";

    private static TimeZoneInfo SystemZone(string timeZone) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? zone
            : TimeZoneInfo.FindSystemTimeZoneById(ZoneNames.Value.TryGetValue(timeZone, out var name) ? name.Target : timeZone);

    /// <summary>
    /// The zone and link names of the system's tzdata.zi (Linux), by name in any case: the name as the IANA data spells it
    /// and the zone it names. Distributions that leave out the files of the legacy links (Debian's tzdata without
    /// tzdata-legacy) still list them there; on Windows ICU knows the links itself and the table stays empty.
    /// </summary>
    private static readonly Lazy<Dictionary<string, (string Name, string Target)>> ZoneNames = new(() =>
    {
        var names = new Dictionary<string, (string Name, string Target)>(StringComparer.OrdinalIgnoreCase);
        var file = Path.Combine(Environment.GetEnvironmentVariable("TZDIR") ?? "/usr/share/zoneinfo", "tzdata.zi");
        if (!File.Exists(file))
        {
            return names;
        }

        foreach (var line in File.ReadLines(file))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0] == "Z")
            {
                names[parts[1]] = (parts[1], parts[1]);
            }
            else if (parts.Length >= 3 && parts[0] == "L")
            {
                names[parts[2]] = (parts[2], parts[1]);
            }
        }

        return names;
    });

    /// <summary>The zone a name links to in the IANA data (itself for a zone), UTC for UTC's aliases.</summary>
    private static string PrimaryZone(string timeZone)
    {
        var target = ZoneNames.Value.TryGetValue(timeZone, out var name) ? name.Target : timeZone;
        return target.Equals("Etc/UTC", StringComparison.OrdinalIgnoreCase) || target.Equals("Etc/GMT", StringComparison.OrdinalIgnoreCase)
            || target.Equals("UTC", StringComparison.OrdinalIgnoreCase)
            ? "UTC"
            : target;
    }

    private static long OffsetSecondsAt(TimeZoneInfo zone, long second)
    {
        var clamped = Math.Clamp(second, FirstSecond, LastSecond);
        return zone.GetUtcOffset(DateTime.UnixEpoch.AddSeconds(clamped)).Ticks / TimeSpan.TicksPerSecond;
    }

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

        return OffsetSecondsAt(SystemZone(timeZone), FloorSeconds(epochNs)) * 1_000_000_000L;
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
        if (!DateTimeWithinLimits(shifted.Date, shifted.Time))
        {
            throw RangeError("date-time outside the supported range");
        }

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
    /// <paramref name="ns"/> at which the zone's offset changes, null when there is none. The zone is sampled day by day
    /// and the change found to the second (IANA transitions are whole seconds), from 1700 to the end of its rules.
    /// </summary>
    private static BigInteger? TimeZoneTransition(string timeZone, BigInteger ns, bool next)
    {
        if (IsOffsetZone(timeZone) || IsUtcZone(timeZone))
        {
            return null;
        }

        var zone = SystemZone(timeZone);
        var rules = zone.GetAdjustmentRules();
        if (rules.Length == 0)
        {
            return null;
        }

        var lastRuleEnd = rules[^1].DateEnd;
        var upper = lastRuleEnd.Year >= 9999
            ? LastSecond
            : Math.Min(LastSecond, (long)(lastRuleEnd - DateTime.UnixEpoch).TotalSeconds + 2 * 86_400);
        const long step = 86_400;
        BigInteger? result = null;
        if (next)
        {
            var a = Math.Max(FloorSeconds(ns), EarliestTransitionSecond);
            var offsetA = OffsetSecondsAt(zone, a);
            while (a < upper)
            {
                var b = Math.Min(a + step, upper);
                if (OffsetSecondsAt(zone, b) != offsetA)
                {
                    // The first second in (a, b] with another offset than a.
                    var lo = a;
                    var hi = b;
                    while (hi - lo > 1)
                    {
                        var mid = lo + (hi - lo) / 2;
                        if (OffsetSecondsAt(zone, mid) != offsetA)
                        {
                            hi = mid;
                        }
                        else
                        {
                            lo = mid;
                        }
                    }

                    result = new BigInteger(hi) * 1_000_000_000;
                    break;
                }

                a = b;
            }
        }
        else
        {
            var b = Math.Min(FloorSeconds(ns - 1), upper);
            var offsetB = OffsetSecondsAt(zone, b);
            while (b > EarliestTransitionSecond)
            {
                var a = Math.Max(b - step, EarliestTransitionSecond);
                if (OffsetSecondsAt(zone, a) != offsetB)
                {
                    // The first second in (a, b] with b's offset.
                    var lo = a;
                    var hi = b;
                    while (hi - lo > 1)
                    {
                        var mid = lo + (hi - lo) / 2;
                        if (OffsetSecondsAt(zone, mid) == offsetB)
                        {
                            hi = mid;
                        }
                        else
                        {
                            lo = mid;
                        }
                    }

                    result = new BigInteger(hi) * 1_000_000_000;
                    break;
                }

                b = a;
            }
        }

        return result is { } r && IsValidEpochNanoseconds(r) ? r : null;
    }

    /// <summary>TimeZoneEquals: the same identifier, or two names of the same zone (UTC's aliases, links with the same rules).</summary>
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

        var primaryOne = PrimaryZone(one);
        var primaryTwo = PrimaryZone(two);
        if (primaryOne == "UTC" || primaryTwo == "UTC" || ZoneNames.Value.Count > 0)
        {
            return string.Equals(primaryOne, primaryTwo, StringComparison.OrdinalIgnoreCase);
        }

        // Without tzdata.zi (Windows): links have the same rules as their zone.
        return string.Equals(one, two, StringComparison.OrdinalIgnoreCase)
            || (TimeZoneInfo.TryFindSystemTimeZoneById(one, out var a) && TimeZoneInfo.TryFindSystemTimeZoneById(two, out var b)
                && a.BaseUtcOffset == b.BaseUtcOffset && a.HasSameRules(b));
    }
}
