using AngleSharp.Html.Dom;
using ManagedWebEngine.Dom;
using AsDom = AngleSharp.Dom;

namespace ManagedWebEngine.Html.AngleSharp;

/// <summary>
/// One depth-first walk over an AngleSharp tree, creating our nodes through the public DOM API. Each element is built
/// with its attributes, template content, shadow root and children while it is detached, and is then inserted into its
/// parent once (#1621): the copy of a document or a fragment inserts only its top-level nodes into a connected tree,
/// whose insertion steps (ids, scripts, frames, custom elements, mutation records) walk the subtree in tree order, as
/// inserting each node on its own did.
/// </summary>
internal sealed class DomConverter(Document document, DeclarativeShadowRoots? shadowRoots, bool scriptsAlreadyStarted)
{
    // Inside template content or a shadow root: its scripts are not marked, as the walk over the children before #1621.
    private int _hiddenDepth;

    public void CopyChildren(AsDom.INode source, Node target)
    {
        foreach (var child in source.ChildNodes)
        {
            CopyNode(child, target);
        }
    }

    public void CopyNode(AsDom.INode source, Node parent)
    {
        switch (source)
        {
            case AsDom.IElement element:
                if (shadowRoots is { FromTemplates: true } && element is IHtmlTemplateElement declarative && parent is Element host
                    && AttachDeclarative(host, element) is { } attached)
                {
                    // The fragment parser's declarative shadow root: the template's content becomes the root's children, the
                    // template itself is not inserted (HTML 13.2.6.4.4, "in head", a template start tag).
                    CopyHidden(declarative.Content, attached);
                    break;
                }

                var copy = CreateElement(element);
                if (element is IHtmlTemplateElement template && copy is TemplateElement templateCopy)
                {
                    CopyHidden(template.Content, templateCopy.Content);
                }

                if (element.ShadowRoot is { } shadow)
                {
                    _hiddenDepth++;
                    CopyShadowRoot(element, shadow, copy);
                    _hiddenDepth--;
                }

                CopyChildren(element, copy);
                parent.AppendChild(copy);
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

    private void CopyHidden(AsDom.INode source, Node target)
    {
        _hiddenDepth++;
        CopyChildren(source, target);
        _hiddenDepth--;
    }

    /// <summary>The shadow root mode of a <c>shadowrootmode</c> value (ASCII case-insensitive), null for any other value.</summary>
    internal static ShadowRootMode? ParseMode(string? value) =>
        string.Equals(value, "open", StringComparison.OrdinalIgnoreCase) ? ShadowRootMode.Open
        : string.Equals(value, "closed", StringComparison.OrdinalIgnoreCase) ? ShadowRootMode.Closed
        : null;

    private static ShadowRoot? AttachDeclarative(Element host, AsDom.IElement template) =>
        ParseMode(template.GetAttribute("shadowrootmode")) is { } mode
            ? host.AttachDeclarativeShadow(mode, template.HasAttribute("shadowrootdelegatesfocus"),
                template.HasAttribute("shadowrootclonable"), template.HasAttribute("shadowrootserializable"))
            : null;

    // AngleSharp's document parse attaches declarative shadow roots itself and drops the template; its flags come from the
    // template the parse recorded for the host. Where our DOM cannot host the root, it stays an ordinary template.
    private void CopyShadowRoot(AsDom.IElement element, AsDom.IShadowRoot shadow, Element copy)
    {
        var template = shadowRoots?.TemplateOf(element);
        var root = template is not null
            ? AttachDeclarative(copy, template)
            : copy.AttachDeclarativeShadow(shadow.Mode == AsDom.ShadowRootMode.Closed ? ShadowRootMode.Closed : ShadowRootMode.Open, false, false, false);
        if (root is not null)
        {
            CopyChildren(shadow, root);
            return;
        }

        var fallback = template is not null ? CreateElement(template) : document.CreateElement("template");
        if (template is null)
        {
            fallback.SetAttribute("shadowrootmode", shadow.Mode == AsDom.ShadowRootMode.Closed ? "closed" : "open");
        }

        // AngleSharp also makes a template the host of a template in its content: there it goes back into the content.
        (copy is TemplateElement outer ? outer.Content : (Node)copy).AppendChild(fallback);
        if (fallback is TemplateElement fallbackTemplate)
        {
            CopyChildren(shadow, fallbackTemplate.Content);
        }
    }

    private Element CreateElement(AsDom.IElement source)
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

        // Scripts of markup a script parsed never run (HTML "already started"), HTML and SVG scripts alike; those in template
        // content and shadow roots as before #1621, unmarked.
        if (scriptsAlreadyStarted && _hiddenDepth == 0 && element.LocalName == "script")
        {
            element.ScriptStarted = true;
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
