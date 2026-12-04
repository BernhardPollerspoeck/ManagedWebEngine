using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core;

/// <summary>
/// The document's target element for :target (#1234, HTML "the indicated part of the document"): the first element whose id
/// is the URL's fragment, else the first a element with that name. Set when a document is shown and on every fragment
/// navigation; it carries <see cref="ElementState.Target"/>, so the style engine restyles only the old and the new target.
/// </summary>
internal static class TargetElement
{
    public static Element? Find(Document document, string id)
    {
        Element? named = null;
        foreach (var element in FormValidation.Descendants(document))
        {
            if (element.Id == id)
            {
                return element;
            }

            if (named is null && element.IsHtml && element.LocalName == "a" && element.GetAttribute("name") == id)
            {
                named = element;
            }
        }

        return named;
    }

    /// <summary>Moves the target state to the element the document's URL fragment names (none for an empty fragment).</summary>
    public static void Update(Document document)
    {
        var id = Uri.UnescapeDataString(document.Url.Fragment);
        var target = id.Length == 0 ? null : Find(document, id);
        foreach (var element in FormValidation.Descendants(document))
        {
            if (element != target && (element.State & ElementState.Target) != 0)
            {
                element.SetState(ElementState.Target, false);
            }
        }

        target?.SetState(ElementState.Target, true);
    }
}
