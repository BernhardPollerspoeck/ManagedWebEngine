namespace ManagedWebEngine.Dom;

/// <summary>The type of a node; values as in the DOM standard.</summary>
public enum NodeType : ushort
{
    Element = 1,
    Text = 3,
    CDataSection = 4,
    ProcessingInstruction = 7,
    Comment = 8,
    Document = 9,
    DocumentType = 10,
    DocumentFragment = 11,
}

/// <summary>The document's mode, set by the parser.</summary>
public enum DocumentMode : byte { NoQuirks, LimitedQuirks, Quirks }

/// <summary>Invalidation state of a node (design section 2.6).</summary>
[Flags]
public enum NodeFlags : ushort
{
    None = 0,

    /// <summary>This element's computed style must be recomputed.</summary>
    StyleDirty = 1 << 0,

    /// <summary>Some descendant has <see cref="StyleDirty"/> or <see cref="SubtreeStyleDirty"/>.</summary>
    ChildStyleDirty = 1 << 1,

    /// <summary>The whole subtree must be recomputed.</summary>
    SubtreeStyleDirty = 1 << 2,

    /// <summary>M1: set on the Document only ("layout everything").</summary>
    LayoutDirty = 1 << 3,
}

/// <summary>The namespaces of the DOM standard.</summary>
public static class Namespaces
{
    public const string Html = "http://www.w3.org/1999/xhtml";
    public const string Svg = "http://www.w3.org/2000/svg";
    public const string MathML = "http://www.w3.org/1998/Math/MathML";
    public const string XLink = "http://www.w3.org/1999/xlink";
    public const string Xml = "http://www.w3.org/XML/1998/namespace";
    public const string Xmlns = "http://www.w3.org/2000/xmlns/";
}

/// <summary>A DOM mutation error with the specification's error name, e.g. "HierarchyRequestError".</summary>
public sealed class DomException : Exception
{
    public DomException(string name, string message) : base(message) => Name = name;

    /// <summary>The DOM standard's error name.</summary>
    public string Name { get; }
}

/// <summary>
/// One listener per document (Core, later MutationObserver, inspector, accessibility tree).
/// Called synchronously after a mutation completed; it must not mutate the DOM.
/// </summary>
public interface IDomMutationListener
{
    void ChildrenChanged(Node parent, Node? addedOrNull, Node? removedOrNull, Node? previousSibling, Node? nextSibling);

    void AttributeChanged(Element element, string? namespaceUri, string localName, string? oldValue);

    void CharacterDataChanged(CharacterData node, string oldValue);
}
