namespace ManagedWebEngine.Core;

/// <summary>
/// The blob URL store of a page (#1272, File API 8.3): <c>URL.createObjectURL(blob)</c> adds an entry with the blob's bytes and
/// type, owned by the document or worker that made it; <c>revokeObjectURL</c> and the end of the owner remove it. The resource
/// loader reads blob: URLs from here, so fetch, XHR, images, links and navigations reach them; a revoked URL fails.
/// </summary>
internal sealed class BlobUrls
{
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>A blob behind a URL: its bytes, its type ("" if none) and the document's or worker's script runner that owns it.</summary>
    public sealed record Entry(byte[] Bytes, string Type, object Owner);

    /// <summary>A new URL <c>blob:&lt;origin&gt;/&lt;uuid&gt;</c> ("null" for an opaque origin) for the bytes.</summary>
    public string Add(Primitives.Origin origin, byte[] bytes, string type, object owner)
    {
        var url = $"blob:{(origin.IsOpaque ? "null" : origin.Serialize())}/{Guid.NewGuid()}";
        lock (_entries)
        {
            _entries[url] = new Entry(bytes, type, owner);
        }

        return url;
    }

    /// <summary>Removes the URL (its fragment ignored); unknown URLs are ignored.</summary>
    public void Revoke(string url)
    {
        lock (_entries)
        {
            _entries.Remove(WithoutFragment(url));
        }
    }

    /// <summary>Removes every URL of <paramref name="owner"/> (the document or worker ended).</summary>
    public void RevokeAll(object owner)
    {
        lock (_entries)
        {
            foreach (var url in _entries.Where(entry => entry.Value.Owner == owner).Select(entry => entry.Key).ToList())
            {
                _entries.Remove(url);
            }
        }
    }

    /// <summary>The blob behind the URL (its fragment ignored); null if it was never made or is revoked.</summary>
    public Entry? Find(string url)
    {
        lock (_entries)
        {
            return _entries.GetValueOrDefault(WithoutFragment(url));
        }
    }

    private static string WithoutFragment(string url) => url.IndexOf('#') is var hash and >= 0 ? url[..hash] : url;
}
