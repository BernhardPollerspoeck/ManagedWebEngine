using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using DomRange = ManagedWebEngine.Dom.Range;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// AbstractRange, Range, StaticRange and Selection (#1496, as Jint's of #1383), <c>document.createRange()</c> and
/// <c>getSelection()</c> on the window and the document: thin rows over the live ranges and the selection of the DOM.
/// </summary>
internal sealed partial class DomBindings
{
    private IEnumerable<InterfaceDefinition> RangeInterfaces() =>
    [
        new("AbstractRange", null, 0, null,
        [
            new AttributeMember("startContainer", self => Wrap(This<AbstractRange>(self).StartContainer)),
            new AttributeMember("startOffset", self => (double)This<AbstractRange>(self).StartOffset),
            new AttributeMember("endContainer", self => Wrap(This<AbstractRange>(self).EndContainer)),
            new AttributeMember("endOffset", self => (double)This<AbstractRange>(self).EndOffset),
            new AttributeMember("collapsed", self => This<AbstractRange>(self).Collapsed),
        ]),
        new("StaticRange", "AbstractRange", 1, args =>
        {
            WebIdl.RequireConstruct(args, 1, "StaticRange");
            var init = WebIdl.Dictionary(args[0], "StaticRange", "constructor", "StaticRangeInit")
                ?? throw Operations.TypeError("Failed to construct 'StaticRange': 1 argument required, but only 0 present.");

            Node Container(string name) => WebIdl.Member(init, name) is HostObject { Target: Node node } wrapper && wrapper.Bindings == this
                ? node
                : throw Operations.TypeError($"Failed to construct 'StaticRange': The provided value for '{name}' is not of type 'Node'.");
            int OffsetOf(string name) => ClampOffset(WebIdl.Member(init, name));

            return new StaticRange(Container("startContainer"), OffsetOf("startOffset"), Container("endContainer"), OffsetOf("endOffset"));
        }, []),
        new("Range", "AbstractRange", 0, _ => new DomRange(Document), RangeMembers()),
        new("Selection", null, 0, null, SelectionMembers()),
    ];

