using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The element geometry of CSSOM View (#1475), as Jint's: getBoundingClientRect, getClientRects, checkVisibility,
/// scrollIntoView, the client and scroll sizes and positions and scrollTo/scroll/scrollBy on Element, and the offset
/// members on HTMLElement, from the host's layout (<see cref="IScriptHost.GetElementLayout"/>, which lays the dirty part out
/// first). The rows go on Element's and HTMLElement's prototypes when those exist (the DOM core's ticket defines them).
/// </summary>
internal sealed partial class DomBindings
{
    /// <summary>Puts the geometry rows on the prototypes of Element and HTMLElement, where the realm has them.</summary>
    private void SetUpGeometry()
    {
        if (_prototypes.TryGetValue("Element", out var element))
        {
            DefineMembers(element, ElementGeometryMembers(), null);
        }

        if (_prototypes.TryGetValue("HTMLElement", out var html))
        {
            DefineMembers(html, HtmlElementGeometryMembers(), null);
        }
    }

    private ElementLayout? LayoutOf(Element element) => Host.GetElementLayout(element);

    private IEnumerable<InterfaceMember> ElementGeometryMembers() =>
    [
        new OperationMember("getBoundingClientRect", 0, (self, _) => Rect(BoundingRect(LayoutOf(This<Element>(self))?.ClientRects ?? []))),
        new OperationMember("getClientRects", 0, (self, _) => Wrap(new RectListData(
            [.. (LayoutOf(This<Element>(self))?.ClientRects ?? []).Select(rect => new RectData(rect.X, rect.Y, rect.Width, rect.Height, readOnly: false))]))),
        // checkVisibility: false without a box; with checkVisibilityCSS or visibilityProperty also for visibility other than visible.
        new OperationMember("checkVisibility", 0, (self, args) =>
        {
            var target = This<Element>(self);
            if (LayoutOf(target) is not { ClientRects.Length: > 0 })
            {
                return false;
            }

            var options = WebIdl.Dictionary(WebIdl.Arg(args, 0), "Element", "checkVisibility", "CheckVisibilityOptions");
            var checkCss = WebIdl.Boolean(WebIdl.Member(options, "checkVisibilityCSS")) || WebIdl.Boolean(WebIdl.Member(options, "visibilityProperty"));
            return !checkCss || Host.GetComputedStyle(target, null).GetValueOrDefault("visibility", "visible") == "visible";
        }),
        new OperationMember("scrollIntoView", 0, (self, args) =>
        {
            var target = This<Element>(self);
            var argument = WebIdl.Arg(args, 0);
            var alignToTop = argument is Undefined
                || (argument is JsObject options ? WebIdl.DomString(Operations.Get(options, "block")) != "end" : WebIdl.Boolean(argument));
            Host.ScrollIntoView(target, alignToTop, BehaviorOf(args));
            return Undefined.Value;
        }),
        new AttributeMember("clientTop", self => (double)(LayoutOf(This<Element>(self))?.Client.Y ?? 0)),
        new AttributeMember("clientLeft", self => (double)(LayoutOf(This<Element>(self))?.Client.X ?? 0)),
        new AttributeMember("clientWidth", self => ClientSize(This<Element>(self), width: true)),
        new AttributeMember("clientHeight", self => ClientSize(This<Element>(self), width: false)),
        new AttributeMember("scrollWidth", self => LayoutOf(This<Element>(self))?.ScrollWidth ?? 0),
        new AttributeMember("scrollHeight", self => LayoutOf(This<Element>(self))?.ScrollHeight ?? 0),
        new AttributeMember("scrollTop", self => LayoutOf(This<Element>(self))?.ScrollTop ?? 0, (self, value) =>
        {
            var target = This<Element>(self);
            Host.ScrollElement(target, LayoutOf(target)?.ScrollLeft ?? 0, Finite(Operations.ToNumber(value)));
        }),
        new AttributeMember("scrollLeft", self => LayoutOf(This<Element>(self))?.ScrollLeft ?? 0, (self, value) =>
        {
            var target = This<Element>(self);
            Host.ScrollElement(target, Finite(Operations.ToNumber(value)), LayoutOf(target)?.ScrollTop ?? 0);
        }),
        new OperationMember("scrollTo", 2, (self, args) => ScrollElement(This<Element>(self), args, relative: false)),
        new OperationMember("scroll", 2, (self, args) => ScrollElement(This<Element>(self), args, relative: false)),
        new OperationMember("scrollBy", 2, (self, args) => ScrollElement(This<Element>(self), args, relative: true)),
    ];

    private IEnumerable<InterfaceMember> HtmlElementGeometryMembers() =>
    [
        new AttributeMember("offsetParent", self => Wrap(LayoutOf(This<Element>(self))?.OffsetParent)),
        new AttributeMember("offsetLeft", self => (double)(LayoutOf(This<Element>(self))?.Offset.X ?? 0)),
        new AttributeMember("offsetTop", self => (double)(LayoutOf(This<Element>(self))?.Offset.Y ?? 0)),
        new AttributeMember("offsetWidth", self => (double)(LayoutOf(This<Element>(self))?.Offset.Width ?? 0)),
        new AttributeMember("offsetHeight", self => (double)(LayoutOf(This<Element>(self))?.Offset.Height ?? 0)),
    ];

    /// <summary>The smallest rectangle around all client rectangles; the empty rectangle without any.</summary>
    private static Rect BoundingRect(Rect[] rects)
    {
        if (rects.Length == 0)
        {
            return default;
        }

        float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
        foreach (var rect in rects)
        {
            left = Math.Min(left, rect.X);
            top = Math.Min(top, rect.Y);
            right = Math.Max(right, rect.X + rect.Width);
            bottom = Math.Max(bottom, rect.Y + rect.Height);
        }

        return new Rect(left, top, right - left, bottom - top);
    }

    /// <summary>clientWidth and clientHeight; the root element (and body in quirks mode) answers with the viewport.</summary>
    private double ClientSize(Element element, bool width)
    {
        var document = element.OwnerDocument ?? Document;
        if (element == document.DocumentElement || (element.LocalName == "body" && document.Mode == DocumentMode.Quirks && element == document.Body))
        {
            var viewport = Host.GetViewport();
            return width ? viewport.InnerWidth : viewport.InnerHeight;
        }

        var client = LayoutOf(element)?.Client ?? default;
        return width ? client.Width : client.Height;
    }

    private object ScrollElement(Element element, object[] args, bool relative)
    {
        var layout = LayoutOf(element);
        var left = layout?.ScrollLeft ?? 0;
        var top = layout?.ScrollTop ?? 0;
        var (x, y) = ScrollArguments(args, relative ? 0 : left, relative ? 0 : top);
        Host.ScrollElement(element, relative ? left + x : x, relative ? top + y : y, BehaviorOf(args), relative);
        return Undefined.Value;
    }
}
