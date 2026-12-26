using ManagedWebEngine.Ipc;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cache;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.HttpClient;

namespace ManagedWebEngine.Contracts.Tests.Net;

/// <summary>
/// The network process's server in this process, on a real endpoint (a Unix domain socket or a named pipe), with a renderer's
/// <see cref="NetworkClient"/> connected to it: the network contracts run through the IPC proxies and the wire format.
/// </summary>
internal sealed class NetworkProxyFixture : IAsyncDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-net-").FullName;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _server;
    private readonly HttpClientTransport _http;
    private readonly string _endpoint;
    // The host's control secret: only a connection that names it adds certificate exceptions (#1300).
    private readonly string _secret = Guid.NewGuid().ToString("N");
    private readonly List<NetworkControl> _controls = [];

    public NetworkProxyFixture(ICookieStore? cookies = null, IHttpCache? cache = null, ManagedWebEngine.WebApi.IStorageBackend? storage = null,
        ManagedWebEngine.WebApi.IIndexedDbBackend? indexedDb = null)
    {
        var exceptions = new CertificateExceptionList();
        _http = new HttpClientTransport { CertificateExceptions = exceptions };
        _endpoint = IpcTransport.NewEndpoint(_folder, "network.sock");
        var listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server = NetworkServer.ServeAsync(_http, cookies ?? new InMemoryCookieStore(), cache ?? new MemoryHttpCache(), _endpoint,
            listening.SetResult, _stop.Token, controlSecret: _secret,
            webSockets: new ClientWebSocketTransport { CertificateExceptions = exceptions }, certificateExceptions: exceptions,
            storage: storage ?? new ManagedWebEngine.WebApi.Storage.MemoryStorageBackend(),
            indexedDb: indexedDb ?? new ManagedWebEngine.WebApi.Storage.MemoryIndexedDbBackend());
        listening.Task.Wait(TimeSpan.FromSeconds(10));
        Client = new NetworkClient(_endpoint);
        HostCertificateExceptions = new ControlExceptions(Control());
    }

    public NetworkClient Client { get; }

    /// <summary>The certificate exceptions as the host adds them: over its control connection, as IpcEngineConnection does.</summary>
    public ICertificateExceptions HostCertificateExceptions { get; }

    /// <summary>A control connection with the host's secret, or with another one (then it is a renderer's in disguise).</summary>
    public NetworkControl Control(string? secret = null)
    {
        var control = new NetworkControl(() => _endpoint, secret ?? _secret, TimeSpan.FromSeconds(10));
        _controls.Add(control);
        return control;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var control in _controls)
        {
            await control.DisposeAsync();
        }

        await Client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
        _http.Dispose();
        _stop.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private sealed class ControlExceptions(NetworkControl control) : ICertificateExceptions
    {
        public Task AllowAsync(string host, string sha256Fingerprint, CancellationToken cancellationToken) =>
            control.SendAsync([(NetworkMessageKind.AllowCertificate, w =>
            {
                w.Write(host);
                w.Write(sha256Fingerprint);
            })], cancellationToken);
    }
}

public sealed class IpcHttpTransportContract : HttpTransportContract, IAsyncDisposable
{
    private readonly NetworkProxyFixture _network = new();

    protected override IHttpTransport CreateTransport() => _network.Client.Http;

    protected override ICertificateExceptions CertificateExceptions => _network.HostCertificateExceptions;

    public ValueTask DisposeAsync() => _network.DisposeAsync();
}

public sealed class IpcWebSocketTransportContract : WebSocketTransportContract, IAsyncDisposable
{
    private readonly NetworkProxyFixture _network = new();

    protected override IWebSocketTransport CreateTransport() => _network.Client.WebSockets;

    protected override ICertificateExceptions CertificateExceptions => _network.HostCertificateExceptions;

    public ValueTask DisposeAsync() => _network.DisposeAsync();
}

public sealed class IpcCookieStoreContract : CookieStoreContract, IAsyncDisposable
{
    private readonly List<NetworkProxyFixture> _networks = [];

