using ManagedWebEngine.Dom;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>The Picture-in-Picture part of the script host (#1508): the page's video in the host's always-on-top window.</summary>
internal sealed partial class ScriptRunner
{
    // A cross-site frame in a renderer of its own (its page has the policy its iframe passed on) has no window at the host.
    bool IScriptHost.PictureInPictureSupported => _context is { Page.FramePolicy: null } && _worker is null;

    bool IScriptHost.PictureInPictureAllowed(Document document) =>
        _worker is null && BrowsingContext.FeatureEnabled(document, "picture-in-picture");

    Element? IScriptHost.PictureInPictureElement(Document document) =>
        _context?.Page.PictureInPictureElement is { } element && element.OwnerDocument == document ? element : null;

    PictureInPictureWindow? IScriptHost.RequestPictureInPicture(Element video) =>
        _context is { } context && Media(video) is { } media ? context.Page.EnterPictureInPicture(video, media, context) : null;

    bool IScriptHost.ExitPictureInPicture(Document document)
    {
        if (_context?.Page is not { } page || page.PictureInPictureElement?.OwnerDocument != document)
        {
            return false;
        }

        page.LeavePictureInPicture(Host.PictureInPictureAction.BackToTab, runMicrotasks: false);
        return true;
    }
}
