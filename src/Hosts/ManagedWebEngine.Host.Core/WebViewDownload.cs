namespace ManagedWebEngine.Host;

/// <summary>Where a download of a web view stands.</summary>
public enum WebViewDownloadState
{
    /// <summary>Reported; waits for <see cref="WebViewDownload.Accept(Stream)"/> or <see cref="WebViewDownload.Cancel"/>.</summary>
    Requested,

    /// <summary>Accepted; the bytes arrive.</summary>
    InProgress,

    /// <summary>All bytes are written.</summary>
    Completed,

    /// <summary>The host or the engine cancelled it.</summary>
    Cancelled,

    /// <summary>It failed (see <see cref="WebViewDownload.Reason"/>).</summary>
    Failed,
}

/// <summary>
/// A download of a web view (#1272): a file the page offers (an attachment, a content type the engine does not show,
/// <c>&lt;a download&gt;</c>, a data: or blob: URL). The engine fetched it with the page's cookies and proxy; the core writes
/// it to the stream or file the host names. Use it only on the core's thread.
/// </summary>
public sealed class WebViewDownload
{
    private readonly Action<WebViewDownload> _accept;
    private readonly Action<WebViewDownload> _cancel;
    private bool _ownsTarget;

    internal WebViewDownload(DownloadId id, string url, string suggestedFileName, string mimeType, long? totalBytes,
        Action<WebViewDownload> accept, Action<WebViewDownload> cancel)
    {
        Id = id;
        Url = url;
        SuggestedFileName = suggestedFileName;
        MimeType = mimeType;
        TotalBytes = totalBytes;
        _accept = accept;
        _cancel = cancel;
    }

    internal DownloadId Id { get; }

    /// <summary>The URL of the file (after redirects; a data: or blob: URL as it is).</summary>
    public string Url { get; }

    /// <summary>The engine's file name: from Content-Disposition, the download attribute or the URL, already sanitised.</summary>
    public string SuggestedFileName { get; }

    public string MimeType { get; }

    /// <summary>The size in bytes; null if unknown.</summary>
    public long? TotalBytes { get; }

    /// <summary>The bytes written so far.</summary>
    public long ReceivedBytes { get; private set; }

    public WebViewDownloadState State { get; private set; } = WebViewDownloadState.Requested;

    /// <summary>Why it failed or was cancelled; empty otherwise.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>The file it is written to when accepted with a path; null for a stream.</summary>
    public string? Path { get; private set; }

    internal Stream? Target { get; private set; }

    /// <summary>Takes the download: its bytes go to <paramref name="target"/>, which the host keeps open and disposes afterwards.</summary>
    public void Accept(Stream target)
    {
        ArgumentNullException.ThrowIfNull(target);
        AcceptCore(target, null, ownsTarget: false);
    }

    /// <summary>Takes the download into a new file at <paramref name="path"/> (replaced if it exists; removed again on failure or cancel).</summary>
    public void Accept(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (State != WebViewDownloadState.Requested)
        {
            throw new InvalidOperationException("The download was already accepted or ended.");
        }

        AcceptCore(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read), path, ownsTarget: true);
    }

    /// <summary>Refuses the download, or stops it while its bytes arrive. Nothing happens once it ended.</summary>
    public void Cancel()
    {
        if (State is WebViewDownloadState.Requested or WebViewDownloadState.InProgress)
        {
            _cancel(this);
            End(WebViewDownloadState.Cancelled, "Cancelled.");
        }
    }

    private void AcceptCore(Stream target, string? path, bool ownsTarget)
    {
        if (State != WebViewDownloadState.Requested)
        {
            throw new InvalidOperationException("The download was already accepted or ended.");
        }

        Target = target;
        Path = path;
        _ownsTarget = ownsTarget;
        State = WebViewDownloadState.InProgress;
        _accept(this);
    }

    internal async Task WriteAsync(byte[] chunk)
    {
        if (State != WebViewDownloadState.InProgress || Target is null)
        {
            return;
        }

        await Target.WriteAsync(chunk);
        ReceivedBytes += chunk.Length;
    }

    /// <summary>The engine's <see cref="DownloadFinished"/>, or the host's cancel: closes a file the core opened.</summary>
    internal void End(WebViewDownloadState state, string reason)
    {
        if (State is WebViewDownloadState.Completed or WebViewDownloadState.Cancelled or WebViewDownloadState.Failed)
        {
            return;
        }

        State = state;
        Reason = reason;
        if (Target is { } target)
        {
            target.Flush();
            if (_ownsTarget)
            {
                target.Dispose();
                if (state != WebViewDownloadState.Completed && Path is { } path)
                {
                    File.Delete(path);
                }
            }
        }
    }
}

/// <summary>
/// The page offers a file for download (#1272). A handler accepts it (<see cref="WebViewDownload.Accept(Stream)"/> or
/// <see cref="WebViewDownload.Accept(string)"/>) or cancels it, now or later (after a save dialog); without a handler the core
/// cancels it. The page stays on its document.
/// </summary>
public sealed class WebViewDownloadRequestedEventArgs(WebViewDownload download) : EventArgs
{
    public WebViewDownload Download { get; } = download;
}

/// <summary>A download's bytes arrived (<see cref="WebViewDownload.ReceivedBytes"/>), or it ended (<see cref="WebViewDownload.State"/>).</summary>
public sealed class WebViewDownloadEventArgs(WebViewDownload download) : EventArgs
{
    public WebViewDownload Download { get; } = download;
}
