using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The host's context menu (#1296): after a <c>contextmenu</c> event the page did not cancel (a right click, Shift+F10 or the
/// context menu key), the page tells the host what is under it (<see cref="ContextMenuRequested"/>); the host draws the menu.
/// "Save image as" comes back as <see cref="Host.DownloadUrl"/>, "Inspect" as <see cref="Host.InspectNode"/>.
/// </summary>
internal sealed partial class Page
{
    /// <summary>
    /// Shift+F10 or the context menu key: <c>contextmenu</c> at the focused element (else the body) of
    /// <paramref name="context"/>, at its top-left corner; true if the key was one of them.
    /// </summary>
    private bool ContextMenuKey(BrowsingContext context, KeyInput key)
    {
        if (key.Action != KeyAction.Down
            || !(key is { Key: "ContextMenu", Modifiers: Modifiers.None } or { Key: "F10", Modifiers: Modifiers.Shift }))
        {
            return false;
        }

        var target = context.Input.Focused ?? Body(context.Document) ?? context.Document?.DocumentElement;
        var corner = default(Point);
        if (InspectorData.BoxModel(_id, 0, 0, target, context.Fragments) is { Found: true, Border: var box }
            && ViewportOrigin(context) is { } origin)
        {
            corner = new Point((origin.X + box.X - context.Scroll.X) * DeviceScale,
                (origin.Y + box.Y - context.Scroll.Y) * DeviceScale);
        }

        var input = new PointerInput(_id, PointerAction.Up, (float)corner.X, (float)corner.Y, MouseButton.Right, MouseButtons.None,
            key.Modifiers, key.TimestampMs);
        if (FireMouse(context, target, "contextmenu", input))
        {
            RequestContextMenu(context, target, input.X, input.Y);
        }

        return true;
    }

    /// <summary>
    /// Reports what is at <paramref name="target"/> in <paramref name="context"/> to the host: the link around it, the media
    /// it is, the selection, whether it is an editable text field, the URLs and the node of the top-level document.
    /// </summary>
    private void RequestContextMenu(BrowsingContext context, Element? target, float deviceX, float deviceY)
    {
        var baseUrl = context.BaseUrl;
        var link = LinkElement(target);
        var linkUrl = link is not null && baseUrl is not null ? ResolveLink(link, baseUrl) : null;
        var linkText = link is null ? null
            : link.LocalName == HtmlNames.Area ? link.GetAttribute("alt") ?? string.Empty
            : string.Join(' ', (link.TextContent ?? string.Empty).Split((char[])[' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries));

        var (mediaUrl, mediaKind) = MediaOf(context, target, baseUrl);

        // A mutable text field, or anything inside an editing host (contenteditable, #1385).
        var editable = target is { IsHtml: true } field && TextFields.IsTextControl(field) && TextFields.IsMutable(field)
            || target is not null && ContentEditable.EditingHostOf(target) is { } host && !Document.IsInert(host);
        string? selection = null;
        if (target is { IsHtml: true } control && TextFields.IsTextControl(control) && context.Input.Focused == control)
        {
            selection = TextFields.SelectedText(control);
        }
        else if (context.Selection.Range is { } range && context.Fragments is { } fragments)
        {
            selection = TextSelection.TextOf(fragments, range);
        }

        // The node of the top-level document: over an iframe, the iframe element (as the inspector shows it).
        Node? node = target;
        for (var inner = context; !inner.IsTop && inner.Parent is { } parent; inner = parent)
        {
            node = inner.Container;
        }

        Publish(new ContextMenuRequested(_id, deviceX, deviceY, linkUrl, linkText, mediaUrl, mediaKind,
            string.IsNullOrEmpty(selection) ? null : selection, editable, UrlOf(_top), UrlOf(context), node?.NodeId));
    }

    /// <summary>The current source of the image, video or audio element <paramref name="target"/>; none for other elements.</summary>
    private (string? Url, ContextMenuMediaKind Kind) MediaOf(BrowsingContext context, Element? target, Url? baseUrl)
    {
        if (target is not { IsHtml: true } element)
        {
            return (null, ContextMenuMediaKind.None);
        }

        switch (element.LocalName)
        {
            case HtmlNames.Img:
                return (ImageCache.ResolveSource(element, baseUrl)?.Href, ContextMenuMediaKind.Image);
            case HtmlNames.Video or HtmlNames.Audio:
                var kind = element.LocalName == HtmlNames.Video ? ContextMenuMediaKind.Video : ContextMenuMediaKind.Audio;
                var source = Media.TryGet(element, out var media) && media.CurrentSrc.Length > 0 ? media.CurrentSrc
                    : element.GetAttribute("src") is { } src && Url.TryParse(src.Trim(), baseUrl, out var url) ? url!.Href
                    : null;
                return (source, kind);
            default:
                return (null, ContextMenuMediaKind.None);
        }
    }

    private static string UrlOf(BrowsingContext context) => context.Document?.Url.Href ?? context.CurrentUrl ?? "about:blank";

    /// <summary>"Save image as" of the host's context menu (#1296): fetches the URL as an <c>&lt;a download&gt;</c> of the top-level document.</summary>
    public void DownloadUrl(string url)
    {
        if (Url.TryParse(url, null, out var parsed))
        {
            _ = _top.DownloadLinkAsync(parsed!, null);
        }
    }
}
