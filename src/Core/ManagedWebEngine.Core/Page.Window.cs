using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>The page's side of the window APIs (#1173): layout on demand, the host's history length and popstate.</summary>
internal sealed partial class Page
{
    /// <summary>The top-level viewport in CSS px (<c>innerWidth</c>, <c>innerHeight</c>).</summary>
    internal Size CssViewport => Viewport;

    /// <summary><c>history.length</c>: the host's number of history entries, 1 until it sends <see cref="Host.SetHistoryLength"/>.</summary>
    internal int HistoryLength { get; set; } = 1;

    /// <summary>
    /// Styles and lays out the page now if a laid-out document of it is dirty (a script asked for style or layout); the
    /// next rendering update paints the result.
    /// </summary>
    internal void UpdateLayoutNow()
    {
        if (_top.Document is null || Width <= 0 || Height <= 0)
        {
            return;
        }

        if (_top.Fragments is not null && !_top.Descendants().Any(context => context.Document is { } document && context.IsLaidOut
                && RenderingPipeline.NeedsUpdate(document)))
        {
            return;
        }

        LayOut(_top, Viewport);
        _needsFrame = true;
    }

    /// <summary>The host's history now has <paramref name="length"/> entries.</summary>
    public void SetHistoryLength(int length) => HistoryLength = Math.Max(1, length);

    /// <summary>
    /// The host went back or forward to an entry of the shown document: its URL and state become the document's, popstate
    /// (and hashchange) fire at the window.
    /// </summary>
    public void PopState(string url, string? state)
    {
        if (_top.Scripts is { } scripts)
        {
            scripts.PopState(url, state);
        }
        else if (_top.Document is { } document && Url.TryParse(url, null, out var parsed))
        {
            document.Url = parsed!;
        }
    }

    /// <summary>The rendering update's script steps of every document before layout: resize, scroll, animation frames.</summary>
    private void RunRenderingSteps()
    {
        foreach (var context in _top.Descendants().ToList())
        {
            context.Scripts?.RunRenderingSteps();
        }
    }

    /// <summary>
    /// The rendering update's observer steps of every document after layout (#1245): the resize observations (which lay
    /// out again between their rounds), then the intersection observations. Returns true if a document needs layout again.
    /// </summary>
    private bool RunObservationSteps()
    {
        foreach (var context in _top.Descendants().ToList())
        {
            context.Scripts?.RunResizeObservations();
        }

        foreach (var context in _top.Descendants().ToList())
        {
            context.Scripts?.UpdateIntersectionObservations();
        }

        return DocumentsNeedUpdate();
    }
}
