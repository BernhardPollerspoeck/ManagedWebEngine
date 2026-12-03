using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The network process's local file access for sandboxed renderers (#1217): the host grants each renderer (by the token it
/// bound the renderer's connections to) the folders of the files it opened; a file: request of that renderer is read only
/// when the file's real path (links resolved) lies in one of them, or below. A connection without a token reads no file.
/// </summary>
internal sealed partial class FileGrants
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, bool>> _folders = new(StringComparer.Ordinal);

    public void Grant(string token, string folder) =>
        _folders.GetOrAdd(token, _ => new ConcurrentDictionary<string, bool>(StringComparer.Ordinal))[RealPath(folder).TrimEnd('/')] = true;

    /// <summary>The file of <paramref name="url"/> as a response, when <paramref name="token"/>'s renderer may read it.</summary>
    public HttpResponse Open(string? token, Url url)
    {
        var path = new Uri(url.Href).LocalPath;
        var real = RealPath(path);
        if (token is null || !_folders.TryGetValue(token, out var folders)
            || !folders.Keys.Any(folder => real.StartsWith(folder + "/", StringComparison.Ordinal)))
        {
            throw new NetException(NetErrorKind.Other, $"The renderer may not read \"{path}\": it is not below a folder the host opened.");
        }

        FileStream stream;
        try
        {
            stream = new FileStream(real, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, useAsync: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new NetException(NetErrorKind.Other, $"The file \"{path}\" cannot be read: {exception.Message}", exception);
        }

        return new HttpResponse
        {
            Url = url, Status = 200, StatusText = "OK", Headers = new HeaderList(), Protocol = HttpProtocol.Http11, Body = stream,
        };
    }

    // The path with every link resolved (realpath on Linux), so a link in a granted folder cannot lead out of it. A path that
    // does not exist stays as it is (it is refused or fails to open).
    private static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (!OperatingSystem.IsLinux())
        {
            return full;
        }

        var resolved = Resolve(full, 0);
        if (resolved == 0)
        {
            return full;
        }

        try
        {
            return Marshal.PtrToStringUTF8(resolved) ?? full;
        }
        finally
        {
            Marshal.FreeHGlobal(resolved);
        }
    }

    [LibraryImport("libc", EntryPoint = "realpath", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Resolve(string path, nint resolved);
}
