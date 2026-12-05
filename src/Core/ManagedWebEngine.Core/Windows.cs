using ManagedWebEngine.Host;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The top-level windows of an engine (#1270): one <see cref="WindowHandle"/> per page, and the popups the host has not
/// answered yet (<see cref="NewWindowRequested"/>) under their opener page and request id. A target name finds a window here;
/// the host's <see cref="CreatePage"/> with an opener turns a waiting handle into the new page's window. Used on the engine thread.
/// </summary>
internal sealed class Windows(bool openers)
{
    private readonly Dictionary<(PageId Opener, long Request), WindowHandle> _waiting = [];
    private readonly List<WindowHandle> _open = [];
    private long _lastRequest;

    /// <summary>
    /// False where a page cannot reach another one (the renderer process holds one page, #1270): every popup opens as with
    /// noopener, so <c>window.open</c> returns null and the new page has no opener.
    /// </summary>
    public bool Openers { get; } = openers;

    /// <summary>The window of a new page: the waiting popup of <paramref name="opener"/> and <paramref name="request"/>, or a new one.</summary>
    public WindowHandle Attach(Page page, PageId? opener, long? request)
    {
        var handle = opener is { } from && request is { } id && _waiting.Remove((from, id), out var waiting) ? waiting : new WindowHandle();
        handle.Page = page;
        _open.Add(handle);
        if (handle.PendingNavigation is { } pending)
        {
            // A link, form or script targeted the window by name while it waited for its page: the host loads that next.
            handle.PendingNavigation = null;
            handle.Navigate(pending.Url, pending.Method, pending.Body, pending.ContentType);
        }

        return handle;
    }

    /// <summary>A page was closed: its window reports closed from now on.</summary>
    public void Detach(WindowHandle handle)
    {
        handle.Page = null;
        handle.Closed = true;
        _open.Remove(handle);
    }

    /// <summary>A waiting popup the host will answer for; returns its request id.</summary>
    public long Wait(PageId opener, WindowHandle handle)
    {
        var request = ++_lastRequest;
        _waiting[(opener, request)] = handle;
        return request;
    }

    /// <summary>The host opens no window for the request: the handle <c>window.open</c> returned reports closed.</summary>
    public void Decline(PageId opener, long request)
    {
        if (_waiting.Remove((opener, request), out var handle))
        {
            handle.Closed = true;
        }
    }

    /// <summary>The open window named <paramref name="name"/>, also one still waiting for its page; null if there is none.</summary>
    public WindowHandle? Find(string name) =>
        name.Length == 0
            ? null
            : _open.FirstOrDefault(handle => !handle.Closed && handle.Name == name)
              ?? _waiting.Values.FirstOrDefault(handle => !handle.Closed && handle.Name == name);
}

/// <summary>
/// A top-level window of the engine (#1270): its page (null while the host has not created it, and after it closed), its
/// name, its opener and whether a script opened it (only such a window may be closed by a script).
/// </summary>
internal sealed class WindowHandle
{
    public Page? Page { get; set; }

    public string Name { get; set; } = string.Empty;

    public WindowHandle? Opener { get; set; }

    public bool OpenedByScript { get; init; }

    /// <summary>The last navigation asked for while the window waited for its page; the host gets it once the page exists.</summary>
    public (string Url, string? Method, byte[]? Body, string? ContentType)? PendingNavigation { get; set; }

    /// <summary>Closed, declined by the host, or a close was requested.</summary>
    public bool Closed { get; set; }

    /// <summary>The serialized origin of the window's document; null while it has none (or the page is gone).</summary>
    public string? Origin => Page?.Top.Document?.Origin.Serialize();

    /// <summary>
    /// A script closes the window: allowed when a script opened it or its history holds one entry (HTML "script-closable");
    /// the host gets <see cref="WindowCloseRequested"/>.
    /// </summary>
    public void Close()
    {
        if (Closed || Page is not { } page || !(OpenedByScript || page.HistoryLength <= 1))
        {
            return;
        }

        Closed = true;
        page.Publish(new WindowCloseRequested(page.Id));
    }

    /// <summary>
    /// Loads <paramref name="url"/> in the window (a submitted form with its method and body): the host navigates its page (a
    /// new history entry). While the window waits for its page, the navigation waits with it.
    /// </summary>
    public void Navigate(string url, string? method = null, byte[]? body = null, string? contentType = null)
    {
        if (Closed)
        {
            return;
        }

        if (Page is not { } page)
        {
            PendingNavigation = (url, method, body, contentType);
            return;
        }

        page.Publish(method is null || method.Equals("GET", StringComparison.OrdinalIgnoreCase)
            ? new NavigationRequested(page.Id, url, false)
            : new FormSubmitted(page.Id, url, method, body, contentType));
    }

    /// <summary>
    /// Delivers a message from <paramref name="source"/> (with its origin) when <paramref name="targetOrigin"/> matches; a
    /// message of a frame names the frame (<paramref name="sourceFrame"/>), which the receiver sees as a window of its frame tree.
    /// </summary>
    public void PostMessage(StructuredData data, string targetOrigin, string sourceOrigin, WindowHandle? source, BrowsingContext? sourceFrame = null)
    {
        if (Closed || Page?.Top.Scripts is not { } runner || Origin is not { } origin || (targetOrigin != "*" && targetOrigin != origin))
        {
            return;
        }

        runner.DeliverWindowMessage(data, sourceOrigin, sourceFrame is not null && sourceFrame.Page == Page ? runner.WindowOf(sourceFrame) : runner.Wrap(source));
    }
}