    private IReadOnlyList<InterfaceMember> RangeMembers() =>
    [
        new ConstantMember("START_TO_START", 0),
        new ConstantMember("START_TO_END", 1),
        new ConstantMember("END_TO_END", 2),
        new ConstantMember("END_TO_START", 3),
        new AttributeMember("commonAncestorContainer", self => Wrap(This<DomRange>(self).CommonAncestorContainer)),
        RangeOperation("setStart", 2, (r, args) => r.SetStart(NodeArg(args, 0, "Range", "setStart"), ClampOffset(args[1]))),
        RangeOperation("setEnd", 2, (r, args) => r.SetEnd(NodeArg(args, 0, "Range", "setEnd"), ClampOffset(args[1]))),
        RangeOperation("setStartBefore", 1, (r, args) => r.SetStartBefore(NodeArg(args, 0, "Range", "setStartBefore"))),
        RangeOperation("setStartAfter", 1, (r, args) => r.SetStartAfter(NodeArg(args, 0, "Range", "setStartAfter"))),
        RangeOperation("setEndBefore", 1, (r, args) => r.SetEndBefore(NodeArg(args, 0, "Range", "setEndBefore"))),
        RangeOperation("setEndAfter", 1, (r, args) => r.SetEndAfter(NodeArg(args, 0, "Range", "setEndAfter"))),
        RangeOperation("collapse", 0, (r, args) => r.Collapse(WebIdl.Boolean(WebIdl.Arg(args, 0)))),
        RangeOperation("selectNode", 1, (r, args) => r.SelectNode(NodeArg(args, 0, "Range", "selectNode"))),
        RangeOperation("selectNodeContents", 1, (r, args) => r.SelectNodeContents(NodeArg(args, 0, "Range", "selectNodeContents"))),
        new OperationMember("compareBoundaryPoints", 2, (self, args) =>
        {
            var range = This<DomRange>(self);
            WebIdl.Require(args, 2, "Range", "compareBoundaryPoints");
            var source = args[1] is HostObject { Target: DomRange other } wrapper && wrapper.Bindings == this
                ? other
                : throw Operations.TypeError("Failed to execute 'compareBoundaryPoints' on 'Range': parameter 2 is not of type 'Range'.");
            // WebIDL unsigned short: modulo 2^16.
            return (double)range.CompareBoundaryPoints((int)(UnsignedLong(args[0]) & 0xFFFF), source);
        }),
        new OperationMember("comparePoint", 2, (self, args) =>
        {
            var range = This<DomRange>(self);
            WebIdl.Require(args, 2, "Range", "comparePoint");
            return (double)range.ComparePoint(NodeArg(args, 0, "Range", "comparePoint"), ClampOffset(args[1]));
        }),
        new OperationMember("isPointInRange", 2, (self, args) =>
        {
            var range = This<DomRange>(self);
            WebIdl.Require(args, 2, "Range", "isPointInRange");
            return range.IsPointInRange(NodeArg(args, 0, "Range", "isPointInRange"), ClampOffset(args[1]));
        }),
        new OperationMember("intersectsNode", 1, (self, args) =>
            This<DomRange>(self).IntersectsNode(NodeArg(args, 0, "Range", "intersectsNode"))),
        new OperationMember("cloneRange", 0, (self, _) => Wrap(This<DomRange>(self).CloneRange())),
        RangeOperation("detach", 0, (_, _) => { }),
        RangeOperation("deleteContents", 0, (r, _) => r.DeleteContents()),
        new OperationMember("extractContents", 0, (self, _) => Wrap(This<DomRange>(self).ExtractContents())),
        new OperationMember("cloneContents", 0, (self, _) => Wrap(This<DomRange>(self).CloneContents())),
        RangeOperation("insertNode", 1, (r, args) => r.InsertNode(NodeArg(args, 0, "Range", "insertNode"))),
        RangeOperation("surroundContents", 1, (r, args) => r.SurroundContents(NodeArg(args, 0, "Range", "surroundContents"))),
        new OperationMember("toString", 0, (self, _) => This<DomRange>(self).ToString()),
        new OperationMember("getClientRects", 0, (self, _) => Wrap(new RectListData(
            [.. RangeRects(This<DomRange>(self)).Select(rect => new RectData(rect.X, rect.Y, rect.Width, rect.Height, readOnly: false))]))),
        new OperationMember("getBoundingClientRect", 0, (self, _) =>
        {
            var rects = RangeRects(This<DomRange>(self));
            var filled = rects.Where(rect => rect.Width > 0 || rect.Height > 0).ToList();
            if (filled.Count == 0)
            {
                return Rect(rects.Count > 0 ? rects[0] : default);
            }

            var left = filled.Min(rect => rect.X);
            var top = filled.Min(rect => rect.Y);
            var right = filled.Max(rect => rect.X + rect.Width);
            var bottom = filled.Max(rect => rect.Y + rect.Height);
            return Rect(new Rect(left, top, right - left, bottom - top));
        }),
        new OperationMember("createContextualFragment", 1, (self, args) =>
        {
            var range = This<DomRange>(self);
            WebIdl.Require(args, 1, "Range", "createContextualFragment");
            var markup = WebIdl.DomString(args[0]);
            var start = range.StartContainer;
            var element = start switch
            {
                Element startElement => startElement,
                Dom.Text or Comment => start.ParentElement,
                _ => null,
            };
            var document = start.NodeDocument;
            if (element is null || (document.ContentType == "text/html" && element is { IsHtml: true, LocalName: "html" }))
            {
                element = document.CreateElement("body");
            }

            return Wrap(Host.ParseFragment(markup, element));
        }),
    ];

