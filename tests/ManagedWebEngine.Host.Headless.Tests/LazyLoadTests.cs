using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The lazy-load reference page (#1245) through the headless engine at 1024×768: its IntersectionObserver loads only the
/// images in the viewport; after the host scrolls to the bottom, the callbacks load the images that came into view and
/// leave the ones scrolled past.
/// </summary>
public sealed class LazyLoadTests
{
    [Fact]
    public async Task Scrolling_loads_the_images_that_come_into_view()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var cancellation = timeout.Token;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "web-apis", "lazy-load.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, 1024, 768, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, url), cancellation);

        var loaded = new List<string>();
        List<string>? beforeScroll = null;
        var scrolledTo = 0f;
        await foreach (var message in connection.ReadMessagesAsync(cancellation))
        {
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case ConsoleMessage { Text: var text } when text.StartsWith("lazy-load loaded ", StringComparison.Ordinal):
                    loaded.Add(text["lazy-load loaded ".Length..]);
                    break;
                case ScrollPositionChanged scrolled:
                    scrolledTo = scrolled.Y;
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    break;
            }

            // The first two cards are in the 768 px viewport; once both loaded (in either order), the host scrolls to the last two.
            if (beforeScroll is null && loaded.Count == 2)
            {
                beforeScroll = [.. loaded.Order()];
                await connection.SendAsync(new ScrollTo(page, 0, 2000), cancellation);
            }

            if (loaded.Count == 4)
            {
                break;
            }
        }

        Assert.Equal(["Landscape 1", "Landscape 2"], beforeScroll);
        Assert.Equal(2000, scrolledTo);
        Assert.Equal(["Landscape 5", "Landscape 6"], loaded.Skip(2).Order().ToList());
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
