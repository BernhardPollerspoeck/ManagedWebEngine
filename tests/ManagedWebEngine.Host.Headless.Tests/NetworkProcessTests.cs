using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Ipc;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>The engine's network process: shared by several renderers, started again when it dies.</summary>
public sealed class NetworkProcessTests : IAsyncDisposable
{
    private static readonly string NetworkProgram = Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.Network.dll");

    private readonly CookieServer _server = new();

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    [Fact]
    public async Task Two_pages_in_two_renderers_share_a_cookie_set_by_one()
    {
        using var timeout = Timeout();
        await using var network = NetworkProcess.Start(NetworkProgram);
        await using var first = IpcEngineConnection.Start(HeadlessEngine.RendererPath, network: network);
        await using var second = IpcEngineConnection.Start(HeadlessEngine.RendererPath, network: network);
        Assert.NotEqual(first.ProcessId, second.ProcessId);

        Assert.Equal("set", await TitleOf(first, _server.Url("/set"), timeout.Token));
        Assert.Equal("cookie:shared=from-the-first-renderer", await TitleOf(second, _server.Url("/check"), timeout.Token));
    }

    [Fact]
    public async Task The_network_process_runs_under_its_own_seccomp_filter()
    {
        if (!ManagedWebEngine.Sandbox.Linux.SeccompFilter.IsSupported)
        {
            Assert.Skip("The seccomp filter exists for Linux on x86-64 and arm64 only.");
        }

        await using var network = NetworkProcess.Start(NetworkProgram);
        Assert.True(SandboxedProcess.IsFiltered(network.ProcessId), "The network program runs without its seccomp filter.");
    }

