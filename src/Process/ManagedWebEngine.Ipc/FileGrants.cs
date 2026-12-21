using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Sandbox.Linux;
using Microsoft.Win32.SafeHandles;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The network process's local file access for sandboxed renderers (#1217): the host grants each renderer (by the token it
/// bound the renderer's connections to) the folders of the files it opened and the files the user chose; a file: request of that renderer is read only
/// when the file's real path (links resolved) is a granted file or lies below a granted folder. A connection without a token reads no file.
/// On Linux the sandboxed network process sees no user files (#1464): its grants are kept by the host (NetworkProcess), which
/// checks and opens each file itself and hands it over opened, over the network program's connection to the host's file
/// socket (<paramref name="hostFiles"/>, with the control secret <paramref name="secret"/>).
/// </summary>
internal sealed partial class FileGrants(Socket? hostFiles = null, string? secret = null)
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, bool>> _folders = new(StringComparer.Ordinal);
    private bool _hostLost;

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

    // Asks the host for the file (#1464) on the one connection to its file socket, which the network program made before its
    // filter (it may create no Unix domain socket after it): one request at a time, the request as a wire message, the answer
    // a descriptor. A request the host does not answer in time leaves the connection out of step, so it is not used again.
    private FileStream OpenThroughHost(Socket host, string secret, string token, string path)
    {
        int descriptor;
        int unreadable;
        lock (host)
        {
            if (_hostLost)
            {
                throw new NetException(NetErrorKind.Other, $"The file \"{path}\" cannot be read: the connection to the host is gone.");
            }

            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var request = NetworkWire.Message(NetworkMessageKind.OpenFile, 0, w =>
                {
                    w.Write(secret);
                    w.Write(token);
                    w.Write(path);
                });
                // A small message: the host's receive buffer takes it whole.
                for (var sent = 0; sent < request.Length;)
                {
                    sent += host.Send(request.AsSpan(sent));
                }

                // Not blocking while it waits for the answer, so the time limit holds.
                host.Blocking = false;
                try
                {
                    (descriptor, unreadable) = DescriptorPassing.Receive(host, timeout.Token);
                }
                finally
                {
                    host.Blocking = true;
                }
            }
            catch (Exception exception) when (exception is SocketException or IOException or OperationCanceledException)
            {
                _hostLost = true;
                throw new NetException(NetErrorKind.Other, $"The file \"{path}\" cannot be read: the host did not answer ({exception.Message}).", exception);
            }
        }

        return descriptor >= 0 ? new FileStream(new SafeFileHandle(descriptor, ownsHandle: true), FileAccess.Read, 1)
            : unreadable != 0 ? throw new NetException(NetErrorKind.Other, $"The file \"{path}\" cannot be read: it is missing, unreadable or no regular file.")
            : throw NotGranted(path);
    }

    /// <summary>
    /// The host's side of <see cref="OpenThroughHost"/> (#1464): answers each request on <paramref name="connection"/> until it
    /// closes, with the file opened read-only (without blocking, so a FIFO cannot hold the answer) when
    /// <paramref name="secret"/> matches and the file is granted and a regular file, else with no descriptor: with the value
    /// 1 when it is granted but missing, unreadable or no regular file (a folder is never handed over), 0 when it is not
    /// granted.
    /// </summary>
    public async Task ServeOpenAsync(NetworkStream connection, string secret, CancellationToken cancellationToken)
    {
        while (await NetworkWire.ReadAsync(connection, cancellationToken).ConfigureAwait(false) is (NetworkMessageKind.OpenFile, _, var payload))
        {
            using var reader = NetworkWire.Reader(payload);
            var (given, token, path) = (reader.ReadString(), reader.ReadString(), reader.ReadString());
            var granted = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(secret))
                && Path.IsPathFullyQualified(path) ? Granted(token, path) : null;
            var descriptor = granted is null ? -1 : DescriptorPassing.OpenForReading(granted);
            try
            {
                DescriptorPassing.Send(connection.Socket, descriptor, granted is not null && descriptor < 0 ? 1 : 0);
            }
            finally
            {
                if (descriptor >= 0)
                {
                    DescriptorPassing.Close(descriptor);
                }
            }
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
