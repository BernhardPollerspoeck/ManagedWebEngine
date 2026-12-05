using System.Text.Json;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net.Cookies;

/// <summary>
/// The cookie jar of <see cref="InMemoryCookieStore"/> that keeps the persistent cookies (those with <c>Expires</c> or
/// <c>Max-Age</c>) in one file, <c>cookies.json</c>, in a folder the host names; session cookies end with the store, as in every
/// browser. The file is read when the store opens (expired cookies are dropped) and written again a few seconds after a change
/// and on <see cref="Dispose"/>, through a temporary file, so a crash leaves the old or the new file. Every attribute and the
/// creation and last-access times are kept, so the Cookie header order and the eviction of the least recently used work
/// across restarts. A file that cannot be read is moved aside (<c>cookies.json.damaged-*</c>) with a warning on standard
/// error, and the store starts empty. One store per folder: a lock file (<c>cookies.lock</c>) guards it while the store is open.
/// The file is not encrypted.
/// </summary>
public sealed class FileCookieStore : ICookieStore, IDisposable
{
    /// <summary>How long after a change the file is written; changes in between go into the same write.</summary>
    internal static readonly TimeSpan WriteDelay = TimeSpan.FromSeconds(2);

    private const string FileName = "cookies.json";
    private const string LockFileName = "cookies.lock";

    private readonly InMemoryCookieStore _jar;
    private readonly FileStream _lockFile;
    private readonly Timer _timer;
    private readonly Lock _writeLock = new();
    private int _scheduled;
    private bool _disposed;

    /// <summary>
    /// Opens the store in <paramref name="folder"/> (created if missing) and reads its file. Throws <see cref="IOException"/>
    /// when another store (in this or another process) has the folder open.
    /// </summary>
    /// <param name="time">The clock for expiry; the system clock if null.</param>
    public FileCookieStore(string folder, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        Folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(Folder);
        _lockFile = OpenLock(Folder);
        _timer = new Timer(_ => Flush());
        _jar = new InMemoryCookieStore(time, ScheduleWrite);
        try
        {
            _jar.Load(Read(FilePath));
        }
        catch
        {
            _timer.Dispose();
            _lockFile.Dispose();
            throw;
        }
    }

    /// <summary>The folder of the cookie file.</summary>
    public string Folder { get; }

    /// <summary>The cookie file.</summary>
    public string FilePath => Path.Combine(Folder, FileName);

    /// <inheritdoc/>
    public IReadOnlyList<Cookie> GetCookies(Url url, CookieContext context) => _jar.GetCookies(url, context);

    /// <inheritdoc/>
    public void SetCookies(Url url, HeaderList responseHeaders, CookieContext context) => _jar.SetCookies(url, responseHeaders, context);

    /// <inheritdoc/>
    public void Clear() => _jar.Clear();

    /// <summary>Writes pending changes and releases the folder. The cookies stay readable in memory, but are no longer written.</summary>
    public void Dispose()
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            _timer.Dispose();
            try
            {
                Write();
            }
            finally
            {
                _disposed = true;
                _lockFile.Dispose();
            }
        }
    }

    /// <summary>Writes the file now, unless the store is disposed; also what the delayed write does.</summary>
    internal void Flush()
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                Write();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The next change tries again; Dispose reports it.
                Console.Error.WriteLine($"ManagedWebEngine warning: the cookie file {FilePath} could not be written ({exception.Message}).");
            }
        }
    }

    // Called by the jar under its lock: only arms the timer, once until the write starts.
    private void ScheduleWrite()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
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

    // Under the write lock. Cleared before the snapshot, so a change after it arms the timer again.
    private void Write()
    {
        Interlocked.Exchange(ref _scheduled, 0);
        var cookies = _jar.SnapshotPersistent();
        var temporary = FilePath + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", 1);
                writer.WriteStartArray("cookies");
                foreach (var (cookie, lastAccess) in cookies)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", cookie.Name);
                    writer.WriteString("value", cookie.Value);
                    writer.WriteString("domain", cookie.Domain);
                    writer.WriteString("path", cookie.Path);
                    writer.WriteBoolean("hostOnly", cookie.HostOnly);
                    writer.WriteString("expires", cookie.Expires!.Value);
                    writer.WriteBoolean("secure", cookie.Secure);
                    writer.WriteBoolean("httpOnly", cookie.HttpOnly);
                    writer.WriteString("sameSite", cookie.SameSite.ToString());
                    writer.WriteString("created", cookie.Created);
                    writer.WriteString("lastAccess", lastAccess);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, FilePath, overwrite: true);
    }

    private static List<(Cookie Cookie, DateTimeOffset LastAccess)> Read(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (FileNotFoundException)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            var cookies = new List<(Cookie, DateTimeOffset)>();
            foreach (var item in document.RootElement.GetProperty("cookies").EnumerateArray())
            {
                var cookie = new Cookie(String(item, "name"), String(item, "value"), String(item, "domain"), String(item, "path"))
                {
                    HostOnly = item.GetProperty("hostOnly").GetBoolean(),
                    Expires = item.GetProperty("expires").GetDateTimeOffset(),
                    Secure = item.GetProperty("secure").GetBoolean(),
                    HttpOnly = item.GetProperty("httpOnly").GetBoolean(),
                    SameSite = Enum.Parse<CookieSameSite>(String(item, "sameSite")),
                    Created = item.GetProperty("created").GetDateTimeOffset(),
                };
                cookies.Add((cookie, item.GetProperty("lastAccess").GetDateTimeOffset()));
            }

            return cookies;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or ArgumentException)
        {
            var aside = $"{path}.damaged-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
            File.Move(path, aside);
            Console.Error.WriteLine($"ManagedWebEngine warning: the cookie file {path} is damaged ({exception.Message}); it was moved to {aside} and the cookie jar starts empty.");
            return [];
        }

        static string String(JsonElement item, string name) =>
            item.GetProperty(name).GetString() ?? throw new FormatException($"\"{name}\" is null.");
    }

    // The lock file stays open, unshared, while the store lives; the operating system releases it when the process ends.
    private static FileStream OpenLock(string folder)
    {
        var path = Path.Combine(folder, LockFileName);
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception) when (exception is not FileNotFoundException and not DirectoryNotFoundException)
        {
            throw new IOException($"The cookie folder {folder} is in use by another engine.", exception);
        }
    }
}
