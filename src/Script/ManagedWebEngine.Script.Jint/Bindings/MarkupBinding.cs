using Jint;
using Jint.Native;
using Jint.Native.Object;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// HTML as a string on Element: innerHTML and outerHTML (get and set), insertAdjacentHTML, insertAdjacentElement and
/// insertAdjacentText. Parsing and serialization are the script host's (<see cref="IScriptHost.ParseFragment"/>,
/// <see cref="IScriptHost.SerializeNode"/>); scripts inserted this way never run, as Core runs only the scripts of the parse.
/// </summary>
internal sealed partial class DomBindings
{
    private void DefineMarkup(ObjectInstance element)
    {
        Accessor(element, "innerHTML", t => Host.SerializeNode(This<Element>(t), includeNode: false), (t, value) =>
        {
            var target = This<Element>(t);
            var fragment = Host.ParseFragment(NullToEmpty(value), target);
            Node parent = target is TemplateElement template ? template.Content : target;
            while (parent.FirstChild is { } child)
            {
                parent.RemoveChild(child);
            }

            parent.AppendChild(fragment);
        });
        Accessor(element, "outerHTML", t => Host.SerializeNode(This<Element>(t), includeNode: true), (t, value) =>
        {
            var target = This<Element>(t);
            switch (target.ParentNode)
            {
                case null:
                    return;
                case Dom.Document:
                    throw DomError("NoModificationAllowedError", "Failed to set 'outerHTML': the element's parent is a document.");
                case var parent:
                    var context = parent as Element ?? target.NodeDocument.CreateElement("body");
                    parent.ReplaceChild(Host.ParseFragment(NullToEmpty(value), context), target);
                    return;
            }
        });
        Method(element, "insertAdjacentHTML", 2, (t, args) =>
        {
            var target = This<Element>(t);
            var where = Position(Text(args, 0, "insertAdjacentHTML"), "insertAdjacentHTML");
            var markup = Text(args, 1, "insertAdjacentHTML");
            Node? context = where is "beforebegin" or "afterend" ? target.ParentNode : target;
            if (context is null or Dom.Document)
            {
                throw DomError("NoModificationAllowedError", "Failed to execute 'insertAdjacentHTML': the element has no parent element.");
            }

            if (context is not Element contextElement
                || (contextElement.IsHtml && contextElement.LocalName == "html"
                    && string.Equals(contextElement.NodeDocument.ContentType, "text/html", StringComparison.Ordinal)))
            {
                contextElement = target.NodeDocument.CreateElement("body");
            }

            InsertAdjacent(target, where, Host.ParseFragment(markup, contextElement));
            return JsValue.Undefined;
        });
        Method(element, "insertAdjacentElement", 2, (t, args) =>
        {
            var target = This<Element>(t);
            var where = Position(Text(args, 0, "insertAdjacentElement"), "insertAdjacentElement");
            if (ToNode(args, 1, "insertAdjacentElement") is not Element inserted)
            {
                throw TypeError("Failed to execute 'insertAdjacentElement': parameter 2 is not of type 'Element'.");
            }

            return Wrap(InsertAdjacent(target, where, inserted));
        });
        Method(element, "insertAdjacentText", 2, (t, args) =>
        {
            var target = This<Element>(t);
            var where = Position(Text(args, 0, "insertAdjacentText"), "insertAdjacentText");
            InsertAdjacent(target, where, target.NodeDocument.CreateTextNode(Text(args, 1, "insertAdjacentText")));
            return JsValue.Undefined;
        });
    }

    /// <summary>The position of the insertAdjacent methods, ASCII case-insensitive; anything else is a SyntaxError.</summary>
    private string Position(string where, string method) => where.ToLowerInvariant() switch
    {
        "beforebegin" => "beforebegin",
        "afterbegin" => "afterbegin",
        "beforeend" => "beforeend",
        "afterend" => "afterend",
        _ => throw DomError("SyntaxError",
            $"Failed to execute '{method}': the value provided ('{where}') is not one of 'beforeBegin', 'afterBegin', 'beforeEnd', or 'afterEnd'."),
    };

    /// <summary>The DOM standard's "insert adjacent": the inserted node, or null before or after an element without a parent.</summary>
    private static Node? InsertAdjacent(Element target, string where, Node node)
    {
        switch (where)
        {
            case "beforebegin":
                return target.ParentNode?.InsertBefore(node, target);
            case "afterbegin":
                return target.InsertBefore(node, target.FirstChild);
            case "beforeend":
                return target.AppendChild(node);
            default:
                return target.ParentNode?.InsertBefore(node, target.NextSibling);
        }
    }
}
