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
/// content attributes; value, checked and selected read and write the form control state (#1180), initialised from the attributes.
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
        var html = Interface("HTMLElement", "Element", constructHtml: newTarget => ConstructHtmlElement(newTarget, null));
        Reflected(html, ("title", Reflect.Text), ("lang", Reflect.Text), ("dir", Reflect.Text), ("hidden", Reflect.Bool),
            ("inert", Reflect.Bool));
        DefineStyleAndDataset(html);
        DefinePopover(html);
        DefineFocus(html);

        // HTMLUnknownElement (no constructor): here only the result of a custom element constructor that threw in createElement.
        Interface("HTMLUnknownElement", "HTMLElement");

        // The SVG element interfaces, without own members yet: Blazor's link interception checks instanceof SVGAElement (#1258).
        DefineFocus(Interface("SVGElement", "Element"));
        Interface("SVGGraphicsElement", "SVGElement");
        Interface("SVGSVGElement", "SVGGraphicsElement");
        Interface("SVGAElement", "SVGGraphicsElement");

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
        var image = HtmlInterface("HTMLImageElement", "HTMLElement", "img");
        Reflected(image, ("src", Reflect.Url), ("srcset", Reflect.Text), ("sizes", Reflect.Text), ("alt", Reflect.Text),
            ("name", Reflect.Text), ("width", Reflect.UnsignedLong), ("height", Reflect.UnsignedLong));
        // The URL of the source the engine chose from src, srcset, sizes and the picture (#1290).
        Accessor(image, "currentSrc", t => Host.ImageCurrentSrc(This<Element>(t)));
        HtmlInterface("HTMLPictureElement", "HTMLElement", "picture");
        Reflected(HtmlInterface("HTMLSourceElement", "HTMLElement", "source"), ("src", Reflect.Url), ("srcset", Reflect.Text),
            ("sizes", Reflect.Text), ("media", Reflect.Text), ("type", Reflect.Text));
        var input = HtmlInterface("HTMLInputElement", "HTMLElement", "input");
        Reflected(input, ("src", Reflect.Url), ("alt", Reflect.Text), ("name", Reflect.Text), ("disabled", Reflect.Bool),
            ("width", Reflect.UnsignedLong), ("height", Reflect.UnsignedLong));
        // value, checked and selected read and write the form control state (#1180), which the attributes only initialise.
        Accessor(input, "value", t => InputValue(This<Element>(t)), (t, value) => SetInputValue(This<Element>(t), TypeConverter.ToString(value)));
        Accessor(input, "checked", t => FormControlState.IsChecked(This<Element>(t)) ? JsBoolean.True : JsBoolean.False,
            (t, value) =>
            {
                var element = This<Element>(t);
                element.GetOrCreateFormState(element.GetAttribute("value") ?? string.Empty).Checked = TypeConverter.ToBoolean(value);
            });
        Accessor(_prototypes["HTMLInputElement"], "type", t => EnumeratedType(This<Element>(t), "text"),
            (t, value) => This<Element>(t).SetAttribute("type", TypeConverter.ToString(value)));
        var button = HtmlInterface("HTMLButtonElement", "HTMLElement", "button");
        Reflected(button, ("name", Reflect.Text), ("value", Reflect.Text), ("disabled", Reflect.Bool));
        Accessor(button, "type", t => EnumeratedType(This<Element>(t), "submit"),
            (t, value) => This<Element>(t).SetAttribute("type", TypeConverter.ToString(value)));
        Reflected(HtmlInterface("HTMLSelectElement", "HTMLElement", "select"), ("name", Reflect.Text), ("disabled", Reflect.Bool));
        var textarea = HtmlInterface("HTMLTextAreaElement", "HTMLElement", "textarea");
        Reflected(textarea, ("name", Reflect.Text), ("disabled", Reflect.Bool));
        Accessor(textarea, "value", t => This<Element>(t).FormState?.Value ?? This<Element>(t).TextContent ?? string.Empty,
            (t, value) =>
            {
                var element = This<Element>(t);
                var text = TypeConverter.ToString(value);
                element.GetOrCreateFormState(element.TextContent ?? string.Empty).SetValue(text, text.Length);
            });
        DefineTextSelection(input);
        DefineTextSelection(textarea);
        var option = HtmlInterface("HTMLOptionElement", "HTMLElement", "option");
        Reflected(option, ("disabled", Reflect.Bool));
        Accessor(option, "selected", t => FormControlState.IsSelected(This<Element>(t)) ? JsBoolean.True : JsBoolean.False,
            (t, value) => SetSelected(This<Element>(t), TypeConverter.ToBoolean(value)));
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
        // Setting open opens or closes the details element; the engine closes its name group and fires toggle (#1235).
        Reflected(HtmlInterface("HTMLDetailsElement", "HTMLElement", "details"), ("open", Reflect.Bool), ("name", Reflect.Text));
        Reflected(HtmlInterface("HTMLOListElement", "HTMLElement", "ol"), ("type", Reflect.Text));
        var canvas = HtmlInterface("HTMLCanvasElement", "HTMLElement", "canvas");
        ReflectedUnsignedLong(canvas, "width", 300);
        ReflectedUnsignedLong(canvas, "height", 150);
        Reflected(HtmlInterface("HTMLMediaElement", "HTMLElement"), ("src", Reflect.Url));
        Reflected(HtmlInterface("HTMLVideoElement", "HTMLMediaElement", "video"),
            ("width", Reflect.UnsignedLong), ("height", Reflect.UnsignedLong));
        HtmlInterface("HTMLAudioElement", "HTMLMediaElement", "audio");
        DefineDialog();
        var template = HtmlInterface("HTMLTemplateElement", "HTMLElement", "template");
        Accessor(template, "content", t => Wrap(This<TemplateElement>(t).Content));
        // Declarative shadow DOM (#1305): shadowRootMode is an enumerated attribute limited to known values, the others
        // boolean attributes.
        Accessor(template, "shadowRootMode", t => This<Element>(t).GetAttribute("shadowrootmode")?.ToLowerInvariant() switch
        {
            "open" => "open",
            "closed" => "closed",
            _ => string.Empty,
        }, (t, value) => This<Element>(t).SetAttribute("shadowrootmode", TypeConverter.ToString(value)));
        Reflected(template, ("shadowRootDelegatesFocus", Reflect.Bool), ("shadowRootClonable", Reflect.Bool),
            ("shadowRootSerializable", Reflect.Bool));
    }

    // The selection API of text controls (HTML 4.10.18.6, #1308): select(), setSelectionRange() and selectionStart, selectionEnd and
    // selectionDirection, on the form control state's selection; Playwright's fill selects the old value with them.
    private void DefineTextSelection(ObjectInstance prototype)
    {
        Method(prototype, "select", 0, (t, _) =>
        {
            if (TextState(This<Element>(t), selectionAttributes: false) is { } state)
            {
                state.Select(0, state.Value.Length);
            }

            return JsValue.Undefined;
        });
        Method(prototype, "setSelectionRange", 2, (t, args) =>
        {
            var state = SelectableState(This<Element>(t));
            SetSelectionRange(state, SelectionOffset(args, 0), SelectionOffset(args, 1),
                args.Length > 2 && !args[2].IsUndefined() ? TypeConverter.ToString(args[2]) : null);
            return JsValue.Undefined;
        });
        Accessor(prototype, "selectionStart",
            t => TextState(This<Element>(t), selectionAttributes: true) is { } state ? JsNumber.Create(state.SelectionStart) : JsValue.Null,
            (t, value) =>
            {
                var state = SelectableState(This<Element>(t));
                var start = SelectionOffset([value], 0);
                SetSelectionRange(state, start, Math.Max(start, state.SelectionEnd), Direction(state));
            });
        Accessor(prototype, "selectionEnd",
            t => TextState(This<Element>(t), selectionAttributes: true) is { } state ? JsNumber.Create(state.SelectionEnd) : JsValue.Null,
            (t, value) =>
            {
                var state = SelectableState(This<Element>(t));
                SetSelectionRange(state, state.SelectionStart, SelectionOffset([value], 0), Direction(state));
            });
        Accessor(prototype, "selectionDirection",
            t => TextState(This<Element>(t), selectionAttributes: true) is { } state ? new JsString(Direction(state)) : JsValue.Null,
            (t, value) =>
            {
                var state = SelectableState(This<Element>(t));
                SetSelectionRange(state, state.SelectionStart, state.SelectionEnd, TypeConverter.ToString(value));
            });
    }

    // The state of a text control the selection API applies to, created from its value; null for other inputs. The selection
    // attributes and setSelectionRange do not apply to the email and number types (select() does).
    private static FormControlState? TextState(Element element, bool selectionAttributes)
    {
        if (!FormValidation.IsTextControl(element)
            || (selectionAttributes && element.LocalName == "input" && EnumeratedType(element, "text") is "email" or "number"))
        {
            return null;
        }

        return element.LocalName == "textarea"
            ? element.GetOrCreateFormState(element.TextContent ?? string.Empty)
            : element.GetOrCreateFormState(InputValue(element).AsString());
    }

    private static FormControlState SelectableState(Element element) =>
        TextState(element, selectionAttributes: true)
        ?? throw new DomException("InvalidStateError", $"The input element's type ('{EnumeratedType(element, "text")}') does not support selection.");

    private static int SelectionOffset(JsValue[] args, int index) =>
        (int)Math.Min(int.MaxValue, TypeConverter.ToUint32(args.Length > index ? args[index] : JsValue.Undefined));

    // setSelectionRange: a start after the end moves to the end; "backward" puts the caret at the start.
    private static void SetSelectionRange(FormControlState state, int start, int end, string? direction)
    {
        start = Math.Min(start, end);
        if (direction == "backward")
        {
            state.Select(end, start);
        }
        else
        {
            state.Select(start, end);
        }
    }

    private static string Direction(FormControlState state) => state.SelectionDirection switch
    {
        SelectionDirection.Forward => "forward",
        SelectionDirection.Backward => "backward",
        _ => "none",
    };

    // HTMLDialogElement (#1236): open, returnValue, show, showModal, close and requestClose.
    private void DefineDialog()
    {
        var dialog = HtmlInterface("HTMLDialogElement", "HTMLElement", "dialog");
        Reflected(dialog, ("open", Reflect.Bool));
        Accessor(dialog, "returnValue", t => Dialogs.ReturnValue(This<Element>(t)),
            (t, value) => Dialogs.SetReturnValue(This<Element>(t), TypeConverter.ToString(value)));
        Method(dialog, "show", 0, (t, _) =>
        {
            Dialogs.Show(This<Element>(t));
            return JsValue.Undefined;
        });
        Method(dialog, "showModal", 0, (t, _) =>
        {
            Dialogs.ShowModal(This<Element>(t));
            return JsValue.Undefined;
        });
        Method(dialog, "close", 0, (t, args) =>
        {
            Dialogs.Close(This<Element>(t), OptionalString(args));
            return JsValue.Undefined;
        });
        Method(dialog, "requestClose", 0, (t, args) =>
        {
            Dialogs.RequestClose(This<Element>(t), OptionalString(args));
            return JsValue.Undefined;
        });
    }

    // tabIndex, focus() and blur() of HTMLOrSVGElement (HTML 6.6.3 and 6.6.4; Blazor focuses the heading after each navigation,
    // #1258), through the engine's focus hooks of the document: focus() on an element that cannot take the focus does nothing,
    // blur() takes the focus only from the focused element.
    private void DefineFocus(ObjectInstance prototype)
    {
        Accessor(prototype, "tabIndex", t =>
        {
            var element = This<Element>(t);
            if (ParseHtmlInteger(element.GetAttribute("tabindex")) is { } index)
            {
                return index;
            }

            return element.NodeDocument.IsFocusable?.Invoke(element) == true ? 0 : -1;
        }, (t, value) => This<Element>(t).SetAttribute("tabindex", TypeConverter.ToInt32(value).ToString(CultureInfo.InvariantCulture)));
        Method(prototype, "focus", 0, (t, _) =>
        {
            var element = This<Element>(t);
            var document = element.NodeDocument;
            if (element.IsConnected && document.IsFocusable?.Invoke(element) == true && document.FocusedElement?.Invoke() != element)
            {
                document.FocusRequested?.Invoke(element);
            }

            return JsValue.Undefined;
        });
        Method(prototype, "blur", 0, (t, _) =>
        {
            var element = This<Element>(t);
            if (element.NodeDocument.FocusedElement?.Invoke() == element)
            {
                element.NodeDocument.FocusRequested?.Invoke(null);
            }

            return JsValue.Undefined;
        });
    }

    /// <summary>The rules for parsing integers (HTML 2.3.4.1): leading whitespace, a sign, digits; null without digits.</summary>
    private static int? ParseHtmlInteger(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.AsSpan().TrimStart(" \t\n\f\r");
        var negative = text.Length > 0 && text[0] == '-';
        if (text.Length > 0 && text[0] is '-' or '+')
        {
            text = text[1..];
        }

        var digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits]))
        {
            digits++;
        }

        if (digits == 0 || !long.TryParse(text[..digits], NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        number = negative ? -number : number;
        return number is >= int.MinValue and <= int.MaxValue ? (int)number : null;
    }

    // The popover API of HTMLElement (#1236): the popover attribute (auto, manual or null), showPopover, hidePopover and
    // togglePopover; and popoverTargetElement and popoverTargetAction of buttons.
    private void DefinePopover(ObjectInstance html)
    {
        Accessor(html, "popover", t => This<Element>(t).GetAttribute("popover") is null ? JsValue.Null : Popovers.State(This<Element>(t))!,
            (t, value) =>
            {
                if (value.IsNull())
                {
                    This<Element>(t).RemoveAttribute("popover");
                }
                else
                {
                    This<Element>(t).SetAttribute("popover", TypeConverter.ToString(value));
                }
            });
        Method(html, "showPopover", 0, (t, _) =>
        {
            Popovers.Show(This<Element>(t));
            return JsValue.Undefined;
        });
        Method(html, "hidePopover", 0, (t, _) =>
        {
            Popovers.Hide(This<Element>(t));
            return JsValue.Undefined;
        });
        Method(html, "togglePopover", 0, (t, args) =>
        {
            bool? force = null;
            if (args.Length > 0 && !args[0].IsUndefined())
            {
                // togglePopover(force) or togglePopover({ force }).
                var option = args[0] is ObjectInstance options ? options.Get("force") : args[0];
                force = option.IsUndefined() ? null : TypeConverter.ToBoolean(option);
            }

            return Popovers.Toggle(This<Element>(t), force);
        });
    }

    private static string? OptionalString(JsValue[] args) =>
        args.Length > 0 && !args[0].IsUndefined() ? TypeConverter.ToString(args[0]) : null;

    private ObjectInstance HtmlInterface(string name, string parent, params string[] localNames)
    {
        var prototype = Interface(name, parent, constructHtml: newTarget => ConstructHtmlElement(newTarget, localNames));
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

    // The input types whose value is the state's (value mode "value"); the others reflect the value attribute.
    private static bool HasValueState(Element input) =>
        (input.GetAttribute("type") ?? "text").Trim().ToLowerInvariant() is not ("hidden" or "checkbox" or "radio" or "submit" or "reset"
            or "button" or "image" or "file");

    private static JsValue InputValue(Element input)
    {
        if (HasValueState(input))
        {
            return input.FormState?.Value ?? (input.GetAttribute("value") ?? string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);
        }

        var type = (input.GetAttribute("type") ?? string.Empty).Trim().ToLowerInvariant();
        if (type == "file")
        {
            // Value mode "filename" (#1273): the first chosen file's name behind the fake path, as in every browser.
            return input.FormState?.Files is { Count: > 0 } files ? @"C:\fakepath\" + files[0].Name : string.Empty;
        }

        return input.GetAttribute("value") ?? (type is "checkbox" or "radio" ? "on" : string.Empty);
    }

    private static void SetInputValue(Element input, string value)
    {
        if ((input.GetAttribute("type") ?? string.Empty).Trim().Equals("file", StringComparison.OrdinalIgnoreCase))
        {
            // A script may only empty the files of a file input.
            if (value.Length != 0)
            {
                throw new DomException("InvalidStateError",
                    "Failed to set the 'value' property on 'HTMLInputElement': This input element accepts a filename, which may only be programmatically set to the empty string.");
            }

            if (input.FormState is { } state)
            {
                state.Files = [];
            }

            return;
        }

        if (HasValueState(input))
        {
            input.GetOrCreateFormState(input.GetAttribute("value") ?? string.Empty).SetValue(value, value.Length);
        }
        else
        {
            input.SetAttribute("value", value);
        }
    }

    // Selecting an option of a select without multiple deselects the others (HTML 4.10.10, selected setter and selectedness).
    private static void SetSelected(Element option, bool selected)
    {
        option.GetOrCreateFormState(string.Empty).Selected = selected;
        var select = option.ParentElement is { LocalName: "optgroup" } group ? group.ParentElement : option.ParentElement;
        if (!selected || select is not { LocalName: "select" } || select.HasAttribute("multiple"))
        {
            return;
        }

        for (var child = select.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            var inGroup = child.LocalName == "optgroup";
            for (var other = inGroup ? child.FirstElementChild : child; other is not null; other = inGroup ? other.NextElementSibling : null)
            {
                if (other != option && other.LocalName == "option")
                {
                    other.GetOrCreateFormState(string.Empty).Selected = false;
                }
            }
        }
    }
}
