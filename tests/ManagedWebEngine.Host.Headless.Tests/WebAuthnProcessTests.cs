using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ManagedWebEngine.Host;
using ManagedWebEngine.Ipc;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// WebAuthn out of process (#1386): a page in a sandboxed renderer asks, the request crosses the process boundary as
/// <see cref="WebAuthnRequested"/> with the engine's client data hash, and the host's <see cref="WebAuthnAnswered"/> comes
/// back to the page as a PublicKeyCredential.
/// </summary>
public sealed class WebAuthnProcessTests
{
    private static readonly string NetworkProgram = Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.Network.dll");

    private const string Page = """
        <!DOCTYPE html><script>
        (async () => {
          const available = await PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable();
          const a = await navigator.credentials.get({ publicKey: { challenge: new Uint8Array([1, 2, 3]) } });
          const bytes = (b) => Array.from(new Uint8Array(b)).join('.');
          console.log(['done', available, a.id, bytes(a.response.signature), bytes(a.response.userHandle), a.authenticatorAttachment].join(' '));
        })().catch((e) => console.log('failed ' + e.name + ' ' + e.message));
        </script>
        """;

    [Fact]
    public async Task A_page_in_a_renderer_process_reaches_the_host_and_gets_its_answer()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var server = new PageServer(Page);
        await using var network = NetworkProcess.Start(NetworkProgram);
        await using var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, network: network);
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 200, 100, 1), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), server.Url), timeout.Token);

        var requests = new List<WebAuthnRequested>();
        var seen = new List<string>();
        try
        {
            await ReadAsync();
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            Assert.Fail("No answer reached the page: " + string.Join(" | ", seen));
        }

        async Task ReadAsync()
        {
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            seen.Add(message switch
            {
                ConsoleMessage line => "console " + line.Text,
                NavigationFailed failed => "failed " + failed.Message,
                TitleChanged title => "title " + title.Title,
                _ => message.GetType().Name,
            });
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(frame.Page, frame.FrameId), timeout.Token);
                    break;
                case WebAuthnRequested { Operation: WebAuthnOperation.IsUserVerifyingPlatformAuthenticatorAvailable } available:
                    requests.Add(available);
                    await connection.SendAsync(new WebAuthnAnswered(page, available.RequestId, Available: true), timeout.Token);
                    break;
                case WebAuthnRequested request:
                    requests.Add(request);
                    await connection.SendAsync(new WebAuthnAnswered(page, request.RequestId, CredentialId: [5, 6],
                        AuthenticatorData: new byte[37], Signature: [7, 8, 9], UserHandle: [1], Attachment: "cross-platform"), timeout.Token);
                    break;
                case ConsoleMessage { Text: var title } when title.StartsWith("done", StringComparison.Ordinal) || title.StartsWith("failed", StringComparison.Ordinal):
                    Assert.Equal("done true BQY 7.8.9 1 cross-platform", title);
                    var get = requests[^1];
                    Assert.Equal(WebAuthnOperation.Get, get.Operation);
                    Assert.Equal(server.Origin, get.Origin);
                    Assert.Equal("localhost", get.RpId);
                    var clientData = $"{{\"type\":\"webauthn.get\",\"challenge\":\"AQID\",\"origin\":\"{server.Origin}\",\"crossOrigin\":false}}";
                    Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(clientData)), get.ClientDataHash);
                    // The clientDataJSON itself crosses the process boundary too (#1387: webauthn.dll hashes it itself).
                    Assert.Equal(Encoding.UTF8.GetBytes(clientData), get.ClientDataJson);
                    return;
            }
        }

        Assert.Fail("The connection ended.");
        }
    }

    /// <summary>One page on http://localhost (a secure context; WebAuthn refuses IP addresses).</summary>
    private sealed class PageServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;
        private readonly byte[] _page;

        public PageServer(string page)
        {
            _page = Encoding.UTF8.GetBytes(page);
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Origin = $"http://localhost:{port}";
            _listener.Prefixes.Add(Origin + "/");
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public string Origin { get; }

        public string Url => Origin + "/";

        public async ValueTask DisposeAsync()
        {
            // Close alone: after Stop, Close removes the prefixes again and so binds the port anew, which fails with "Address
            // already in use" once another test has taken the port.
            _listener.Close();
            await _loop;
        }

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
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

                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.OutputStream.WriteAsync(_page);
                context.Response.Close();
            }
        }
    }
}
