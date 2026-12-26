using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// The Fullscreen API (#1507), as Chrome: <c>requestFullscreen()</c> needs a connected HTML, svg or math element that is not
/// a dialog, the Permissions Policy's "fullscreen" in its document (an iframe needs <c>allowfullscreen</c> or
/// <c>allow="fullscreen"</c>) and transient user activation of its context, which it consumes. Then the host is asked
/// (<see cref="FullscreenRequested"/>); on its <see cref="FullscreenAnswered"/> the element and the iframes around its
/// document become fullscreen (the top layer, <c>:fullscreen</c>, the UA style that fills the viewport over a black
/// <c>::backdrop</c>; the root only gets its flag and stays the page that scrolls). The state changes in the next rendering
/// update, as in Chrome; the events (fullscreenchange, fullscreenerror) are queued in the document of their element and fire in
/// the next rendering update, document by document in frame tree order (the top-level document first, as the spec's
/// "run the fullscreen steps"), and the promises settle after them. <c>exitFullscreen()</c>, Esc, the host's <see cref="ExitFullscreen"/> and a removed
/// fullscreen element fully exit fullscreen; the host hears <see cref="FullscreenRequested"/> with false.
/// </summary>
internal sealed partial class Page
{
    /// <summary>The pending fullscreen events, each with the document it was queued in.</summary>
    private readonly List<(string Type, Element Target, Document Document)> _fullscreenEvents = [];
    private readonly List<(TaskCompletionSource<string?> Promise, string? Error)> _fullscreenPromises = [];
    private (Element Element, BrowsingContext Context, TaskCompletionSource<string?> Promise)? _fullscreenPending;

    /// <summary>
    /// The state changes of granted requests and of exits, in the order they came: as in Chrome, the fullscreen element changes
    /// only in the next rendering update, with its fullscreenchange, not when the script asks.
    /// </summary>
    private readonly List<Action> _fullscreenChanges = [];

    /// <summary>Whether the host shows the page in fullscreen (it granted a request and was not told to leave yet).</summary>
    private bool _hostFullscreen;

    /// <summary>Whether an Esc keydown left fullscreen, so that its keyup does not reach the page either.</summary>
    private bool _fullscreenEscapeDown;

    /// <summary>
    /// <c>element.requestFullscreen()</c>: the task holds null once the element is fullscreen, else the TypeError's message;
    /// it completes after the event fired.
    /// </summary>
    internal Task<string?> RequestFullscreen(Element element)
    {
        var promise = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = _top.Descendants().FirstOrDefault(each => each.Document == element.NodeDocument);
        var error = context is null ? "Document not active" : FullscreenError(element, context);
        if (error is not null)
        {
            Fail(element, promise, error);
            return promise.Task;
        }

        if (_hostFullscreen)
        {
            // The window is in fullscreen already: the element takes over without asking the host again.
            _fullscreenChanges.Add(() => ApplyFullscreen(element, context!, promise));
            _needsFrame = true;
            return promise.Task;
        }

        _fullscreenPending = (element, context!, promise);
        Publish(new FullscreenRequested(_id, true));
        return promise.Task;
    }

    private string? FullscreenError(Element element, BrowsingContext context)
    {
        if (!element.IsConnected || _fullscreenPending is not null)
        {
            return "Document not active";
        }

        if (!(element.IsHtml || element.LocalName is "svg" or "math") || Dialogs.IsDialog(element))
        {
            return "Element not supported";
        }

        if (!BrowsingContext.FeatureEnabled(element.NodeDocument, "fullscreen"))
        {
            return "Disallowed by permissions policy";
        }

        return ConsumeActivation(context) ? null : "Permissions check failed";
    }

    private void Fail(Element element, TaskCompletionSource<string?> promise, string error)
    {
        _fullscreenEvents.Add(("fullscreenerror", element, element.NodeDocument));
        _fullscreenPromises.Add((promise, error));
        _needsFrame = true;
    }

    /// <summary>The host's answer to the pending request; an answer without one is dropped.</summary>
    public void AnswerFullscreen(FullscreenAnswered answer)
    {
        if (_fullscreenPending is not { } pending)
        {
            return;
        }

        _fullscreenPending = null;
        if (answer.Granted)
        {
            _hostFullscreen = true;
        }

        if (!answer.Granted)
        {
            Fail(pending.Element, pending.Promise, "Fullscreen request denied");
            return;
        }

        _fullscreenChanges.Add(() => ApplyFullscreen(pending.Element, pending.Context, pending.Promise));
        _needsFrame = true;
    }

