using Jint;
using Jint.Native;
using Jint.Native.Object;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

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
            MarkupOperations.ReplaceChildren(target, Host.ParseFragment(NullToEmpty(value), target));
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
            var contextElement = MarkupOperations.InsertAdjacentHtmlContext(target, where)
                ?? throw DomError("NoModificationAllowedError", "Failed to execute 'insertAdjacentHTML': the element has no parent element.");
            MarkupOperations.InsertAdjacent(target, where, Host.ParseFragment(markup, contextElement));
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

            return Wrap(MarkupOperations.InsertAdjacent(target, where, inserted));
        });
        Method(element, "insertAdjacentText", 2, (t, args) =>
        {
            var target = This<Element>(t);
            var where = Position(Text(args, 0, "insertAdjacentText"), "insertAdjacentText");
            MarkupOperations.InsertAdjacent(target, where, target.NodeDocument.CreateTextNode(Text(args, 1, "insertAdjacentText")));
            return JsValue.Undefined;
        });
    }

    /// <summary>The position of the insertAdjacent methods, ASCII case-insensitive; anything else is a SyntaxError.</summary>
    private string Position(string where, string method) =>
        MarkupOperations.Position(where) ?? throw DomError("SyntaxError", MarkupOperations.PositionError(method, where));
}
