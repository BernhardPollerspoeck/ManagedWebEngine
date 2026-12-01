using System.Collections.Concurrent;
using System.Collections.Frozen;

namespace ManagedWebEngine.Dom;

/// <summary>
/// The process-wide name table: local names, attribute names, ids and class tokens are interned here, so ordinal
/// equality is always correct and reference equality is an allowed fast path. The one thread-safe part of the DOM:
/// the well-known names are a frozen set (lock-free reads), other names go into a concurrent dictionary.
/// </summary>
public static partial class DomNames
{
    private static readonly FrozenDictionary<string, string> Seeded =
        CreateWellKnownNames().Distinct(StringComparer.Ordinal).ToFrozenDictionary(name => name, name => name, StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, string> Added = new(StringComparer.Ordinal);

    /// <summary>Returns the one shared instance of <paramref name="name"/>.</summary>
    public static string Intern(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Seeded.TryGetValue(name, out var seeded))
        {
            return seeded;
        }

        return Added.GetOrAdd(name, name);
    }
}