    [Fact]
    public async Task A_killed_network_process_fails_the_pending_request_with_connection_failed_and_is_started_again()
    {
        using var timeout = Timeout();
        await using var network = NetworkProcess.Start(NetworkProgram);
        var restarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        network.Restarted += (_, _) => restarted.TrySetResult();
        await using var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, network: network);
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 200, 100, 1), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), _server.Url("/slow")), timeout.Token);
        await _server.SlowRequestArrived.WaitAsync(timeout.Token);

        var killed = network.ProcessId;
        using (var process = Process.GetProcessById(killed))
        {
            process.Kill();
        }

        var failed = await Next<NavigationFailed>(connection, timeout.Token);
        Assert.Equal(NavigationError.ConnectionFailed, failed.Error);

        await restarted.Task.WaitAsync(timeout.Token);
        Assert.NotEqual(killed, network.ProcessId);
        Assert.Equal(1, network.Restarts);
        await connection.SendAsync(new Navigate(page, new NavigationId(2), _server.Url("/check")), timeout.Token);
        // The error page of the failed navigation may still name its title first.
        string title;
        do
        {
            title = (await Next<TitleChanged>(connection, timeout.Token, new NavigationId(2))).Title;
        }
        while (!title.StartsWith("cookie:", StringComparison.Ordinal));

        // The new network process starts with an empty cookie jar.
        Assert.Equal("cookie:", title);
    }

    [Fact]
    public async Task A_persistent_login_cookie_is_still_sent_after_the_network_process_restarts_on_the_same_folder()
    {
        using var timeout = Timeout();
        var folder = Directory.CreateTempSubdirectory("mwe-cookies-").FullName;
        try
        {
            await using (var network = NetworkProcess.Start(NetworkProgram, cookieFolder: folder))
            await using (var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, network: network))
            {
                Assert.Equal("logged-in", await TitleOf(connection, _server.Url("/login"), timeout.Token));
            }

            // Disposing ended the network program, which wrote its cookie file; a new one reads it back.
            await using (var network = NetworkProcess.Start(NetworkProgram, cookieFolder: folder))
            await using (var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, network: network))
            {
                Assert.Equal("cookie:login=secret", await TitleOf(connection, _server.Url("/check"), timeout.Token));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task An_http_login_through_the_network_process_asks_the_host_once_for_all_renderers()
    {
        // #1299: the renderer's engine answers the 401 itself, the network process only carries the Authorization header.
        using var timeout = Timeout();
        await using var network = NetworkProcess.Start(NetworkProgram);
        await using var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, network: network);
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 200, 100, 1), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), _server.Url("/protected")), timeout.Token);

        var request = await Next<AuthenticationRequested>(connection, timeout.Token);
        Assert.Equal("Admin", request.Realm);
        Assert.Equal("Basic", request.Scheme);
        await connection.SendAsync(new AuthenticationAnswered(page, request.RequestId, false, "anna", "pässwort"), timeout.Token);

        Assert.Equal("welcome", (await Next<TitleChanged>(connection, timeout.Token)).Title);

        // The network process keeps the credentials for every renderer: a page in a second renderer is not asked again.
        await using var second = IpcEngineConnection.Start(HeadlessEngine.RendererPath, network: network);
        Assert.NotEqual(connection.ProcessId, second.ProcessId);
        Assert.Equal("welcome", await TitleOf(second, _server.Url("/protected"), timeout.Token));
    }

    [Fact]
    public async Task A_certificate_error_warns_and_continue_loads_the_page_and_its_websocket_through_the_network_process()
    {
        using var timeout = Timeout();
        await using var server = await LocalTlsServer.StartAsync(LocalTlsServer.SelfSigned());
        server.Pages["/index.html"] = ("<body><script>var socket = new WebSocket('" + server.WebSocketUrl("/echo") + "');"
            + "socket.onopen = () => socket.send('hi'); socket.onmessage = e => console.log('echo ' + e.data);</script></body>", null);
        await using var network = NetworkProcess.Start(NetworkProgram);
        await using var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, network: network);
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 200, 100, 1), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), server.Url("/index.html")), timeout.Token);

        var failed = await Until<NavigationFailed>(connection, timeout.Token, TimeSpan.FromSeconds(20));
        Assert.Equal(NavigationError.Certificate, failed.Error);
        Assert.Empty(server.Received);
        // The warning page is shown once it is complete; the host's answer is for the page it shows.
        while ((await Until<LoadStateChanged>(connection, timeout.Token)).State != LoadState.Complete)
        {
        }

        // The host's consent: the network process adds the exception, the page and its wss: connection load.
        await connection.SendAsync(new ContinueWithCertificateError(page, server.Url("/index.html"), "localhost", server.Fingerprint), timeout.Token);
        Assert.True((await Until<NavigationCommitted>(connection, timeout.Token)).CertificateErrorAllowed);
        while ((await Until<ConsoleMessage>(connection, timeout.Token)).Text != "echo hi")
        {
        }

        Assert.Contains("/echo", server.Received);
    }

    // The next message of a type; frames are acknowledged on the way, faults fail the test.
    private static async Task<T> Until<T>(IpcEngineConnection connection, CancellationToken cancellationToken, TimeSpan? within = null)
        where T : EngineMessage
    {
        var seen = new List<string>();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(within ?? TimeSpan.FromSeconds(20));
        try
        {
            return await UntilCoreAsync<T>(connection, seen, limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"No {typeof(T).Name}; got: {string.Join(", ", seen)}");
        }
    }

    private static async Task<T> UntilCoreAsync<T>(IpcEngineConnection connection, List<string> seen, CancellationToken cancellationToken)
        where T : EngineMessage
    {
        await foreach (var message in connection.ReadMessagesAsync(cancellationToken))
        {
            seen.Add(message is ConsoleMessage line ? "console: " + line.Text : message.GetType().Name);
            switch (message)
            {
                case T wanted:
                    return wanted;
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(frame.Page, frame.FrameId), cancellationToken);
                    break;
            }
        }

        throw new InvalidOperationException("The engine ended.");
    }

    private static CancellationTokenSource Timeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        return timeout;
    }

    private static async Task<string> TitleOf(IpcEngineConnection connection, string url, CancellationToken cancellationToken)
    {
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 200, 100, 1), cancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), url), cancellationToken);
        return (await Next<TitleChanged>(connection, cancellationToken)).Title;
    }

    // The next message of a type; frames are acknowledged on the way, faults fail the test, and so does a failed navigation
    // (only <paramref name="navigation"/> if given: starting it cancels the error page of the one before).
    private static async Task<T> Next<T>(IpcEngineConnection connection, CancellationToken cancellationToken,
        NavigationId? navigation = null) where T : EngineMessage
    {
        await foreach (var message in connection.ReadMessagesAsync(cancellationToken))
        {
            switch (message)
            {
                case T wanted:
                    return wanted;
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case AuthenticationRequested login:
                    Assert.Fail($"Unexpected login request for {login.Url}.");
                    break;
                case NavigationFailed navigationFailed when navigation is null || navigationFailed.Navigation == navigation:
                    Assert.Fail($"{navigationFailed.Error}: {navigationFailed.Message}");
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(frame.Page, frame.FrameId), cancellationToken);
                    break;
            }
        }

        throw new InvalidOperationException("The connection ended.");
    }

    /// <summary>/set sets a session cookie, /login a persistent one, /check shows the Cookie header in the title, /slow never answers.</summary>
    private sealed class CookieServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly TaskCompletionSource _slow = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task _loop;
        private readonly int _port;

        public CookieServer()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            _listener.Start();
            _loop = Task.Run(LoopAsync);
        }

        public Task SlowRequestArrived => _slow.Task;

        public string Url(string path) => $"http://127.0.0.1:{_port}{path}";

        public async ValueTask DisposeAsync()
        {
            _listener.Close();
            await _loop;
        }

        private async Task LoopAsync()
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

                _ = Task.Run(() => Answer(context));
            }
        }

        private void Answer(HttpListenerContext context)
        {
            try
            {
                string title;
                switch (context.Request.Url!.AbsolutePath)
                {
                    case "/set":
                        context.Response.AppendHeader("Set-Cookie", "shared=from-the-first-renderer; Path=/");
                        title = "set";
                        break;
                    case "/login":
                        context.Response.AppendHeader("Set-Cookie", "login=secret; Max-Age=3600; Path=/; HttpOnly");
                        title = "logged-in";
                        break;
                    case "/protected":
                        // Basic "anna:pässwort" in UTF-8 (#1299).
                        if (context.Request.Headers["Authorization"] != "Basic YW5uYTpww6Rzc3dvcnQ=")
                        {
                            context.Response.StatusCode = 401;
                            context.Response.AppendHeader("WWW-Authenticate", "Basic realm=\"Admin\"");
                            title = "denied";
                            break;
                        }

                        title = "welcome";
                        break;
                    case "/check":
                        title = "cookie:" + context.Request.Headers["Cookie"];
                        break;
                    case "/slow":
                        _slow.TrySetResult();
                        // Never answered; the listener's close ends it.
                        return;
                    default:
                        context.Response.StatusCode = 404;
                        title = "missing";
                        break;
                }

                var body = Encoding.UTF8.GetBytes($"<!DOCTYPE html><html><head><title>{title}</title></head><body></body></html>");
                context.Response.ContentType = "text/html; charset=utf-8";
                context.Response.ContentLength64 = body.Length;
                context.Response.OutputStream.Write(body);
                context.Response.Close();
            }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or IOException)
            {
            }
        }
    }
}

/// <summary>Reads from /proc whether a process started through the sandbox launcher runs under its seccomp filter (#1464).</summary>
internal static class SandboxedProcess
{
    /// <summary>
    /// Whether <paramref name="processId"/> or one of its descendants (the program, when the launcher started it in its
    /// namespaces) runs under a seccomp filter ("Seccomp: 2" in its status) with no_new_privs.
    /// </summary>
    public static bool IsFiltered(int processId)
    {
        var pending = new Stack<int>([processId]);
        while (pending.TryPop(out var current))
        {
            try
            {
                var status = File.ReadAllLines($"/proc/{current}/status");
                if (status.Contains("Seccomp:\t2") && status.Contains("NoNewPrivs:\t1"))
                {
                    return true;
                }

                foreach (var task in Directory.EnumerateDirectories($"/proc/{current}/task"))
                {
                    foreach (var child in File.ReadAllText(Path.Combine(task, "children")).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        pending.Push(int.Parse(child, System.Globalization.CultureInfo.InvariantCulture));
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The process ended meanwhile.
            }
        }

        return false;
    }
}
