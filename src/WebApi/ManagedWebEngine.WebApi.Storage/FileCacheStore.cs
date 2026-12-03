using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ManagedWebEngine.WebApi.Storage;

/// <summary>
/// The cache store of the Cache API in files: one JSON file per origin in <see cref="Folder"/>, named by the SHA-256 of the
/// origin (bodies in base64). An origin's file is read once, on its first use, and kept in memory; every change writes it
/// whole again (to a temporary file first, then moved over the old one), so a store on the same folder after a restart
/// sees what was stored. Writing a large cache costs a full rewrite per put. Safe for concurrent use within the process
/// (one lock); two stores, or processes, must not use one folder at the same time.
/// </summary>
public sealed class FileCacheStore : ICacheStore
{
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = false };
    private readonly Lock _lock = new();
    private readonly Dictionary<string, OriginCaches> _loaded = new(StringComparer.Ordinal);

    /// <param name="folder">The folder of the files; created if it does not exist.</param>
    public FileCacheStore(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        Folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(Folder);
    }

    public string Folder { get; }

    public IReadOnlyList<string> CacheNames(string origin) => Read(origin, caches => caches.Names());

    public bool HasCache(string origin, string cacheName) => Read(origin, caches => caches.Find(cacheName) is not null);

    public void OpenCache(string origin, string cacheName) => Write(origin, caches =>
    {
        var existed = caches.Find(cacheName) is not null;
        caches.Open(cacheName);
        return !existed;
    });

    public bool DeleteCache(string origin, string cacheName) => Write(origin, caches => caches.Remove(cacheName));

    public void Put(string origin, string cacheName, CachedResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        Write(origin, caches =>
        {
            caches.Open(cacheName).Put(response);
            return true;
        });
    }

    public CachedResponse? Match(string origin, string cacheName, string requestUrl) =>
        Read(origin, caches => caches.Find(cacheName)?.Match(requestUrl));

    public bool Delete(string origin, string cacheName, string requestUrl) =>
        Write(origin, caches => caches.Find(cacheName)?.Delete(requestUrl) ?? false);

    public IReadOnlyList<string> Keys(string origin, string cacheName) => Read(origin, caches => caches.Find(cacheName)?.Keys() ?? []);

    private T Read<T>(string origin, Func<OriginCaches, T> read)
    {
        lock (_lock)
        {
            return read(Load(origin));
        }
    }

    /// <summary>Changes the origin's caches and saves them if <paramref name="write"/> returns true (something changed).</summary>
    private bool Write(string origin, Func<OriginCaches, bool> write)
    {
        lock (_lock)
        {
            var caches = Load(origin);
            var changed = write(caches);
            if (changed)
            {
                Save(origin, caches);
            }

            return changed;
        }
    }

    private string FileOf(string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(origin)));
        return Path.Combine(Folder, hash + ".json");
    }

    private OriginCaches Load(string origin)
    {
        if (!_loaded.TryGetValue(origin, out var caches))
        {
            _loaded[origin] = caches = Read(origin);
        }

        return caches;
    }

    private OriginCaches Read(string origin)
    {
        var path = FileOf(origin);
        if (!File.Exists(path))
        {
            return new OriginCaches();
        }

        var file = JsonSerializer.Deserialize<OriginFile>(File.ReadAllBytes(path), Json);
        return new OriginCaches
        {
            Caches = file?.Caches.Select(c => new NamedCache
            {
                Name = c.Name,
                Entries = c.Entries.Select(e => new CachedResponse(e.RequestUrl, e.Status, e.StatusText, e.ResponseUrl,
                    e.Headers.Select(h => new KeyValuePair<string, string>(h[0], h[1])).ToArray(), Convert.FromBase64String(e.Body))).ToList(),
            }).ToList() ?? [],
        };
    }

    private void Save(string origin, OriginCaches caches)
    {
        var path = FileOf(origin);
        if (caches.Caches.Count == 0)
        {
            File.Delete(path);
            return;
        }

        var file = new OriginFile(origin, caches.Caches.Select(c => new CacheFile(c.Name, c.Entries.Select(e =>
            new EntryFile(e.RequestUrl, e.Status, e.StatusText, e.ResponseUrl, e.Headers.Select(h => new[] { h.Key, h.Value }).ToArray(),
                Convert.ToBase64String(e.Body))).ToArray())).ToArray());
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(file, Json));
        File.Move(temporary, path, overwrite: true);
    }

    private sealed record OriginFile(string Origin, CacheFile[] Caches);

    private sealed record CacheFile(string Name, EntryFile[] Entries);

    private sealed record EntryFile(string RequestUrl, int Status, string StatusText, string ResponseUrl, string[][] Headers, string Body);
}
