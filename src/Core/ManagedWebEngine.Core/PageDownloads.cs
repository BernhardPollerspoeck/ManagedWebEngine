using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// The downloads of a page (#1272): each one is reported as <see cref="DownloadStarted"/> and waits for the host's
/// <see cref="AcceptDownload"/> (then its bytes go out as <see cref="DownloadData"/> chunks of at most 64 KiB, one per engine
/// task, so a <see cref="CancelDownload"/> in between stops it) or <see cref="CancelDownload"/>. <see cref="DownloadFinished"/>
/// is always the last message. The engine fetched the bytes itself, with the page's cookies, proxy and network process.
/// </summary>
internal sealed class PageDownloads(PageId page, Action<EngineMessage> publish)
{
    private readonly Dictionary<DownloadId, Download> _downloads = [];
    private long _next;

    private sealed class Download(byte[] bytes)
    {
        public byte[] Bytes { get; } = bytes;

        public bool Accepted { get; set; }

        public bool Cancelled { get; set; }
    }

    /// <summary>The downloads that wait for the host or still send; for tests.</summary>
    internal int Pending => _downloads.Count;

    public DownloadId Start(string url, string fileName, string mimeType, byte[] bytes)
    {
        var id = new DownloadId(++_next);
        _downloads[id] = new Download(bytes);
        publish(new DownloadStarted(page, id, url, fileName, mimeType, bytes.LongLength));
        return id;
    }

    public void Accept(DownloadId id)
    {
        if (_downloads.TryGetValue(id, out var download) && !download.Accepted)
        {
            download.Accepted = true;
            _ = SendAsync(id, download);
        }
    }

    public void Cancel(DownloadId id)
    {
        if (_downloads.Remove(id, out var download))
        {
            download.Cancelled = true;
            publish(new DownloadFinished(page, id, true, "Cancelled."));
        }
    }

    /// <summary>The page closes: every download that is not done yet fails.</summary>
    public void CancelAll()
    {
        foreach (var id in _downloads.Keys.ToList())
        {
            _downloads.Remove(id, out var download);
            download!.Cancelled = true;
            publish(new DownloadFinished(page, id, true, "The page was closed."));
        }
    }

    private async Task SendAsync(DownloadId id, Download download)
    {
        var bytes = download.Bytes;
        for (var offset = 0; offset < bytes.Length; offset += DownloadData.MaxChunk)
        {
            // One chunk per engine task: a cancel that arrives meanwhile is handled before the next one.
            await Task.Yield();
            if (download.Cancelled)
            {
                return;
            }

            publish(new DownloadData(page, id, bytes.AsSpan(offset, Math.Min(DownloadData.MaxChunk, bytes.Length - offset)).ToArray()));
        }

        await Task.Yield();
        if (!download.Cancelled && _downloads.Remove(id))
        {
            publish(new DownloadFinished(page, id, false, string.Empty));
        }
    }
}