    // The element and the iframes around its document, each its document's fullscreen element; an element that left its
    // document since it asked fails.
    private void ApplyFullscreen(Element element, BrowsingContext context, TaskCompletionSource<string?> promise)
    {
        if (!element.IsConnected || context.Document != element.NodeDocument)
        {
            Fail(element, promise, "Fullscreen request denied");
            return;
        }

        var target = element;
        for (var each = context; ; each = each.Parent!)
        {
            if (Fullscreen.ElementOf(target.NodeDocument) != target)
            {
                Fullscreen.Enter(target);
                _fullscreenEvents.Add(("fullscreenchange", target, target.NodeDocument));
            }

            if (each.Parent is null || each.Container is not { } container)
            {
                break;
            }

            target = container;
        }

        _fullscreenPromises.Add((promise, null));
        _needsFrame = true;
    }

    /// <summary><c>document.exitFullscreen()</c>: fully exits fullscreen; the TypeError's message when the document has none.</summary>
    internal Task<string?> ExitFullscreen(Document document)
    {
        if (!document.IsConnected || Fullscreen.ElementOf(document) is null)
        {
            return Task.FromResult<string?>("Document not active");
        }

        var promise = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        FullyExitFullscreen();
        _fullscreenPromises.Add((promise, null));
        return promise.Task;
    }

    /// <summary>The host left fullscreen (<see cref="Host.ExitFullscreen"/>): the page follows without telling it again.</summary>
    public void HostExitedFullscreen()
    {
        _hostFullscreen = false;
        if (_fullscreenPending is { } pending)
        {
            // A request the host has not answered yet: it fails, and its answer, should one come, is dropped.
            _fullscreenPending = null;
            Fail(pending.Element, pending.Promise, "Fullscreen request denied");
        }

        FullyExitFullscreen();
    }

    // "Fully exit fullscreen", in the next rendering update.
    private void FullyExitFullscreen()
    {
        _fullscreenChanges.Add(LeaveFullscreen);
        _needsFrame = true;
    }

    // Every fullscreen element of every document leaves fullscreen now.
    private void LeaveFullscreen()
    {
        foreach (var context in _top.Descendants().Reverse().ToList())
        {
            if (context.Document is not { } document)
            {
                continue;
            }

            foreach (var element in Fullscreen.ElementsOf(document).Reverse().ToList())
            {
                Fullscreen.Leave(document, element);
                _fullscreenEvents.Add(("fullscreenchange", element, document));
            }
        }

        _needsFrame = true;
    }

    /// <summary>Esc while the page is in fullscreen leaves it, and the key goes no further (as in Chrome).</summary>
    private bool FullscreenEscapeKey(KeyInput key)
    {
        if (key.Key != "Escape")
        {
            return false;
        }

        if (key.Action != KeyAction.Down)
        {
            // The keyup of the Esc that left fullscreen, also when the rendering update ended fullscreen in between.
            var swallowed = _fullscreenEscapeDown || _hostFullscreen || AnyFullscreen();
            _fullscreenEscapeDown = false;
            return swallowed;
        }

        if (!(_hostFullscreen || AnyFullscreen()))
        {
            return false;
        }

        _fullscreenEscapeDown = true;
        FullyExitFullscreen();
        return true;
    }

    private bool AnyFullscreen() => _top.Descendants().Any(context => context.Document is { } document && Fullscreen.ElementOf(document) is not null);

    /// <summary>
    /// "Run the fullscreen steps" of the rendering update: a removed fullscreen element leaves fullscreen, the pending events
    /// fire (at the element while it is still in its document, else at the document), the promises settle, and the host
    /// hears when the page is no longer in fullscreen.
    /// </summary>
    private void RunFullscreenSteps()
    {
        if (_fullscreenChanges.Count == 0 && _fullscreenEvents.Count == 0 && _fullscreenPromises.Count == 0 && !_hostFullscreen)
        {
            return;
        }

        var changes = _fullscreenChanges.ToList();
        _fullscreenChanges.Clear();
        foreach (var change in changes)
        {
            change();
        }

        if (_top.Descendants().Any(context => context.Document is { } document
            && document.TopLayer.Any(element => Fullscreen.IsFullscreen(element) && (!element.IsConnected || context.Document != element.NodeDocument))))
        {
            LeaveFullscreen();
        }

        // Document by document in frame tree order, each document's events in the order they were queued (OrderBy is stable);
        // a document no longer in the frame tree comes last.
        var order = _top.Descendants().Select(context => context.Document).ToList();
        var events = _fullscreenEvents
            .OrderBy(each => order.IndexOf(each.Document) is var index and >= 0 ? index : int.MaxValue)
            .ToList();
        _fullscreenEvents.Clear();
        foreach (var (type, element, document) in events)
        {
            EventTarget target = element.IsConnected && element.NodeDocument == document ? element : document;
            target.DispatchEvent(new Event(type) { Bubbles = true, Composed = true, IsTrusted = true });
        }

        var promises = _fullscreenPromises.ToList();
        _fullscreenPromises.Clear();
        foreach (var (promise, error) in promises)
        {
            promise.TrySetResult(error);
        }

        if (_hostFullscreen && _fullscreenPending is null && !AnyFullscreen())
        {
            _hostFullscreen = false;
            Publish(new FullscreenRequested(_id, false));
        }
    }
}
