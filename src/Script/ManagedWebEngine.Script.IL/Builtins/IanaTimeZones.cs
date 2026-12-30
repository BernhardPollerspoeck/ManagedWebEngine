using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The system's IANA time zone data where .NET's TimeZoneInfo falls short (#1472), shared by Temporal and Intl:
/// <list type="bullet">
/// <item>the zone and link names of tzdata.zi, so names whose files a distribution leaves out (Debian's tzdata without
/// tzdata-legacy: Asia/Calcutta, GMT0, ...) still resolve, in the spelling of the data;</item>
/// <item>the transitions and offsets of a zone's TZif file (RFC 8536), because TimeZoneInfo cuts offsets to whole minutes
/// (local mean time, Africa/Monrovia until 1972, Pacific/Niue).</item>
/// </list>
/// Windows has neither file: there ICU knows the links and TimeZoneInfo's data is all there is.
/// </summary>
internal static class IanaTimeZones
{
    private static string Folder => Environment.GetEnvironmentVariable("TZDIR") ?? "/usr/share/zoneinfo";

    /// <summary>The zones of a region (ISO 3166 code) in zone.tab, sorted; empty where the system has no zone.tab (Windows).</summary>
    public static string[] ZonesOfRegion(string region) => ZonesByRegion.Value.TryGetValue(region, out var zones) ? zones : [];

    private static readonly Lazy<Dictionary<string, string[]>> ZonesByRegion = new(() =>
    {
        var path = Path.Combine(Folder, "zone.tab");
        if (!File.Exists(path))
        {
            return [];
        }

        return File.ReadLines(path)
            .Where(line => line.Length > 0 && line[0] != '#')
            .Select(line => line.Split('\t'))
            .Where(fields => fields.Length >= 3)
            .GroupBy(fields => fields[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(fields => fields[2]).Order(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
    });

    /// <summary>The names of tzdata.zi by name in any case: the name as the data spells it and the zone it is or links to.</summary>
    public static readonly Lazy<Dictionary<string, (string Name, string Target)>> Names = new(() =>
    {
        var names = new Dictionary<string, (string Name, string Target)>(StringComparer.OrdinalIgnoreCase);
        var file = Path.Combine(Folder, "tzdata.zi");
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

    /// <summary>The zone of a name: the system's, else the zone tzdata.zi links the name to; null when there is none.</summary>
    public static TimeZoneInfo? Find(string name)
    {
        if (TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone))
        {
            return zone;
        }

        return Names.Value.TryGetValue(name, out var listed) && TimeZoneInfo.TryFindSystemTimeZoneById(listed.Target, out zone) ? zone : null;
    }

    /// <summary>A zone's transitions in seconds (ascending), the offset in seconds after each, and the offset before the first.</summary>
    public sealed record Transitions(long[] Times, long[] Offsets, long Initial)
    {
        /// <summary>The offset at <paramref name="second"/>, or null after the last transition (the TZ string's rules then).</summary>
        public long? OffsetAt(long second)
        {
            var index = Array.BinarySearch(Times, second);
            index = index >= 0 ? index : ~index - 1;
            return index < 0 ? Initial : index == Times.Length - 1 ? null : Offsets[index];
        }
    }

    private static readonly ConcurrentDictionary<string, Transitions?> Files = new(StringComparer.Ordinal);

    /// <summary>The transitions of a zone's TZif file whose offset changes; null on Windows, for a missing or broken file.</summary>
    public static Transitions? TransitionsOf(string name)
    {
        var target = Names.Value.TryGetValue(name, out var listed) ? listed.Target : name;
        return Files.GetOrAdd(target, Read);
    }

    private static Transitions? Read(string name)
    {
        // Names reach here validated (TemporalParser.IsTimeZoneName) or from the system; never leave the folder anyway.
        if (name.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(name))
        {
            return null;
        }

        var path = Path.Combine(Folder, name);
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllBytes(path)) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The 64-bit data block of a TZif file of version 2 or later (RFC 8536, section 3).</summary>
    internal static Transitions? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 44 || data[0] != 'T' || data[1] != 'Z' || data[2] != 'i' || data[3] != 'f' || data[4] < '2')
        {
            return null;
        }

        // Skip the version 1 header and its 32-bit block.
        var v1 = Counts(data);
        var start = 44 + v1.Time * 5 + v1.Type * 6 + v1.Chars + v1.Leap * 8 + v1.Std + v1.Ut;
        if (data.Length < start + 44)
        {
            return null;
        }

        var block = data[start..];
        var c = Counts(block);
        var times = 44;
        var indices = times + c.Time * 8;
        var types = indices + c.Time;
        if (c.Type == 0 || block.Length < types + c.Type * 6)
        {
            return null;
        }

        var initial = TypeOffset(block, types, 0);
        var resultTimes = new List<long>(c.Time);
        var resultOffsets = new List<long>(c.Time);
        var previous = initial;
        for (var i = 0; i < c.Time; i++)
        {
            var type = block[indices + i];
            if (type >= c.Type)
            {
                return null;
            }

            var offset = TypeOffset(block, types, type);
            if (offset != previous)
            {
                resultTimes.Add(BinaryPrimitives.ReadInt64BigEndian(block[(times + i * 8)..]));
                resultOffsets.Add(offset);
                previous = offset;
            }
        }

        return new Transitions([.. resultTimes], [.. resultOffsets], initial);
    }

    private static long TypeOffset(ReadOnlySpan<byte> block, int types, int type) =>
        BinaryPrimitives.ReadInt32BigEndian(block[(types + type * 6)..]);

    private static (int Ut, int Std, int Leap, int Time, int Type, int Chars) Counts(ReadOnlySpan<byte> header) => (
        BinaryPrimitives.ReadInt32BigEndian(header[20..]), BinaryPrimitives.ReadInt32BigEndian(header[24..]),
        BinaryPrimitives.ReadInt32BigEndian(header[28..]), BinaryPrimitives.ReadInt32BigEndian(header[32..]),
        BinaryPrimitives.ReadInt32BigEndian(header[36..]), BinaryPrimitives.ReadInt32BigEndian(header[40..]));
}
