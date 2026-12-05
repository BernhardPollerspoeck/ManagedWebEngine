using static ManagedWebEngine.Host.Core.Tests.CoreHarness;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>Downloads in the web view core (#1272): the DownloadRequested event, accept and cancel, progress and the history.</summary>
public sealed class DownloadTests
{
    private static DownloadStarted Started(long id, long? total = 6) =>
        new(Page, new DownloadId(id), "https://start.test/file.zip", "file.zip", "application/zip", total);

    [Fact]
    public async Task Without_a_handler_a_download_is_cancelled()
    {
        await using var harness = Start();
        WebViewDownload? completed = null;
        harness.Core.DownloadCompleted += (_, e) => completed = e.Download;

        harness.Deliver(Started(1));
        harness.Pump(() => completed is not null);

        Assert.Equal(new CancelDownload(Page, new DownloadId(1)), harness.Engine.Sent.OfType<CancelDownload>().Single());
        Assert.Empty(harness.Engine.Sent.OfType<AcceptDownload>());
        Assert.Equal(WebViewDownloadState.Cancelled, completed!.State);
    }

    [Fact]
    public async Task An_accepted_download_writes_its_chunks_to_the_stream_reports_progress_and_completes()
    {
        await using var harness = Start();
        var target = new MemoryStream();
        var progress = new List<long>();
        WebViewDownload? requested = null, completed = null;
        harness.Core.DownloadRequested += (_, e) =>
        {
            requested = e.Download;
            e.Download.Accept(target);
        };
        harness.Core.DownloadProgressChanged += (_, e) => progress.Add(e.Download.ReceivedBytes);
        harness.Core.DownloadCompleted += (_, e) => completed = e.Download;

        harness.Deliver(Started(2));
        harness.Deliver(new DownloadData(Page, new DownloadId(2), [1, 2, 3]));
        harness.Deliver(new DownloadData(Page, new DownloadId(2), [4, 5, 6]));
        harness.Deliver(new DownloadFinished(Page, new DownloadId(2), false, string.Empty));

        Assert.Equal(("file.zip", "application/zip", (long?)6), (requested!.SuggestedFileName, requested.MimeType, requested.TotalBytes));
        Assert.Equal(new AcceptDownload(Page, new DownloadId(2)), harness.Engine.Sent.OfType<AcceptDownload>().Single());
        Assert.Equal([1, 2, 3, 4, 5, 6], target.ToArray());
        Assert.Equal([3L, 6L], progress);
        Assert.Same(requested, completed);
        Assert.Equal(WebViewDownloadState.Completed, completed!.State);
    }

    [Fact]
    public async Task A_download_accepted_into_a_file_is_removed_again_when_it_is_cancelled_meanwhile()
    {
        await using var harness = Start();
        var path = Path.Combine(Path.GetTempPath(), $"mwe-download-{Guid.NewGuid():N}.zip");
        WebViewDownload? download = null;
        harness.Core.DownloadRequested += (_, e) => (download = e.Download).Accept(path);
        WebViewDownload? completed = null;
        harness.Core.DownloadCompleted += (_, e) => completed = e.Download;

        harness.Deliver(Started(3));
        harness.Deliver(new DownloadData(Page, new DownloadId(3), [1, 2, 3]));
        Assert.True(File.Exists(path));
        download!.Cancel();
        harness.Pump(() => completed is not null);

        Assert.Equal(new CancelDownload(Page, new DownloadId(3)), harness.Engine.Sent.OfType<CancelDownload>().Single());
        Assert.Equal(WebViewDownloadState.Cancelled, completed!.State);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task A_navigation_that_turns_out_to_be_a_download_leaves_the_history_and_the_address_as_they_were()
    {
        await using var harness = Start();
        var core = harness.Core;
        harness.Deliver(new NavigationCommitted(Page, harness.LastNavigate.Navigation, "https://start.test/", 200));
        harness.Deliver(new LoadStateChanged(Page, harness.LastNavigate.Navigation, LoadState.Complete));

        core.Navigate("https://start.test/file.zip");
        Assert.True(core.CanGoBack);
        harness.Deliver(new NavigationFailed(Page, harness.LastNavigate.Navigation, "https://start.test/file.zip",
            NavigationError.Download, "The URL is a download."));

        Assert.False(core.CanGoBack);
        Assert.False(core.IsLoading);
        Assert.Equal("https://start.test/", core.Source);
        Assert.Equal(new SetHistoryLength(Page, 1), harness.Engine.Sent.OfType<SetHistoryLength>().Last());
    }
}
