using ManagedWebEngine.Host;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page's content policy (#1457): in <see cref="ContentPolicy.Mail"/> no script runs, remote content (http, https, ws, wss)
/// is blocked until the host allows it (<see cref="AllowRemoteContent"/>) and reported (<see cref="RemoteContentBlocked"/>), and
/// links, forms and refreshes go to the host instead of navigating.
/// </summary>
internal sealed partial class Page
{
    private readonly Lock _blockedLock = new();
    private readonly SortedSet<string> _blockedOrigins = new(StringComparer.Ordinal);
    private int _blockedCount;
    private int _blockedReported;
    private bool _remoteContentAllowed;

    /// <summary>The page's content policy (<see cref="CreatePage.Content"/>, <see cref="SetContentPolicy"/>).</summary>
    public ContentPolicy ContentPolicy { get; set; }

    /// <summary>The page is in mail mode: scripts off, remote content blocked until allowed, every navigation the host's.</summary>
    public bool MailMode => ContentPolicy == ContentPolicy.Mail;

    /// <summary>
    /// True if a load of <paramref name="url"/> must not happen: the page is in mail mode, the host has not allowed remote
    /// content and the URL is remote (http, https, ws, wss). A blocked load counts for <see cref="RemoteContentBlocked"/>.
    /// </summary>
    internal bool BlocksRemote(Url url)
    {
        if (!MailMode || _remoteContentAllowed || url.Scheme is not ("http" or "https" or "ws" or "wss"))
        {
            return false;
        }

        // Loads may start on the thread pool (a style sheet's fetch); the report goes out on the engine thread.
        lock (_blockedLock)
        {
            _blockedCount++;
            _blockedOrigins.Add(url.Origin.IsOpaque ? $"{url.Scheme}://{url.Host}" : url.Origin.Serialize());
        }

        return true;
    }

    /// <summary>
    /// The host allowed remote content: it loads from now on (until the host's next navigation), and a document that blocked
    /// some loads again.
    /// </summary>
    public void AllowRemoteContent()
    {
        if (_remoteContentAllowed)
        {
            return;
        }

        _remoteContentAllowed = true;
        int blocked;
        lock (_blockedLock)
        {
            blocked = _blockedCount;
        }

        if (blocked > 0)
        {
            Reload(_navigation);
        }
    }

    /// <summary>The host's own navigation (not a reload) ends the release of remote content.</summary>
    private void ResetRemoteContent() => _remoteContentAllowed = false;

    /// <summary>A new top-level document starts with nothing blocked.</summary>
    internal void ResetBlockedContent()
    {
        lock (_blockedLock)
        {
            _blockedCount = 0;
            _blockedReported = 0;
            _blockedOrigins.Clear();
        }
    }

    /// <summary>After each engine task: what the task blocked reaches the host as one <see cref="RemoteContentBlocked"/>.</summary>
    internal void PublishBlockedContent()
    {
        RemoteContentBlocked? report = null;
        lock (_blockedLock)
        {
            if (_blockedCount != _blockedReported)
            {
                _blockedReported = _blockedCount;
                report = new RemoteContentBlocked(_id, _blockedCount, [.. _blockedOrigins.Select(origin => new BlockedOrigin(origin))]);
            }
        }

        if (report is not null)
        {
            Publish(report);
        }
    }
}
