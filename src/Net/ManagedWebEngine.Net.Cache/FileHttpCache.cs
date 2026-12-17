using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net.Cache;

/// <summary>
/// <see cref="IHttpCache"/> on disk (#1431), in a folder the host names, so cached responses survive restarts. The same rules as
/// <see cref="MemoryHttpCache"/> (RFC 9111 subset, a private cache, revalidation with ETag and Last-Modified, partitioned by
/// top-level site and frame site), at most <see cref="MaxBytes"/> (256 MB by default), the least recently used entries go first.
/// One file per body under <c>bodies/</c> and one index, <c>index.json</c>, with the headers, the freshness data, the body's
/// length and SHA-256 of every entry, most recently used first. Bodies and the index are written off the request path by a
/// writer of its own (a new body is served from memory until it is written), each through a temporary file; the index a few
/// seconds after a change (a store, a 304, a removal, not a lookup) and on <see cref="Dispose"/>, with the recency order of then. A crash leaves the old or the new index; an entry whose body is
/// missing, torn or changed is dropped, never served, and body files the index does not name are deleted when the cache
/// opens. An index that cannot be read is moved aside (<c>index.json.damaged-*</c>) with a warning on standard error, and
/// the cache starts empty. One cache per folder: a lock file (<c>cache.lock</c>) guards it while the cache is open. The
/// files are not encrypted.
/// </summary>
public sealed class FileHttpCache : IHttpCache, IDisposable
{
    /// <summary>The size limit when none is given: 256 MB.</summary>
    public const long DefaultMaxBytes = 256L * 1024 * 1024;

    /// <summary>How long after a change the index is written; changes in between go into the same write.</summary>
    internal static readonly TimeSpan WriteDelay = TimeSpan.FromSeconds(2);

    private const string IndexFileName = "index.json";
    private const string LockFileName = "cache.lock";
    private const string BodiesFolderName = "bodies";

    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _byKey = [];
    private readonly LinkedList<Entry> _recency = []; // most recently used first
    private readonly TimeProvider _clock;
    private readonly FileStream _lockFile;
    private readonly Channel<Work> _work = Channel.CreateUnbounded<Work>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _writer;
    private readonly Timer _timer;
    private readonly Lock _indexLock = new();
    private long _bytes;
    private int _scheduled;
    private bool _disposed;

    /// <summary>
    /// Opens the cache in <paramref name="folder"/> (created if missing) and reads its index. Throws <see cref="IOException"/>
    /// when another cache (in this or another process) has the folder open.
    /// </summary>
    /// <param name="maxBytes">The size limit: bodies plus header text of all entries.</param>
    /// <param name="clock">The clock for ages; the system clock if null.</param>
    public FileHttpCache(string folder, long maxBytes = DefaultMaxBytes, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        MaxBytes = maxBytes;
        _clock = clock ?? TimeProvider.System;
        Folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(Path.Combine(Folder, BodiesFolderName));
        _lockFile = OpenLock(Folder);
        try
        {
            Load();
        }
        catch
        {
            _lockFile.Dispose();
            throw;
        }

        _timer = new Timer(_ => Flush());
        _writer = Task.Run(WriteBodiesAsync);
    }

    /// <summary>The cache's folder.</summary>
    public string Folder { get; }

    public long MaxBytes { get; }

    /// <summary>The bytes of all stored responses (bodies plus header text).</summary>
    public long SizeInBytes
    {
        get
        {
            lock (_lock)
            {
                return _bytes;
            }
        }
    }

    /// <summary>
    /// Opens the cache in <paramref name="folder"/>, or, when the folder is in use by another engine (or cannot be opened), an
    /// in-memory cache with a warning on standard error, as the cookie store does.
    /// </summary>
    public static IHttpCache OpenOrInMemory(string folder, long maxBytes = DefaultMaxBytes)
    {
        try
        {
            return new FileHttpCache(folder, maxBytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"ManagedWebEngine warning: the HTTP cache is kept in memory only ({exception.Message}).");
            return new MemoryHttpCache();
        }
    }

