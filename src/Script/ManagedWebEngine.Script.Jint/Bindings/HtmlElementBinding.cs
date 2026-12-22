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
        DefineNonce(html);
        // contentEditable and isContentEditable (HTML 6.8.1, #1385).
        Accessor(html, "contentEditable", t => ContentEditable.Get(This<Element>(t)), (t, value) =>
        {
            if (!ContentEditable.TrySet(This<Element>(t), TypeConverter.ToString(value)))
            {
                throw DomError("SyntaxError",
                    "Failed to set the 'contentEditable' property on 'HTMLElement': The value provided ('" + TypeConverter.ToString(value)
                    + "') is not one of 'true', 'false', 'plaintext-only', or 'inherit'.");
            }
        });
        Accessor(html, "isContentEditable", t => ContentEditable.IsContentEditable(This<Element>(t)));
        // draggable (HTML 6.11.6, #1424).
        Accessor(html, "draggable", t => Draggable.Of(This<Element>(t)),
            (t, value) => This<Element>(t).SetAttribute(AttributeNames.Draggable, TypeConverter.ToBoolean(value) ? "true" : "false"));
        // innerText and outerText (HTML 3.2.7, #1403): the getter is the rendered text the host computes from the layout,
        // the setters put text nodes and a <br> for every line break in place of the children or of the element itself.
        Accessor(html, "innerText", t => Host.GetInnerText(This<Element>(t)), (t, value) =>
        {
            var target = This<Element>(t);
            var fragment = RenderedTextFragment(NullToEmpty(value), target.NodeDocument);
            while (target.FirstChild is { } child)
            {
                target.RemoveChild(child);
            }

            target.AppendChild(fragment);
        });
        Accessor(html, "outerText", t => Host.GetInnerText(This<Element>(t)), (t, value) =>
        {
            var target = This<Element>(t);
            if (target.ParentNode is not { } parent)
            {
                throw DomError("NoModificationAllowedError", "Failed to set the 'outerText' property on 'HTMLElement': The element has no parent.");
            }

            var next = target.NextSibling;
            var previous = target.PreviousSibling;
            var fragment = RenderedTextFragment(NullToEmpty(value), target.NodeDocument);
            if (fragment.FirstChild is null)
            {
                fragment.AppendChild(target.NodeDocument.CreateTextNode(string.Empty));
            }

            parent.ReplaceChild(fragment, target);
            if (next?.PreviousSibling is Dom.Text before)
            {
                MergeWithNextText(before);
            }

            if (previous is Dom.Text text)
            {
                MergeWithNextText(text);
            }
        });

        // HTMLUnknownElement (no constructor): here only the result of a custom element constructor that threw in createElement.
        Interface("HTMLUnknownElement", "HTMLElement");

        // The SVG element interfaces: Blazor's link interception checks instanceof SVGAElement (#1258); style and dataset as on
        // HTMLElement, and createSVGRect (a zero DOMRect, SVGRect being DOMRect's legacy alias), for hCaptcha (#1448).
        var svgElement = Interface("SVGElement", "Element");
        DefineFocus(svgElement);
        DefineNonce(svgElement);
        DefineInlineStyleAndDataset(svgElement);
        Interface("SVGGraphicsElement", "SVGElement");
        Method(Interface("SVGSVGElement", "SVGGraphicsElement"), "createSVGRect", 0, (t, _) =>
        {
            This<Element>(t);
            return Rect(new Rect(0, 0, 0, 0));
        });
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
                     ("HTMLStyleElement", ["style"]),
                 })
        {
            HtmlInterface(name, "HTMLElement", localNames);
        }

        var anchor = HtmlInterface("HTMLAnchorElement", "HTMLElement", "a");
        Reflected(anchor, ("href", Reflect.Url), ("target", Reflect.Text), ("rel", Reflect.Text), ("type", Reflect.Text));
        DefineHyperlinkUtils(anchor);
        var area = HtmlInterface("HTMLAreaElement", "HTMLElement", "area");
        Reflected(area, ("href", Reflect.Url), ("alt", Reflect.Text), ("target", Reflect.Text), ("rel", Reflect.Text));
        DefineHyperlinkUtils(area);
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
        Reflected(HtmlInterface("HTMLOutputElement", "HTMLElement", "output"), ("name", Reflect.Text));
        // data, type, width and height: the resource the object shows and its size (#1483).
        Reflected(HtmlInterface("HTMLObjectElement", "HTMLElement", "object"), ("name", Reflect.Text), ("data", Reflect.Url), ("type", Reflect.Text),
            ("width", Reflect.Text), ("height", Reflect.Text));
        Reflected(HtmlInterface("HTMLLabelElement", "HTMLElement", "label"));
        Reflected(HtmlInterface("HTMLScriptElement", "HTMLElement", "script"), ("src", Reflect.Url), ("type", Reflect.Text));
        var iframe = HtmlInterface("HTMLIFrameElement", "HTMLElement", "iframe");
        Reflected(iframe, ("src", Reflect.Url), ("srcdoc", Reflect.Text), ("name", Reflect.Text), ("width", Reflect.Text), ("height", Reflect.Text),
            ("allow", Reflect.Text), ("scrolling", Reflect.Text));
        // frameBorder reflects the frameborder content attribute (HTML 16.3.1, obsolete but still in browsers, #1448).
        Accessor(iframe, "frameBorder", t => This<Element>(t).GetAttribute("frameborder") ?? string.Empty,
            (t, value) => This<Element>(t).SetAttribute("frameborder", TypeConverter.ToString(value)));
        // The frame's window (#1324): the restricted WindowProxy for a cross-origin frame, full access for a same-origin one (#1325).
        Accessor(iframe, "contentWindow", t => WindowObject(Host.ContentWindow(This<Element>(t))));
        // The frame's document (#1325): only while it is of the same origin as this document, null otherwise.
        Accessor(iframe, "contentDocument", t => Wrap(Realm?.DocumentOf(Host.ContentWindow(This<Element>(t)))));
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

    // The form API of #1315 on the engine's form logic (FormValidation, and through the host Core's submission, reset and entry
    // list): form.elements and length, submit(), requestSubmit(), reset(), checkValidity() and reportValidity();
    // fieldset.elements and type; form on the listed elements; labels on the labelable ones; label.control, form and htmlFor;
    // and the constraint validation API (willValidate, validity, validationMessage, setCustomValidity(), checkValidity(),
    // reportValidity()) on the listed elements.
    // After DefineCollections: HTMLFormControlsCollection and RadioNodeList extend HTMLCollection and NodeList.
    private void DefineForms()
    {
        var controls = Interface("HTMLFormControlsCollection", "HTMLCollection");
        Method(controls, "namedItem", 1, (t, args) =>
            FormControlsNamedItem(This<FormControlsCollectionWrapper>(t, "HTMLFormControlsCollection"), Text(args, 0, "namedItem")));
        var radios = Interface("RadioNodeList", "NodeList");
        Accessor(radios, "value", t => RadioListValue(This<NodeListWrapper>(t, "RadioNodeList")),
            (t, value) => SetRadioListValue(This<NodeListWrapper>(t, "RadioNodeList"), TypeConverter.ToString(value)));
        var validity = Interface("ValidityState", null);
        foreach (var (name, flag) in new[]
                 {
                     ("valueMissing", ValidityFlags.ValueMissing), ("typeMismatch", ValidityFlags.TypeMismatch),
                     ("patternMismatch", ValidityFlags.PatternMismatch), ("tooLong", ValidityFlags.TooLong),
                     ("tooShort", ValidityFlags.TooShort), ("rangeUnderflow", ValidityFlags.RangeUnderflow),
                     ("rangeOverflow", ValidityFlags.RangeOverflow), ("stepMismatch", ValidityFlags.StepMismatch),
                     ("badInput", ValidityFlags.BadInput), ("customError", ValidityFlags.CustomError),
                 })
        {
            Accessor(validity, name, t => (FormValidation.Validity(ThisValidity(t)) & flag) != 0);
        }

        Accessor(validity, "valid", t => FormValidation.Validity(ThisValidity(t)) == ValidityFlags.None);

        var form = _prototypes["HTMLFormElement"];
        Accessor(form, "elements", t =>
        {
            var wrapper = ThisWrapper(t);
            return wrapper.FormElements ??= new FormControlsCollectionWrapper(this, controls, This<Element>(t));
        });
        Accessor(form, "length", t => FormControls(This<Element>(t)).Count());
        Method(form, "submit", 0, (t, _) =>
        {
            Host.SubmitForm(This<Element>(t), null, requested: false);
            return JsValue.Undefined;
        });
        Method(form, "requestSubmit", 0, (t, args) =>
        {
            var element = This<Element>(t);
            Element? submitter = null;
            if (args.Length > 0 && !args[0].IsNull() && !args[0].IsUndefined())
            {
                // HTML 4.10.3: the submitter must be a submit button of this form.
                submitter = args[0] is NodeWrapper { Node: Element candidate } && FormValidation.IsSubmitButton(candidate)
                    ? candidate
                    : throw TypeError("Failed to execute 'requestSubmit' on 'HTMLFormElement': The specified element is not a submit button.");
                if (FormValidation.FormOwner(submitter) != element)
                {
                    throw new DomException("NotFoundError", "The specified element is not owned by this form element.");
                }
            }

            Host.SubmitForm(element, submitter, requested: true);
            return JsValue.Undefined;
        });
        Method(form, "reset", 0, (t, _) =>
        {
            // HTML 4.10.3: a form locked for reset (a reset() inside its own reset listener) does nothing.
            var element = This<Element>(t);
            if (!_lockedForReset.Add(element))
            {
                return JsValue.Undefined;
            }

            try
            {
                if (element.DispatchEvent(new Event("reset") { Bubbles = true, Cancelable = true, IsTrusted = true }))
                {
                    Host.ResetForm(element);
                }
            }
            finally
            {
                _lockedForReset.Remove(element);
            }

            return JsValue.Undefined;
        });
        Method(form, "checkValidity", 0, (t, _) => CheckFormValidity(This<Element>(t), report: false));
        Method(form, "reportValidity", 0, (t, _) => CheckFormValidity(This<Element>(t), report: true));

        var fieldset = _prototypes["HTMLFieldSetElement"];
        Accessor(fieldset, "elements", t =>
        {
            var wrapper = ThisWrapper(t);
            return wrapper.FormElements ??= new HtmlCollectionWrapper(this, _prototypes["HTMLCollection"], wrapper.Node, childrenOnly: false,
                IsListedElement);
        });
        Accessor(fieldset, "type", _ => "fieldset");
        Accessor(_prototypes["HTMLOutputElement"], "type", _ => "output");

        foreach (var name in new[]
                 {
                     "HTMLButtonElement", "HTMLFieldSetElement", "HTMLInputElement", "HTMLObjectElement", "HTMLOutputElement",
                     "HTMLSelectElement", "HTMLTextAreaElement",
                 })
        {
            var listed = _prototypes[name];
            Accessor(listed, "form", t => Wrap(FormValidation.FormOwner(This<Element>(t))));
            Accessor(listed, "willValidate", t => FormValidation.WillValidate(This<Element>(t)));
            Accessor(listed, "validity", t =>
            {
                var wrapper = ThisWrapper(t);
                return wrapper.Validity ??= new ValidityStateWrapper(this, validity, This<Element>(t));
            });
            Accessor(listed, "validationMessage", t => FormValidation.ValidationMessage(This<Element>(t)) ?? string.Empty);
            Method(listed, "setCustomValidity", 1, (t, args) =>
            {
                This<Element>(t).CustomValidityMessage = Text(args, 0, "setCustomValidity");
                return JsValue.Undefined;
            });
            Method(listed, "checkValidity", 0, (t, _) => CheckValidity(This<Element>(t), report: false));
            Method(listed, "reportValidity", 0, (t, _) => CheckValidity(This<Element>(t), report: true));
        }

        foreach (var name in new[] { "HTMLButtonElement", "HTMLInputElement", "HTMLOutputElement", "HTMLSelectElement", "HTMLTextAreaElement" })
        {
            Accessor(_prototypes[name], "labels", t =>
            {
                var wrapper = ThisWrapper(t);
                var element = This<Element>(t);
                if (!FormValidation.IsLabelable(element))
                {
                    // An input of type hidden is not labelable: no NodeList.
                    return JsValue.Null;
                }

                return wrapper.Labels ??= new NodeListWrapper(this, _prototypes["NodeList"], () => FormValidation.Labels(element));
            });
        }

        var label = _prototypes["HTMLLabelElement"];
        Accessor(label, "control", t => Wrap(FormValidation.LabeledControl(This<Element>(t))));
        Accessor(label, "form", t => Wrap(FormValidation.LabeledControl(This<Element>(t)) is { } control && FormValidation.IsListed(control)
            ? FormValidation.FormOwner(control)
            : null));
        Accessor(label, "htmlFor", t => This<Element>(t).GetAttribute("for") ?? string.Empty,
            (t, value) => This<Element>(t).SetAttribute("for", TypeConverter.ToString(value)));
    }

    // The forms whose reset() runs now (HTML: locked for reset).
    private readonly HashSet<Element> _lockedForReset = [];

    private Element ThisValidity(JsValue thisObject) =>
        thisObject switch
        {
            ValidityStateWrapper wrapper when wrapper.Bindings == this => wrapper.Control,
            ValidityWrapper internals => internals.Target, // internals.validity of a form-associated custom element (#1307)
            _ => throw TypeError("Illegal invocation"),
        };

    /// <summary>
    /// The rendered text fragment (HTML): the text between line breaks as text nodes and a <c>&lt;br&gt;</c> for every
    /// line break (LF, CR, or CR LF as one).
    /// </summary>
    private static DocumentFragment RenderedTextFragment(string input, Dom.Document document)
    {
        var fragment = document.CreateDocumentFragment();
        var start = 0;
        for (var i = 0; i <= input.Length; i++)
        {
            if (i < input.Length && input[i] is not ('\n' or '\r'))
            {
                continue;
            }

            if (i > start)
            {
                fragment.AppendChild(document.CreateTextNode(input[start..i]));
            }

            if (i < input.Length)
            {
                if (input[i] == '\r' && i + 1 < input.Length && input[i + 1] == '\n')
                {
                    i++;
                }

                fragment.AppendChild(document.CreateElement("br"));
            }

            start = i + 1;
        }

        return fragment;
    }

    /// <summary>Merge with the next text node (HTML): the data of the text node after <paramref name="node"/> joins it.</summary>
    private static void MergeWithNextText(Dom.Text node)
    {
        if (node.NextSibling is Dom.Text next)
        {
            node.AppendData(next.Data);
            next.Remove();
        }
    }

    // The listed elements of the form's tree whose form owner is the form, in tree order, without image buttons (as form.elements);
    // form-associated custom elements included (#1307).
    private static IEnumerable<Element> FormControls(Element form) =>
        FormValidation.Descendants(form.GetRootNode()).Where(e => IsListedElement(e) && FormValidation.FormOwner(e) == form
            && !(e.LocalName == "input" && FormValidation.InputType(e) == "image"));

    // The submittable elements whose form owner is the form, image buttons included: the controls the submission validates.
    private static IEnumerable<Element> SubmittableControls(Element form) =>
        FormValidation.Descendants(form.GetRootNode()).Where(e => FormValidation.IsSubmittable(e) && FormValidation.FormOwner(e) == form);

    // Invalid for checkValidity, reportValidity and submission: a candidate for constraint validation with a validity state.
    private static bool IsInvalid(Element control) => FormValidation.WillValidate(control) && FormValidation.Validity(control) != ValidityFlags.None;

    /// <summary>
    /// namedItem of form.elements (HTML 2.7.2.2): null without a match, the element for one, else a live RadioNodeList of the
    /// controls whose id or name is <paramref name="name"/>.
    /// </summary>
    public JsValue FormControlsNamedItem(FormControlsCollectionWrapper collection, string name)
    {
        if (name.Length == 0)
        {
            return JsValue.Null;
        }

        bool Matches(Element e) => e.Id == name || e.GetAttribute("name") == name;
        var matches = collection.Elements().Where(Matches).Take(2).ToList();
        return matches.Count switch
        {
            0 => JsValue.Null,
            1 => Wrap(matches[0]),
            _ => new NodeListWrapper(this, _prototypes["RadioNodeList"], () => [.. collection.Elements().Where(Matches)]),
        };
    }

    // RadioNodeList.value (HTML 2.7.2.2): the value of the first checked radio button of the list ("on" without a value attribute).
    private static string RadioListValue(NodeListWrapper list)
    {
        for (var i = 0; i < list.Length; i++)
        {
            if (list.Item(i) is NodeWrapper { Node: Element radio } && FormValidation.IsRadio(radio) && FormControlState.IsChecked(radio))
            {
                return radio.GetAttribute("value") ?? "on";
            }
        }

        return string.Empty;
    }

    // Setting RadioNodeList.value checks the first radio button with that value, which unchecks the others of its group.
    private static void SetRadioListValue(NodeListWrapper list, string value)
    {
        for (var i = 0; i < list.Length; i++)
        {
            if (list.Item(i) is NodeWrapper { Node: Element radio } && FormValidation.IsRadio(radio) && (radio.GetAttribute("value") ?? "on") == value)
            {
                foreach (var other in FormValidation.RadioGroup(radio))
                {
                    other.GetOrCreateFormState(other.GetAttribute("value") ?? string.Empty).Checked = other == radio;
                    other.NoteFormStateChanged();
                }

                return;
            }
        }
    }

    // checkValidity() and reportValidity() of a control (HTML 4.10.20.3): an invalid candidate gets a cancelable invalid event;
    // reportValidity() then shows the message bubble unless the event was canceled.
    private JsValue CheckValidity(Element control, bool report)
    {
        if (!IsInvalid(control))
        {
            return true;
        }

        if (control.DispatchEvent(new Event("invalid") { Cancelable = true, IsTrusted = true }) && report
            && FormValidation.ValidationMessage(control) is { } message)
        {
            Host.ReportValidity(control, message);
        }

        return false;
    }

    // checkValidity() and reportValidity() of a form (HTML 4.10.20.2, statically validate the constraints): an invalid event at every
    // invalid submittable element of the form; reportValidity() shows the message of the first one whose event was not canceled.
    private JsValue CheckFormValidity(Element form, bool report)
    {
        var invalid = SubmittableControls(form).Where(IsInvalid).ToList();
        var reported = false;
        foreach (var control in invalid)
        {
            if (control.DispatchEvent(new Event("invalid") { Cancelable = true, IsTrusted = true }) && report && !reported
                && FormValidation.ValidationMessage(control) is { } message)
            {
                reported = true;
                Host.ReportValidity(control, message);
            }
        }

        return invalid.Count == 0;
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
            t => TextState(This<Element>(t), selectionAttributes: true) is { } state ? JsNumber.Create(HiddenOffset(state, state.SelectionStart)) : JsValue.Null,
            (t, value) =>
            {
                var state = SelectableState(This<Element>(t));
                var start = SelectionOffset([value], 0);
                SetSelectionRange(state, start, Math.Max(start, state.SelectionEnd), Direction(state));
            });
        Accessor(prototype, "selectionEnd",
            t => TextState(This<Element>(t), selectionAttributes: true) is { } state ? JsNumber.Create(HiddenOffset(state, state.SelectionEnd)) : JsValue.Null,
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

    // A password the host filled does not tell its length through the selection either (#1392).
    private static int HiddenOffset(FormControlState state, int offset) => state.ValueHiddenFromScript ? 0 : offset;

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

    // nonce of HTMLOrSVGElement (HTML 3.2.6.6, #1447): the element's cryptographic nonce, not the content attribute, which nonce
    // hiding empties.
    private void DefineNonce(ObjectInstance prototype) =>
        Accessor(prototype, "nonce", t => This<Element>(t).Nonce, (t, value) => This<Element>(t).Nonce = TypeConverter.ToString(value));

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

    /// <summary>
    /// The URL parts of HTMLHyperlinkElementUtils (HTML 4.6.6; #1517) on a and area: origin, protocol, username, password, host,
    /// hostname, port, pathname, search and hash of the element's href, read and written, and the href stringifier. Without
    /// an href or with one that does not parse, the parts are empty (protocol ":") and the setters change nothing.
    /// </summary>
    private void DefineHyperlinkUtils(ObjectInstance prototype)
    {
        Accessor(prototype, "origin", t => HyperlinkUrl(This<Element>(t)) is { } url ? HyperlinkOrigin(url) : string.Empty);
        foreach (var part in new[] { "protocol", "username", "password", "host", "hostname", "port", "pathname", "search", "hash" })
        {
            Accessor(prototype, part, t => HyperlinkPart(HyperlinkUrl(This<Element>(t)), part),
                (t, value) => SetHyperlinkPart(This<Element>(t), part, TypeConverter.ToString(value)));
        }

        Method(prototype, "toString", 0, (t, _) => ResolveUrl(This<Element>(t), "href"));
    }

    // The element's url: its href parsed as the href getter does; null without one or if it does not parse.
    private static Url? HyperlinkUrl(Element element) =>
        element.GetAttribute("href") is { } href && Url.TryParse(href, element.NodeDocument.Url, out var url) ? url : null;

    // The origin's serialization; a blob: URL has the origin of the URL in its path (URL standard, "origin").
    private static string HyperlinkOrigin(Url url) =>
        url.Scheme == "blob" && Url.TryParse(url.Path, null, out var inner) && inner is { Scheme: "http" or "https" }
            ? inner.Origin.Serialize()
            : url.Origin.Serialize();

    private static string HyperlinkPart(Url? url, string part)
    {
        if (url is null)
        {
            return part == "protocol" ? ":" : string.Empty;
        }

        if (!HasAuthority(url))
        {
            // A URL without an authority (mailto:, javascript:, data:): System.Uri reads mailto:'s user and host into it, so
            // the path, query and fragment come from the serialization.
            var rest = url.Href[(url.Scheme.Length + 1)..];
            var hashAt = rest.IndexOf('#');
            var hash = hashAt < 0 ? string.Empty : rest[hashAt..];
            rest = hashAt < 0 ? rest : rest[..hashAt];
            var queryAt = rest.IndexOf('?');
            return part switch
            {
                "protocol" => url.Scheme + ":",
                "pathname" => queryAt < 0 ? rest : rest[..queryAt],
                "search" => queryAt < 0 || queryAt == rest.Length - 1 ? string.Empty : rest[queryAt..],
                "hash" => hash.Length > 1 ? hash : string.Empty,
                _ => string.Empty,
            };
        }

        var separator = url.UserInfo.IndexOf(':');
        return part switch
        {
            "protocol" => url.Scheme + ":",
            "username" => separator < 0 ? url.UserInfo : url.UserInfo[..separator],
            "password" => separator < 0 ? string.Empty : url.UserInfo[(separator + 1)..],
            "host" => url.Port is { } port ? url.Host + ":" + port.ToString(CultureInfo.InvariantCulture) : url.Host,
            "hostname" => url.Host,
            "port" => url.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            "pathname" => url.Path,
            "search" => url.Query.Length > 0 ? "?" + url.Query : string.Empty,
            _ => url.Fragment.Length > 0 ? "#" + url.Fragment : string.Empty,
        };
    }

    private static bool HasAuthority(Url url) => url.Href.StartsWith(url.Scheme + "://", StringComparison.OrdinalIgnoreCase);

    // The schemes the URL standard calls special: a setter of protocol cannot change a URL from special to not or back.
    private static bool IsSpecialScheme(string scheme) => scheme is "http" or "https" or "ws" or "wss" or "ftp" or "file";

    /// <summary>
    /// A setter of HTMLHyperlinkElementUtils: the element's url with the one part changed, parsed again; if that parses, the
    /// href attribute becomes its serialization ("update href"), otherwise nothing changes.
    /// </summary>
    private static void SetHyperlinkPart(Element element, string part, string value)
    {
        if (HyperlinkUrl(element) is not { } url)
        {
            return;
        }

        var hasAuthority = HasAuthority(url);
        var special = IsSpecialScheme(url.Scheme);
        var scheme = url.Scheme;
        var username = HyperlinkPart(url, "username");
        var password = HyperlinkPart(url, "password");
        var hostname = url.Host;
        var port = HyperlinkPart(url, "port");
        var path = HyperlinkPart(url, "pathname");
        var search = HyperlinkPart(url, "search");
        var hash = HyperlinkPart(url, "hash");
        switch (part)
        {
            case "protocol":
                var newScheme = value.Split(':')[0].ToLowerInvariant();
                if (newScheme.Length == 0 || IsSpecialScheme(newScheme) != special)
                {
                    return;
                }

                scheme = newScheme;
                break;
            case "username" or "password":
                if (!hasAuthority || hostname.Length == 0 || url.Scheme == "file")
                {
                    return;
                }

                if (part == "username")
                {
                    username = Uri.EscapeDataString(value);
                }
                else
                {
                    password = Uri.EscapeDataString(value);
                }

                break;
            case "host" or "hostname":
                var match = System.Text.RegularExpressions.Regex.Match(value, @"^(\[[^\]]*\]|[^:/?#\\]*)(?::(\d*))?");
                if (!hasAuthority || (special && match.Groups[1].Length == 0))
                {
                    return;
                }

                hostname = match.Groups[1].Value;
                if (part == "host" && match.Groups[2].Success)
                {
                    port = match.Groups[2].Value;
                }

                break;
            case "port":
                var digits = new string([.. value.TakeWhile(char.IsAsciiDigit)]);
                if (!hasAuthority || hostname.Length == 0 || url.Scheme == "file" || (value.Length > 0 && digits.Length == 0))
                {
                    return;
                }

                port = digits;
                break;
            case "pathname":
                if (!hasAuthority)
                {
                    return;
                }

                path = value.Replace("?", "%3F", StringComparison.Ordinal).Replace("#", "%23", StringComparison.Ordinal);
                path = path.StartsWith('/') ? path : "/" + path;
                break;
            case "search":
                var query = value.StartsWith('?') ? value[1..] : value;
                search = query.Length == 0 ? string.Empty : "?" + query.Replace("#", "%23", StringComparison.Ordinal);
                break;
            default:
                var fragment = value.StartsWith('#') ? value[1..] : value;
                hash = fragment.Length == 0 ? string.Empty : "#" + fragment;
                break;
        }

        var href = new System.Text.StringBuilder(scheme).Append(':');
        if (hasAuthority)
        {
            href.Append("//");
            if (username.Length > 0 || password.Length > 0)
            {
                href.Append(username).Append(password.Length > 0 ? ":" + password : string.Empty).Append('@');
            }

            href.Append(hostname).Append(port.Length > 0 ? ":" + port : string.Empty);
        }

        href.Append(path).Append(search).Append(hash);
        if (Url.TryParse(href.ToString(), null, out var changed) && changed is not null)
        {
            element.SetAttribute("href", changed.Href);
        }
    }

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
            // A password the host filled reads empty until the person interacts with the page (#1392).
            if (input.FormState is { ValueHiddenFromScript: true })
            {
                return string.Empty;
            }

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