    protected override ICookieStore CreateStore(TimeProvider time)
    {
        var network = new NetworkProxyFixture(cookies: new InMemoryCookieStore(time));
        _networks.Add(network);
        return network.Client.Cookies;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var network in _networks)
        {
            await network.DisposeAsync();
        }
    }
}

/// <summary>The file-backed jar behind the network process's server, as the demo's network process uses it.</summary>
public sealed class IpcFileCookieStoreContract : CookieStoreContract, IAsyncDisposable
{
    private readonly List<(NetworkProxyFixture Network, FileCookieStore Store, string Folder)> _networks = [];

    protected override ICookieStore CreateStore(TimeProvider time)
    {
        var folder = Directory.CreateTempSubdirectory("mwe-cookies-").FullName;
        var store = new FileCookieStore(folder, time);
        var network = new NetworkProxyFixture(cookies: store);
        _networks.Add((network, store, folder));
        return network.Client.Cookies;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var (network, store, folder) in _networks)
        {
            await network.DisposeAsync();
            store.Dispose();
            Directory.Delete(folder, recursive: true);
        }
    }
}

public sealed class IpcHttpCacheContract : HttpCacheContract, IAsyncDisposable
{
    private readonly List<NetworkProxyFixture> _networks = [];

    protected override IHttpCache CreateCache(TimeProvider clock, long maxBytes)
    {
        var network = new NetworkProxyFixture(cache: new MemoryHttpCache(maxBytes, clock));
        _networks.Add(network);
        return network.Client.Cache;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var network in _networks)
        {
            await network.DisposeAsync();
        }
    }
}

/// <summary>
/// Certificate exceptions apply to every renderer of the engine (#1300), so the network process takes them only from the host's
/// control connection, and only for a certificate its transports refused for that host: a renderer's connection is refused,
/// the renderer's own end sends nothing, and a pair no connection met is refused even from the host.
/// </summary>
public sealed class NetworkCertificateExceptionTests : IAsyncDisposable
{
    private readonly NetworkProxyFixture _network = new();

    [Fact]
    public async Task Only_the_hosts_control_connection_adds_a_certificate_exception()
    {
        var token = TestContext.Current.CancellationToken;
        await using var server = await LocalTlsServer.StartAsync(LocalTlsServer.SelfSigned());
        server.Pages["/"] = ("ok", null);
        var request = new HttpRequest(ManagedWebEngine.Primitives.Url.TryParse(server.Url("/"), null, out var url) ? url! : null!, "GET", new HeaderList());

        // A connection without the host's secret (a compromised renderer) is refused, and the renderer's end sends nothing.
        var refused = await Assert.ThrowsAnyAsync<IOException>(() => _network.Control("not-the-secret").SendAsync([(NetworkMessageKind.AllowCertificate, w =>
        {
            w.Write("localhost");
            w.Write(server.Fingerprint);
        })], token));
        Assert.Contains("refused", refused.Message, StringComparison.Ordinal);
        await _network.Client.CertificateExceptions.AllowAsync("localhost", server.Fingerprint, token);
        Assert.NotNull((await Assert.ThrowsAsync<NetException>(() => _network.Client.Http.SendAsync(request, token))).Certificate);

        // Not even the host adds a certificate no connection met for that host (a renderer's request names both itself).
        await Assert.ThrowsAnyAsync<IOException>(() => _network.HostCertificateExceptions.AllowAsync("bank.test", server.Fingerprint, token));
        await Assert.ThrowsAnyAsync<IOException>(() => _network.HostCertificateExceptions.AllowAsync("localhost", new string('B', 64), token));

        // The host's control connection adds the certificate the transport refused.
        await _network.HostCertificateExceptions.AllowAsync("localhost", server.Fingerprint, token);
        await using var response = await _network.Client.Http.SendAsync(request, token);
        Assert.Equal(200, response.Status);
    }

    public ValueTask DisposeAsync() => _network.DisposeAsync();
}
