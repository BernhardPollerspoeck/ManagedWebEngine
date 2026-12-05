namespace ManagedWebEngine.Host;

/// <summary>A navigation of a <see cref="WebView"/> started or committed.</summary>
public class WebViewNavigationEventArgs(string url) : EventArgs
{
    /// <summary>The URL; for a committed navigation the URL after redirects.</summary>
    public string Url { get; } = url;
}

/// <summary>A navigation of a <see cref="WebView"/> failed; the engine shows its error page.</summary>
public sealed class WebViewNavigationFailedEventArgs(string url, NavigationError error, string message) : WebViewNavigationEventArgs(url)
{
    public NavigationError Error { get; } = error;

    public string Message { get; } = message;
}

/// <summary>The page's title changed.</summary>
public sealed class WebViewTitleChangedEventArgs(string title) : EventArgs
{
    public string Title { get; } = title;
}

/// <summary>
/// A link was clicked; <see cref="Url"/> is already absolute. When a handler sets <see cref="Handled"/>, the view does not
/// navigate, so the host can open the link elsewhere (a new tab, the system browser).
/// </summary>
public sealed class WebViewLinkClickedEventArgs(string url) : EventArgs
{
    public string Url { get; } = url;

    public bool Handled { get; set; }
}

/// <summary>
/// "Continue anyway" was clicked on the engine's warning page for <see cref="Url"/>, which the URL check flagged with
/// <see cref="Threat"/>. Unless a handler sets <see cref="Handled"/>, the view lets the person go on (sends
/// <see cref="ContinueToUnsafeUrl"/>); a handler that sets it decides itself (e.g. asks first, or never allows phishing).
/// </summary>
public sealed class WebViewUnsafeUrlContinueRequestedEventArgs(string url, UrlThreat threat) : EventArgs
{
    public string Url { get; } = url;

    public UrlThreat Threat { get; } = threat;

    public bool Handled { get; set; }
}

/// <summary>The engine reported a fault, or talking to the engine failed unexpectedly.</summary>
public sealed class WebViewErrorEventArgs(string message, Exception? exception) : EventArgs
{
    /// <summary>A message for the person.</summary>
    public string Message { get; } = message;

    /// <summary>The exception, or null for a fault the engine reported.</summary>
    public Exception? Exception { get; } = exception;
}

/// <summary>A console line of the page: its level, text, and the script URL and line it came from (empty and 0 if unknown).</summary>
public sealed class WebViewConsoleMessageEventArgs(ConsoleLevel level, string text, string source, int line) : EventArgs
{
    public ConsoleLevel Level { get; } = level;

    public string Text { get; } = text;

    public string Source { get; } = source;

    public int Line { get; } = line;
}

/// <summary>The page's renderer process died or stopped responding (see <see cref="PageCrashed"/>); the view shows its crash page.</summary>
public sealed class WebViewCrashedEventArgs(PageCrashReason reason, string message) : EventArgs
{
    public PageCrashReason Reason { get; } = reason;

    /// <summary>The reason as the engine connection reported it (the exit code or the heartbeat timeout).</summary>
    public string Message { get; } = message;
}

/// <summary>The engine copied text to the clipboard (a copy in the page): the wrapper puts it on its window's clipboard.</summary>
public sealed class WebViewClipboardEventArgs(string text) : EventArgs
{
    public string Text { get; } = text;
}

/// <summary>
/// "Continue as Firefox" was clicked on the engine's mask warning page for <see cref="Site"/> (#1275). Unless a handler sets
/// <see cref="Cancel"/>, the view adds the site to its mask list, and the page loads masked.
/// </summary>
public sealed class WebViewUserAgentMaskRequestedEventArgs(string site, string ownUserAgent, string maskUserAgent) : EventArgs
{
    /// <summary>The site (a scheme-less registrable domain, e.g. "example.com").</summary>
    public string Site { get; } = site;

    /// <summary>The engine's own User-Agent, as the warning page showed it.</summary>
    public string OwnUserAgent { get; } = ownUserAgent;

    /// <summary>The masked (Firefox) User-Agent, as the warning page showed it.</summary>
    public string MaskUserAgent { get; } = maskUserAgent;

    /// <summary>Set it and the site is not added to the mask list.</summary>
    public bool Cancel { get; set; }
}

/// <summary>The view's page began or ended sending the masked identity for <see cref="Site"/> (#1275).</summary>
public sealed class WebViewUserAgentMaskEventArgs(string site, string maskUserAgent) : EventArgs
{
    /// <summary>The site (a scheme-less registrable domain, e.g. "example.com").</summary>
    public string Site { get; } = site;

    /// <summary>The masked (Firefox) User-Agent the page sends, or sent until now.</summary>
    public string MaskUserAgent { get; } = maskUserAgent;
}

/// <summary>
/// The page asks for a new window (#1270): <c>window.open</c>, or a link or form with a target of another window. A handler
/// that opens one sets <see cref="NewWindow"/> to a new web view core (of any wrapper, not shown yet): the core takes it over
/// on the same connection (a page id of its own, the opener, the navigation to <see cref="Url"/>) and passes it its page's
/// messages. Left null, the request is declined and the page's popup reports <c>closed</c>.
/// </summary>
public sealed class WebViewNewWindowRequestedEventArgs(string url, string name, WindowFeatures features, bool noOpener, bool userGesture)
    : EventArgs
{
    /// <summary>The absolute URL the new window loads ("about:blank" for none).</summary>
    public string Url { get; } = url;

    /// <summary>The window's name ("" for <c>_blank</c>).</summary>
    public string Name { get; } = name;

    /// <summary>The size and position the page asked for, in CSS px (null: not given).</summary>
    public WindowFeatures Features { get; } = features;

    /// <summary>The new window has no <c>window.opener</c>.</summary>
    public bool NoOpener { get; } = noOpener;

    /// <summary>The request came from a click or key press (the engine blocks popups without one).</summary>
    public bool UserGesture { get; } = userGesture;

    /// <summary>The core of the new window; null declines it.</summary>
    public WebViewCore? NewWindow { get; set; }
}
