namespace ManagedWebEngine.Script.Bindings;

/// <summary>An HTML element interface: its name, the interface it extends, the local names it binds and its reflected attributes.</summary>
public sealed record HtmlInterface(string Name, string Parent, IReadOnlyList<string> LocalNames, IReadOnlyList<ReflectedAttribute> Attributes);

/// <summary>
/// The table of the HTML element interfaces both engines' bindings build (#1474): the DOM has one element class, so the
/// wrapper picks the interface by local name (an HTML element without an own interface gets HTMLElement). Each interface
/// comes after the one it extends; the members beyond reflection (form control state, URL parts, frames) are each
/// engine's own rows.
/// </summary>
public static class HtmlInterfaces
{
    private static ReflectedAttribute T(string name) => new(name, ReflectKind.Text);

    private static ReflectedAttribute U(string name) => new(name, ReflectKind.Url);

    private static ReflectedAttribute B(string name) => new(name, ReflectKind.Bool);

    private static ReflectedAttribute N(string name, uint defaultValue = 0) => new(name, ReflectKind.UnsignedLong, defaultValue);

    /// <summary>The reflected attributes of HTMLElement itself.</summary>
    public static IReadOnlyList<ReflectedAttribute> HtmlElementAttributes { get; } = [T("title"), T("lang"), T("dir"), B("hidden"), B("inert")];

    /// <summary>The interfaces below HTMLElement, each after its parent.</summary>
    public static IReadOnlyList<HtmlInterface> All { get; } =
    [
        new("HTMLDivElement", "HTMLElement", ["div"], []),
        new("HTMLSpanElement", "HTMLElement", ["span"], []),
        new("HTMLParagraphElement", "HTMLElement", ["p"], []),
        new("HTMLHeadingElement", "HTMLElement", ["h1", "h2", "h3", "h4", "h5", "h6"], []),
        new("HTMLUListElement", "HTMLElement", ["ul"], []),
        new("HTMLLIElement", "HTMLElement", ["li"], []),
        new("HTMLDListElement", "HTMLElement", ["dl"], []),
        new("HTMLBodyElement", "HTMLElement", ["body"], []),
        new("HTMLHeadElement", "HTMLElement", ["head"], []),
        new("HTMLHtmlElement", "HTMLElement", ["html"], []),
        new("HTMLTitleElement", "HTMLElement", ["title"], []),
        new("HTMLBRElement", "HTMLElement", ["br"], []),
        new("HTMLHRElement", "HTMLElement", ["hr"], []),
        new("HTMLPreElement", "HTMLElement", ["pre", "listing", "xmp"], []),
        new("HTMLQuoteElement", "HTMLElement", ["blockquote", "q"], []),
        new("HTMLTableElement", "HTMLElement", ["table"], []),
        new("HTMLTableRowElement", "HTMLElement", ["tr"], []),
        new("HTMLTableCellElement", "HTMLElement", ["td", "th"], []),
        new("HTMLTableSectionElement", "HTMLElement", ["thead", "tbody", "tfoot"], []),
        new("HTMLTableCaptionElement", "HTMLElement", ["caption"], []),
        new("HTMLStyleElement", "HTMLElement", ["style"], []),
        new("HTMLAnchorElement", "HTMLElement", ["a"], [U("href"), T("target"), T("rel"), T("type")]),
        new("HTMLAreaElement", "HTMLElement", ["area"], [U("href"), T("alt"), T("target"), T("rel")]),
        new("HTMLLinkElement", "HTMLElement", ["link"], [U("href"), T("rel"), T("type")]),
        new("HTMLImageElement", "HTMLElement", ["img"], [U("src"), T("srcset"), T("sizes"), T("alt"), T("name"), N("width"), N("height")]),
        new("HTMLPictureElement", "HTMLElement", ["picture"], []),
        new("HTMLSourceElement", "HTMLElement", ["source"], [U("src"), T("srcset"), T("sizes"), T("media"), T("type")]),
        new("HTMLInputElement", "HTMLElement", ["input"], [U("src"), T("alt"), T("name"), B("disabled"), N("width"), N("height")]),
        new("HTMLButtonElement", "HTMLElement", ["button"], [T("name"), T("value"), B("disabled")]),
        new("HTMLSelectElement", "HTMLElement", ["select"], [T("name"), B("disabled")]),
        new("HTMLTextAreaElement", "HTMLElement", ["textarea"], [T("name"), B("disabled")]),
        new("HTMLOptionElement", "HTMLElement", ["option"], [B("disabled")]),
        new("HTMLFieldSetElement", "HTMLElement", ["fieldset"], [T("name"), B("disabled")]),
        new("HTMLFormElement", "HTMLElement", ["form"], [T("name"), T("target"), T("rel")]),
        new("HTMLOutputElement", "HTMLElement", ["output"], [T("name")]),
        // data, type, width and height: the resource the object shows and its size (#1483).
        new("HTMLObjectElement", "HTMLElement", ["object"], [T("name"), U("data"), T("type"), T("width"), T("height")]),
        new("HTMLLabelElement", "HTMLElement", ["label"], []),
        new("HTMLScriptElement", "HTMLElement", ["script"], [U("src"), T("type")]),
        new("HTMLIFrameElement", "HTMLElement", ["iframe"],
            [U("src"), T("srcdoc"), T("name"), T("width"), T("height"), T("allow"), T("scrolling")]),
        new("HTMLMetaElement", "HTMLElement", ["meta"], [T("name")]),
        // Setting open opens or closes the details element; the engine closes its name group and fires toggle (#1235).
        new("HTMLDetailsElement", "HTMLElement", ["details"], [B("open"), T("name")]),
        new("HTMLOListElement", "HTMLElement", ["ol"], [T("type")]),
        new("HTMLCanvasElement", "HTMLElement", ["canvas"], [N("width", 300), N("height", 150)]),
        new("HTMLMediaElement", "HTMLElement", [], [U("src")]),
        new("HTMLVideoElement", "HTMLMediaElement", ["video"], [N("width"), N("height")]),
        new("HTMLAudioElement", "HTMLMediaElement", ["audio"], []),
        new("HTMLTemplateElement", "HTMLElement", ["template"], []),
    ];
}
