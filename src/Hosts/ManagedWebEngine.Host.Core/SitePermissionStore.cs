using System.Text.Json;

namespace ManagedWebEngine.Host;

/// <summary>
/// The stored permission decisions per site (#1504): for an origin (e.g. https://meet.example) and a kind (camera,
/// microphone, display-capture) granted or denied, in one file (<c>permissions.json</c>) in a folder the host names; what is
/// not stored is <see cref="PermissionState.Prompt"/>. Every change rewrites the file atomically (a temporary file moved over
/// it). A file that cannot be read is moved aside (<c>permissions.json.damaged-*</c>) with a warning on standard error, and
/// every permission is prompt again; an entry of a kind or state this version does not know (written by a later one) is
/// kept as it is and written back. Thread-safe. One store per folder: a lock file (<c>permissions.lock</c>) guards it while
/// the store is open, as <c>FileCookieStore</c>'s.
/// </summary>
public sealed class SitePermissionStore : IDisposable
{
    /// <summary>The name of the store's file in its folder.</summary>
    public const string FileName = "permissions.json";

    private const string LockFileName = "permissions.lock";

    private readonly Lock _lock = new();
    private readonly string _path;
    private readonly FileStream _lockFile;
    private readonly Dictionary<(string Origin, PermissionKind Kind), bool> _decisions = [];
    private readonly List<JsonElement> _unknown = [];

    /// <summary>
    /// Opens the store in <paramref name="folder"/> (created when missing) and reads its file, if any. Throws
    /// <see cref="IOException"/> when another store has the folder open.
    /// </summary>
    public SitePermissionStore(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        Directory.CreateDirectory(folder);
        _path = Path.Combine(folder, FileName);
        _lockFile = OpenLock(folder);
        try
        {
            Load();
        }
        catch
        {
            _lockFile.Dispose();
            throw;
        }
    }

    /// <summary>Releases the folder's lock; every change was written already.</summary>
    public void Dispose() => _lockFile.Dispose();

    /// <summary>The stored state of <paramref name="kind"/> for <paramref name="origin"/>; prompt when nothing is stored.</summary>
    public PermissionState Get(string origin, PermissionKind kind)
    {
        lock (_lock)
        {
            return !_decisions.TryGetValue((origin, kind), out var granted) ? PermissionState.Prompt
                : granted ? PermissionState.Granted : PermissionState.Denied;
        }
    }

    /// <summary>Stores <paramref name="state"/> of <paramref name="kind"/> for <paramref name="origin"/>; prompt removes the decision.</summary>
    public void Set(string origin, PermissionKind kind, PermissionState state)
    {
        ArgumentException.ThrowIfNullOrEmpty(origin);
        if (PermissionNames.Of(kind) is null)
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a permission kind.");
        }

        lock (_lock)
        {
            var changed = state == PermissionState.Prompt
                ? _decisions.Remove((origin, kind))
                : !_decisions.TryGetValue((origin, kind), out var granted) || granted != (state == PermissionState.Granted);
            if (state != PermissionState.Prompt)
            {
                _decisions[(origin, kind)] = state == PermissionState.Granted;
            }

            if (changed)
            {
                Save();
            }
        }
    }

    /// <summary>Every stored decision, ordered by origin and kind.</summary>
    public IReadOnlyList<SitePermission> List()
    {
        lock (_lock)
        {
            return [.. _decisions.OrderBy(d => d.Key.Origin, StringComparer.Ordinal).ThenBy(d => d.Key.Kind)
                .Select(d => new SitePermission(d.Key.Origin, d.Key.Kind, d.Value ? PermissionState.Granted : PermissionState.Denied))];
        }
    }

    /// <summary>
    /// Forgets the decisions of <paramref name="origin"/>, only of <paramref name="kind"/> when given, so the site is asked
    /// again; false when nothing was stored.
    /// </summary>
    public bool Reset(string origin, PermissionKind? kind = null)
    {
        lock (_lock)
        {
            var keys = _decisions.Keys.Where(key => key.Origin == origin && (kind is null || key.Kind == kind)).ToList();
            foreach (var key in keys)
            {
                _decisions.Remove(key);
            }

            if (keys.Count > 0)
            {
                Save();
            }

            return keys.Count > 0;
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
        {
            return;
        }

        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(_path));
            var read = new Dictionary<(string, PermissionKind), bool>();
            var unknown = new List<JsonElement>();
            foreach (var entry in json.RootElement.GetProperty("permissions").EnumerateArray())
            {
                var origin = entry.GetProperty("origin").GetString();
                var kind = entry.GetProperty("kind").GetString();
                var state = entry.GetProperty("state").GetString();
                if (string.IsNullOrEmpty(origin) || string.IsNullOrEmpty(kind) || string.IsNullOrEmpty(state))
                {
                    throw new JsonException("An entry has no origin, kind or state.");
                }

                // A kind or state of a later version: kept for it, unused here.
                if (PermissionNames.KindOf(kind) is { } known && PermissionNames.StateOf(state) is PermissionState.Granted or PermissionState.Denied)
                {
                    read[(origin, known)] = state == PermissionNames.Of(PermissionState.Granted);
                }
                else
                {
                    unknown.Add(entry.Clone());
                }
            }

            foreach (var (key, granted) in read)
            {
                _decisions[key] = granted;
            }

            _unknown.AddRange(unknown);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or IOException)
        {
            var aside = $"{_path}.damaged-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
            File.Move(_path, aside);
            Console.Error.WriteLine($"ManagedWebEngine warning: the permission file {_path} is damaged ({exception.Message}); it was moved to "
                + $"{aside} and every site is asked again.");
        }
    }

    // Called under _lock: the decisions into a temporary file, which then replaces the store's file in one step.
    private void Save()
    {
        var temporary = _path + ".tmp";
        using (var stream = File.Create(temporary))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartArray("permissions");
            foreach (var permission in List())
            {
                writer.WriteStartObject();
                writer.WriteString("origin", permission.Origin);
                writer.WriteString("kind", PermissionNames.Of(permission.Kind));
                writer.WriteString("state", PermissionNames.Of(permission.State));
                writer.WriteEndObject();
            }

            foreach (var entry in _unknown)
            {
                entry.WriteTo(writer);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        File.Move(temporary, _path, overwrite: true);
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
            throw new IOException($"The permission folder {folder} is in use by another engine.", exception);
        }
    }
}

/// <summary>A stored decision of <see cref="SitePermissionStore"/>: the origin, the kind and granted or denied.</summary>
public sealed record SitePermission(string Origin, PermissionKind Kind, PermissionState State);
