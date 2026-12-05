namespace ManagedWebEngine.Host;

/// <summary>
/// The engine-wide mask list (#1275): the sites (scheme-less registrable domains, e.g. "example.com") whose pages are sent the
/// masked (Firefox) identity. Several web views share one list; each sends the complete list to its page at creation and on
/// every change (<see cref="SetUserAgentMasks"/>). <see cref="Default"/> is the one list of the process that every view uses
/// unless the host gives it another. The host keeps it, e.g. stores it in a file and fills it again at start. Thread-safe;
/// <see cref="Changed"/> is raised on the thread that changed the list.
/// </summary>
public sealed class UserAgentMaskList
{
    private readonly SortedSet<string> _sites = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    /// <summary>The process's in-memory list that every web view shares unless the host sets its own.</summary>
    public static UserAgentMaskList Default { get; } = new();

    /// <summary>A site was added or removed.</summary>
    public event EventHandler? Changed;

    /// <summary>The sites, sorted.</summary>
    public IReadOnlyList<string> Sites
    {
        get
        {
            lock (_lock)
            {
                return [.. _sites];
            }
        }
    }

    public bool Contains(string site)
    {
        lock (_lock)
        {
            return _sites.Contains(Normalize(site));
        }
    }

    /// <summary>Adds a site (trimmed, lower case, without a trailing dot); false when it was on the list already or is empty.</summary>
    public bool Add(string site)
    {
        bool added;
        lock (_lock)
        {
            var normalized = Normalize(site);
            added = normalized.Length > 0 && _sites.Add(normalized);
        }

        if (added)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return added;
    }

    /// <summary>Removes a site; false when it was not on the list.</summary>
    public bool Remove(string site)
    {
        bool removed;
        lock (_lock)
        {
            removed = _sites.Remove(Normalize(site));
        }

        if (removed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    private static string Normalize(string site)
    {
        ArgumentNullException.ThrowIfNull(site);
        return site.Trim().TrimEnd('.').ToLowerInvariant();
    }
}
