using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using DomRange = ManagedWebEngine.Dom.Range;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>The script object of a Range, a StaticRange or a Selection: one object per DOM object in this realm.</summary>
internal sealed class RangeWrapper : ObjectInstance
{
    public RangeWrapper(DomBindings bindings, object value, ObjectInstance prototype) : base(bindings.Engine)
    {
        Bindings = bindings;
        Value = value;
        Prototype = prototype;
    }

    public DomBindings Bindings { get; }

    public object Value { get; }
}

/// <summary>
/// AbstractRange, Range, StaticRange and Selection (#1383), Text.splitText and Node.normalize, <c>document.createRange()</c>
/// and <c>getSelection()</c> on the window and the document: thin methods over the live ranges and the selection of the DOM.
/// </summary>
internal sealed partial class DomBindings
{
    private readonly ConditionalWeakTable<object, RangeWrapper> _rangeWrappers = new();

    private void DefineRanges()
    {
        Method(_prototypes["Text"], "splitText", 1, (t, args) => Wrap(This<Dom.Text>(t).SplitText(Offset(args, 0))));
        Method(_prototypes["Node"], "normalize", 0, (t, _) =>
        {
            This<Node>(t).Normalize();
            return JsValue.Undefined;
        });

        var abstractRange = Interface("AbstractRange", null);
        Accessor(abstractRange, "startContainer", t => Wrap(ThisRange<AbstractRange>(t).StartContainer));
        Accessor(abstractRange, "startOffset", t => ThisRange<AbstractRange>(t).StartOffset);
        Accessor(abstractRange, "endContainer", t => Wrap(ThisRange<AbstractRange>(t).EndContainer));
        Accessor(abstractRange, "endOffset", t => ThisRange<AbstractRange>(t).EndOffset);
        Accessor(abstractRange, "collapsed", t => ThisRange<AbstractRange>(t).Collapsed);

        Interface("StaticRange", "AbstractRange", (prototype, args) =>
        {
            if (args.Length == 0 || args[0] is not ObjectInstance init)
            {
                throw TypeError("Failed to construct 'StaticRange': 1 argument required, but only 0 present.");
            }

            Node Container(string name) => init.Get(name) is NodeWrapper wrapper && wrapper.Bindings == this
                ? wrapper.Node
                : throw TypeError($"Failed to construct 'StaticRange': The provided value for '{name}' is not of type 'Node'.");
            int OffsetOf(string name) => (int)Math.Min(TypeConverter.ToUint32(init.Get(name)), int.MaxValue);

            var range = new StaticRange(Container("startContainer"), OffsetOf("startOffset"), Container("endContainer"), OffsetOf("endOffset"));
            return WrapRange(range, prototype);
        });

        var range = Interface("Range", "AbstractRange", (prototype, _) => WrapRange(new DomRange(Document), prototype));
        foreach (var (name, value) in new[] { ("START_TO_START", 0), ("START_TO_END", 1), ("END_TO_END", 2), ("END_TO_START", 3) })
        {
            Constant(range, name, value);
            Constant((ObjectInstance)Engine.GetValue("Range"), name, value);
        }

        Accessor(range, "commonAncestorContainer", t => Wrap(ThisRange<DomRange>(t).CommonAncestorContainer));
        RangeMethod(range, "setStart", 2, (r, args) => r.SetStart(ToNode(args, 0, "setStart"), Offset(Required(args, 2, "setStart"), 1)));
        RangeMethod(range, "setEnd", 2, (r, args) => r.SetEnd(ToNode(args, 0, "setEnd"), Offset(Required(args, 2, "setEnd"), 1)));
        RangeMethod(range, "setStartBefore", 1, (r, args) => r.SetStartBefore(ToNode(args, 0, "setStartBefore")));
        RangeMethod(range, "setStartAfter", 1, (r, args) => r.SetStartAfter(ToNode(args, 0, "setStartAfter")));
        RangeMethod(range, "setEndBefore", 1, (r, args) => r.SetEndBefore(ToNode(args, 0, "setEndBefore")));
        RangeMethod(range, "setEndAfter", 1, (r, args) => r.SetEndAfter(ToNode(args, 0, "setEndAfter")));
        RangeMethod(range, "collapse", 0, (r, args) => r.Collapse(args.Length > 0 && TypeConverter.ToBoolean(args[0])));
        RangeMethod(range, "selectNode", 1, (r, args) => r.SelectNode(ToNode(args, 0, "selectNode")));
        RangeMethod(range, "selectNodeContents", 1, (r, args) => r.SelectNodeContents(ToNode(args, 0, "selectNodeContents")));
        Method(range, "compareBoundaryPoints", 2, (t, args) =>
        {
            var how = Required(args, 2, "compareBoundaryPoints")[0];
            var source = args[1] is RangeWrapper { Value: DomRange other } wrapper && wrapper.Bindings == this
                ? other
                : throw TypeError("Failed to execute 'compareBoundaryPoints' on 'Range': parameter 2 is not of type 'Range'.");
            // WebIDL unsigned short: modulo 2^16.
            return ThisRange<DomRange>(t).CompareBoundaryPoints((int)(TypeConverter.ToUint32(how) & 0xFFFF), source);
        });
        Method(range, "comparePoint", 2, (t, args) =>
            ThisRange<DomRange>(t).ComparePoint(ToNode(args, 0, "comparePoint"), Offset(Required(args, 2, "comparePoint"), 1)));
        Method(range, "isPointInRange", 2, (t, args) =>
            ThisRange<DomRange>(t).IsPointInRange(ToNode(args, 0, "isPointInRange"), Offset(Required(args, 2, "isPointInRange"), 1)));
        Method(range, "intersectsNode", 1, (t, args) => ThisRange<DomRange>(t).IntersectsNode(ToNode(args, 0, "intersectsNode")));
        Method(range, "cloneRange", 0, (t, _) => WrapRange(ThisRange<DomRange>(t).CloneRange()));
        RangeMethod(range, "detach", 0, (_, _) => { });
        RangeMethod(range, "deleteContents", 0, (r, _) => r.DeleteContents());
        Method(range, "extractContents", 0, (t, _) => Wrap(ThisRange<DomRange>(t).ExtractContents()));
        Method(range, "cloneContents", 0, (t, _) => Wrap(ThisRange<DomRange>(t).CloneContents()));
        RangeMethod(range, "insertNode", 1, (r, args) => r.InsertNode(ToNode(args, 0, "insertNode")));
        RangeMethod(range, "surroundContents", 1, (r, args) => r.SurroundContents(ToNode(args, 0, "surroundContents")));
        Method(range, "toString", 0, (t, _) => ThisRange<DomRange>(t).ToString());
        Method(range, "getClientRects", 0, (t, _) =>
            Engine.Call(_rectListFactory, JsValue.Undefined, [new JsArray(Engine, RangeRects(ThisRange<DomRange>(t)).Select(Rect).ToArray())]));
        Method(range, "getBoundingClientRect", 0, (t, _) =>
        {
            var rects = RangeRects(ThisRange<DomRange>(t));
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
        });
        Method(range, "createContextualFragment", 1, (t, args) =>
        {
            var target = ThisRange<DomRange>(t);
            var markup = Text(args, 0, "createContextualFragment");
            var start = target.StartContainer;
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

            return Wrap(HostOf(start).ParseFragment(markup, element));
        });

        var selection = Interface("Selection", null);
        Accessor(selection, "anchorNode", t => Wrap(ThisSelection(t).AnchorNode));
        Accessor(selection, "anchorOffset", t => ThisSelection(t).AnchorOffset);
        Accessor(selection, "focusNode", t => Wrap(ThisSelection(t).FocusNode));
        Accessor(selection, "focusOffset", t => ThisSelection(t).FocusOffset);
        Accessor(selection, "isCollapsed", t => ThisSelection(t).IsCollapsed);
        Accessor(selection, "rangeCount", t => ThisSelection(t).RangeCount);
        Accessor(selection, "type", t => ThisSelection(t).Type);
        Accessor(selection, "direction", t => ThisSelection(t).Direction switch
        {
            SelectionDirection.Forward => "forward",
            SelectionDirection.Backward => "backward",
            _ => "none",
        });
        Method(selection, "getRangeAt", 1, (t, args) => WrapRange(ThisSelection(t).GetRangeAt(Offset(Required(args, 1, "getRangeAt"), 0))));
        SelectionMethod(selection, "addRange", 1, (s, args) => s.AddRange(args.Length > 0 && args[0] is RangeWrapper { Value: DomRange added } wrapper
            && wrapper.Bindings == this
            ? added
            : throw TypeError("Failed to execute 'addRange' on 'Selection': parameter 1 is not of type 'Range'.")));
        SelectionMethod(selection, "removeRange", 1, (s, args) => s.RemoveRange(args.Length > 0 && args[0] is RangeWrapper { Value: DomRange removed } wrapper
            && wrapper.Bindings == this
            ? removed
            : throw TypeError("Failed to execute 'removeRange' on 'Selection': parameter 1 is not of type 'Range'.")));
        SelectionMethod(selection, "removeAllRanges", 0, (s, _) => s.RemoveAllRanges());
        SelectionMethod(selection, "empty", 0, (s, _) => s.RemoveAllRanges());
        SelectionMethod(selection, "collapse", 1, (s, args) => s.Collapse(ToNullableNode(Required(args, 1, "collapse"), 0, "collapse"), Offset(args, 1)));
        SelectionMethod(selection, "setPosition", 1, (s, args) => s.Collapse(ToNullableNode(Required(args, 1, "setPosition"), 0, "setPosition"), Offset(args, 1)));
        SelectionMethod(selection, "collapseToStart", 0, (s, _) => s.CollapseToStart());
        SelectionMethod(selection, "collapseToEnd", 0, (s, _) => s.CollapseToEnd());
        SelectionMethod(selection, "extend", 1, (s, args) => s.Extend(ToNode(args, 0, "extend"), Offset(args, 1)));
        SelectionMethod(selection, "setBaseAndExtent", 4, (s, args) =>
        {
            Required(args, 4, "setBaseAndExtent");
            s.SetBaseAndExtent(ToNode(args, 0, "setBaseAndExtent"), Offset(args, 1), ToNode(args, 2, "setBaseAndExtent"), Offset(args, 3));
        });
        SelectionMethod(selection, "selectAllChildren", 1, (s, args) => s.SelectAllChildren(ToNode(args, 0, "selectAllChildren")));
        SelectionMethod(selection, "deleteFromDocument", 0, (s, _) => s.DeleteFromDocument());
        Method(selection, "containsNode", 1, (t, args) =>
            ThisSelection(t).ContainsNode(ToNode(args, 0, "containsNode"), args.Length > 1 && TypeConverter.ToBoolean(args[1])));
        Method(selection, "toString", 0, (t, _) => ThisSelection(t).ToString());
        // Basic: the selection's range as a static range, without rescoping into shadow roots.
        Method(selection, "getComposedRanges", 0, (t, _) =>
        {
            var ranges = ThisSelection(t).Range is { } current
                ? new JsValue[] { WrapRange(new StaticRange(current.StartContainer, current.StartOffset, current.EndContainer, current.EndOffset)) }
                : [];
            return new JsArray(Engine, ranges);
        });

        var document = _prototypes["Document"];
        Method(document, "createRange", 0, (t, _) => WrapRange(new DomRange(This<Document>(t))));
        Method(document, "getSelection", 0, (t, _) => WrapSelection(This<Document>(t)));
        Engine.Global.DefineOwnProperty("getSelection", new PropertyDescriptor(
            new ClrFunction(Engine, "getSelection", (_, _) => Guard(() => WrapSelection(Document))),
            writable: true, enumerable: true, configurable: true));
    }

