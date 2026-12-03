using System.Text.Json;

namespace ManagedWebEngine.WebApi.Storage;

/// <summary>
/// The <c>localStorage</c> of an engine as one JSON file per origin in <c>folder</c> (created when the first item is set):
/// <c>{"origin": "...", "items": [{"key": "...", "value": "..."}, ...]}</c>, the items in their order. The file is read when
/// the origin's area is first opened and written again after every change (through a temporary file, so a crash leaves the
/// old or the new file). A file that cannot be read counts as empty. The backend does not watch the folder: two backends on
/// one folder do not see each other's changes.
/// </summary>
public sealed class FileStorageBackend(string folder, long quota = StorageQuota.DefaultBytes) : IStorageBackend
{
    private readonly Dictionary<string, IStorageArea> _areas = new(StringComparer.Ordinal);

    /// <summary>The folder of the files.</summary>
    public string Folder { get; } = folder ?? throw new ArgumentNullException(nameof(folder));

    /// <inheritdoc/>
    public IStorageArea Open(string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        lock (_areas)
        {
            if (!_areas.TryGetValue(origin, out var area))
            {
                var path = PathOf(origin);
                _areas[origin] = area = new MemoryStorageArea(origin, quota, Read(path), items => Write(path, origin, items));
            }

            return area;
        }
    }

    /// <summary>The file of <paramref name="origin"/>: the origin with every character a file name may not hold escaped.</summary>
    public string PathOf(string origin) => Path.Combine(Folder, Uri.EscapeDataString(origin) + ".json");

    private static List<KeyValuePair<string, string>> Read(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            return [.. document.RootElement.GetProperty("items").EnumerateArray().Select(item =>
                new KeyValuePair<string, string>(item.GetProperty("key").GetString()!, item.GetProperty("value").GetString()!))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException
            or InvalidOperationException)
        {
            return [];
        }
    }

    private void Write(string path, string origin, IReadOnlyList<KeyValuePair<string, string>> items)
    {
        Directory.CreateDirectory(Folder);
        var temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("origin", origin);
            writer.WriteStartArray("items");
            foreach (var (key, value) in items)
            {
                writer.WriteStartObject();
                writer.WriteString("key", key);
                writer.WriteString("value", value);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        File.Move(temporary, path, overwrite: true);
    }
}