    private IReadOnlyList<InterfaceMember> SelectionMembers() =>
    [
        new AttributeMember("anchorNode", self => Wrap(This<Selection>(self).AnchorNode)),
        new AttributeMember("anchorOffset", self => (double)This<Selection>(self).AnchorOffset),
        new AttributeMember("focusNode", self => Wrap(This<Selection>(self).FocusNode)),
        new AttributeMember("focusOffset", self => (double)This<Selection>(self).FocusOffset),
        new AttributeMember("isCollapsed", self => This<Selection>(self).IsCollapsed),
        new AttributeMember("rangeCount", self => (double)This<Selection>(self).RangeCount),
        new AttributeMember("type", self => This<Selection>(self).Type),
        new AttributeMember("direction", self => This<Selection>(self).Direction switch
        {
            SelectionDirection.Forward => "forward",
            SelectionDirection.Backward => "backward",
            _ => "none",
        }),
        new OperationMember("getRangeAt", 1, (self, args) =>
        {
            var selection = This<Selection>(self);
            WebIdl.Require(args, 1, "Selection", "getRangeAt");
            return Wrap(selection.GetRangeAt(ClampOffset(args[0])));
        }),
        SelectionOperation("addRange", 1, (s, args) => s.AddRange(RangeArg(args, "addRange"))),
        SelectionOperation("removeRange", 1, (s, args) => s.RemoveRange(RangeArg(args, "removeRange"))),
        SelectionOperation("removeAllRanges", 0, (s, _) => s.RemoveAllRanges()),
        SelectionOperation("empty", 0, (s, _) => s.RemoveAllRanges()),
        SelectionOperation("collapse", 1, (s, args) => s.Collapse(NullableNodeArg(args, 0, "Selection", "collapse"), ClampOffset(WebIdl.Arg(args, 1)))),
        SelectionOperation("setPosition", 1, (s, args) => s.Collapse(NullableNodeArg(args, 0, "Selection", "setPosition"), ClampOffset(WebIdl.Arg(args, 1)))),
        SelectionOperation("collapseToStart", 0, (s, _) => s.CollapseToStart()),
        SelectionOperation("collapseToEnd", 0, (s, _) => s.CollapseToEnd()),
        SelectionOperation("extend", 1, (s, args) => s.Extend(NodeArg(args, 0, "Selection", "extend"), ClampOffset(WebIdl.Arg(args, 1)))),
        SelectionOperation("setBaseAndExtent", 4, (s, args) =>
        {
            WebIdl.Require(args, 4, "Selection", "setBaseAndExtent");
            s.SetBaseAndExtent(NodeArg(args, 0, "Selection", "setBaseAndExtent"), ClampOffset(args[1]),
                NodeArg(args, 2, "Selection", "setBaseAndExtent"), ClampOffset(args[3]));
        }),
        SelectionOperation("selectAllChildren", 1, (s, args) => s.SelectAllChildren(NodeArg(args, 0, "Selection", "selectAllChildren"))),
        SelectionOperation("deleteFromDocument", 0, (s, _) => s.DeleteFromDocument()),
        new OperationMember("containsNode", 1, (self, args) =>
            This<Selection>(self).ContainsNode(NodeArg(args, 0, "Selection", "containsNode"), WebIdl.Boolean(WebIdl.Arg(args, 1)))),
        new OperationMember("toString", 0, (self, _) => This<Selection>(self).ToString()),
        // Basic: the selection's range as a static range, without rescoping into shadow roots.
        new OperationMember("getComposedRanges", 0, (self, _) =>
        {
            var array = new JsArray(Realm.ArrayPrototype);
            if (This<Selection>(self).Range is { } current)
            {
                array.Items.Add(Wrap(new StaticRange(current.StartContainer, current.StartOffset, current.EndContainer, current.EndOffset)));
            }

            return array;
        }),
    ];

    /// <summary>Puts createRange and getSelection on Document's prototype and getSelection on the global object.</summary>
    private void SetUpRanges()
    {
        DefineMembers(_prototypes["Document"],
        [
            new OperationMember("createRange", 0, (self, _) => Wrap(new DomRange(This<Document>(self)))),
            new OperationMember("getSelection", 0, (self, _) => SelectionOf(This<Document>(self))),
        ], null);
        Realm.GlobalObject.DefineOwn("getSelection", new PropertySlot(
            new NativeFunction(Realm, "getSelection", 0, (_, _) => Guard(() => SelectionOf(Document))), PropertyFlags.All));
    }

    /// <summary>A document's selection; null for a document without a browsing context other than the realm's.</summary>
    private object SelectionOf(Document document) =>
        document.DefaultView is null && document != Document ? null! : Wrap(document.Selection);

    private DomRange RangeArg(object[] args, string operation)
    {
        WebIdl.Require(args, 1, "Selection", operation);
        return args[0] is HostObject { Target: DomRange range } wrapper && wrapper.Bindings == this
            ? range
            : throw Operations.TypeError($"Failed to execute '{operation}' on 'Selection': parameter 1 is not of type 'Range'.");
    }

    /// <summary>
    /// CSSOM View: the border boxes of the elements the range contains whose parent it does not contain, and the selected
    /// part of every text node.
    /// </summary>
    private List<Rect> RangeRects(DomRange range)
    {
        var rects = new List<Rect>();
        var root = range.CommonAncestorContainer;
        for (var node = root.FirstChild; node is not null; node = DomRange.Following(node, root))
        {
            if (node is Element element && range.Contains(element) && (element.ParentNode is not { } parent || !range.Contains(parent)))
            {
                rects.AddRange(LayoutOf(element)?.ClientRects ?? []);
            }
        }

        rects.AddRange(Host.GetRangeTextRects(range));
        return rects;
    }

    private OperationMember RangeOperation(string name, int length, Action<DomRange, object[]> body) =>
        new(name, length, (self, args) =>
        {
            var range = This<DomRange>(self);
            WebIdl.Require(args, length, "Range", name);
            body(range, args);
            return Undefined.Value;
        });

    private OperationMember SelectionOperation(string name, int length, Action<Selection, object[]> body) =>
        new(name, length, (self, args) =>
        {
            var selection = This<Selection>(self);
            WebIdl.Require(args, length, "Selection", name);
            body(selection, args);
            return Undefined.Value;
        });
}