    public CachedResponse? Lookup(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var directives = CacheRules.Directives.Parse(request.Headers.Get("Cache-Control"));
        if (request.Method != "GET" || directives.NoStore)
        {
            return null;
        }

        Entry entry;
        byte[]? body;
        bool fresh;
        lock (_lock)
        {
            if (!_byKey.TryGetValue(CacheRules.Key(request), out var node) || !CacheRules.VaryMatches(node.Value.Vary, request.Headers))
            {
                return null;
            }

            _recency.Remove(node);
            _recency.AddFirst(node);
            entry = node.Value;
            body = entry.PendingBody;
            var now = _clock.GetUtcNow();
            var age = entry.InitialAge + (now > entry.ResponseTime ? now - entry.ResponseTime : TimeSpan.Zero);
            fresh = CacheRules.IsFresh(entry.Headers, age, entry.Lifetime, directives);
            // A lookup alone does not write the index: the new recency order goes into the next write after a change, or
            // on Dispose, so browsing from the cache causes no writes.
        }

        body ??= ReadBody(entry);
        if (body is null)
        {
            lock (_lock)
            {
                if (_byKey.TryGetValue(entry.Key, out var node) && node.Value == entry)
                {
                    Remove(entry.Key);
                    ScheduleIndexWrite();
                }
            }

            return null;
        }

        return new CachedResponse(entry.Url, entry.Status, entry.StatusText, entry.Headers, body) { IsFresh = fresh };
    }

    public bool Store(HttpRequest request, HttpResponse response, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(body);
        var key = CacheRules.Key(request);
        Entry? entry = null;
        if (CacheRules.Storable(request, response))
        {
            var headers = CacheRules.Copy(response.Headers);
            var (lifetime, initialAge) = CacheRules.Freshness(headers, _clock.GetUtcNow());
            entry = new Entry(key, request.Url, request.TopLevelSite, request.FrameSite, CacheRules.Vary(headers, request.Headers),
                $"{Guid.NewGuid():N}.body", body.LongLength, SHA256.HashData(body))
            {
                Status = response.Status,
                StatusText = response.StatusText,
                Headers = headers,
                Lifetime = lifetime,
                InitialAge = initialAge,
                ResponseTime = _clock.GetUtcNow(),
                Size = CacheRules.Size(body.LongLength, headers),
                PendingBody = body,
            };
        }

        lock (_lock)
        {
            var removed = Remove(key);
            if (entry is null || entry.Size > MaxBytes || _disposed)
            {
                if (removed)
                {
                    ScheduleIndexWrite();
                }

                return false;
            }

            while (_bytes + entry.Size > MaxBytes && _recency.Last is { } oldest)
            {
                Remove(oldest.Value.Key);
            }

            _byKey[key] = _recency.AddFirst(entry);
            _bytes += entry.Size;
            _work.Writer.TryWrite(new Work(entry, null));
            ScheduleIndexWrite();
            return true;
        }
    }

