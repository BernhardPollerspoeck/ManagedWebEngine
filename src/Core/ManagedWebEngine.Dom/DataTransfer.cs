namespace ManagedWebEngine.Dom;

/// <summary>The mode of a drag data store (HTML 6.11.2): read/write, read-only, or protected (no data readable).</summary>
public enum DataTransferMode
{
    ReadWrite,
    ReadOnly,
    Protected,
}

/// <summary>
/// One item of a <see cref="DataTransfer"/> (HTML 6.11.2): kind "string" with its type and text, or kind "file" with the
/// file (its type is the file's).
/// </summary>
public sealed class DataTransferItem
{
    private DataTransferItem(string kind, string type, string data, SelectedFile? file)
    {
        Kind = kind;
        Type = type;
        Data = data;
        File = file;
    }

    /// <summary>"string" or "file".</summary>
    public string Kind { get; }

    /// <summary>The type string (lower-case for a string item).</summary>
    public string Type { get; }

    /// <summary>The text of a string item; empty for a file.</summary>
    public string Data { get; }

    /// <summary>The file of a file item; null for a string.</summary>
    public SelectedFile? File { get; }

    public static DataTransferItem OfString(string type, string data) => new("string", type, data, null);

    public static DataTransferItem OfFile(SelectedFile file) => new("file", file.Type, string.Empty, file);
}

/// <summary>
/// The data of a clipboard event (#1423), and later of drag and drop (HTML 6.11.3 DataTransfer): an ordered list of string
/// items (one per type) and file items, in a <see cref="DataTransferMode"/>. getData and setData take "text" as
/// "text/plain" and "url" as "text/uri-list"; in protected mode nothing is readable but the types, in read-only mode
/// nothing changes.
/// </summary>
public sealed class DataTransfer
{
    private readonly List<DataTransferItem> _items = [];

    public DataTransferMode Mode { get; set; } = DataTransferMode.ReadWrite;

    /// <summary>The items in order.</summary>
    public IReadOnlyList<DataTransferItem> Items => _items;

    /// <summary>The types of the string items in order, then "Files" when there are files.</summary>
    public IReadOnlyList<string> Types
    {
        get
        {
            var types = _items.Where(item => item.Kind == "string").Select(item => item.Type).ToList();
            if (_items.Any(item => item.Kind == "file"))
            {
                types.Add("Files");
            }

            return types;
        }
    }

    /// <summary>The files in order; none in protected mode.</summary>
    public IReadOnlyList<SelectedFile> Files =>
        Mode == DataTransferMode.Protected ? [] : [.. _items.Where(item => item.File is not null).Select(item => item.File!)];

    /// <summary>getData: the text of the format, "" when there is none or in protected mode.</summary>
    public string GetData(string format)
    {
        if (Mode == DataTransferMode.Protected)
        {
            return string.Empty;
        }

        var (type, url) = Normalize(format);
        var data = _items.FirstOrDefault(item => item.Kind == "string" && item.Type == type)?.Data ?? string.Empty;
        if (!url)
        {
            return data;
        }

        // "url": the first URL of the uri-list (lines starting with # are comments).
        return data.Split('\n').Select(line => line.TrimEnd('\r')).FirstOrDefault(line => line.Length > 0 && line[0] != '#') ?? string.Empty;
    }

    /// <summary>setData: replaces the format's text; nothing unless read/write.</summary>
    public void SetData(string format, string data)
    {
        if (Mode != DataTransferMode.ReadWrite)
        {
            return;
        }

        var (type, _) = Normalize(format);
        var index = _items.FindIndex(item => item.Kind == "string" && item.Type == type);
        if (index >= 0)
        {
            _items.RemoveAt(index);
        }

        _items.Add(DataTransferItem.OfString(type, data));
    }

    /// <summary>clearData: the format's string item, or every string item without a format; nothing unless read/write.</summary>
    public void ClearData(string? format)
    {
        if (Mode != DataTransferMode.ReadWrite)
        {
            return;
        }

        if (format is null)
        {
            _items.RemoveAll(item => item.Kind == "string");
            return;
        }

        var (type, _) = Normalize(format);
        _items.RemoveAll(item => item.Kind == "string" && item.Type == type);
    }

    /// <summary>items.add(data, type): null unless read/write; false when a string item of that type exists already.</summary>
    public DataTransferItem? AddString(string data, string type, out bool exists)
    {
        exists = false;
        if (Mode != DataTransferMode.ReadWrite)
        {
            return null;
        }

        type = type.ToLowerInvariant();
        if (_items.Any(item => item.Kind == "string" && item.Type == type))
        {
            exists = true;
            return null;
        }

        var added = DataTransferItem.OfString(type, data);
        _items.Add(added);
        return added;
    }

    /// <summary>items.add(file): null unless read/write.</summary>
    public DataTransferItem? AddFile(SelectedFile file)
    {
        if (Mode != DataTransferMode.ReadWrite)
        {
            return null;
        }

        var added = DataTransferItem.OfFile(file);
        _items.Add(added);
        return added;
    }

    /// <summary>items.remove(index) (out of range: nothing); nothing unless read/write.</summary>
    public void RemoveAt(int index)
    {
        if (Mode == DataTransferMode.ReadWrite && index >= 0 && index < _items.Count)
        {
            _items.RemoveAt(index);
        }
    }

    /// <summary>items.clear(); nothing unless read/write.</summary>
    public void Clear()
    {
        if (Mode == DataTransferMode.ReadWrite)
        {
            _items.Clear();
        }
    }

    private static (string Type, bool Url) Normalize(string format)
    {
        var type = format.ToLowerInvariant();
        return type switch
        {
            "text" => ("text/plain", false),
            "url" => ("text/uri-list", true),
            _ => (type, false),
        };
    }
}
