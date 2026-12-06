using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>The script dialogs of the window (#1271): alert, confirm, prompt and beforeunload.</summary>
internal sealed partial class ScriptRunner
{
    /// <summary>
    /// <c>alert</c>, <c>confirm</c> and <c>prompt</c>: the page asks the host and the engine thread waits for the answer. As in
    /// Chrome a cross-origin iframe gets no dialog (the defaults, and a console warning).
    /// </summary>
    ScriptDialogAnswer IScriptHost.ShowDialog(ScriptDialogKind kind, string message, string? defaultText)
    {
        var fallback = new ScriptDialogAnswer(kind == ScriptDialogKind.Alert, null);
        if (_disposed || _context is null)
        {
            return fallback;
        }

        var top = _context.Page.Top.Document;
        if (!_context.IsTop && (top is null || !top.Origin.IsSameOrigin(_document.Origin)))
        {
            _console(ConsoleLevel.Warn,
                $"A different origin subframe tried to create a JavaScript dialog ({kind.ToString().ToLowerInvariant()}); it was ignored.",
                _document.Url.Href, 0);
            return fallback;
        }

        var (accepted, text) = _context.Page.ScriptDialogs.Show((JavaScriptDialogKind)(int)kind, message, defaultText, _document.Origin.Serialize());
        return new ScriptDialogAnswer(accepted, text ?? (kind == ScriptDialogKind.Prompt && accepted ? defaultText : null));
    }

    /// <summary><c>print()</c> (#1301): the top-level page asks its host; as in Chrome a cross-origin iframe may not print.</summary>
    void IScriptHost.Print()
    {
        if (_disposed || _context is null)
        {
            return;
        }

        var top = _context.Page.Top.Document;
        if (!_context.IsTop && (top is null || !top.Origin.IsSameOrigin(_document.Origin)))
        {
            return;
        }

        _context.Page.Publish(new PrintRequested(_context.Page.Id));
    }

    /// <summary>Fires the event <paramref name="type"/> (beforeprint, afterprint) at the window and runs the microtasks.</summary>
    public void FireWindowEvent(string type)
    {
        if (!_disposed && _document.DefaultView is { } window)
        {
            window.DispatchEvent(new Event(type) { IsTrusted = true });
            RunMicrotasks();
        }
    }

    /// <summary>Fires <c>beforeunload</c> at the window and runs the microtasks; null when the document is gone.</summary>
    public BeforeUnloadEvent? FireBeforeUnload()
    {
        if (_disposed || _document.DefaultView is not { } window)
        {
            return null;
        }

        var @event = new BeforeUnloadEvent("beforeunload") { Cancelable = true, IsTrusted = true };
        window.DispatchEvent(@event);
        PerformMicrotaskCheckpoint();
        return @event;
    }
}
