using ManagedWebEngine.Dom;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The engine's half of <c>navigator.clipboard</c> (#1423): writing and reading need transient user activation and a
/// top-level document or a same-origin frame (a cross-origin frame, also one in a renderer of its own, never may; the
/// Permissions Policy of clipboard-read and clipboard-write comes later). Writing goes straight to the host's clipboard;
/// reading asks the host, which asks the person each time.
/// </summary>
internal sealed partial class ScriptRunner
{
    string? IScriptHost.ClipboardDenied(bool read)
    {
        if (_worker is not null || _disposed || _context is null)
        {
            return "The document is gone.";
        }

        var page = _context.Page;
        var top = page.Top.Document;
        if (page.FramePolicy is not null || (!_context.IsTop && (top is null || !top.Origin.IsSameOrigin(_document.Origin))))
        {
            return "Clipboard access is not allowed in a cross-origin frame.";
        }

        return page.HasTransientActivation ? null : read ? "Read permission denied." : "Write permission denied.";
    }

    void IScriptHost.ClipboardWrite(string text, string html) => _context?.Page.WriteClipboard(text, html);

    Task<ScriptClipboardData>? IScriptHost.ClipboardRead(ScriptCallback completion)
    {
        if (_worker is not null || _disposed || _context is null)
        {
            return null;
        }

        var task = ReadClipboardAsync(_context.Page, _document.Origin.Serialize());
        _ = CompleteFetchAsync(task, completion);
        return task;
    }

    private static async Task<ScriptClipboardData> ReadClipboardAsync(Page page, string origin)
    {
        var answer = await page.RequestClipboardReadAsync(origin);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return new ScriptClipboardData(answer.Allowed, answer.Allowed ? answer.Text : string.Empty, answer.Allowed ? answer.Html : string.Empty,
            answer.Allowed ? [.. (answer.Files ?? []).Select(file => new SelectedFile(file.Name, file.Type, now, file.Data))] : []);
    }
}
