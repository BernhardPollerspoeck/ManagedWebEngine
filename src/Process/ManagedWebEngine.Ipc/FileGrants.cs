using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ManagedWebEngine.Sandbox.Linux;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The network process's local file access for sandboxed renderers (#1217): the host grants each renderer (by the token it
/// bound the renderer's connections to) the folders of the files it opened and the files the user chose; a file: request of that renderer is read only
/// when the file's real path (links resolved) is a granted file or lies below a granted folder. A connection without a token reads no file.
/// On Linux the sandboxed network process sees no user files (#1464): its grants are kept by the host (NetworkProcess), which
/// checks and opens each file itself and hands it over opened, on the host's file socket (<paramref name="hostFiles"/>, with
/// the control secret <paramref name="secret"/>).
/// </summary>
internal sealed partial class FileGrants(string? hostFiles = null, string? secret = null)
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, bool>> _folders = new(StringComparer.Ordinal);

    /// <summary>
    /// Grants <paramref name="path"/> to <paramref name="token"/>'s renderer: a folder with everything below it, an existing
    /// file (one the user chose for a file input, #1273) only itself.
    /// </summary>
    public void Grant(string token, string path) =>
        _folders.GetOrAdd(token, _ => new ConcurrentDictionary<string, bool>(StringComparer.Ordinal))[
            File.Exists(path) ? RealPath(path) : RealPath(path).TrimEnd('/') + "/"] = true;

    /// <summary>The file of <paramref name="url"/> as a response, when <paramref name="token"/>'s renderer may read it.</summary>
    public HttpResponse Open(string? token, Url url)
    {
        var path = new Uri(url.Href).LocalPath;
        FileStream stream;
        if (hostFiles is not null)
        {
            stream = token is null ? throw NotGranted(path) : OpenThroughHost(hostFiles, secret ?? "", token, path);
        }
        else
        {
            var real = Granted(token, path) ?? throw NotGranted(path);
            try
            {
                stream = new FileStream(real, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, useAsync: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new NetException(NetErrorKind.Other, $"The file \"{path}\" cannot be read: {exception.Message}", exception);
            }
        }

        // The file's time, so a chosen file's lastModified is known in the renderer (#1273).
        var headers = new HeaderList();
        headers.Add("Last-Modified", File.GetLastWriteTimeUtc(stream.SafeFileHandle).ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        return new HttpResponse
        {
            Url = url, Status = 200, StatusText = "OK", Headers = headers, Protocol = HttpProtocol.Http11, Body = stream,
        };
    }

    /// <summary>The real path of <paramref name="path"/> when <paramref name="token"/>'s renderer may read it, else null.</summary>
    public string? Granted(string? token, string path)
    {
        var real = RealPath(path);
        return token is not null && _folders.TryGetValue(token, out var folders)
            && folders.Keys.Any(granted => granted.EndsWith('/') ? real.StartsWith(granted, StringComparison.Ordinal) : real == granted)
            ? real
            : null;
    }

    private static NetException NotGranted(string path) =>
        new(NetErrorKind.Other, $"The renderer may not read \"{path}\": it is not below a folder the host opened.");

    // Asks the host for the file (#1464): one connection per file, the request as a wire message, the answer a descriptor.
    private static FileStream OpenThroughHost(string hostFiles, string secret, string token, string path)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        int descriptor;
        try
        {
            socket.Connect(new UnixDomainSocketEndPoint(hostFiles));
            socket.Send(NetworkWire.Message(NetworkMessageKind.OpenFile, 0, w =>
            {
                w.Write(secret);
                w.Write(token);
                w.Write(path);
            }));
            (descriptor, _) = DescriptorPassing.Receive(socket, timeout.Token);
        }
        catch (Exception exception) when (exception is SocketException or IOException or OperationCanceledException)
        {
            throw new NetException(NetErrorKind.Other, $"The file \"{path}\" cannot be read: the host did not answer ({exception.Message}).", exception);
        }

        if (descriptor < 0)
        {
            throw NotGranted(path);
        }

        return new FileStream(new SafeFileHandle(descriptor, ownsHandle: true), FileAccess.Read, 1);
    }

    /// <summary>
    /// The host's side of <see cref="OpenThroughHost"/> (#1464): answers one request on <paramref name="connection"/> with the
    /// file opened read-only when <paramref name="secret"/> matches and the file is granted, else with no descriptor.
    /// </summary>
    public async Task ServeOpenAsync(NetworkStream connection, string secret, CancellationToken cancellationToken)
    {
        var request = await NetworkWire.ReadAsync(connection, cancellationToken).ConfigureAwait(false);
        SafeFileHandle? file = null;
        try
        {
            if (request is (NetworkMessageKind.OpenFile, _, var payload))
            {
                using var reader = NetworkWire.Reader(payload);
                var (given, token, path) = (reader.ReadString(), reader.ReadString(), reader.ReadString());
                if (CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(secret))
                    && Path.IsPathFullyQualified(path) && Granted(token, path) is { } real)
                {
                    try
                    {
                        file = File.OpenHandle(real, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        // Granted, but not there or not readable: the network process reports it as not readable.
                    }
                }
            }

            DescriptorPassing.Send(connection.Socket, file is null ? -1 : (int)file.DangerousGetHandle());
        }
        finally
        {
            file?.Dispose();
        }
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
