using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Sandbox.Windows;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The renderer in the Windows sandbox (AppContainer and job object): it renders a page whose HTML comes through the network
/// process, and from inside it cannot read a user file, start a process or open a socket, but can read the system fonts.
/// Windows only: tests/run-autotest.sh leaves this class out by name on Linux.
/// </summary>
public sealed class WindowsSandboxTests : IDisposable
{
    private static readonly PageId Page = new(1);
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-sandbox-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task A_sandboxed_renderer_renders_a_page_but_cannot_read_user_files_start_processes_or_open_sockets()
    {
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10), "The AppContainer sandbox exists on Windows only.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var userFile = Path.Combine(_folder, "secret.txt");
        await File.WriteAllTextAsync(userFile, "only for the user", timeout.Token);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        await using var server = PageServer.Start("<html><body style=\"margin:0;background:#00ff00\"></body></html>");

        await using var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, ["--no-caret-blink", "--test-hooks"],
            options: new RendererProcessOptions { Sandbox = new AppContainerSandbox(), MemoryLimitBytes = 2L * 1024 * 1024 * 1024 });
        await connection.SendAsync(new CreatePage(Page, 200, 100, 1), timeout.Token);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), server.Url), timeout.Token);
        var color = await FirstFrameColorAsync(connection, timeout.Token);
        Assert.Equal("00FF00FF", color);

        var probe = await connection.ProbeSandboxForTestAsync(userFile, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
        Assert.False(probe.UserFileRead, probe.Details);
        Assert.False(probe.ProcessStarted, probe.Details);
        Assert.False(probe.SocketConnected, probe.Details);
        Assert.True(probe.SystemFontRead, probe.Details);
    }

    [Fact]
    public async Task Without_the_sandbox_the_same_probe_succeeds()
    {
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10), "The probe's counterpart of the sandbox test, Windows only.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var userFile = Path.Combine(_folder, "secret.txt");
        await File.WriteAllTextAsync(userFile, "only for the user", timeout.Token);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        await using var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, ["--no-caret-blink", "--test-hooks"]);
        var probe = await connection.ProbeSandboxForTestAsync(userFile, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
        Assert.True(probe.UserFileRead, probe.Details);
        Assert.True(probe.ProcessStarted, probe.Details);
        Assert.True(probe.SocketConnected, probe.Details);
        Assert.True(probe.SystemFontRead, probe.Details);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task The_network_pipe_shared_with_the_sandbox_accepts_a_current_user_only_client_of_this_user()
    {
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10), "The pipe shared with the AppContainer exists on Windows only.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var stop = new CancellationTokenSource();
        var endpoint = $"managedwebengine-test-{Guid.NewGuid():N}";
        var listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        var serve = IpcTransport.AcceptManyAsync(endpoint, () => listening.TrySetResult(), stream => accepted.TrySetResult(stream), stop.Token,
            new AppContainerSandbox().ChannelIdentity);
        await listening.Task.WaitAsync(timeout.Token);

        // The client checks with CurrentUserOnly that this user's token owns the pipe (also in an elevated process).
        await using (var client = await IpcTransport.ConnectAsync(endpoint, timeout.Token))
        await using (var server = await accepted.Task.WaitAsync(timeout.Token))
        {
            await client.WriteAsync(new byte[] { 42 }, timeout.Token);
            var received = new byte[1];
            await server.ReadExactlyAsync(received, timeout.Token);
            Assert.Equal(42, received[0]);
        }

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => serve);
    }

    // The color in the middle of the page's first frame after its navigation committed (BGRA as hex).
    private static async Task<string> FirstFrameColorAsync(IpcEngineConnection connection, CancellationToken cancellationToken)
    {
        var committed = false;
        await foreach (var message in connection.ReadMessagesAsync(cancellationToken))
        {
            switch (message)
            {
                case NavigationCommitted:
                    committed = true;
                    break;
                case NavigationFailed failed:
                    Assert.Fail($"The navigation failed: {failed.Error} {failed.Message}");
                    break;
                case EngineFault fault:
                    Assert.Fail($"The renderer failed: {fault.Message}");
                    break;
                case FrameReady frame:
                    var pixels = connection.Frames.GetPixels(frame.Buffer);
                    var middle = (frame.Height / 2 * frame.Buffer.Stride) + (frame.Width / 2 * 4);
                    var color = Convert.ToHexString(pixels.Slice(middle, 4));
                    await connection.SendAsync(new FrameAck(frame.Page, frame.FrameId), cancellationToken);
                    if (committed && color != "FFFFFFFF")
                    {
                        return color;
                    }

                    break;
            }
        }

        throw new InvalidOperationException("The renderer ended before it rendered the page.");
    }

    /// <summary>Serves one HTML page on a free loopback port (the network process fetches it; the renderer has no network).</summary>
    private sealed class PageServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly byte[] _body;
        private readonly Task _loop;

        private PageServer(string html)
        {
            _body = Encoding.UTF8.GetBytes(html);
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Url = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public string Url { get; }

        public static PageServer Start(string html) => new(html);

        public async ValueTask DisposeAsync()
        {
            _listener.Close();
            await _loop;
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

                context.Response.ContentType = "text/html; charset=utf-8";
                context.Response.ContentLength64 = _body.Length;
                await context.Response.OutputStream.WriteAsync(_body);
                context.Response.Close();
            }
        }
    }
}
