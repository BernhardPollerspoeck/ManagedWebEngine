using System.Diagnostics;
using ManagedWebEngine.Ipc;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>The end-to-end tests again, with the engine in the renderer process (the out-of-process test run variant).</summary>
public sealed class OutOfProcessEndToEndTests : EndToEndTests
{
    protected override bool OutOfProcess => true;
}

/// <summary>The process boundary itself: frames through shared memory, and a renderer that dies.</summary>
public sealed class OutOfProcessTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-oop-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string GreenPage()
    {
        var path = Path.Combine(_folder, "green.html");
        File.WriteAllText(path, "<html><body style=\"margin:0;height:2000px;background:#00ff00\"></body></html>");
        return new Uri(path).AbsoluteUri;
    }

    // #1508: the Picture-in-Picture stream shares the ring of slots with the page's frames under its own numbers, so its
    // acknowledgement frees only its own slot, even where both frames have the same id; the reader maps both.
    [Fact]
    public void A_picture_in_picture_frame_has_its_own_slot_and_acknowledgement_in_shared_memory()
    {
        var page = new PageId(1);
        using var writer = new SharedFrameWriter(_folder);
        using var reader = new SharedFrameReader(_folder);
        var pageFrame = writer.Write(page, 1, [1, 2, 3, 4], 4);
        var pictureFrame = writer.Write(page, 1, [5, 6, 7, 8], 4, pictureInPicture: true);
        Assert.NotEqual(pageFrame.BufferIndex, pictureFrame.BufferIndex);
        Assert.Equal([5, 6, 7, 8], reader.GetPixels(pictureFrame).ToArray());

        writer.Release(page, 1, pictureInPicture: true);
        var next = writer.Write(page, 2, [9, 9, 9, 9], 4, pictureInPicture: true);
        Assert.Equal(SharedFrames.DecodeIndex(pictureFrame.BufferIndex).Slot, SharedFrames.DecodeIndex(next.BufferIndex).Slot);
        Assert.Equal([1, 2, 3, 4], reader.GetPixels(pageFrame).ToArray());
    }

    [Fact]
    public async Task Frames_arrive_through_shared_memory_also_after_the_page_grows()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = HeadlessEngine.StartOutOfProcess();
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 320, 240, 1), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), GreenPage()), timeout.Token);

        var sizes = new List<(int Width, int Height)>();
        var complete = false;
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            if (message is EngineFault fault)
            {
                Assert.Fail(fault.Message);
            }

            complete |= message is LoadStateChanged { State: LoadState.Complete };
            if (message is not FrameReady frame)
            {
                continue;
            }

            var pixels = connection.Frames.GetPixels(frame.Buffer);
            Assert.Equal(frame.Buffer.Stride * frame.Height, pixels.Length);
            if (complete)
            {
                // BGRA: the green background in the middle of the frame.
                var middle = (frame.Height / 2 * frame.Buffer.Stride) + (frame.Width / 2 * 4);
                Assert.True(pixels.Slice(middle, 4).SequenceEqual(new byte[] { 0, 255, 0, 255 }),
                    $"Frame {frame.FrameId} of {frame.Width}x{frame.Height}: {Convert.ToHexString(pixels.Slice(middle, 4))}");
                sizes.Add((frame.Width, frame.Height));
            }

            await connection.SendAsync(new FrameAck(page, frame.FrameId), timeout.Token);
            if (complete && sizes.Count == 1)
            {
                // Larger than the first frame's shared memory: the slot moves on to a new, larger segment.
                await connection.SendAsync(new Resize(page, 1280, 800, 1), timeout.Token);
            }

            if (sizes.Contains((1280, 800)))
            {
                break;
            }
        }

        Assert.Equal((320, 240), sizes[0]);
        Assert.Equal((1280, 800), sizes[^1]);
    }

    [Fact]
    public async Task The_page_icon_arrives_as_png_through_the_process_boundary()
    {
        // A file: page with a data: SVG icon (#1298): decoded and rasterised in the renderer, 32 px at scale 1.
        var path = Path.Combine(_folder, "icon.html");
        File.WriteAllText(path, "<html><head><link rel=icon href=\"data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' "
            + "viewBox='0 0 16 16'%3E%3Crect width='16' height='16' fill='red'/%3E%3C/svg%3E\"></head><body>icon</body></html>");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = HeadlessEngine.StartOutOfProcess();
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 320, 240, 1), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), new Uri(path).AbsoluteUri), timeout.Token);

        FaviconChanged? favicon = null;
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.False(message is EngineFault, (message as EngineFault)?.Message);
            if (message is FrameReady frame)
            {
                await connection.SendAsync(new FrameAck(page, frame.FrameId), timeout.Token);
            }

            if (message is FaviconChanged icon)
            {
                favicon = icon;
                break;
            }
        }

        Assert.NotNull(favicon);
        Assert.StartsWith("data:image/svg+xml,", favicon.Url);
        var png = PngReader.Read(favicon.Png);
        Assert.Equal((32, 32), (png.Width, png.Height));
    }

    [Fact]
    public async Task A_download_arrives_complete_through_the_process_boundary_and_render_reports_it()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = HeadlessEngine.StartOutOfProcess();
        var page = new PageId(1);
        var bytes = Enumerable.Range(0, 150_000).Select(i => (byte)(i * 3)).ToArray();
        var url = "data:application/zip;base64," + Convert.ToBase64String(bytes);
        await connection.SendAsync(new CreatePage(page, 320, 240, 1), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), GreenPage()), timeout.Token);

        var received = new MemoryStream();
        DownloadFinished? finished = null;
        var navigated = false;
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), timeout.Token);
                    break;
                case LoadStateChanged { State: LoadState.Complete } when !navigated:
                    navigated = true;
                    await connection.SendAsync(new Navigate(page, new NavigationId(2), url), timeout.Token);
                    break;
                case DownloadStarted started:
                    Assert.Equal(("download", "application/zip", (long?)bytes.Length), (started.SuggestedFileName, started.MimeType, started.TotalBytes));
                    await connection.SendAsync(new AcceptDownload(page, started.Download), timeout.Token);
                    break;
                case DownloadData data:
                    Assert.InRange(data.Chunk.Length, 1, DownloadData.MaxChunk);
                    received.Write(data.Chunk);
                    break;
                case DownloadFinished done:
                    finished = done;
                    break;
                case NavigationCommitted committed:
                    Assert.NotEqual(new NavigationId(2), committed.Navigation);
                    break;
            }

            if (finished is not null)
            {
                break;
            }
        }

        Assert.False(finished!.Failed, finished.Reason);
        Assert.Equal(bytes, received.ToArray());

        var result = await HeadlessRenderer.RenderToPngAsync(url, 320, 240, 1, fullPage: false, Path.Combine(_folder, "zip.png"),
            timeout.Token, outOfProcess: true);
        Assert.Equal("the URL is a download (download, application/zip).", result.Error);
        Assert.False(result.PngWritten);
    }

    [Fact]
    public async Task The_print_preview_paints_the_raster_prints_pages_through_the_process_boundary()
    {
        // The print preview (#1456) out of process: page 2 of the preview is page 2 of the raster print, with the total.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = HeadlessEngine.StartOutOfProcess();
        var page = new PageId(1);
        var path = Path.Combine(_folder, "pages.html");
        File.WriteAllText(path, "<html><style>@page { size: 400px 300px; margin: 50px } body { margin: 0 } div { height: 200px }</style>"
            + "<div style=\"background:red\"></div><div style=\"background:lime\"></div><div style=\"background:blue\"></div></html>");
        await connection.SendAsync(new CreatePage(page, 320, 240, 1), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), new Uri(path).AbsoluteUri), timeout.Token);

        var print = new PrintToPdf(page, 1, 793.7f, 1122.5f, false, null, null, null, null, 1, true, "") { RasterScale = 1.25f };
        var bands = new List<PrintBand>();
        var finished = new List<PrintFinished>();
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), timeout.Token);
                    break;
                case LoadStateChanged { State: LoadState.Complete } when finished.Count == 0:
                    await connection.SendAsync(print, timeout.Token);
                    await connection.SendAsync(print with { RequestId = 2, PreviewPages = "2" }, timeout.Token);
                    await connection.SendAsync(new EndPrintPreview(page), timeout.Token);
                    break;
                case PrintBand band:
                    bands.Add(band);
                    break;
                case PrintFinished done:
                    finished.Add(done);
                    break;
            }

            if (finished.Count == 2)
            {
                break;
            }
        }

        Assert.Equal([(1L, 3, 3, (string?)null), (2L, 1, 3, null)], finished.Select(done => (done.RequestId, done.PageCount, done.TotalPages, done.Error)));
        var preview = bands.Where(band => band.RequestId == 2).ToList();
        Assert.Equal([2], preview.Select(band => band.PageNumber).Distinct());
        Assert.All(preview, band => Assert.Equal((500, 375, 400f, 300f), (band.Width, band.Height, band.PageWidth, band.PageHeight)));
        Assert.Equal(bands.Where(band => band.RequestId == 1 && band.PageNumber == 2).SelectMany(band => band.Pixels), preview.SelectMany(band => band.Pixels));
    }

    [Fact]
    public async Task Killing_the_renderer_gives_every_page_an_engine_fault_and_later_messages_one_too()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = (IpcEngineConnection)HeadlessEngine.StartOutOfProcess();
        await connection.SendAsync(new CreatePage(new PageId(1), 200, 100, 1), timeout.Token);
        await connection.SendAsync(new CreatePage(new PageId(2), 200, 100, 1), timeout.Token);
        await using var messages = connection.ReadMessagesAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        var created = new HashSet<PageId>();
        while (created.Count < 2 && await messages.MoveNextAsync())
        {
            if (messages.Current is PageCreated page)
            {
                created.Add(page.Page);
            }
        }

        using (var renderer = Process.GetProcessById(connection.ProcessId))
        {
            renderer.Kill();
        }

        var faulted = new HashSet<PageId>();
        while (faulted.Count < 2 && await messages.MoveNextAsync())
        {
            if (messages.Current is EngineFault fault)
            {
                Assert.Contains("renderer", fault.Message, StringComparison.Ordinal);
                faulted.Add(fault.Page);
            }
        }

        Assert.Equal([1, 2], faulted.Select(p => p.Value).Order());

        await connection.SendAsync(new Navigate(new PageId(1), new NavigationId(1), GreenPage()), timeout.Token);
        Assert.True(await messages.MoveNextAsync());
        Assert.Equal(new PageId(1), Assert.IsType<EngineFault>(messages.Current).Page);
    }

    [Fact]
    public async Task The_renderer_also_starts_from_its_own_executable()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var executable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "ManagedWebEngine.Renderer.exe" : "ManagedWebEngine.Renderer");
        await using var connection = IpcEngineConnection.Start(executable);
        await connection.SendAsync(new CreatePage(new PageId(7), 200, 100, 1), timeout.Token);

        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.IsNotType<EngineFault>(message);
            if (message is PageCreated created)
            {
                Assert.Equal(new PageId(7), created.Page);
                break;
            }
        }
    }

    [Fact]
    public async Task Web_audio_renders_offline_and_in_real_time_in_and_out_of_process()
    {
        var path = Path.Combine(_folder, "web-audio.html");
        File.WriteAllText(path, """
            <!DOCTYPE html><body style="margin:0;height:200px"><script>
              window.events = [];
              const offline = new OfflineAudioContext(1, 256, 8000);
              const constant = new ConstantSourceNode(offline, { offset: 0.5 });
              constant.connect(offline.destination);
              constant.start();
              offline.startRendering().then(b => events.push('offline:' + b.getChannelData(0)[255]));
              document.addEventListener('click', () => {
                const context = new AudioContext();
                const tone = context.createOscillator();
                tone.connect(context.destination);
                tone.onended = () => events.push('ended:' + context.state + ':' + (context.currentTime > 0));
                tone.start();
                tone.stop(context.currentTime + 0.05);
              });
            </script></body>
            """);
        await using var inProcess = HeadlessEngine.Start();
        await using var outOfProcess = HeadlessEngine.StartOutOfProcess();

        // The click activates the page, so the context starts running; out of process it renders in the renderer and plays
        // through the media process's output (or, without one, at the same pace on its own clock thread).
        Assert.Equal("offline:0.5,ended:running:true", await WebAudioEventsAsync(inProcess, new Uri(path).AbsoluteUri));
        Assert.Equal("offline:0.5,ended:running:true", await WebAudioEventsAsync(outOfProcess, new Uri(path).AbsoluteUri));
    }

    private static async Task<string> WebAudioEventsAsync(IEngineConnection connection, string url)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 320, 240, 1), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), url), timeout.Token);
        var request = 0L;
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), timeout.Token);
                    break;
                case LoadStateChanged { State: LoadState.Complete }:
                    await connection.SendAsync(new PointerInput(page, PointerAction.Down, 50, 50, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1000), timeout.Token);
                    await connection.SendAsync(new PointerInput(page, PointerAction.Up, 50, 50, MouseButton.Left, MouseButtons.None, Modifiers.None, 1050), timeout.Token);
                    await connection.SendAsync(new EvaluateScript(page, ++request, "events.join()", true, true, null), timeout.Token);
                    break;
                case ScriptEvaluated evaluated when evaluated.RequestId == request:
                    var events = evaluated.Result?.Json?.Trim('"') ?? "";
                    if (events.Split(',').Length >= 2)
                    {
                        return events;
                    }

                    // Not both yet: ask again shortly.
                    await Task.Delay(20, timeout.Token);
                    await connection.SendAsync(new EvaluateScript(page, ++request, "events.join()", true, true, null), timeout.Token);
                    break;
            }
        }

        throw new TimeoutException("No Web Audio events.");
    }

    [Fact]
    public async Task Performance_metrics_answer_with_the_same_figures_in_and_out_of_process()
    {
        var path = Path.Combine(_folder, "metrics.html");
        File.WriteAllText(path, "<!DOCTYPE html><html><head></head><body><p>one</p><p>two</p></body></html>");
        await using var inProcess = HeadlessEngine.Start();
        await using var outOfProcess = HeadlessEngine.StartOutOfProcess();

        var local = await MetricsAsync(inProcess, new Uri(path).AbsoluteUri);
        var remote = await MetricsAsync(outOfProcess, new Uri(path).AbsoluteUri);

        // The document, doctype, html, head, body, two p and their texts.
        Assert.Equal(new PageContentCounts(1, 9, 0, 0, 0, 0, 0, 0), local.Content);
        Assert.Equal(local.Content, remote.Content);
        Assert.All([local, remote], metrics =>
        {
            Assert.True(metrics.Counters.Frames >= 1);
            Assert.True(metrics.Counters.Layouts >= 1);
            // The phase fields (#1487): the counters' and the latest frame's style, layout, paint and raster times.
            Assert.True(metrics.Counters.StyleRecalcs >= 1 && metrics.Counters.StyleMs > 0 && metrics.Counters.LayoutMs > 0
                && metrics.Counters.PaintMs > 0 && metrics.Counters.RasterMs > 0, metrics.Counters.ToString());
            Assert.True(metrics.LastFrame.PaintMs > 0 && metrics.LastFrame.RasterMs > 0, metrics.LastFrame.ToString());
            Assert.True(metrics.Counters.TaskMs > 0);
            Assert.True(metrics.Process.WorkingSetBytes > 0);
            Assert.True(metrics.Process.ManagedHeapBytes > 0);
        });
    }

    private static async Task<PerformanceMetricsReported> MetricsAsync(IEngineConnection connection, string url)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 320, 240, 1), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), url), timeout.Token);
        var complete = false;
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case LoadStateChanged { State: LoadState.Complete }:
                    complete = true;
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), timeout.Token);
                    if (complete)
                    {
                        // The first frame after the load: the page is laid out and painted.
                        complete = false;
                        await connection.SendAsync(new GetPerformanceMetrics(page, 5), timeout.Token);
                    }

                    break;
                case PerformanceMetricsReported metrics when metrics.RequestId == 5:
                    return metrics;
            }
        }

        throw new TimeoutException("No performance metrics.");
    }

    [Fact]
    public async Task Find_in_page_counts_and_moves_through_the_matches_across_the_process_boundary()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = HeadlessEngine.StartOutOfProcess();
        var page = new PageId(1);
        var path = Path.Combine(_folder, "find.html");
        File.WriteAllText(path, "<html><body><p>Find me here, and find <b>me</b> there.</p></body></html>");
        await connection.SendAsync(new CreatePage(page, 320, 240, 1), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), new Uri(path).AbsoluteUri), timeout.Token);

        var complete = false;
        var results = new List<(int, int)>();
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case LoadStateChanged { State: LoadState.Complete }:
                    complete = true;
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), timeout.Token);
                    if (complete && results.Count == 0)
                    {
                        // The first frame after the load: the text is laid out.
                        complete = false;
                        await connection.SendAsync(new Find(page, "find ME", Forward: true, MatchCase: false, FindNext: false), timeout.Token);
                    }

                    break;
                case FindResult result:
                    results.Add((result.Matches, result.ActiveMatchOrdinal));
                    if (results.Count == 1)
                    {
                        await connection.SendAsync(new Find(page, "find ME", Forward: true, MatchCase: false, FindNext: true), timeout.Token);
                    }

                    break;
            }

            if (results.Count == 2)
            {
                break;
            }
        }

        Assert.Equal([(2, 1), (2, 2)], results);
    }

    [Fact]
    public void A_self_contained_renderer_starts_from_its_executable_without_a_dotnet_host()
    {
        var executable = Path.Combine(_folder, OperatingSystem.IsWindows() ? "ManagedWebEngine.Renderer.exe" : "ManagedWebEngine.Renderer");
        File.WriteAllText(executable, "");
        File.WriteAllText(Path.Combine(_folder, "ManagedWebEngine.Renderer.dll"), "");
        File.WriteAllText(Path.Combine(_folder, "ManagedWebEngine.Renderer.runtimeconfig.json"),
            """{ "runtimeOptions": { "tfm": "net11.0", "includedFrameworks": [ { "name": "Microsoft.NETCore.App", "version": "11.0.0" } ] } }""");

        var start = IpcEngineConnection.RendererStartInfo(Path.Combine(_folder, "ManagedWebEngine.Renderer.dll"));

        Assert.Equal(executable, start.FileName);
        Assert.Empty(start.ArgumentList);
        Assert.False(start.Environment.ContainsKey("DOTNET_ROOT") && Environment.GetEnvironmentVariable("DOTNET_ROOT") is null);
    }

    [Fact]
    public void A_missing_renderer_is_a_file_not_found_error()
    {
        Assert.Throws<FileNotFoundException>(() => IpcEngineConnection.Start(Path.Combine(_folder, "ManagedWebEngine.Renderer.dll")));
    }
}

