using System.Net.Sockets;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Net;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Local files of a sandboxed network process (#1464): the host keeps the grants, checks each file and hands it over opened on
/// its file socket; the network process reads nothing it was not handed.
/// </summary>
public sealed class FileGrantsTests : IDisposable
{
    private const string Secret = "the-control-secret";
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("mwe-file-grants-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task The_host_hands_over_a_granted_file_and_nothing_else()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The host's file socket exists on Linux only; on Windows the network process reads the files itself.");
        }

        var granted = Directory.CreateDirectory(Path.Combine(_folder.FullName, "granted")).FullName;
        Directory.CreateDirectory(Path.Combine(granted, "sub"));
        await File.WriteAllTextAsync(Path.Combine(granted, "page.html"), "<p>granted</p>", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_folder.FullName, "secret.txt"), "not granted", TestContext.Current.CancellationToken);
        var host = new FileGrants();
        host.Grant("renderer", granted);

        var endpoint = Path.Combine(_folder.FullName, "files.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(endpoint));
        listener.Listen();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serve = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                using var connection = new NetworkStream(await listener.AcceptAsync(stop.Token), ownsSocket: true);
                await host.ServeOpenAsync(connection, Secret, stop.Token);
            }
        }, CancellationToken.None);

        // The network program's one connection, made before its filter; every request goes over it.
        var connection = Connect(endpoint);
        var network = new FileGrants(connection, Secret);
        await using (var response = await Task.Run(() => network.Open("renderer", Url("page.html", "granted")), TestContext.Current.CancellationToken))
        {
            using var reader = new StreamReader(response.Body);
            Assert.Equal(200, response.Status);
            Assert.Equal("<p>granted</p>", await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
            Assert.NotNull(response.Headers.Get("Last-Modified"));
        }

        // A folder below the grant is never handed over (its descriptor would lead up past the mount view with ".."), and a
        // missing file is reported as not readable, not as not granted.
        var folder = await Assert.ThrowsAsync<NetException>(() => Task.Run(() => network.Open("renderer", Url("sub", "granted")),
            TestContext.Current.CancellationToken));
        Assert.Contains("cannot be read", folder.Message, StringComparison.Ordinal);
        var missing = await Assert.ThrowsAsync<NetException>(() => Task.Run(() => network.Open("renderer", Url("missing.html", "granted")),
            TestContext.Current.CancellationToken));
        Assert.Contains("cannot be read", missing.Message, StringComparison.Ordinal);

        // Outside the granted folder, through a ".." out of it, for another renderer, and with a wrong secret: no file.
        var outside = await Assert.ThrowsAsync<NetException>(() => Task.Run(() => network.Open("renderer", Url("secret.txt")),
            TestContext.Current.CancellationToken));
        Assert.Contains("not below a folder the host opened", outside.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<NetException>(() => Task.Run(() => network.Open("renderer", Url("granted", "..", "secret.txt")),
            TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<NetException>(() => Task.Run(() => network.Open("another", Url("page.html", "granted")),
            TestContext.Current.CancellationToken));
        // The host serves one connection after the other here: the first one ends before the impostor's.
        connection.Dispose();
        using var impostorConnection = Connect(endpoint);
        var impostor = new FileGrants(impostorConnection, "a-guessed-secret");
        await Assert.ThrowsAsync<NetException>(() => Task.Run(() => impostor.Open("renderer", Url("page.html", "granted")),
            TestContext.Current.CancellationToken));

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => serve);
    }

    private static Socket Connect(string endpoint)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(endpoint));
        return socket;
    }

    private Primitives.Url Url(string name, params string[] folders) =>
        Primitives.Url.TryParse("file://" + string.Join('/', [_folder.FullName, .. folders, name]), null, out var url) ? url! : throw new ArgumentException(name);
}
