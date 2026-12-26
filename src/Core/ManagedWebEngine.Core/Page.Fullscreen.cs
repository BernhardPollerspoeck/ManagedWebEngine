using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// The Fullscreen API (#1507), as Chrome: <c>requestFullscreen()</c> needs a connected HTML, svg or math element that is not
/// a dialog, the Permissions Policy's "fullscreen" in its document (an iframe needs <c>allowfullscreen</c> or
/// <c>allow="fullscreen"</c>) and transient user activation of its context, which it consumes. Then the host is asked
/// (<see cref="FullscreenRequested"/>); on its <see cref="FullscreenAnswered"/> the element and the iframes around its
/// document become fullscreen (the top layer, <c>:fullscreen</c>, the UA style that fills the viewport over a black
/// <c>::backdrop</c>). The events (fullscreenchange, fullscreenerror) fire in the next rendering update, innermost first,
/// and the promises settle after them. <c>exitFullscreen()</c>, Esc, the host's <see cref="ExitFullscreen"/> and a removed
/// fullscreen element fully exit fullscreen; the host hears <see cref="FullscreenRequested"/> with false.
/// </summary>
internal sealed partial class Page
{
    private readonly List<(string Type, Element Target)> _fullscreenEvents = [];
    private readonly List<(TaskCompletionSource<string?> Promise, string? Error)> _fullscreenPromises = [];
    private (Element Element, BrowsingContext Context, TaskCompletionSource<string?> Promise)? _fullscreenPending;

    /// <summary>Whether the host shows the page in fullscreen (it granted a request and was not told to leave yet).</summary>
    private bool _hostFullscreen;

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
            ApplyFullscreen(element, context!, promise);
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
        _fullscreenEvents.Add(("fullscreenerror", element));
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

        if (!answer.Granted || !pending.Element.IsConnected || pending.Context.Document != pending.Element.NodeDocument)
        {
            Fail(pending.Element, pending.Promise, "Fullscreen request denied");
            return;
        }

        ApplyFullscreen(pending.Element, pending.Context, pending.Promise);
    }

    // The element and the iframes around its document, innermost first, each its document's fullscreen element.
    private void ApplyFullscreen(Element element, BrowsingContext context, TaskCompletionSource<string?> promise)
    {
        var target = element;
        for (var each = context; ; each = each.Parent!)
        {
            if (Fullscreen.ElementOf(target.NodeDocument) != target)
            {
                Fullscreen.Enter(target);
                _fullscreenEvents.Add(("fullscreenchange", target));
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
        FullyExitFullscreen();
    }

    // "Fully exit fullscreen": every fullscreen element of every document, innermost documents first.
    private void FullyExitFullscreen()
    {
        foreach (var context in _top.Descendants().Reverse().ToList())
        {
            if (context.Document is not { } document)
            {
                continue;
            }

            foreach (var element in document.TopLayer.Where(Fullscreen.IsFullscreen).Reverse().ToList())
            {
                Fullscreen.Leave(element);
                _fullscreenEvents.Add(("fullscreenchange", element));
            }
        }

        _needsFrame = true;
    }

    /// <summary>Esc while the page is in fullscreen leaves it, and the key goes no further (as in Chrome).</summary>
    private bool FullscreenEscapeKey(KeyInput key)
    {
        if (key.Key != "Escape" || !(_hostFullscreen || AnyFullscreen()))
        {
            return false;
        }

        if (key.Action == KeyAction.Down)
        {
            FullyExitFullscreen();
        }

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
        if (_fullscreenEvents.Count == 0 && _fullscreenPromises.Count == 0 && !_hostFullscreen)
        {
            return;
        }

        if (_top.Descendants().Any(context => context.Document is { } document
            && document.TopLayer.Any(element => Fullscreen.IsFullscreen(element) && (!element.IsConnected || context.Document != element.NodeDocument))))
        {
            FullyExitFullscreen();
        }

        var events = _fullscreenEvents.ToList();
        _fullscreenEvents.Clear();
        foreach (var (type, element) in events)
        {
            var document = element.NodeDocument;
            EventTarget target = element.IsConnected ? element : document;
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
