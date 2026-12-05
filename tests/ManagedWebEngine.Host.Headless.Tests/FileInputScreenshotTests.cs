using ManagedWebEngine.Host;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Sandbox;
using ManagedWebEngine.Sandbox.Linux;
using static ManagedWebEngine.Host.Headless.Tests.TextFieldScreenshotTests;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The file input of the reference page <c>forms-input/file-input.html</c> (#1273): a click on the photo field asks the host
/// for files, the test answers with a red image from a temporary folder (not below the page's folder), and the page shows the
/// file's name and previews it through FileReader.readAsDataURL. In process it writes
/// <c>screenshots/forms-input/file-input-chosen.png</c>; out of process the sandboxed renderer reads the image through the
/// network process, which the host granted exactly that file.
/// </summary>
public sealed class FileInputScreenshotTests : IDisposable
{
    // The form's padding box starts at 21 px; the photo field at 140/16 inside it, the preview at 140/140 (80 by 80 px).
    private const float PhotoX = 21 + 140 + 20, PhotoY = 21 + 16 + 8;
    private const int PreviewX = 21 + 140 + 40, PreviewY = 21 + 140 + 40;

    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-file-input-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task A_chosen_image_shows_its_name_and_its_preview()
    {
        await using var connection = HeadlessEngine.Start();
        var chosen = await ChooseImageAsync(connection);
        await SaveAsync("file-input-chosen.png", chosen, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_sandboxed_renderer_reads_the_chosen_file_through_the_grant()
    {
        if (!SeccompFilter.IsSupported)
        {
            Assert.Skip("The renderer sandbox exists on Linux (x86-64, arm64) only.");
        }

        await using var connection = IpcEngineConnection.Start(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        Assert.NotEqual(SandboxLevel.None, connection.Sandbox);
        await ChooseImageAsync(connection);
    }

    private async Task<byte[]> ChooseImageAsync(IEngineConnection connection)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        var image = Path.Combine(_folder, "red.bmp");
        await File.WriteAllBytesAsync(image, RedBitmap(16, 16), cancellation);
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "forms-input", "file-input.html")).AbsoluteUri;
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), url), cancellation);
        await using var messages = connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);
        await NextFrameAfterAsync(connection, messages, page, m => m is LoadStateChanged { State: LoadState.Complete });

        await connection.SendAsync(Pointer(page, PointerAction.Down, PhotoX, PhotoY, MouseButton.Left, MouseButtons.Left), cancellation);
        await connection.SendAsync(Pointer(page, PointerAction.Up, PhotoX, PhotoY, MouseButton.Left, MouseButtons.None), cancellation);
        FilePickerRequested? request = null;
        while (request is null && await messages.MoveNextAsync())
        {
            switch (messages.Current)
            {
                case FilePickerRequested picker:
                    request = picker;
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    break;
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
            }
        }

        Assert.NotNull(request);
        Assert.Equal([new FileAcceptToken("image/*")], request.Accept);
        await connection.SendAsync(new FilesChosen(page, request.RequestId, [new ChosenFile(image)]), cancellation);

        // The file is read, then FileReader and the image load run in later tasks: each of them brings a frame, the last one
        // shows the preview.
        while (await messages.MoveNextAsync())
        {
            if (messages.Current is FrameReady frame && frame.Page == page)
            {
                var png = PngEncoder.Encode(connection.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                if (PngReader.Read(png).Pixel(PreviewX, PreviewY) is (255, 0, 0, _))
                {
                    return png;
                }
            }
            else if (messages.Current is EngineFault fault)
            {
                Assert.Fail(fault.Message);
            }
        }

        throw new InvalidOperationException("The engine stopped before the preview.");
    }

    // A 24-bit BMP of one red colour (rows bottom-up, each padded to four bytes).
    private static byte[] RedBitmap(int width, int height)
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
                bytes[54 + y * row + x * 3 + 2] = 255;
            }
        }

        return bytes;
    }
}
