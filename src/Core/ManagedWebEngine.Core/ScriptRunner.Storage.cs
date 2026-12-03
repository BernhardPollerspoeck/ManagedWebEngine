using ManagedWebEngine.Net;
using ManagedWebEngine.Script;
using ManagedWebEngine.WebApi;

namespace ManagedWebEngine.Core;

/// <summary>
/// localStorage, sessionStorage and document.cookie of the document's scripts (#1195), and their IndexedDB databases (#1196,
/// keyed like localStorage). The areas are keyed by the document's
/// serialized origin; every file: document shares the area "file://" (as in Chrome), other opaque origins have none. A change
/// fires a storage event at the other documents of the origin that see the area, each as a task of its own.
/// </summary>
internal sealed partial class ScriptRunner
{
    private ScriptCallback? _storageListener;

    /// <summary>The key of the document's storage areas: its serialized origin, "file://" for a file: document, else null.</summary>
    internal string? StorageOrigin => !_document.Origin.IsOpaque ? _document.Origin.Serialize()
        : _document.Url.Scheme == "file" ? "file://" : null;

    IScriptStorage? IScriptHost.GetStorage(bool session)
    {
        if (_context is not { } context || StorageOrigin is not { } origin)
        {
            return null;
        }

        var page = context.Page;
        IStorageArea? area = session
            ? page.SessionStorage.TryGetValue(origin, out var existing) ? existing : page.SessionStorage[origin] = new SessionStorageArea(origin)
            : page.Storage.Local(origin);
        return area is null ? null : new ScriptStorage(this, page, session, area);
    }

    IIndexedDbOrigin? IScriptHost.GetIndexedDb() =>
        _context is { } context && StorageOrigin is { } origin ? context.Page.Services.IndexedDb?.Open(origin) : null;

    void IScriptHost.SetStorageListener(ScriptCallback onStorage) => _storageListener = onStorage;

    string IScriptHost.GetCookie() => _context is not { } context
        ? string.Empty
        : string.Join("; ", context.Page.Services.Cookies.GetCookies(_document.Url, context.ScriptCookies(_document))
            .Select(c => c.Name.Length == 0 ? c.Value : c.Name + "=" + c.Value));

    void IScriptHost.SetCookie(string text)
    {
        if (_context is not { } context)
        {
            return;
        }

        var headers = new HeaderList();
        headers.Add("Set-Cookie", text);
        context.Page.Services.Cookies.SetCookies(_document.Url, headers, context.ScriptCookies(_document));
    }

    /// <summary>Fires a storage event at the document's window, as a task of its own, unless the runner is gone by then.</summary>
    internal async Task QueueStorageEvent(bool session, string? key, string? oldValue, string? newValue, string url)
    {
        await Task.Yield();
        if (_disposed || _storageListener is not { } listener)
        {
            return;
        }

        Report(Timed(() => _realm.Invoke(listener, [session ? "session" : "local", key, oldValue, newValue, url])));
        PerformMicrotaskCheckpoint();
    }

    private sealed class ScriptStorage(ScriptRunner runner, Page page, bool session, IStorageArea area) : IScriptStorage
    {
        public IReadOnlyList<string> Keys => area.Keys;

        public string? GetItem(string key) => area.Get(key);

        public bool SetItem(string key, string value)
        {
            var old = area.Get(key);
            if (!area.Set(key, value))
            {
                return false;
            }

            if (old != value)
            {
                Changed(key, old, value);
            }

            return true;
        }

        public void RemoveItem(string key)
        {
            var old = area.Get(key);
            if (old is not null && area.Remove(key))
            {
                Changed(key, old, null);
            }
        }

        public void Clear()
        {
            if (area.Keys.Count > 0)
            {
                area.Clear();
                Changed(null, null, null);
            }
        }

        private void Changed(string? key, string? oldValue, string? newValue) =>
            page.Storage.Changed(runner, page, session, area.Origin, key, oldValue, newValue, runner._document.Url.Href);
    }
}
