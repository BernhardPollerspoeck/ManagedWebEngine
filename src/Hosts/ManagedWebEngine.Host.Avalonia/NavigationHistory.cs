namespace ManagedWebEngine.Host.Avalonia;

/// <summary>The back/forward list of a web view: the entries and the current position.</summary>
internal sealed class NavigationHistory
{
    private readonly List<string> _entries = [];
    private int _index = -1;

    public string? Current => _index >= 0 ? _entries[_index] : null;

    public bool CanGoBack => _index > 0;

    public bool CanGoForward => _index < _entries.Count - 1;

    public IReadOnlyList<string> Entries => _entries;

    /// <summary>A new navigation: drops the forward entries and appends the URL (not twice in a row).</summary>
    public void Push(string url)
    {
        _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
        if (Current != url)
        {
            _entries.Add(url);
            _index = _entries.Count - 1;
        }
    }

    /// <summary>The engine committed the current entry under another URL (redirects).</summary>
    public void ReplaceCurrent(string url)
    {
        if (_index >= 0)
        {
            _entries[_index] = url;
        }
    }

    public string? GoBack() => CanGoBack ? _entries[--_index] : null;

    public string? GoForward() => CanGoForward ? _entries[++_index] : null;
}
