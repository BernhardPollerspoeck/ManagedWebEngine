using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>A node as Chrome's console and CDP's RemoteObject describe it, for the tool values of both engines.</summary>
public static class NodeDescription
{
    /// <summary>The node as Chrome's console names it: <c>button#send.primary</c>, <c>#document</c>, <c>#text</c>.</summary>
    public static string Of(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is not Element element)
        {
            return node.NodeName;
        }

        var text = element.LocalName;
        if (element.GetAttribute("id") is { Length: > 0 } id)
        {
            text += $"#{id}";
        }

        if (element.GetAttribute("class") is { Length: > 0 } classes)
        {
            text += string.Concat(classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(c => $".{c}"));
        }

        return text;
    }
}
