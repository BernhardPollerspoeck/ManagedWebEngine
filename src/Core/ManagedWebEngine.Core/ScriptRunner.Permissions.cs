using ManagedWebEngine.Host;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The engine's half of <c>navigator.permissions</c> (#1504): query asks the host for the state of the document's origin;
/// a document that may not ask (no secure context, or the Permissions Policy disables the feature) gets "denied" without
/// asking. A new decision for the origin reaches the realm's listener, which fires change.
/// </summary>
internal sealed partial class ScriptRunner
{
    private ScriptCallback? _permissionListener;

    Task<string>? IScriptHost.PermissionQuery(string name, ScriptCallback completion)
    {
        if (_worker is not null || _disposed || _context is null || PermissionNames.KindOf(name) is not { } kind)
        {
            return null;
        }

        var task = Page.MayAskForPermission(_context, _document, [kind])
            ? QueryPermissionAsync(_context.Page, _document.Origin.Serialize(), kind)
            : Task.FromResult("denied");
        _ = CompleteFetchAsync(task, completion);
        return task;
    }

    void IScriptHost.SetPermissionListener(ScriptCallback onChange) => _permissionListener = onChange;

    /// <summary>The state of <paramref name="kind"/> of <paramref name="origin"/> is now <paramref name="state"/>: queued for the listener of a document of that origin.</summary>
    internal void PermissionChanged(string origin, PermissionKind kind, PermissionState state)
    {
        if (_worker is null && !_disposed && _permissionListener is not null && _document.Origin.Serialize() == origin)
        {
            _ = QueuePermissionChange(PermissionNames.Of(kind)!, PermissionNames.Of(state));
        }
    }

    private async Task QueuePermissionChange(string name, string state)
    {
        await Task.Yield();
        if (_disposed || _permissionListener is not { } listener)
        {
            return;
        }

        Report(Timed(() => _realm.Invoke(listener, [name, state])));
        PerformMicrotaskCheckpoint();
    }

    private static async Task<string> QueryPermissionAsync(Page page, string origin, PermissionKind kind) =>
        PermissionNames.Of(await page.QueryPermissionAsync(origin, kind));
}
