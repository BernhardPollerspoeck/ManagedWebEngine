namespace ManagedWebEngine.WebApi;

/// <summary>
/// Where an engine keeps the <c>localStorage</c> of its pages: one <see cref="IStorageArea"/> per origin. The host picks the
/// backend (in memory, a folder, or its own persistence); every page of the engine with the same origin shares one area.
/// Used on the engine thread; an implementation shared by several engines must be safe for concurrent use.
/// </summary>
public interface IStorageBackend
{
    /// <summary>
    /// The storage area of <paramref name="origin"/>, the serialized origin of the documents (<c>"https://example.com"</c>,
    /// <c>"http://localhost:8080"</c>; <c>"file://"</c> for every file: document). The same origin gives an area with the same
    /// items, also after the area was opened again.
    /// </summary>
    IStorageArea Open(string origin);
}

/// <summary>
/// The items of one origin: string keys to string values in the order they were first set, limited to <see cref="Quota"/>
/// bytes. A key and a value count two bytes per UTF-16 code unit (<see cref="StorageQuota.SizeOf"/>).
/// </summary>
public interface IStorageArea
{
    /// <summary>The origin of the area, as passed to <see cref="IStorageBackend.Open"/>.</summary>
    string Origin { get; }

    /// <summary>The most bytes the items of the area may take.</summary>
    long Quota { get; }

    /// <summary>The bytes the items take now: the sum of <see cref="StorageQuota.SizeOf"/> of every item.</summary>
    long Usage { get; }

    /// <summary>The keys, in the order they were first set (a replaced value keeps its key's place).</summary>
    IReadOnlyList<string> Keys { get; }

    /// <summary>The value of <paramref name="key"/>; null if there is no such item.</summary>
    string? Get(string key);

    /// <summary>
    /// Sets the value of <paramref name="key"/>. False, and nothing changes, if the area would then take more than
    /// <see cref="Quota"/> bytes.
    /// </summary>
    bool Set(string key, string value);

    /// <summary>Removes the item of <paramref name="key"/>; false if there was none.</summary>
    bool Remove(string key);

    /// <summary>Removes every item.</summary>
    void Clear();
}

/// <summary>The quota of a storage area.</summary>
public static class StorageQuota
{
    /// <summary>The default quota of an origin: 5 MiB.</summary>
    public const long DefaultBytes = 5L * 1024 * 1024;

    /// <summary>The bytes an item takes: two per UTF-16 code unit of its key and of its value.</summary>
    public static long SizeOf(string key, string value) => 2L * (key.Length + value.Length);
}
