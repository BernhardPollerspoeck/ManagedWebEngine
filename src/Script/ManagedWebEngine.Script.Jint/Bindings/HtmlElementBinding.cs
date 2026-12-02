using System.Globalization;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// HTMLElement and its interfaces. The DOM has one element class, so the wrapper picks the interface prototype by local
/// name (an HTML element without an own interface in the table gets HTMLElement). The interface attributes reflect
/// content attributes; value and checked reflect the attributes until the form state exists.
/// </summary>
internal sealed partial class DomBindings
{
    private enum Reflect
    {
        /// <summary>DOMString: the attribute, or the empty string.</summary>
        Text,

        /// <summary>USVString URL: the attribute resolved against the document URL (as it is if it does not parse).</summary>
        Url,

        /// <summary>boolean: present or not.</summary>
        Bool,

        /// <summary>unsigned long with a default: the attribute as a non-negative integer.</summary>
        UnsignedLong,
    }

    private void DefineHtmlElements()
    {
        var html = Interface("HTMLElement", "Element");
        Reflected(html, ("title", Reflect.Text), ("lang", Reflect.Text), ("dir", Reflect.Text), ("hidden", Reflect.Bool));
        DefineStyleAndDataset(html);

        // Interfaces without own members here (their members come with later tickets).
        foreach (var (name, localNames) in new (string, string[])[]
                 {
                     ("HTMLDivElement", ["div"]), ("HTMLSpanElement", ["span"]), ("HTMLParagraphElement", ["p"]),
                     ("HTMLHeadingElement", ["h1", "h2", "h3", "h4", "h5", "h6"]), ("HTMLUListElement", ["ul"]),
                     ("HTMLLIElement", ["li"]), ("HTMLDListElement", ["dl"]), ("HTMLBodyElement", ["body"]),
                     ("HTMLHeadElement", ["head"]), ("HTMLHtmlElement", ["html"]), ("HTMLTitleElement", ["title"]),
                     ("HTMLBRElement", ["br"]), ("HTMLHRElement", ["hr"]), ("HTMLPreElement", ["pre", "listing", "xmp"]),
                     ("HTMLQuoteElement", ["blockquote", "q"]), ("HTMLTableElement", ["table"]),
                     ("HTMLTableRowElement", ["tr"]), ("HTMLTableCellElement", ["td", "th"]),
                     ("HTMLTableSectionElement", ["thead", "tbody", "tfoot"]), ("HTMLTableCaptionElement", ["caption"]),
                     ("HTMLLabelElement", ["label"]), ("HTMLStyleElement", ["style"]),
                 })
        {
            HtmlInterface(name, "HTMLElement", localNames);
        }

        Reflected(HtmlInterface("HTMLAnchorElement", "HTMLElement", "a"),
            ("href", Reflect.Url), ("target", Reflect.Text), ("rel", Reflect.Text), ("type", Reflect.Text));
        Reflected(HtmlInterface("HTMLAreaElement", "HTMLElement", "area"),
            ("href", Reflect.Url), ("alt", Reflect.Text), ("target", Reflect.Text), ("rel", Reflect.Text));
        Reflected(HtmlInterface("HTMLLinkElement", "HTMLElement", "link"),
            ("href", Reflect.Url), ("rel", Reflect.Text), ("type", Reflect.Text));
        Reflected(HtmlInterface("HTMLImageElement", "HTMLElement", "img"),
            ("src", Reflect.Url), ("alt", Reflect.Text), ("name", Reflect.Text), ("width", Reflect.UnsignedLong),
            ("height", Reflect.UnsignedLong));
        Reflected(HtmlInterface("HTMLInputElement", "HTMLElement", "input"),
            ("src", Reflect.Url), ("alt", Reflect.Text), ("name", Reflect.Text), ("value", Reflect.Text),
            ("checked", Reflect.Bool), ("disabled", Reflect.Bool), ("width", Reflect.UnsignedLong), ("height", Reflect.UnsignedLong));
        Accessor(_prototypes["HTMLInputElement"], "type", t => EnumeratedType(This<Element>(t), "text"),
            (t, value) => This<Element>(t).SetAttribute("type", TypeConverter.ToString(value)));
        var button = HtmlInterface("HTMLButtonElement", "HTMLElement", "button");
        Reflected(button, ("name", Reflect.Text), ("value", Reflect.Text), ("disabled", Reflect.Bool));
        Accessor(button, "type", t => EnumeratedType(This<Element>(t), "submit"),
            (t, value) => This<Element>(t).SetAttribute("type", TypeConverter.ToString(value)));
        Reflected(HtmlInterface("HTMLSelectElement", "HTMLElement", "select"), ("name", Reflect.Text), ("disabled", Reflect.Bool));
        Reflected(HtmlInterface("HTMLTextAreaElement", "HTMLElement", "textarea"), ("name", Reflect.Text), ("disabled", Reflect.Bool));
        var option = HtmlInterface("HTMLOptionElement", "HTMLElement", "option");
        Reflected(option, ("disabled", Reflect.Bool));
        // value falls back to the option's text without the attribute (whitespace stripped and collapsed).
        Accessor(option, "value",
            t => This<Element>(t).GetAttribute("value") ?? string.Join(' ',
                (This<Element>(t).TextContent ?? string.Empty).Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries)),
            (t, value) => This<Element>(t).SetAttribute("value", TypeConverter.ToString(value)));
        Reflected(HtmlInterface("HTMLFieldSetElement", "HTMLElement", "fieldset"), ("name", Reflect.Text), ("disabled", Reflect.Bool));
        Reflected(HtmlInterface("HTMLFormElement", "HTMLElement", "form"),
            ("name", Reflect.Text), ("target", Reflect.Text), ("rel", Reflect.Text));
        Reflected(HtmlInterface("HTMLScriptElement", "HTMLElement", "script"), ("src", Reflect.Url), ("type", Reflect.Text));
        Reflected(HtmlInterface("HTMLIFrameElement", "HTMLElement", "iframe"),
            ("src", Reflect.Url), ("name", Reflect.Text), ("width", Reflect.Text), ("height", Reflect.Text));
        Reflected(HtmlInterface("HTMLMetaElement", "HTMLElement", "meta"), ("name", Reflect.Text));
        Reflected(HtmlInterface("HTMLOListElement", "HTMLElement", "ol"), ("type", Reflect.Text));
        var canvas = HtmlInterface("HTMLCanvasElement", "HTMLElement", "canvas");
        ReflectedUnsignedLong(canvas, "width", 300);
        ReflectedUnsignedLong(canvas, "height", 150);
        Reflected(HtmlInterface("HTMLMediaElement", "HTMLElement"), ("src", Reflect.Url));
        Reflected(HtmlInterface("HTMLVideoElement", "HTMLMediaElement", "video"),
            ("width", Reflect.UnsignedLong), ("height", Reflect.UnsignedLong));
        HtmlInterface("HTMLAudioElement", "HTMLMediaElement", "audio");
        var template = HtmlInterface("HTMLTemplateElement", "HTMLElement", "template");
        Accessor(template, "content", t => Wrap(This<TemplateElement>(t).Content));
    }

    private ObjectInstance HtmlInterface(string name, string parent, params string[] localNames)
    {
        var prototype = Interface(name, parent);
        foreach (var localName in localNames)
        {
            _htmlPrototypeByLocalName[localName] = prototype;
        }

        return prototype;
    }

    private void Reflected(ObjectInstance prototype, params (string Name, Reflect Kind)[] attributes)
    {
        foreach (var (name, kind) in attributes)
        {
            switch (kind)
            {
                case Reflect.Text:
                    Accessor(prototype, name, t => This<Element>(t).GetAttribute(name) ?? string.Empty,
                        (t, value) => This<Element>(t).SetAttribute(name, TypeConverter.ToString(value)));
                    break;
                case Reflect.Url:
                    Accessor(prototype, name, t => ResolveUrl(This<Element>(t), name),
                        (t, value) => This<Element>(t).SetAttribute(name, TypeConverter.ToString(value)));
                    break;
                case Reflect.Bool:
                    Accessor(prototype, name, t => This<Element>(t).HasAttribute(name), (t, value) =>
                    {
                        if (TypeConverter.ToBoolean(value))
                        {
                            This<Element>(t).SetAttribute(name, string.Empty);
                        }
                        else
                        {
                            This<Element>(t).RemoveAttribute(name);
                        }
                    });
                    break;
                case Reflect.UnsignedLong:
                    ReflectedUnsignedLong(prototype, name, 0);
                    break;
            }
        }
    }

    private void ReflectedUnsignedLong(ObjectInstance prototype, string name, uint defaultValue) =>
        Accessor(prototype, name, t =>
        {
            var text = This<Element>(t).GetAttribute(name)?.Trim(' ', '\t', '\n', '\f', '\r');
            var digits = text is null ? string.Empty : new string(text.TrimStart('+').TakeWhile(char.IsAsciiDigit).ToArray());
            return uint.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number <= int.MaxValue
                ? number
                : defaultValue;
        }, (t, value) => This<Element>(t).SetAttribute(name,
            Math.Min(TypeConverter.ToUint32(value), (uint)int.MaxValue).ToString(CultureInfo.InvariantCulture)));

    private static string ResolveUrl(Element element, string name)
    {
        if (element.GetAttribute(name) is not { } value)
        {
            return string.Empty;
        }

        return Url.TryParse(value, element.NodeDocument.Url, out var url) && url is not null ? url.Href : value;
    }

    /// <summary>The type of input and button: the attribute in lower case, or the default without one.</summary>
    private static string EnumeratedType(Element element, string defaultValue) =>
        element.GetAttribute("type") is { Length: > 0 } type ? type.ToLowerInvariant() : defaultValue;
}
