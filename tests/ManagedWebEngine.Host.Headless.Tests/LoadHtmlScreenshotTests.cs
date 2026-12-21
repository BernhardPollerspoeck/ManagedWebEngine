using System.Diagnostics;
using ManagedWebEngine.Ipc;
using static ManagedWebEngine.Host.Headless.Tests.TextFieldScreenshotTests;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// A mail shown from a string (LoadHtml, #1458) with its embedded parts: an img and a CSS background name cid: URLs, the test
/// answers them as the host (a green and an orange image), a third part it does not have stays empty without an error page.
/// In process it writes <c>screenshots/mail/load-html-cid.png</c>; out of process (the renderer process manager) the same
/// parts reach the renderer over the process boundary, and after the renderer was killed a reload shows the same HTML again.
/// </summary>
public sealed class LoadHtmlScreenshotTests
{
    private const string Mail = "<body style='margin:0;padding:16px;font:16px sans-serif;background:#fff'>"
        + "<h1 style='font-size:22px;margin:0 0 12px'>Hallo aus der Mail</h1>"
        + "<p style='margin:0 0 12px'>Das Bild darunter ist ein eingebetteter Teil (cid:logo@mail), der Kasten rechts sein CSS-Hintergrund.</p>"
        + "<img src='cid:logo@mail' width=80 height=80 style='vertical-align:top'>"
        + "<span style='display:inline-block;width:80px;height:80px;margin-left:16px;background:url(cid:background@mail)'></span>"
        + "<img src='cid:missing@mail' width=80 height=80 style='margin-left:16px;vertical-align:top'>"
        + "<p style='margin:12px 0 0'><a href='impressum.html'>Impressum</a></p></body>";

    // The img and the box with the background, 80 by 80 px each, in the line below the heading and the paragraph.
    private const int ImageX = 16 + 40, BackgroundX = 16 + 80 + 16 + 40;

    [Fact]
    public async Task A_mail_from_a_string_shows_its_embedded_parts()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var connection = HeadlessEngine.Start();
        await using var messages = await LoadMailAsync(connection, timeout.Token);
        var png = await ShowMailAsync(connection, messages, timeout.Token);
        var folder = Path.Combine(ScreenshotFolder(), "mail");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "load-html-cid.png"), png, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_renderer_process_gets_the_embedded_parts_over_the_process_boundary_also_after_a_crash()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var cancellation = timeout.Token;
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var messages = await LoadMailAsync(manager, cancellation);
        await ShowMailAsync(manager, messages, cancellation);

        // The renderer dies; a reload starts a new one, which gets the same HTML again (it has no URL) and asks for its parts.
        using (var renderer = Process.GetProcessById(manager.GetProcessId(Page)!.Value))
        {
            renderer.Kill();
        }

        while (await messages.MoveNextAsync() && messages.Current is not PageCrashed)
        {
        }

        await manager.SendAsync(new Reload(Page, new NavigationId(2)), cancellation);
        await ShowMailAsync(manager, messages, cancellation);
    }

    private static readonly PageId Page = new(1);

    private static async Task<IAsyncEnumerator<EngineMessage>> LoadMailAsync(IEngineConnection connection, CancellationToken cancellation)
    {
        await connection.SendAsync(new CreatePage(Page, Width, Height, 1), cancellation);
        await connection.SendAsync(new LoadHtml(Page, new NavigationId(1), Mail, "https://mail.test/"), cancellation);
        return connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);
    }

    // Answers the mail's cid: requests as the host until its load is complete, then returns the first frame with both parts.
    private static async Task<byte[]> ShowMailAsync(IEngineConnection connection, IAsyncEnumerator<EngineMessage> messages,
        CancellationToken cancellation)
    {
        var page = Page;
        var asked = new List<string>();
        string? committed = null;
        while (await messages.MoveNextAsync())
        {
            var message = messages.Current;
            if (message is LoadStateChanged { State: LoadState.Complete })
            {
                break;
            }

            switch (message)
            {
                case InlineResourceRequested request:
                    asked.Add(request.Url);
                    await connection.SendAsync(new InlineResourceAnswered(page, request.RequestId, "image/bmp", request.Url switch
                    {
                        "cid:logo@mail" => Bitmap(16, 16, (0, 160, 0)),
                        "cid:background@mail" => Bitmap(8, 8, (255, 140, 0)),
                        _ => null,
                    }), cancellation);
                    break;
                case NavigationCommitted navigation:
                    committed = navigation.Url;
                    break;
                case NavigationFailed failed:
                    Assert.Fail(failed.Message);
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    break;
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
            }
        }

        Assert.Equal("about:blank", committed);
        Assert.Equal(["cid:background@mail", "cid:logo@mail", "cid:missing@mail"], asked.Order(StringComparer.Ordinal));

        // A resize to the same size forces a frame; the first frame that shows both parts is the screenshot.
        await connection.SendAsync(new Resize(page, Width, Height, 1), cancellation);
        while (true)
        {
            var png = await NextFrameAfterAsync(connection, messages, page, _ => true);
            var image = PngReader.Read(png);
            if (Enumerable.Range(0, Height - 40).Any(y => image.Pixel(ImageX, y) is (0, 160, 0, _) && image.Pixel(BackgroundX, y + 40) is (255, 140, 0, _)))
            {
                return png;
            }
        }
    }

    // A 24-bit BMP of one colour (rows bottom-up, each padded to four bytes).
    private static byte[] Bitmap(int width, int height, (byte R, byte G, byte B) colour)
    {
        var row = (width * 3 + 3) & ~3;
        var bytes = new byte[54 + row * height];
        void Int(int offset, int value) => BitConverter.TryWriteBytes(bytes.AsSpan(offset, 4), value);
        bytes[0] = (byte)'B';
        bytes[1] = (byte)'M';
        Int(2, bytes.Length);
        Int(10, 54);
        Int(14, 40);
        Int(18, width);
        Int(22, height);
        bytes[26] = 1;
        bytes[28] = 24;
        Int(34, row * height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bytes[54 + y * row + x * 3] = colour.B;
                bytes[54 + y * row + x * 3 + 1] = colour.G;
                bytes[54 + y * row + x * 3 + 2] = colour.R;
            }
        }

        return bytes;
    }

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
}
