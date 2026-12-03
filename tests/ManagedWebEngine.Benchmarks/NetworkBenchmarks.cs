using System.Net;
using System.Net.Sockets;
using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// A 50 MB download from a local HTTP server, read to the end: with the HTTP transport in this process, and through the
/// network process (the renderer's proxy, the body in 64 KiB chunks over the socket or pipe).
/// </summary>
[MemoryDiagnoser]
public class NetworkBenchmarks
{
    private const int Size = 50 * 1024 * 1024;

    private readonly byte[] _body = new byte[Size];
    private HttpListener _listener = null!;
    private Task _server = null!;
    private Url _url = null!;
    private HttpClientTransport _inProcess = null!;
    private NetworkProcess _network = null!;
    private NetworkClient _client = null!;

    [GlobalSetup]
    public void Setup()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Start();
        _server = Task.Run(ServeAsync);
        _url = Url.TryParse($"http://127.0.0.1:{port}/download", null, out var url) ? url! : throw new InvalidOperationException();
        _inProcess = new HttpClientTransport();
        _network = NetworkProcess.Start(Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.Network.dll"));
        _client = new NetworkClient(_network.Endpoint);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _network.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _inProcess.Dispose();
        _listener.Close();
        _server.GetAwaiter().GetResult();
    }

    [Benchmark(Baseline = true)]
    public Task<long> Download50MbInProcess() => DownloadAsync(_inProcess);

    [Benchmark]
    public Task<long> Download50MbViaNetworkProcess() => DownloadAsync(_client.Http);

    private async Task<long> DownloadAsync(IHttpTransport transport)
    {
        await using var response = await transport.SendAsync(new HttpRequest(_url, "GET", new HeaderList()), CancellationToken.None);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await response.Body.ReadAsync(buffer)) > 0)
        {
            total += read;
        }

        return total == Size ? total : throw new InvalidOperationException($"{total} bytes instead of {Size}.");
    }

    private async Task ServeAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    context.Response.ContentType = "application/octet-stream";
                    context.Response.ContentLength64 = Size;
                    await context.Response.OutputStream.WriteAsync(_body);
                    context.Response.Close();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or IOException)
                {
                }
            });
        }
    }
}
