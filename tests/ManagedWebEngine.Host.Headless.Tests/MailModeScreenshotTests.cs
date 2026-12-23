using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Mail mode out of process (#1457): a newsletter (MailMode/newsletter.html, a made-up brand) from a local server in a page in
/// mail mode of the sandboxed renderer. Nothing but the document is requested, the page reports the blocked loads with the
/// server's origin and shows its noscript; after the host's release the images, the style sheet and the pixel load. Writes
/// <c>screenshots/mail-mode/newsletter-blocked.png</c> and <c>screenshots/mail-mode/newsletter-allowed.png</c>.
/// </summary>
public sealed class MailModeScreenshotTests
{
    private const int Width = 640;
    private const int Height = 760;

    [Fact]
    public async Task A_newsletter_loads_no_remote_content_until_the_host_allows_it()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var newsletter = await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(), "tests", "ManagedWebEngine.Host.Headless.Tests",
            "MailMode", "newsletter.html"), timeout.Token);
        await using var server = LocalHttpServer.Respond(request => request.Target switch
        {
            "/newsletter.html" => LocalHttpServer.Response("HTTP/1.1 200 OK", newsletter, ("Content-Type", "text/html; charset=utf-8")),
            "/fonts.css" => LocalHttpServer.Response("HTTP/1.1 200 OK", "h1 { color: #7a4b1f }", ("Content-Type", "text/css")),
            "/logo.png" => Png(160, 48, 0x2f, 0x5d, 0x3a),
            "/hero.png" => Png(552, 180, 0xd9, 0x8c, 0x3c),
            "/stollen.png" => Png(264, 140, 0xc9, 0xa2, 0x6b),
            "/kekse.png" => Png(264, 140, 0x9c, 0x5a, 0x2e),
            "/open.png" => Png(1, 1, 0xff, 0xff, 0xff),
            _ => LocalHttpServer.Response("HTTP/1.1 404 Not Found", string.Empty),
        });
        var origin = server.Url(string.Empty);

        await using var connection = HeadlessEngine.StartOutOfProcess();
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1, Content: ContentPolicy.Mail), timeout.Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), server.Url("/newsletter.html")), timeout.Token);

        RemoteContentBlocked? blocked = null;
        var blockedAfterRelease = false;
        string[]? requestedWhileBlocked = null;
        byte[]? before = null;
        byte[]? after = null;
        var waitingForFrame = false;
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case RemoteContentBlocked report:
                    blockedAfterRelease |= before is not null;
                    blocked = report;
                    break;
                case LoadStateChanged { State: LoadState.Complete }:
                    // A frame of the complete page: the same size again makes the engine paint one.
                    waitingForFrame = true;
                    await connection.SendAsync(new Resize(page, Width, Height, 1), timeout.Token);
                    break;
                case FrameReady frame:
                    var png = PngEncoder.Encode(connection.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), timeout.Token);
                    if (!waitingForFrame)
                    {
                        break;
                    }

                    waitingForFrame = false;
                    if (before is null)
                    {
                        before = png;
                        lock (server.Received)
                        {
                            requestedWhileBlocked = [.. server.Received.Select(r => r.Target)];
                        }

                        await connection.SendAsync(new AllowRemoteContent(page), timeout.Token);
                    }
                    else
                    {
                        after = png;
                    }

                    break;
            }

            if (after is not null)
            {
                break;
            }
        }

        Assert.Equal(["/newsletter.html"], requestedWhileBlocked!);
        Assert.NotNull(blocked);
        Assert.True(blocked.Count >= 6, $"{blocked.Count} blocked loads");
        Assert.Equal([new BlockedOrigin(origin)], blocked.Origins);
        Assert.False(blockedAfterRelease);
        string[] requested;
        lock (server.Received)
        {
            requested = [.. server.Received.Select(r => r.Target)];
        }

        Assert.Contains("/fonts.css", requested);
        Assert.Contains("/hero.png", requested);
        Assert.Contains("/open.png", requested);

        var folder = Path.Combine(ScreenshotFolder(), "mail-mode");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "newsletter-blocked.png"), before!, timeout.Token);
        await File.WriteAllBytesAsync(Path.Combine(folder, "newsletter-allowed.png"), after!, timeout.Token);

        // The hero image's middle: no image while blocked, its orange once released.
        var hero = (X: 320, Y: 190);
        var released = PngReader.Read(after!);
        released.AssertColor(hero.X, hero.Y, 0xd9, 0x8c, 0x3c);
        Assert.NotEqual(before, after);
    }

    // A PNG of one colour (BGRA premultiplied, opaque).
    private static byte[] Png(int width, int height, byte r, byte g, byte b)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (b, g, r, 255);
        }

        return LocalHttpServer.Response("HTTP/1.1 200 OK", PngEncoder.Encode(pixels, width, height, width * 4), ("Content-Type", "image/png"));
    }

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

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
}