    private JsValue WrapSelection(Document document) => document.DefaultView is null && document != Document
        ? JsValue.Null
        : _rangeWrappers.GetValue(document.Selection, value => new RangeWrapper(this, value, _prototypes["Selection"]));

    private RangeWrapper WrapRange(AbstractRange range, ObjectInstance? prototype = null) =>
        _rangeWrappers.GetValue(range, value => new RangeWrapper(this, value,
            prototype ?? _prototypes[value is StaticRange ? "StaticRange" : "Range"]));

    private IReadOnlyList<Rect> RangeRects(DomRange range)
    {
        // CSSOM View: the border boxes of the elements the range contains whose parent it does not contain, and the
        // selected part of every text node.
        var rects = new List<Rect>();
        var root = range.CommonAncestorContainer;
        for (var node = root.FirstChild; node is not null; node = DomRange.Following(node, root))
        {
            if (node is Element element && range.Contains(element) && (element.ParentNode is not { } parent || !range.Contains(parent)))
            {
                rects.AddRange(LayoutOf(element)?.ClientRects ?? []);
            }
        }

        rects.AddRange(HostOf(range.StartContainer).GetRangeTextRects(range));
        return rects;
    }

    private void RangeMethod(ObjectInstance target, string name, int length, Action<DomRange, JsValue[]> body) =>
        Method(target, name, length, (t, args) =>
        {
            body(ThisRange<DomRange>(t), args);
            return JsValue.Undefined;
        });

    private void SelectionMethod(ObjectInstance target, string name, int length, Action<Selection, JsValue[]> body) =>
        Method(target, name, length, (t, args) =>
        {
            body(ThisSelection(t), args);
            return JsValue.Undefined;
        });

    private T ThisRange<T>(JsValue thisObject)
        where T : AbstractRange =>
        thisObject is RangeWrapper { Value: T range } wrapper && wrapper.Bindings == this ? range : throw TypeError("Illegal invocation");

    private Selection ThisSelection(JsValue thisObject) =>
        thisObject is RangeWrapper { Value: Selection selection } wrapper && wrapper.Bindings == this
            ? selection
            : throw TypeError("Illegal invocation");

    /// <summary>The arguments, after checking that at least <paramref name="count"/> are present (WebIDL: a TypeError).</summary>
    private JsValue[] Required(JsValue[] args, int count, string method) =>
        args.Length >= count
            ? args
            : throw TypeError($"Failed to execute '{method}': {count} argument(s) required, but only {args.Length} present.");
}
