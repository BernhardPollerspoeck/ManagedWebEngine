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
    private readonly HttpClientTransport _http = new();

    public NetworkProxyFixture(ICookieStore? cookies = null, IHttpCache? cache = null)
    {
        var endpoint = IpcTransport.NewEndpoint(_folder, "network.sock");
        var listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server = NetworkServer.ServeAsync(_http, cookies ?? new InMemoryCookieStore(), cache ?? new MemoryHttpCache(), endpoint,
            listening.SetResult, _stop.Token, webSockets: new ClientWebSocketTransport());
        listening.Task.Wait(TimeSpan.FromSeconds(10));
        Client = new NetworkClient(endpoint);
    }

    public NetworkClient Client { get; }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
        _http.Dispose();
        _stop.Dispose();
        Directory.Delete(_folder, recursive: true);
    }
}

public sealed class IpcHttpTransportContract : HttpTransportContract, IAsyncDisposable
{
    private readonly NetworkProxyFixture _network = new();

    protected override IHttpTransport CreateTransport() => _network.Client.Http;

    public ValueTask DisposeAsync() => _network.DisposeAsync();
}

public sealed class IpcWebSocketTransportContract : WebSocketTransportContract, IAsyncDisposable
{
    private readonly NetworkProxyFixture _network = new();

    protected override IWebSocketTransport CreateTransport() => _network.Client.WebSockets;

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
