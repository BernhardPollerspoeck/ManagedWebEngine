namespace ManagedWebEngine.Host;

/// <summary>
/// The back/forward list of a web view: the entries and the current position. Every entry knows the document it belongs to:
/// entries a document added itself (history.pushState, fragment navigations) share their document's number, so going to
/// one of them from the same document is a popstate, not a load.
/// </summary>
internal sealed class NavigationHistory
{
    private readonly List<HistoryEntry> _entries = [];
    private int _index = -1;
    private int _lastDocument;

    public string? Current => _index >= 0 ? _entries[_index].Url : null;

    /// <summary>The current entry, null without entries.</summary>
    public HistoryEntry? CurrentEntry => _index >= 0 ? _entries[_index] : null;

    public bool CanGoBack => _index > 0;

    public bool CanGoForward => _index < _entries.Count - 1;

    public IReadOnlyList<string> Entries => _entries.Select(entry => entry.Url).ToList();

    public int Count => _entries.Count;

    /// <summary>
    /// A new navigation: drops the forward entries and appends the URL (not twice in a row, unless the current entry is the
    /// host's HTML, #1458, which an empty about:blank must not take over) for a new document.
    /// </summary>
    public void Push(string url)
    {
        _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
        if (Current != url || _entries[_index].Html is not null)
        {
            _entries.Add(new HistoryEntry(url, null, ++_lastDocument));
            _index = _entries.Count - 1;
        }
    }

    /// <summary>
    /// The host's HTML (#1458): drops the forward entries and appends an about:blank entry that keeps the HTML and its base URL,
    /// always a new one (each call shows a new document), so going back or forward to it shows the HTML again.
    /// </summary>
    public void PushHtml(string html, string? baseUrl)
    {
        _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
        _entries.Add(new HistoryEntry("about:blank", null, ++_lastDocument, new HistoryHtml(html, baseUrl)));
        _index = _entries.Count - 1;
    }

    /// <summary>
    /// The shown document added an entry (<paramref name="replace"/> false: drops the forward entries) or replaced the current
    /// one, with its serialized state. The entries of a document of the host's HTML keep that HTML (#1458).
    /// </summary>
    public void PushSameDocument(string url, string? state, bool replace)
    {
        if (_index < 0)
        {
            return;
        }

        var (document, html) = (_entries[_index].Document, _entries[_index].Html);
        if (replace)
        {
            _entries[_index] = new HistoryEntry(url, state, document, html);
            return;
        }

        _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
        _entries.Add(new HistoryEntry(url, state, document, html));
        _index = _entries.Count - 1;
    }

    /// <summary>
    /// A new document replaces the current entry (location.replace), with the host's HTML it shows (#1458) or none; a list
    /// without entries gets its first.
    /// </summary>
    public void Replace(string url, HistoryHtml? html = null)
    {
        if (_index < 0)
        {
            Push(url);
            return;
        }

        _entries[_index] = new HistoryEntry(url, null, ++_lastDocument, html);
    }

    /// <summary>The engine committed the current entry under another URL (redirects).</summary>
    public void ReplaceCurrent(string url)
    {
        if (_index >= 0)
        {
            _entries[_index] = _entries[_index] with { Url = url };
        }
    }

    /// <summary>The list as it is, to go back to when a navigation turns out to be a download (#1272), or when the page kept its document (#1271).</summary>
    public Snapshot Save() => new([.. _entries], _index, _lastDocument);

    public void Restore(Snapshot snapshot)
    {
        _entries.Clear();
        _entries.AddRange(snapshot.Entries);
        _index = snapshot.Index;
        _lastDocument = snapshot.LastDocument;
    }

    internal sealed record Snapshot(HistoryEntry[] Entries, int Index, int LastDocument);

    public string? GoBack() => Go(-1)?.Entry.Url;

    public string? GoForward() => Go(1)?.Entry.Url;

    /// <summary>
    /// Moves <paramref name="delta"/> entries back (negative) or forward; null if that is outside the list. SameDocument: the
    /// entry belongs to the document of the entry before the move.
    /// </summary>
    public (HistoryEntry Entry, bool SameDocument)? Go(int delta)
    {
        var target = _index + delta;
        if (delta == 0 || _index < 0 || target < 0 || target >= _entries.Count)
        {
            return null;
        }

        var sameDocument = _entries[target].Document == _entries[_index].Document;
        _index = target;
        return (_entries[target], sameDocument);
    }
}

/// <summary>
/// An entry of the history: its URL, the state its document gave it (JSON, null for none), the document's number, and for an
/// entry of the host's HTML (#1458) that HTML.
/// </summary>
internal sealed record HistoryEntry(string Url, string? State, int Document, HistoryHtml? Html = null);

/// <summary>The HTML and base URL of a <see cref="WebViewCore.LoadHtml"/> entry (#1458).</summary>
internal sealed record HistoryHtml(string Html, string? BaseUrl);
