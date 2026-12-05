using static ManagedWebEngine.Host.Core.Tests.CoreHarness;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>The context menu request in the web view core (#1296): the engine's message as event args, and "Save image as".</summary>
public sealed class ContextMenuTests
{
    [Fact]
    public async Task The_engine_message_is_mapped_to_the_event_args_in_view_coordinates()
    {
        await using var harness = Start(scale: 2);
        WebViewContextMenuRequestedEventArgs? args = null;
        harness.Core.ContextMenuRequested += (_, e) => args = e;

        harness.Deliver(new ContextMenuRequested(Page, 120, 80, "https://start.test/next", "Next page", "https://start.test/a.png",
            ContextMenuMediaKind.Image, "selected words", true, "https://start.test/", "https://frame.test/inner", 42));

        Assert.NotNull(args);
        Assert.Equal((60d, 40d), (args.X, args.Y));
        Assert.Equal(("https://start.test/next", "Next page"), (args.LinkUrl, args.LinkText));
        Assert.Equal(("https://start.test/a.png", ContextMenuMediaKind.Image), (args.MediaUrl, args.MediaKind));
        Assert.Equal("selected words", args.SelectionText);
        Assert.True(args.IsEditable);
        Assert.Equal(("https://start.test/", "https://frame.test/inner"), (args.PageUrl, args.FrameUrl));
        Assert.Equal(42L, args.SelectedNodeId);
        Assert.False(args.Handled);
    }

    [Fact]
    public async Task DownloadUrl_asks_the_engine_for_the_download_which_raises_DownloadRequested()
    {
        await using var harness = Start();
        WebViewDownload? requested = null;
        harness.Core.DownloadRequested += (_, e) => requested = e.Download;

        harness.Core.DownloadUrl("https://start.test/a.png");
        harness.Pump(() => harness.Engine.Sent.OfType<DownloadUrl>().Any());
        // The engine's answer: the existing download flow.
        harness.Deliver(new DownloadStarted(Page, new DownloadId(7), "https://start.test/a.png", "a.png", "image/png", 3));

        Assert.Equal(new DownloadUrl(Page, "https://start.test/a.png"), harness.Engine.Sent.OfType<DownloadUrl>().Single());
        Assert.Equal(("https://start.test/a.png", "a.png"), (requested!.Url, requested.SuggestedFileName));
    }
}
