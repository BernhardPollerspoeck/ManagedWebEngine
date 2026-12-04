using AngleSharp.Html.Dom;
using ManagedWebEngine.Dom;
using AsDom = AngleSharp.Dom;

namespace ManagedWebEngine.Html.AngleSharp;

/// <summary>One depth-first walk over an AngleSharp tree, creating our nodes through the public DOM API.</summary>
internal static class DomConverter
{
    public static void CopyChildren(AsDom.INode source, Node target)
    {
        var document = target as Document ?? target.NodeDocument;
        foreach (var child in source.ChildNodes)
        {
            CopyNode(child, target, document);
        }
    }

    public static void CopyNode(AsDom.INode source, Node parent, Document document)
    {
        switch (source)
        {
            case AsDom.IElement element:
                var copy = CreateElement(element, document);
                parent.AppendChild(copy);
                if (element is IHtmlTemplateElement template && copy is TemplateElement templateCopy)
                {
                    CopyChildren(template.Content, templateCopy.Content);
                }

                CopyChildren(element, copy);
                break;
            case AsDom.IText text:
                parent.AppendChild(document.CreateTextNode(text.Data));
                break;
            case AsDom.IComment comment:
                parent.AppendChild(document.CreateComment(comment.Data));
                break;
            case AsDom.IDocumentType doctype:
                parent.AppendChild(document.CreateDocumentType(
                    doctype.Name ?? string.Empty, doctype.PublicIdentifier ?? string.Empty, doctype.SystemIdentifier ?? string.Empty));
                break;
        }
    }

    private static Element CreateElement(AsDom.IElement source, Document document)
    {
        var ns = source.NamespaceUri;
        Element element;
        if (string.IsNullOrEmpty(ns) || ns == Namespaces.Html)
        {
            // HTML elements from the parser: the whole tag name is the local name, no prefix (also for "a:b").
            element = document.CreateElement(source.LocalName);
            // The is value of a customized built-in element (HTML 13.2.6.1): the element stays undefined until it is upgraded.
            if (source.GetAttribute("is") is { } isValue)
            {
                element.IsValue = isValue;
            }
        }
        else
        {
            try
            {
                element = document.CreateElementNS(ns, source.Prefix is null ? source.LocalName : source.Prefix + ":" + source.LocalName);
            }
            catch (DomException)
            {
                // A foreign tag name the DOM's name rules reject (e.g. "a:" in SVG); never throw on markup.
                element = document.CreateElementNS(ns, "_");
            }
        }

        element.SourceLine = source.SourceReference?.Position.Line ?? 0;
        foreach (var attribute in source.Attributes)
        {
            try
            {
                if (string.IsNullOrEmpty(attribute.NamespaceUri))
                {
                    // Without a namespace the whole attribute name is the local name (e.g. "xlink:href" on an HTML element).
                    element.SetAttribute(attribute.LocalName, attribute.Value);
                }
                else
                {
                    element.SetAttributeNS(attribute.NamespaceUri, attribute.Name, attribute.Value);
                }
            }
            catch (DomException)
            {
                // The tokenizer accepts attribute names the DOM rejects (e.g. "=" or "/"); they are dropped.
            }
        }

        return element;
    }
}
