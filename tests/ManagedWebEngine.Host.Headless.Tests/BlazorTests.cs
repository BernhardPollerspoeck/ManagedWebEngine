using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ManagedWebEngine.Host;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Sandbox;
using ManagedWebEngine.Sandbox.Linux;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The Blazor WebAssembly template app (#1258, <c>tests/fixtures/BlazorSample</c>), published at test time and served by a
/// local Kestrel server: Home renders, a click on the Counter link navigates on the client (history API), three clicks count
/// to 3, and Weather fetches its JSON file. Writes <c>screenshots/blazor/home.png</c> and <c>screenshots/blazor/counter.png</c>
/// and the time from the navigation to the rendered Home page and to an interactive Counter (report.md, "Blazor WebAssembly").
/// <see cref="OutOfProcessBlazorTests"/> runs it again with the engine in the renderer process, sandboxed on Linux,
/// <see cref="OwnEngineBlazorTests"/> with the pages on the own JavaScript engine (Script.IL, #1571), left out of the default run by name for now (tests/run-autotest.sh says why).
/// <see cref="AotBlazorTests"/> and <see cref="OutOfProcessAotBlazorTests"/> (#1313) do the same checks against the app
/// published with AOT compilation (<c>-p:RunAOTCompilation=true</c>), which needs the wasm-tools workload;
/// <c>tests/run-autotest.sh</c> leaves them out by name where it is not installed.
/// </summary>
[Collection(nameof(BlazorTests))]
public class BlazorTests
{
    private const int Width = 1024;
    private const int Height = 768;
    private static readonly PageId Page = new(1);
    private static readonly Lazy<Task<string>> Published = new(() => PublishAsync(aot: false));
    private static readonly Lazy<Task<string>> PublishedAot = new(() => PublishAsync(aot: true));

    /// <summary>True to run the engine in its own process (the renderer program) instead of in the test process.</summary>
    protected virtual bool OutOfProcess => false;

    /// <summary>True to run the app published with AOT compilation instead of the interpreted build.</summary>
    protected virtual bool Aot => false;

    /// <summary>True to run the pages on the own JavaScript engine (Script.IL) instead of Jint (#1571).</summary>
    protected virtual bool OwnScriptEngine => false;

    [Fact]
    public async Task Template_app_renders_home_counts_on_the_counter_page_and_loads_the_weather()
    {
        var root = await (Aot ? PublishedAot : Published).Value.WaitAsync(TestContext.Current.CancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        await using var server = await StartServerAsync(root, token);
        await using var connection = OutOfProcess ? HeadlessEngine.StartOutOfProcess() : HeadlessEngine.Start(ownScriptEngine: OwnScriptEngine);
        if (OutOfProcess && SeccompFilter.IsSupported)
        {
            // The renderer runs sandboxed on Linux (with the seccomp filter only where user namespaces are disabled).
            Assert.NotEqual(SandboxLevel.None, ((IpcEngineConnection)connection).Sandbox);
        }

        var session = new Session(connection, token);
        await connection.SendAsync(new CreatePage(Page, Width, Height, 1), token);
        var watch = Stopwatch.StartNew();
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), server.Urls.First() + "/"), token);

        await session.WaitForAsync("(document.querySelector('h1') || {}).textContent === 'Hello, world!'");
        var home = watch.Elapsed;
        // FocusOnNavigate focuses the heading; Blazor's error bar stays hidden.
        Assert.Equal("\"H1\"", await session.EvaluateAsync("document.activeElement.tagName"));
        await SaveScreenshotAsync(session, "home.png", token);

        await session.ClickAsync("a.nav-link[href=counter]");
        await session.WaitForAsync("location.pathname === '/counter' && document.querySelector('[role=status]') !== null");
        await session.ClickAsync("button.btn-primary");
        await session.WaitForAsync("document.querySelector('[role=status]').textContent === 'Current count: 1'");
        var counter = watch.Elapsed;
        await session.ClickAsync("button.btn-primary");
        await session.ClickAsync("button.btn-primary");
        await session.WaitForAsync("document.querySelector('[role=status]').textContent === 'Current count: 3'");
        await SaveScreenshotAsync(session, "counter.png", token);

        await session.ClickAsync("a.nav-link[href=weather]");
        await session.WaitForAsync("location.pathname === '/weather' && document.querySelectorAll('table tbody tr').length === 5");
        Assert.Equal("\"none\"", await session.EvaluateAsync("getComputedStyle(document.getElementById('blazor-error-ui')).display"));

        await WriteTimingsAsync(root, home, counter, token);
    }

    private async Task SaveScreenshotAsync(Session session, string name, CancellationToken token)
    {
        if (OutOfProcess || Aot || OwnScriptEngine)
        {
            // The interpreted in-process run writes the screenshots; the frames are the same.
            return;
        }

        var png = await session.NextFrameAsync();
        var folder = Path.Combine(ScreenshotFolder(), "blazor");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, name), png, token);
    }

    private async Task WriteTimingsAsync(string root, TimeSpan home, TimeSpan counter, CancellationToken token)
    {
        var folder = Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_REPORTS") is { Length: > 0 } reports
            ? reports
            : Path.Combine(AppContext.BaseDirectory, "reports");
        Directory.CreateDirectory(folder);
        var mode = OutOfProcess ? "out of process" : OwnScriptEngine ? "in process, own engine" : "in process";
        var build = Aot ? "AOT" : "interpreted";
        // The runtime's module (dotnet.native.<hash>.wasm): with AOT it holds the compiled app and framework too.
        var module = new FileInfo(Directory.GetFiles(Path.Combine(root, "_framework"), "dotnet.native.*wasm").Single());
        var line = string.Create(CultureInfo.InvariantCulture,
            $"| {build} | {mode} | {module.Length / 1048576.0:F1} MB | {home.TotalSeconds:F1} s | {counter.TotalSeconds:F1} s |{Environment.NewLine}");
        var name = OwnScriptEngine
            ? "blazor-in-process-il.md"
            : $"blazor-{(Aot ? "aot-" : "")}{(OutOfProcess ? "out-of-process" : "in-process")}.md";
        await File.WriteAllTextAsync(Path.Combine(folder, name), line, token);
    }

    /// <summary>
    /// Publishes the fixture once per test run into the test's output folder; returns its wwwroot. The AOT publish keeps its
    /// own intermediate and output folders below the fixture's obj and bin, so it never mixes with the interpreted build.
    /// </summary>
    private static async Task<string> PublishAsync(bool aot)
    {
        var project = Path.Combine(RepositoryRoot(), "tests", "fixtures", "BlazorSample", "BlazorSample.csproj");
        var output = Path.Combine(AppContext.BaseDirectory, aot ? "blazor-sample-aot" : "blazor-sample");
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } dotnet ? dotnet : "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // Without the Brotli and gzip copies of every asset (#1433): the test's server serves the plain files only, and
        // compressing them took about a fifth of the publish.
        foreach (var argument in new[] { "publish", project, "-c", "Release", "-o", output, "--nologo", "-p:CompressionEnabled=false" })
        {
            start.ArgumentList.Add(argument);
        }

        if (aot)
        {
            foreach (var argument in new[] { "-p:RunAOTCompilation=true", "-p:IntermediateOutputPath=obj/Release/aot/", "-p:OutputPath=bin/Release/aot/" })
            {
                start.ArgumentList.Add(argument);
            }
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"Publishing the Blazor sample{(aot ? " with AOT compilation" : "")} failed:\n{await stdout}\n{await stderr}");
        return Path.Combine(output, "wwwroot");
    }

    /// <summary>A Kestrel server over the published wwwroot: .wasm as application/wasm, unknown paths answered with index.html.</summary>
    private static async Task<WebApplication> StartServerAsync(string root, CancellationToken token)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var files = new PhysicalFileProvider(root);
        var types = new FileExtensionContentTypeProvider();
        types.Mappings[".wasm"] = "application/wasm";
        types.Mappings[".dat"] = "application/octet-stream";
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = files, ContentTypeProvider = types });
        app.MapFallbackToFile("index.html", new StaticFileOptions { FileProvider = files });
        await app.StartAsync(token);
        return app;
    }

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ManagedWebEngine.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }

    /// <summary>The page's messages in order: frames are acknowledged, scripts evaluated, clicks sent as real pointer input.</summary>
    private sealed class Session(IEngineConnection connection, CancellationToken token)
    {
        private readonly IAsyncEnumerator<EngineMessage> _messages = connection.ReadMessagesAsync(token).GetAsyncEnumerator(token);
        private readonly List<string> _console = [];
        private Task<bool>? _pending;
        private byte[]? _frame;
        private long _request;
        private long _time = 1000;

        public async Task<string?> EvaluateAsync(string expression)
        {
            var id = ++_request;
            await connection.SendAsync(new EvaluateScript(Page, id, expression, true, false, null), token);
            while (true)
            {
                if (await NextAsync() is ScriptEvaluated evaluated && evaluated.RequestId == id)
                {
                    return evaluated.Result?.Json;
                }
            }
        }

        /// <summary>Waits until the expression is true: checked again after each message the page sends, at most every 100 ms.</summary>
        public async Task WaitForAsync(string expression)
        {
            while (await EvaluateAsync($"!!({expression})") != "true")
            {
                using var pause = CancellationTokenSource.CreateLinkedTokenSource(token);
                pause.CancelAfter(100);
                try
                {
                    await NextAsync(pause.Token);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                }
                catch (OperationCanceledException)
                {
                    Assert.Fail($"Timed out waiting for {expression}. The page's console:\n{string.Join('\n', _console)}");
                }
            }
        }

        /// <summary>A left click in the middle of the first element the selector finds.</summary>
        public async Task ClickAsync(string selector)
        {
            var json = await EvaluateAsync(
                $"JSON.stringify((r => [r.x + r.width / 2, r.y + r.height / 2])(document.querySelector('{selector}').getBoundingClientRect()))");
            var point = JsonSerializer.Deserialize<float[]>(JsonSerializer.Deserialize<string>(json!)!)!;
            _time += 500;
            await connection.SendAsync(new PointerInput(Page, PointerAction.Down, point[0], point[1], MouseButton.Left, MouseButtons.Left, Modifiers.None, _time), token);
            await connection.SendAsync(new PointerInput(Page, PointerAction.Up, point[0], point[1], MouseButton.Left, MouseButtons.None, Modifiers.None, _time + 50), token);
        }

        /// <summary>The PNG of a frame drawn after everything above: a resize makes the engine draw one.</summary>
        public async Task<byte[]> NextFrameAsync()
        {
            await connection.SendAsync(new Resize(Page, Width, Height, 1), token);
            while (await NextAsync() is not FrameReady)
            {
            }

            return _frame!;
        }

        private Task<EngineMessage> NextAsync() => NextAsync(token);

        private async Task<EngineMessage> NextAsync(CancellationToken cancellation)
        {
            // A wait that gave up leaves its read pending; the next one takes it over.
            _pending ??= _messages.MoveNextAsync().AsTask();
            var more = await _pending.WaitAsync(cancellation);
            _pending = null;
            Assert.True(more, "The engine closed the connection.");
            var message = _messages.Current;
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case ConsoleMessage console:
                    _console.Add($"{console.Level}: {console.Text}");
                    break;
                case FrameReady frame:
                    var pixels = connection.Frames.GetPixels(frame.Buffer).ToArray();
                    await connection.SendAsync(new FrameAck(Page, frame.FrameId), token);
                    _frame = PngEncoder.Encode(pixels, frame.Width, frame.Height, frame.Buffer.Stride);
                    break;
            }

            return message;
        }
    }
}

/// <summary>The Blazor test with the engine in the renderer process (sandboxed on Linux); after the in-process one, not beside it.</summary>
[Collection(nameof(BlazorTests))]
public sealed class OutOfProcessBlazorTests : BlazorTests
{
    protected override bool OutOfProcess => true;
}

/// <summary>
/// The Blazor test with the pages on the own JavaScript engine (Script.IL) instead of Jint, in process (#1571); after the
/// in-process one, not beside it.
/// </summary>
[Collection(nameof(BlazorTests))]
public sealed class OwnEngineBlazorTests : BlazorTests
{
    protected override bool OwnScriptEngine => true;
}

/// <summary>
/// The Blazor test against the app published with AOT compilation (#1313), in process. Needs the wasm-tools workload:
/// tests/run-autotest.sh leaves it out by name where the workload is not installed.
/// </summary>
[Collection(nameof(BlazorTests))]
public class AotBlazorTests : BlazorTests
{
    protected override bool Aot => true;
}

/// <summary>The AOT Blazor test with the engine in the renderer process (sandboxed on Linux).</summary>
[Collection(nameof(BlazorTests))]
public sealed class OutOfProcessAotBlazorTests : AotBlazorTests
{
    protected override bool OutOfProcess => true;
}