    public void AddConditionalHeaders(CachedResponse stored, HeaderList requestHeaders)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(requestHeaders);
        CacheRules.AddConditionalHeaders(stored, requestHeaders);
    }

    public CachedResponse Freshen(HttpRequest request, CachedResponse stored, HttpResponse notModified)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(notModified);
        var headers = CacheRules.Freshened(stored.Headers, notModified.Headers);
        var (lifetime, initialAge) = CacheRules.Freshness(headers, _clock.GetUtcNow());
        var updated = false;
        lock (_lock)
        {
            // The stored body stays where it is: only the entry's headers and freshness change (no body is written again).
            if (_byKey.TryGetValue(CacheRules.Key(request), out var node) && node.Value.Length == stored.Body.LongLength &&
                !Directives(headers).NoStore)
            {
                var entry = node.Value;
                _bytes -= entry.Size;
                entry.Headers = headers;
                entry.Lifetime = lifetime;
                entry.InitialAge = initialAge;
                entry.ResponseTime = _clock.GetUtcNow();
                entry.Size = CacheRules.Size(entry.Length, headers);
                _bytes += entry.Size;
                _recency.Remove(node);
                _recency.AddFirst(node);
                ScheduleIndexWrite();
                updated = true;
            }
        }

        if (!updated)
        {
            Store(request, new HttpResponse
            {
                Url = notModified.Url,
                Status = stored.Status,
                StatusText = stored.StatusText,
                Headers = headers,
                Protocol = notModified.Protocol,
                Body = Stream.Null,
            }, stored.Body);
        }

        return new CachedResponse(stored.Url, stored.Status, stored.StatusText, headers, stored.Body) { IsFresh = true };
    }

    public void Clear(string? site = null)
    {
        lock (_lock)
        {
            foreach (var entry in _recency.Where(e => site is null || CacheRules.OfSite(site, e.Url, e.TopLevelSite)).ToList())
            {
                Remove(entry.Key);
            }

            ScheduleIndexWrite();
        }
    }

    /// <summary>Writes the pending bodies and the index, then releases the folder. Later stores are refused.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _work.Writer.TryComplete();
        }

        _writer.GetAwaiter().GetResult();
        _timer.Dispose();
        lock (_indexLock)
        {
            try
            {
                WriteIndex();
            }
            finally
            {
                _lockFile.Dispose();
            }
        }
    }

    /// <summary>Writes the index now; also what the delayed write does. Bodies still being written join a later write.</summary>
    internal void Flush()
    {
        lock (_indexLock)
        {
            if (!_lockFile.CanWrite)
            {
                return;
            }

            try
            {
                WriteIndex();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"ManagedWebEngine warning: the HTTP cache index {IndexPath} could not be written ({exception.Message}).");
            }
        }
    }

    /// <summary>Waits until every body stored so far is on disk (tests).</summary>
    internal async Task WhenBodiesWrittenAsync()
    {
        while (true)
        {
            lock (_lock)
            {
                if (_recency.All(e => e.PendingBody is null))
                {
                    return;
                }
            }

            await Task.Delay(10);
        }
    }

    private string IndexPath => Path.Combine(Folder, IndexFileName);

    private string BodyPath(string file) => Path.Combine(Folder, BodiesFolderName, file);

    private static CacheRules.Directives Directives(HeaderList headers) => CacheRules.Directives.Parse(headers.Get("Cache-Control"));

    // Under _lock. A body still waiting for the writer is not written any more; a written one is deleted by the writer.
    private bool Remove(string key)
    {
        if (!_byKey.Remove(key, out var node))
        {
            return false;
        }

        _recency.Remove(node);
        _bytes -= node.Value.Size;
        node.Value.Removed = true;
        if (node.Value.PendingBody is null)
        {
            _work.Writer.TryWrite(new Work(null, node.Value.File));
        }

        return true;
    }

    // Under _lock: arms the timer once until the index write starts.
    private void ScheduleIndexWrite()
    {
        if (!_disposed && Interlocked.Exchange(ref _scheduled, 1) == 0)
        {
            try
            {
                _timer.Change(WriteDelay, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private async Task WriteBodiesAsync()
    {
        await foreach (var work in _work.Reader.ReadAllAsync())
        {
            try
            {
                if (work.Delete is { } file)
                {
                    File.Delete(BodyPath(file));
                    continue;
                }

                var entry = work.Write!;
                byte[]? body;
                lock (_lock)
                {
                    body = entry.Removed ? null : entry.PendingBody;
                }

                if (body is null)
                {
                    continue;
                }

                var path = BodyPath(entry.File);
                var temporary = path + ".tmp";
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(body);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temporary, path, overwrite: true);
                bool removed;
                lock (_lock)
                {
                    removed = entry.Removed;
                    entry.PendingBody = null;
                    if (!removed)
                    {
                        ScheduleIndexWrite();
                    }
                }

                if (removed)
                {
                    File.Delete(path);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The entry stays served from memory; the index names only written bodies.
                Console.Error.WriteLine($"ManagedWebEngine warning: the HTTP cache in {Folder} could not be written ({exception.Message}).");
            }
        }
    }

    // Under _indexLock. Cleared before the snapshot, so a change after it arms the timer again.
    private void WriteIndex()
    {
        Interlocked.Exchange(ref _scheduled, 0);
        List<Entry> entries;
        lock (_lock)
        {
            entries = _recency.Where(e => e.PendingBody is null).ToList();
        }

        var temporary = IndexPath + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", 1);
                writer.WriteStartArray("entries");
                foreach (var entry in entries)
                {
                    writer.WriteStartObject();
                    writer.WriteString("key", entry.Key);
                    writer.WriteString("url", entry.Url.Href);
                    writer.WriteString("topLevelSite", entry.TopLevelSite);
                    writer.WriteString("frameSite", entry.FrameSite);
                    writer.WriteNumber("status", entry.Status);
                    writer.WriteString("statusText", entry.StatusText);
                    writer.WriteStartArray("headers");
                    foreach (var (name, value) in entry.Headers.All)
                    {
                        writer.WriteStartArray();
                        writer.WriteStringValue(name);
                        writer.WriteStringValue(value);
                        writer.WriteEndArray();
                    }

                    writer.WriteEndArray();
                    writer.WriteStartArray("vary");
                    foreach (var (name, value) in entry.Vary)
                    {
                        writer.WriteStartArray();
                        writer.WriteStringValue(name);
                        writer.WriteStringValue(value);
                        writer.WriteEndArray();
                    }

                    writer.WriteEndArray();
                    writer.WriteNumber("lifetime", entry.Lifetime.Ticks);
                    writer.WriteNumber("initialAge", entry.InitialAge.Ticks);
                    writer.WriteString("responseTime", entry.ResponseTime);
                    writer.WriteString("file", entry.File);
                    writer.WriteNumber("length", entry.Length);
                    writer.WriteBase64String("sha256", entry.Sha256);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, IndexPath, overwrite: true);
    }

    // Reads the index (most recently used first), drops entries whose body file is missing or of another length, deletes
    // body files the index does not name, and evicts down to the size limit.
    private void Load()
    {
        foreach (var entry in ReadIndex())
        {
            var info = new FileInfo(BodyPath(entry.File));
            if (_byKey.ContainsKey(entry.Key) || !info.Exists || info.Length != entry.Length)
            {
                continue;
            }

            _byKey[entry.Key] = _recency.AddLast(entry);
            _bytes += entry.Size;
        }

        while (_bytes > MaxBytes && _recency.Last is { } oldest)
        {
            _byKey.Remove(oldest.Value.Key);
            _recency.RemoveLast();
            _bytes -= oldest.Value.Size;
        }

        var named = _recency.Select(e => e.File).ToHashSet(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(Path.Combine(Folder, BodiesFolderName)))
        {
            if (!named.Contains(Path.GetFileName(path)))
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private List<Entry> ReadIndex()
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(IndexPath);
        }
        catch (FileNotFoundException)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            var entries = new List<Entry>();
            foreach (var item in document.RootElement.GetProperty("entries").EnumerateArray())
            {
                if (!Url.TryParse(String(item, "url"), null, out var url) || url is null)
                {
                    throw new FormatException("An entry's URL is invalid.");
                }

                var headers = new HeaderList();
                foreach (var pair in item.GetProperty("headers").EnumerateArray())
                {
                    headers.Add(pair[0].GetString()!, pair[1].GetString()!);
                }

                var vary = item.GetProperty("vary").EnumerateArray().Select(pair => (pair[0].GetString()!, pair[1].GetString())).ToArray();
                var file = String(item, "file");
                if (Path.GetFileName(file) != file)
                {
                    throw new FormatException("An entry's body file is not in the bodies folder.");
                }

                var length = item.GetProperty("length").GetInt64();
                entries.Add(new Entry(String(item, "key"), url, item.GetProperty("topLevelSite").GetString(),
                    item.GetProperty("frameSite").GetString(), vary, file, length, item.GetProperty("sha256").GetBytesFromBase64())
                {
                    Status = item.GetProperty("status").GetInt32(),
                    StatusText = String(item, "statusText"),
                    Headers = headers,
                    Lifetime = TimeSpan.FromTicks(item.GetProperty("lifetime").GetInt64()),
                    InitialAge = TimeSpan.FromTicks(item.GetProperty("initialAge").GetInt64()),
                    ResponseTime = item.GetProperty("responseTime").GetDateTimeOffset(),
                    Size = CacheRules.Size(length, headers),
                });
            }

            return entries;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or ArgumentException or IndexOutOfRangeException)
        {
            var aside = $"{IndexPath}.damaged-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
            File.Move(IndexPath, aside);
            Console.Error.WriteLine($"ManagedWebEngine warning: the HTTP cache index {IndexPath} is damaged ({exception.Message}); it was moved to {aside} and the cache starts empty.");
            return [];
        }

        static string String(JsonElement item, string name) =>
            item.GetProperty(name).GetString() ?? throw new FormatException($"\"{name}\" is null.");
    }

    // A body that is missing, of another length or with another SHA-256 than the index says is never served.
    private byte[]? ReadBody(Entry entry)
    {
        byte[] body;
        try
        {
            body = File.ReadAllBytes(BodyPath(entry.File));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (body.LongLength != entry.Length || !SHA256.HashData(body).AsSpan().SequenceEqual(entry.Sha256))
        {
            Console.Error.WriteLine($"ManagedWebEngine warning: the cached body of {entry.Url.Href} is damaged; it is dropped.");
            return null;
        }

        return body;
    }

    // The lock file stays open, unshared, while the cache lives; the operating system releases it when the process ends.
    private static FileStream OpenLock(string folder)
    {
        var path = Path.Combine(folder, LockFileName);
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception) when (exception is not FileNotFoundException and not DirectoryNotFoundException)
        {
            throw new IOException($"The HTTP cache folder {folder} is in use by another engine.", exception);
        }
    }

    /// <summary>A body to write (<see cref="Write"/>) or a body file to delete (<see cref="Delete"/>).</summary>
    private sealed record Work(Entry? Write, string? Delete);

    /// <summary>
    /// A stored response: what the index keeps of it. The headers and freshness change in place on a 304 (under the cache's
    /// lock); the body file and its length and hash never change.
    /// </summary>
    private sealed class Entry(string key, Url url, string? topLevelSite, string? frameSite, (string Name, string? Value)[] vary,
        string file, long length, byte[] sha256)
    {
        public string Key { get; } = key;

        public Url Url { get; } = url;

        public string? TopLevelSite { get; } = topLevelSite;

        public string? FrameSite { get; } = frameSite;

        public (string Name, string? Value)[] Vary { get; } = vary;

        public string File { get; } = file;

        public long Length { get; } = length;

        public byte[] Sha256 { get; } = sha256;

        public required int Status { get; init; }

        public required string StatusText { get; init; }

        public required HeaderList Headers { get; set; }

        public TimeSpan Lifetime { get; set; }

        public TimeSpan InitialAge { get; set; }

        public DateTimeOffset ResponseTime { get; set; }

        public long Size { get; set; }

        /// <summary>The body until the writer has written it; null once it is on disk.</summary>
        public byte[]? PendingBody { get; set; }

        /// <summary>True once the entry left the cache (replaced, evicted, cleared).</summary>
        public bool Removed { get; set; }
    }
}
