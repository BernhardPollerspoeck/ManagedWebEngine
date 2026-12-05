namespace ManagedWebEngine.Dom;

/// <summary>
/// A file chosen for an input of type file (#1273), read into memory: its name (without folders), MIME type (from the
/// extension, empty when unknown), last modification in ms since the Unix epoch, its bytes, and for a folder choice
/// (webkitdirectory) its path relative to the chosen folder's parent, else empty.
/// </summary>
public sealed record SelectedFile(string Name, string Type, long LastModified, byte[] Bytes, string RelativePath = "");
