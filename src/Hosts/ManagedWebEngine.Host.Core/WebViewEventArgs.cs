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
/// The page asks for files (#1273): <see cref="Accept"/> holds the tokens of the input's accept attribute in lower case (MIME
/// types such as "image/*", extensions such as ".png"; empty: any file), <see cref="Multiple"/> allows several files,
/// <see cref="Directory"/> asks for a folder. Answer exactly once, now or later, on any thread: <see cref="Choose"/> with
/// the local paths, <see cref="ChooseFolder"/> with a folder (its files are passed), or <see cref="Cancel"/>; further
/// answers are ignored. The engine reads only the files passed here.
/// </summary>
public sealed class WebViewFilePickerRequestedEventArgs : EventArgs
{
    private readonly Action<ChosenFile[]> _answer;
    private int _answered;

    internal WebViewFilePickerRequestedEventArgs(IReadOnlyList<string> accept, bool multiple, bool directory, Action<ChosenFile[]> answer)
    {
        Accept = accept;
        Multiple = multiple;
        Directory = directory;
        _answer = answer;
    }

    public IReadOnlyList<string> Accept { get; }

    public bool Multiple { get; }

    public bool Directory { get; }

    /// <summary>The chosen files by their full local paths; an empty list cancels.</summary>
    public void Choose(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Answer([.. paths.Select(path => new ChosenFile(Path.GetFullPath(path)))]);
    }

    /// <summary>The chosen folder: every file below it, with its path relative to the folder's parent (webkitRelativePath).</summary>
    public void ChooseFolder(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(full) ?? full;
        Answer([.. System.IO.Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(path => new ChosenFile(path, Path.GetRelativePath(parent, path).Replace(Path.DirectorySeparatorChar, '/')))]);
    }

    /// <summary>No file: the input keeps what it had, the page gets a cancel event.</summary>
    public void Cancel() => Answer([]);

    private void Answer(ChosenFile[] files)
    {
        if (Interlocked.Exchange(ref _answered, 1) == 0)
        {
            _answer(files);
        }
    }
}
