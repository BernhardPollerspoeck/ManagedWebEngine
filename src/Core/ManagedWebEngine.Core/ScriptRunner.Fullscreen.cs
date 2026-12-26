using ManagedWebEngine.Dom;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>The engine's half of the Fullscreen API's bindings (#1507); the logic is the page's (Page.Fullscreen.cs).</summary>
internal sealed partial class ScriptRunner
{
    bool IScriptHost.FullscreenEnabled => _worker is null && !_disposed && BrowsingContext.FeatureEnabled(_document, "fullscreen");

    Task<string?>? IScriptHost.RequestFullscreen(Element element, ScriptCallback completion)
    {
        if (_worker is not null || _disposed || _context is null)
        {
            return null;
        }

        var task = _context.Page.RequestFullscreen(element, _context);
        _ = CompleteFetchAsync(task, completion);
        return task;
    }

    Task<string?>? IScriptHost.ExitFullscreen(ScriptCallback completion)
    {
        if (_worker is not null || _disposed || _context is null)
        {
            return null;
        }

        var task = _context.Page.ExitFullscreen(_document);
        _ = CompleteFetchAsync(task, completion);
        return task;
    }
}
