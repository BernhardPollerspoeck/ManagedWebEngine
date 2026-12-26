using System.Text.Json;

namespace ManagedWebEngine.Host;

/// <summary>
/// The stored permission decisions per site (#1504): for an origin (e.g. https://meet.example) and a kind (camera,
/// microphone, display-capture) granted or denied, in one file (<c>permissions.json</c>) in a folder the host names; what is
/// not stored is <see cref="PermissionState.Prompt"/>. Every change rewrites the file atomically (a temporary file moved over
/// it). A file that cannot be read is moved aside (<c>permissions.json.damaged-*</c>) with a warning on standard error, and
/// every permission is prompt again. Thread-safe; one store per folder.
/// </summary>
public sealed class SitePermissionStore
{
    /// <summary>The name of the store's file in its folder.</summary>
    public const string FileName = "permissions.json";

    private readonly Lock _lock = new();
    private readonly string _path;
    private readonly Dictionary<(string Origin, PermissionKind Kind), bool> _decisions = [];

    /// <summary>Opens the store in <paramref name="folder"/> (created when missing) and reads its file, if any.</summary>
    public SitePermissionStore(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        Directory.CreateDirectory(folder);
        _path = Path.Combine(folder, FileName);
        Load();
    }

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
            foreach (var entry in json.RootElement.GetProperty("permissions").EnumerateArray())
            {
                var origin = entry.GetProperty("origin").GetString();
                var kind = KindOf(entry.GetProperty("kind").GetString());
                var state = entry.GetProperty("state").GetString();
                if (string.IsNullOrEmpty(origin) || kind is null || state is not ("granted" or "denied"))
                {
                    throw new JsonException("An entry has no valid origin, kind or state.");
                }

                read[(origin, kind.Value)] = state == "granted";
            }

            foreach (var (key, granted) in read)
            {
                _decisions[key] = granted;
            }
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
                writer.WriteString("kind", NameOf(permission.Kind));
                writer.WriteString("state", permission.State == PermissionState.Granted ? "granted" : "denied");
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        File.Move(temporary, _path, overwrite: true);
    }

    /// <summary>The Permissions API's name of a kind: camera, microphone, display-capture.</summary>
    internal static string NameOf(PermissionKind kind) => kind switch
    {
        PermissionKind.Camera => "camera",
        PermissionKind.Microphone => "microphone",
        _ => "display-capture",
    };

    private static PermissionKind? KindOf(string? name) => name switch
    {
        "camera" => PermissionKind.Camera,
        "microphone" => PermissionKind.Microphone,
        "display-capture" => PermissionKind.DisplayCapture,
        _ => null,
    };
}

/// <summary>A stored decision of <see cref="SitePermissionStore"/>: the origin, the kind and granted or denied.</summary>
public sealed record SitePermission(string Origin, PermissionKind Kind, PermissionState State);
