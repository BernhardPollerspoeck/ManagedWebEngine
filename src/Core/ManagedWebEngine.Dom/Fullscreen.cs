namespace ManagedWebEngine.Dom;

/// <summary>
/// The fullscreen state of the DOM (Fullscreen API, #1507): an element is fullscreen when its fullscreen flag is set
/// (<see cref="ElementState.Fullscreen"/>, which <c>:fullscreen</c> matches) and it is in its document's top layer; the
/// document's fullscreen element is the topmost of them. The engine decides when (user activation, Permissions Policy, the
/// host's answer) and queues the events; this class only changes the state.
/// </summary>
public static class Fullscreen
{
    public static bool IsFullscreen(Element element) => (element.State & ElementState.Fullscreen) != 0;

    /// <summary>The document's fullscreen element: the topmost fullscreen element of its top layer, or null.</summary>
    public static Element? ElementOf(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var topLayer = document.TopLayer;
        for (var i = topLayer.Count - 1; i >= 0; i--)
        {
            if (IsFullscreen(topLayer[i]))
            {
                return topLayer[i];
            }
        }

        return null;
    }

    /// <summary>"Fullscreen an element": sets its flag and moves it to the top of its document's top layer.</summary>
    public static void Enter(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetState(ElementState.Fullscreen, on: true);
        element.NodeDocument.AddToTopLayer(element);
    }

    /// <summary>"Unfullscreen an element": clears its flag and takes it out of the top layer.</summary>
    public static void Leave(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetState(ElementState.Fullscreen, on: false);
        element.NodeDocument.RemoveFromTopLayer(element);
    }
}
