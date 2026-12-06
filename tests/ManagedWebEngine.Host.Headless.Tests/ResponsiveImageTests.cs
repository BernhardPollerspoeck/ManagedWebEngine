using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The responsive images reference page (#1290) through the headless engine at 1024×768: after the load event each img's
/// <c>currentSrc</c> names the candidate chosen for the device scale, the picture's JPEG XL source skipped.
/// </summary>
public sealed class ResponsiveImageTests
{
    [Theory]
    [InlineData(1, "w320.png", "dot-1x.png")]
    [InlineData(2, "w640.png", "dot-2x.png")]
    public async Task CurrentSrc_names_the_candidate_for_the_device_scale(float scale, string srcsetOnly, string density)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var cancellation = timeout.Token;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "responsive-images", "responsive-images.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, (int)(1024 * scale), (int)(768 * scale), scale), cancellation);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), url), cancellation);

        var logged = new List<string>();
        await foreach (var message in connection.ReadMessagesAsync(cancellation))
        {
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case ConsoleMessage { Text: var text } when text.StartsWith("responsive-images ", StringComparison.Ordinal):
                    logged.Add(text["responsive-images ".Length..]);
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    break;
            }

            if (logged.Count == 3)
            {
                break;
            }
        }

        Assert.Equal([$"srcset-only {srcsetOnly}", $"density {density}", "picture wide.png"], logged);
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
}
