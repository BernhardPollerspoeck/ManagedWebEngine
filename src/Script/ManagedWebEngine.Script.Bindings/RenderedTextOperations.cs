using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The setters of innerText and outerText (HTML 3.2.7, #1403) that both engines' bindings call (#1571): text nodes and a
/// <c>&lt;br&gt;</c> for every line break in place of the element's children or of the element itself. The getters are the
/// rendered text the host computes from the layout (IScriptHost.GetInnerText).
/// </summary>
public static class RenderedTextOperations
{
    /// <summary>Replaces the children of <paramref name="target"/> with the rendered text fragment of <paramref name="value"/>.</summary>
    public static void SetInnerText(Element target, string value)
    {
        var fragment = RenderedTextFragment(value, target.NodeDocument);
        while (target.FirstChild is { } child)
        {
            target.RemoveChild(child);
        }

        target.AppendChild(fragment);
    }

    /// <summary>
    /// Replaces <paramref name="target"/> with the rendered text fragment of <paramref name="value"/> (an empty text node for
    /// none) and merges the text nodes at both ends with their neighbours; false, and nothing changed, when it has no parent
    /// (the bindings throw NoModificationAllowedError).
    /// </summary>
    public static bool SetOuterText(Element target, string value)
    {
        if (target.ParentNode is not { } parent)
        {
            return false;
        }

        var next = target.NextSibling;
        var previous = target.PreviousSibling;
        var fragment = RenderedTextFragment(value, target.NodeDocument);
        if (fragment.FirstChild is null)
        {
            fragment.AppendChild(target.NodeDocument.CreateTextNode(string.Empty));
        }

        parent.ReplaceChild(fragment, target);
        if (next?.PreviousSibling is Text before)
        {
            MergeWithNextText(before);
        }

        if (previous is Text text)
        {
            MergeWithNextText(text);
        }

        return true;
    }

    /// <summary>
    /// The rendered text fragment (HTML): the text between line breaks as text nodes and a <c>&lt;br&gt;</c> for every
    /// line break (LF, CR, or CR LF as one).
    /// </summary>
    private static DocumentFragment RenderedTextFragment(string input, Document document)
    {
        var fragment = document.CreateDocumentFragment();
        var start = 0;
        for (var i = 0; i <= input.Length; i++)
        {
            if (i < input.Length && input[i] is not ('\n' or '\r'))
            {
                continue;
            }

            if (i > start)
            {
                fragment.AppendChild(document.CreateTextNode(input[start..i]));
            }

            if (i < input.Length)
            {
                if (input[i] == '\r' && i + 1 < input.Length && input[i + 1] == '\n')
                {
                    i++;
                }

                fragment.AppendChild(document.CreateElement("br"));
            }

            start = i + 1;
        }

        return fragment;
    }

    /// <summary>Merge with the next text node (HTML): the data of the text node after <paramref name="node"/> joins it.</summary>
    private static void MergeWithNextText(Text node)
    {
        if (node.NextSibling is Text next)
        {
            node.AppendData(next.Data);
            next.Remove();
        }
    }
}
