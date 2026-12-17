namespace ManagedWebEngine.Dom;

/// <summary>The states of the contenteditable attribute (HTML 6.8.1): an invalid or missing value inherits.</summary>
public enum ContentEditableState
{
    Inherit,
    True,
    False,
    PlaintextOnly,
}

/// <summary>
/// contenteditable (HTML 6.8.1, #1385): the attribute's state, the <c>contentEditable</c> and <c>isContentEditable</c>
/// members, and the editing host of a node: the outermost element of the chain of editable ancestors, where
/// contenteditable=false cuts the chain (a non-editable island inside a host).
/// </summary>
public static class ContentEditable
{
    /// <summary>The state of <paramref name="element"/>'s own contenteditable attribute.</summary>
    public static ContentEditableState StateOf(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (!element.IsHtml || element.GetAttribute(AttributeNames.Contenteditable) is not { } value)
        {
            return ContentEditableState.Inherit;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "" or "true" => ContentEditableState.True,
            "false" => ContentEditableState.False,
            "plaintext-only" => ContentEditableState.PlaintextOnly,
            _ => ContentEditableState.Inherit,
        };
    }

    /// <summary>The <c>contentEditable</c> getter: "true", "false", "plaintext-only" or "inherit".</summary>
    public static string Get(Element element) => StateOf(element) switch
    {
        ContentEditableState.True => "true",
        ContentEditableState.False => "false",
        ContentEditableState.PlaintextOnly => "plaintext-only",
        _ => "inherit",
    };

    /// <summary>
    /// The <c>contentEditable</c> setter: "inherit" removes the attribute, "true", "false" and "plaintext-only" (any case) set
    /// it; false for any other value (the binding throws a SyntaxError then).
    /// </summary>
    public static bool TrySet(Element element, string value)
    {
        ArgumentNullException.ThrowIfNull(element);
        var lower = value.ToLowerInvariant();
        switch (lower)
        {
            case "inherit":
                element.RemoveAttribute(AttributeNames.Contenteditable);
                return true;
            case "true" or "false" or "plaintext-only":
                element.SetAttribute(AttributeNames.Contenteditable, lower);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// The editing host of <paramref name="node"/> (the node itself if it is one); null if the node is not editable. Inert
    /// content is not checked here: the engine refuses to edit it (Core), as it refuses focus and selection there.
    /// </summary>
    public static Element? EditingHostOf(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.OwnerDocument is { DesignMode: true } designed && (designed.Body ?? designed.DocumentElement) is { } root
            && (node == root || root.Contains(node)))
        {
            // designMode (#1421): the body is the editing host of everything in it, except a text control's own content.
            for (var current = node as Element ?? node.ParentElement; current is not null && current != root; current = current.ParentElement)
            {
                if (FormValidation.IsTextControl(current))
                {
                    return null;
                }
            }

            return root;
        }

        Element? host = null;
        for (var current = node as Element ?? node.ParentElement; current is not null; current = current.ParentElement)
        {
            if (FormValidation.IsTextControl(current))
            {
                // Inside a text control's own content nothing is rich-text editable.
                return null;
            }

            switch (StateOf(current))
            {
                case ContentEditableState.True or ContentEditableState.PlaintextOnly:
                    host = current;
                    break;
                case ContentEditableState.False:
                    return host;
            }
        }

        return host;
    }

    /// <summary><c>isContentEditable</c>: the element is an editing host or editable.</summary>
    public static bool IsContentEditable(Element element) => EditingHostOf(element) is not null;

    /// <summary>Whether <paramref name="element"/> is an editing host itself.</summary>
    public static bool IsEditingHost(Element element) => EditingHostOf(element) == element;

    /// <summary>Whether the editing host takes plain text only (contenteditable=plaintext-only).</summary>
    public static bool IsPlaintextOnly(Element host) => StateOf(host) == ContentEditableState.PlaintextOnly;
}

/// <summary>
/// What paint draws of the focused editing host (#1385): the caret at a DOM position (in a text node, or at the start of an
/// element without text) while it is visible, and the IME composition's underline in a text node. Set by the engine.
/// </summary>
public sealed record EditingMarks(Node? CaretNode, int CaretOffset, bool CaretVisible, Node? CompositionNode = null,
    int CompositionStart = 0, int CompositionEnd = 0);
