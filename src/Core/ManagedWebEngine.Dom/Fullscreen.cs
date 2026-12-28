namespace ManagedWebEngine.Dom;

/// <summary>
/// The fullscreen state of the DOM (Fullscreen API, #1507): an element is fullscreen when its fullscreen flag is set
/// (<see cref="ElementState.Fullscreen"/>, which <c>:fullscreen</c> matches) and it is in its document's top layer, or it is
/// the document's root; the document's fullscreen element is the topmost of them. The engine decides when (user activation, Permissions Policy, the
/// host's answer) and queues the events; this class only changes the state.
/// </summary>
public static class Fullscreen
{
    public static bool IsFullscreen(Element element) => (element.State & ElementState.Fullscreen) != 0;

    /// <summary>The document's fullscreen element: the topmost fullscreen element of its top layer, else its root if that is
    /// fullscreen, or null.</summary>
    public static Element? ElementOf(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var elements = ElementsOf(document);
        return elements.Count > 0 ? elements[^1] : null;
    }

    /// <summary>The document's fullscreen elements, the topmost last: its root first, if that is fullscreen, then those of its top layer.</summary>
    public static IReadOnlyList<Element> ElementsOf(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var elements = new List<Element>();
        if (document.DocumentElement is { } root && IsFullscreen(root))
        {
            elements.Add(root);
        }

        elements.AddRange(document.TopLayer.Where(IsFullscreen));
        return elements;
    }

    /// <summary>
    /// "Fullscreen an element": sets its flag and moves it to the top of its document's top layer. The root stays where it is
    /// (as in Chrome): it already fills the viewport and stays the page that scrolls; only its flag is set.
    /// </summary>
    public static void Enter(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetState(ElementState.Fullscreen, on: true);
        if (element != element.NodeDocument.DocumentElement)
        {
            element.NodeDocument.AddToTopLayer(element);
        }
    }

    /// <summary>
    /// "Unfullscreen an element": clears its flag and takes it out of <paramref name="document"/>'s top layer, the one it was
    /// fullscreen in (it may have moved to another document since). An open modal dialog or showing popover stays there.
    /// </summary>
    public static void Leave(Document document, Element element)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(element);
        element.SetState(ElementState.Fullscreen, on: false);
        if (!Dialogs.IsModal(element) && !Popovers.IsShowing(element))
        {
            document.RemoveFromTopLayer(element);
        }
    }
}
