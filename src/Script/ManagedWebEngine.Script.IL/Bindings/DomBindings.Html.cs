using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The lists (NodeList, HTMLCollection, NamedNodeMap, DOMTokenList), Attr, HTMLElement with its interfaces from the shared
/// table (reflected attributes), innerHTML/outerHTML/insertAdjacent*, element.style and element.dataset (#1474).
/// </summary>
internal sealed partial class DomBindings
{
    private readonly ConditionalWeakTable<Element, StyleData> _styles = new();
    private readonly ConditionalWeakTable<Element, DatasetData> _datasets = new();
    private readonly Dictionary<string, string> _htmlInterfaceByLocalName = new(StringComparer.Ordinal);
    private CssPropertyNames? _cssNames;

    /// <summary>The realm's known CSS property names: a property is known when the cascade's parse keeps it with <c>inherit</c>.</summary>
    private CssPropertyNames CssNames => _cssNames ??= new CssPropertyNames(name => Realm.Host.ParseStyleDeclarations(name + ": inherit").Count > 0);

    /// <summary>
    /// The selection API of text controls (HTML 4.10.18.6): select(), setSelectionRange() and selectionStart, selectionEnd and
    /// selectionDirection on the form control state's selection, as Jint's (#1308, #1638).
    /// </summary>
    private IEnumerable<InterfaceMember> TextSelectionMembers() =>
    [
        new OperationMember("select", 0, (self, _) =>
        {
            if (TextState(This<Element>(self), selectionAttributes: false) is { } state)
            {
                state.Select(0, state.Value.Length);
            }

            return Undefined.Value;
        }),
        new OperationMember("setSelectionRange", 2, (self, args) =>
        {
            var state = SelectableState(This<Element>(self));
            SetSelectionRange(state, SelectionOffset(WebIdl.Arg(args, 0)), SelectionOffset(WebIdl.Arg(args, 1)),
                args.Length > 2 && args[2] is not Undefined ? WebIdl.DomString(args[2]) : null);
            return Undefined.Value;
        }),
        new AttributeMember("selectionStart",
            self => TextState(This<Element>(self), selectionAttributes: true) is { } state ? (double)HiddenOffset(state, state.SelectionStart) : null!,
            (self, value) =>
            {
                var state = SelectableState(This<Element>(self));
                var start = SelectionOffset(value);
                SetSelectionRange(state, start, Math.Max(start, state.SelectionEnd), Direction(state));
            }),
        new AttributeMember("selectionEnd",
            self => TextState(This<Element>(self), selectionAttributes: true) is { } state ? (double)HiddenOffset(state, state.SelectionEnd) : null!,
            (self, value) =>
            {
                var state = SelectableState(This<Element>(self));
                SetSelectionRange(state, state.SelectionStart, SelectionOffset(value), Direction(state));
            }),
        new AttributeMember("selectionDirection",
            self => TextState(This<Element>(self), selectionAttributes: true) is { } state ? Direction(state) : null!,
            (self, value) =>
            {
                var state = SelectableState(This<Element>(self));
                SetSelectionRange(state, state.SelectionStart, state.SelectionEnd, WebIdl.DomString(value));
            }),
    ];

    // A text control's value for its form control state, as setRangeText takes it: a textarea's text, an input's attribute.
    private static string TextControlValue(Element element) =>
        element.LocalName == "textarea" ? element.TextContent ?? string.Empty : element.GetAttribute("value") ?? string.Empty;

    // The state of a text control the selection API applies to; null for other inputs.
    private static FormControlState? TextState(Element element, bool selectionAttributes) =>
        TextControlOperations.SelectionApplies(element, selectionAttributes) ? element.GetOrCreateFormState(TextControlValue(element)) : null;

    private static FormControlState SelectableState(Element element) =>
        TextControlOperations.SelectableState(element, () => TextControlValue(element));

    // A password the host filled does not tell its length through the selection either (#1392).
    private static int HiddenOffset(FormControlState state, int offset) => state.ValueHiddenFromScript ? 0 : offset;

    private static int SelectionOffset(object value) => (int)Math.Min(int.MaxValue, Operations.ToUint32(Operations.ToNumber(value)));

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

    private IEnumerable<InterfaceDefinition> CollectionInterfaces() =>
    [
        new("NodeList", null, 0, null,
        [
            new AttributeMember("length", self => (double)This<NodeListData>(self).Items.Count),
            new OperationMember("item", 1, (self, args) =>
            {
                var items = This<NodeListData>(self).Items;
                WebIdl.Require(args, 1, "NodeList", "item");
                var index = UnsignedLong(WebIdl.Arg(args, 0));
                return index < items.Count ? Wrap(items[(int)index]) : null!;
            }),
            .. ArrayIteration(withForEach: true),
        ]),
        new("HTMLCollection", null, 0, null,
        [
            new AttributeMember("length", self => (double)This<HtmlCollectionData>(self).Items.Count),
            new OperationMember("item", 1, (self, args) =>
            {
                var items = This<HtmlCollectionData>(self).Items;
                WebIdl.Require(args, 1, "HTMLCollection", "item");
                var index = UnsignedLong(WebIdl.Arg(args, 0));
                return index < items.Count ? Wrap(items[(int)index]) : null!;
            }),
            new OperationMember("namedItem", 1, (self, args) =>
            {
                var items = This<HtmlCollectionData>(self).Items;
                WebIdl.Require(args, 1, "HTMLCollection", "namedItem");
                var name = WebIdl.DomString(args[0]);
                return Wrap(name.Length == 0 ? null
                    : items.FirstOrDefault(e => e.GetAttribute("id") == name)
                      ?? items.FirstOrDefault(e => e.IsHtml && e.GetAttribute("name") == name));
            }),
            .. ArrayIteration(withForEach: false),
        ]),
        new("NamedNodeMap", null, 0, null,
        [
            new AttributeMember("length", self => (double)This<NamedNodeMapData>(self).Owner.Attributes.Count),
            new OperationMember("item", 1, (self, args) =>
            {
                var owner = This<NamedNodeMapData>(self).Owner;
                WebIdl.Require(args, 1, "NamedNodeMap", "item");
                var index = UnsignedLong(WebIdl.Arg(args, 0));
                return index < owner.Attributes.Count ? Wrap(AttrOf(owner, owner.Attributes[(int)index])) : null!;
            }),
            new OperationMember("getNamedItem", 1, (self, args) =>
            {
                var owner = This<NamedNodeMapData>(self).Owner;
                WebIdl.Require(args, 1, "NamedNodeMap", "getNamedItem");
                return NodeOperations.FindAttribute(owner, WebIdl.DomString(args[0])) is { } attribute ? Wrap(AttrOf(owner, attribute)) : null!;
            }),
            new OperationMember("getNamedItemNS", 2, (self, args) =>
            {
                var owner = This<NamedNodeMapData>(self).Owner;
                WebIdl.Require(args, 2, "NamedNodeMap", "getNamedItemNS");
                var (ns, local) = (NullableString(args[0]), WebIdl.DomString(args[1]));
                foreach (var attribute in owner.Attributes)
                {
                    if (attribute.NamespaceUri == (ns is { Length: 0 } ? null : ns) && attribute.LocalName == local)
                    {
                        return Wrap(AttrOf(owner, attribute));
                    }
                }

                return null!;
            }),
            .. ArrayIteration(withForEach: false),
        ]),
        new("Attr", null, 0, null,
        [
            new AttributeMember("name", self => This<AttrData>(self).Attribute.QualifiedName),
            new AttributeMember("nodeName", self => This<AttrData>(self).Attribute.QualifiedName),
            new AttributeMember("localName", self => This<AttrData>(self).Attribute.LocalName),
            new AttributeMember("namespaceURI", self => (object?)This<AttrData>(self).Attribute.NamespaceUri ?? null!),
            new AttributeMember("prefix", self => (object?)This<AttrData>(self).Attribute.Prefix ?? null!),
            new AttributeMember("nodeType", _ => 2.0),
            new AttributeMember("specified", _ => true),
            new AttributeMember("ownerElement", self => This<AttrData>(self) is { Attached: true } attr ? Wrap(attr.Owner) : null!),
            new AttributeMember("value", self => This<AttrData>(self).Value, (self, value) =>
            {
                var attr = This<AttrData>(self);
                var text = WebIdl.DomString(value);
                if (!attr.Attached)
                {
                    attr.Attribute = attr.Attribute with { Value = text };
                }
                else if (attr.Attribute.NamespaceUri is null)
                {
                    attr.Owner.SetAttribute(attr.Attribute.QualifiedName, text);
                }
                else
                {
                    attr.Owner.SetAttributeNS(attr.Attribute.NamespaceUri, attr.Attribute.QualifiedName, text);
                }
            }),
        ]),
        new("DOMTokenList", null, 0, null,
        [
            new AttributeMember("length", self => (double)This<TokenListData>(self).Tokens.Count),
            new AttributeMember("value", self => TokenValue(This<TokenListData>(self)), (self, value) =>
            {
                var list = This<TokenListData>(self);
                list.Owner.SetAttribute(list.AttributeName, WebIdl.DomString(value));
            }),
            new OperationMember("toString", 0, (self, _) => TokenValue(This<TokenListData>(self))),
            new OperationMember("item", 1, (self, args) =>
            {
                var tokens = This<TokenListData>(self).Tokens;
                WebIdl.Require(args, 1, "DOMTokenList", "item");
                var index = UnsignedLong(WebIdl.Arg(args, 0));
                return index < tokens.Count ? tokens[(int)index] : null!;
            }),
            new OperationMember("contains", 1, (self, args) =>
            {
                var list = This<TokenListData>(self);
                WebIdl.Require(args, 1, "DOMTokenList", "contains");
                return list.Tokens.Contains(WebIdl.DomString(args[0]));
            }),
            new OperationMember("add", 0, (self, args) =>
            {
                var list = This<TokenListData>(self);
                DomTokenListOperations.Add(list.Owner, list.AttributeName, [.. args.Select(WebIdl.DomString)]);
                return Undefined.Value;
            }),
            new OperationMember("remove", 0, (self, args) =>
            {
                var list = This<TokenListData>(self);
                DomTokenListOperations.Remove(list.Owner, list.AttributeName, [.. args.Select(WebIdl.DomString)]);
                return Undefined.Value;
            }),
            new OperationMember("toggle", 1, (self, args) =>
            {
                var list = This<TokenListData>(self);
                WebIdl.Require(args, 1, "DOMTokenList", "toggle");
                return DomTokenListOperations.Toggle(list.Owner, list.AttributeName, WebIdl.DomString(args[0]),
                    WebIdl.Arg(args, 1) is Undefined ? null : WebIdl.Boolean(args[1]));
            }),
            new OperationMember("replace", 2, (self, args) =>
            {
                var list = This<TokenListData>(self);
                WebIdl.Require(args, 2, "DOMTokenList", "replace");
                return DomTokenListOperations.Replace(list.Owner, list.AttributeName, WebIdl.DomString(args[0]), WebIdl.DomString(args[1]));
            }),
            .. ArrayIteration(withForEach: true),
        ]),
    ];

    private static string TokenValue(TokenListData list) => DomTokenListOperations.Value(list.Owner, list.AttributeName);

    /// <summary>
    /// The iteration of the lists as browsers give it: Array.prototype's own functions (they work on any array-like), with
    /// forEach, keys, values and entries on NodeList and DOMTokenList, and @@iterator on every list (WebIDL 3.7.9).
    /// </summary>
    private IEnumerable<InterfaceMember> ArrayIteration(bool withForEach)
    {
        var array = Realm.ArrayPrototype;
        if (withForEach)
        {
            foreach (var name in new[] { "forEach", "keys", "values", "entries" })
            {
                yield return new FunctionMember(name, (JsFunction)array.GetOwn(name)!.Value, Enumerable: true);
            }
        }

        yield return new FunctionMember("@@iterator", (JsFunction)array.GetOwn("values")!.Value, Enumerable: false);
    }

    private IEnumerable<InterfaceDefinition> HtmlInterfaceDefinitions()
    {
        yield return new InterfaceDefinition("HTMLElement", "Element", 0, null,
        [
            .. HtmlInterfaces.HtmlElementAttributes.Select(Reflected),
            .. HtmlOrSvgMembers(),
            // contentEditable and isContentEditable (HTML 6.8.1) and draggable (HTML 6.11.6), as Jint's (#1385, #1424).
            new AttributeMember("contentEditable", self => ContentEditable.Get(This<Element>(self)), (self, value) =>
            {
                var text = WebIdl.DomString(value);
                if (!ContentEditable.TrySet(This<Element>(self), text))
                {
                    throw DomError("SyntaxError", "Failed to set the 'contentEditable' property on 'HTMLElement': The value provided ('" + text
                        + "') is not one of 'true', 'false', 'plaintext-only', or 'inherit'.");
                }
            }),
            new AttributeMember("isContentEditable", self => ContentEditable.IsContentEditable(This<Element>(self))),
            new AttributeMember("draggable", self => Draggable.Of(This<Element>(self)),
                (self, value) => This<Element>(self).SetAttribute(AttributeNames.Draggable, WebIdl.Boolean(value) ? "true" : "false")),
            // translate (HTML 3.2.6.8): the translation mode, "yes" or "" enabled and "no" disabled, inherited from the parent
            // element otherwise, enabled at the root; the setter writes "yes" or "no".
            new AttributeMember("translate", self => TranslateEnabled(This<Element>(self)),
                (self, value) => This<Element>(self).SetAttribute("translate", WebIdl.Boolean(value) ? "yes" : "no")),
            // click() (HTML 6.4.6) through the shared ClickOperations, as Jint's (#1614).
            new OperationMember("click", 0, (self, _) =>
            {
                ClickOperations.Click(This<Element>(self));
                return Undefined.Value;
            }),
            // contentEditable and isContentEditable (HTML 6.8.1), as Jint's (#1385, #1638).
            new AttributeMember("contentEditable", self => ContentEditable.Get(This<Element>(self)), (self, value) =>
            {
                var text = WebIdl.DomString(value);
                if (!ContentEditable.TrySet(This<Element>(self), text))
                {
                    throw DomError("SyntaxError", "Failed to set the 'contentEditable' property on 'HTMLElement': The value provided ('"
                        + text + "') is not one of 'true', 'false', 'plaintext-only', or 'inherit'.");
                }
            }),
            new AttributeMember("isContentEditable", self => ContentEditable.IsContentEditable(This<Element>(self))),
            // innerText and outerText (HTML 3.2.7, #1403, #1571): the rendered text the host computes from the layout, set
            // through the shared RenderedTextOperations, as Jint's.
            new AttributeMember("innerText", self => Realm.Host.GetInnerText(This<Element>(self)),
                (self, value) => RenderedTextOperations.SetInnerText(This<Element>(self), NullToEmpty(value))),
            new AttributeMember("outerText", self => Realm.Host.GetInnerText(This<Element>(self)), (self, value) =>
            {
                if (!RenderedTextOperations.SetOuterText(This<Element>(self), NullToEmpty(value)))
                {
                    throw DomError("NoModificationAllowedError", "Failed to set the 'outerText' property on 'HTMLElement': The element has no parent.");
                }
            }),
        ], HtmlConstructor: true);
        yield return new InterfaceDefinition("HTMLUnknownElement", "HTMLElement", 0, null, []);

        // The SVG element interfaces, as Jint's (#1258, #1448): style, dataset and focus as on HTMLElement, and createSVGRect (a
        // zero DOMRect, SVGRect being DOMRect's legacy alias).
        yield return new InterfaceDefinition("SVGElement", "Element", 0, null, [.. HtmlOrSvgMembers()]);
        yield return new InterfaceDefinition("SVGGraphicsElement", "SVGElement", 0, null, []);
        yield return new InterfaceDefinition("SVGSVGElement", "SVGGraphicsElement", 0, null,
        [
            new OperationMember("createSVGRect", 0, (self, _) =>
            {
                This<Element>(self);
                return Wrap(new RectData(0, 0, 0, 0, readOnly: false));
            }),
        ]);
        yield return new InterfaceDefinition("SVGAElement", "SVGGraphicsElement", 0, null, []);
        foreach (var definition in HtmlInterfaces.All)
        {
            foreach (var localName in definition.LocalNames)
            {
                _htmlInterfaceByLocalName[localName] = definition.Name;
            }

            List<InterfaceMember> members = [.. definition.Attributes.Select(Reflected)];
            if (definition.Name == "HTMLTemplateElement")
            {
                members.Add(new AttributeMember("content", self => Wrap(This<TemplateElement>(self).Content)));
                // Declarative shadow DOM (#1636, as Jint's #1305): shadowRootMode is an enumerated attribute limited to
                // known values, the others boolean attributes.
                members.Add(new AttributeMember("shadowRootMode", self => This<Element>(self).GetAttribute("shadowrootmode")?.ToLowerInvariant() switch
                {
                    "open" => "open",
                    "closed" => "closed",
                    _ => string.Empty,
                }, (self, value) => This<Element>(self).SetAttribute("shadowrootmode", WebIdl.DomString(value))));
                members.Add(Reflected(new ReflectedAttribute("shadowRootDelegatesFocus", ReflectKind.Bool)));
                members.Add(Reflected(new ReflectedAttribute("shadowRootClonable", ReflectKind.Bool)));
                members.Add(Reflected(new ReflectedAttribute("shadowRootSerializable", ReflectKind.Bool)));
            }
            else if (definition.Name is "HTMLInputElement" or "HTMLButtonElement")
            {
                var defaultType = definition.Name == "HTMLInputElement" ? "text" : "submit";
                members.Add(new AttributeMember("type", self => AttributeReflection.EnumeratedType(This<Element>(self), defaultType),
                    (self, value) => This<Element>(self).SetAttribute("type", WebIdl.DomString(value))));
                if (definition.Name == "HTMLInputElement")
                {
                    // checked reads and writes the form control state, which the attribute only initialises, as Jint's (#1180, #1582).
                    members.Add(new AttributeMember("checked", self => FormControlState.IsChecked(This<Element>(self)), (self, value) =>
                    {
                        var element = This<Element>(self);
                        element.GetOrCreateFormState(element.GetAttribute("value") ?? string.Empty).Checked = WebIdl.Boolean(value);
                    }));
                }
            }

            if (definition.Name == "HTMLFormElement")
            {
                // form.elements, length and reset() (HTML 4.10.3), as Jint's: the listed elements whose form owner is the form, in
                // tree order, without image buttons; reset() fires reset and, unless it is cancelled, resets the controls.
                members.Add(new AttributeMember("elements", self =>
                {
                    var form = This<Element>(self);
                    return Wrap(new HtmlCollectionData(form.GetRootNode(), childrenOnly: false, element => IsFormControl(form, element)));
                }));
                members.Add(new AttributeMember("length", self =>
                {
                    var form = This<Element>(self);
                    return (double)FormValidation.Descendants(form.GetRootNode()).Count(element => IsFormControl(form, element));
                }));
                members.Add(new OperationMember("reset", 0, (self, _) =>
                {
                    var form = This<Element>(self);
                    if (_lockedForReset.Add(form))
                    {
                        try
                        {
                            if (form.DispatchEvent(new Event("reset") { Bubbles = true, Cancelable = true, IsTrusted = true }))
                            {
                                Realm.Host.ResetForm(form);
                            }
                        }
                        finally
                        {
                            _lockedForReset.Remove(form);
                        }
                    }

                    return Undefined.Value;
                }));
            }

            if (definition.Name == "HTMLFieldSetElement")
            {
                // fieldset.elements (HTML 4.10.15): the listed elements below the fieldset, as Jint's.
                members.Add(new AttributeMember("elements", self =>
                    Wrap(new HtmlCollectionData(This<Element>(self), childrenOnly: false, IsListedElement))));
            }

            if (definition.Name == "HTMLLabelElement")
            {
                // label.control, form and htmlFor (HTML 4.10.4), as Jint's.
                members.Add(new AttributeMember("control", self => Wrap(FormValidation.LabeledControl(This<Element>(self)))));
                members.Add(new AttributeMember("form", self =>
                    Wrap(FormValidation.LabeledControl(This<Element>(self)) is { } control && FormValidation.IsListed(control)
                        ? FormValidation.FormOwner(control)
                        : null)));
                members.Add(new AttributeMember("htmlFor", self => This<Element>(self).GetAttribute("for") ?? string.Empty,
                    (self, value) => This<Element>(self).SetAttribute("for", WebIdl.DomString(value))));
            }

            if (definition.Name == "HTMLSelectElement")
            {
                // select.options (HTML 4.10.7, #1607): the select's list of options as a live HTMLCollection, as Jint's.
                members.Add(new AttributeMember("options", self => Wrap(_options.GetValue(This<Element>(self),
                    select => new HtmlCollectionData(select, childrenOnly: false, element => FormValidation.IsListedOption(select, element))))));
            }

            if (definition.Name is "HTMLButtonElement" or "HTMLFieldSetElement" or "HTMLInputElement" or "HTMLObjectElement"
                or "HTMLOutputElement" or "HTMLSelectElement" or "HTMLTextAreaElement")
            {
                // The form owner of a listed element (HTML 4.10.17.3), as Jint's (#1638).
                members.Add(new AttributeMember("form", self => Wrap(FormValidation.FormOwner(This<Element>(self)))));
            }

            if (definition.Name is "HTMLInputElement" or "HTMLTextAreaElement")
            {
                members.AddRange(TextSelectionMembers());
                members.Add(new OperationMember("setRangeText", 1, (self, args) =>
                {
                    var element = This<Element>(self);
                    var ranged = args.Length > 2;
                    TextControlOperations.SetRangeText(element, () => element.GetAttribute("value") ?? string.Empty, args.Length,
                        WebIdl.DomString(WebIdl.Arg(args, 0)), ranged ? UnsignedLong(args[1]) : null, ranged ? UnsignedLong(args[2]) : null,
                        args.Length > 3 && args[3] is not Undefined ? WebIdl.DomString(args[3]) : "preserve");
                    return Undefined.Value;
                }));
            }

            yield return new InterfaceDefinition(definition.Name, definition.Parent, 0, null, members, HtmlConstructor: true);
        }

        // One interface for element.style and getComputedStyle (CSSOM 6.7): a declaration block, or a computed style, which is
        // read-only (#1493: two interfaces of the same name left the computed style with the block's prototype).
        yield return new InterfaceDefinition("CSSStyleDeclaration", null, 0, null,
        [
            new AttributeMember("cssText",
                self => StyleMember(self, style => style.Block.CssText, computed => string.Join(" ", computed.Select(pair => $"{pair.Key}: {pair.Value};"))),
                (self, value) => StyleMember(self, style =>
                {
                    style.Block.SetCssText(NullToEmpty(value));
                    return Undefined.Value;
                }, _ => throw ComputedStyleReadOnly("set the 'cssText' property on"))),
            new AttributeMember("length", self => StyleMember(self, style => (double)style.Block.Count, computed => (double)computed.Count)),
            new AttributeMember("parentRule", self => StyleMember(self, style => Wrap(style.Rule), _ => null!)),
            new AttributeMember("cssFloat",
                self => StyleMember(self, style => style.Block.GetPropertyValue("float"), computed => computed.GetValueOrDefault("float", string.Empty)),
                (self, value) => StyleMember(self, style =>
                {
                    style.Block.SetProperty("float", NullToEmpty(value), string.Empty);
                    return Undefined.Value;
                }, _ => throw ComputedStyleReadOnly("set the 'cssFloat' property on"))),
            new OperationMember("item", 1, (self, args) => StyleMember(self, style =>
            {
                WebIdl.Require(args, 1, "CSSStyleDeclaration", "item");
                return style.Block.Item(UnsignedLong(args[0])) ?? string.Empty;
            }, computed =>
            {
                var index = args.Length > 0 ? Operations.ToUint32(Operations.ToNumber(args[0])) : 0;
                return index < computed.Count ? computed.Keys.ElementAt((int)index) : string.Empty;
            })),
            new OperationMember("getPropertyValue", 1, (self, args) => StyleMember(self, style =>
            {
                WebIdl.Require(args, 1, "CSSStyleDeclaration", "getPropertyValue");
                return style.Block.GetPropertyValue(WebIdl.DomString(args[0]));
            }, computed =>
            {
                WebIdl.Require(args, 1, "CSSStyleDeclaration", "getPropertyValue");
                var name = WebIdl.DomString(args[0]);
                return computed.TryGetValue(name.StartsWith("--", StringComparison.Ordinal) ? name : name.ToLowerInvariant(), out var value)
                    ? value
                    : string.Empty;
            })),
            new OperationMember("getPropertyPriority", 1, (self, args) => StyleMember(self, style =>
            {
                WebIdl.Require(args, 1, "CSSStyleDeclaration", "getPropertyPriority");
                return style.Block.GetPropertyPriority(WebIdl.DomString(args[0]));
            }, _ => string.Empty)),
            new OperationMember("setProperty", 2, (self, args) => StyleMember(self, style =>
            {
                WebIdl.Require(args, 2, "CSSStyleDeclaration", "setProperty");
                style.Block.SetProperty(WebIdl.DomString(args[0]), NullToEmpty(args[1]), WebIdl.Arg(args, 2) is Undefined ? string.Empty : NullToEmpty(args[2]));
                return Undefined.Value;
            }, _ => throw ComputedStyleReadOnly("execute 'setProperty' on"))),
            new OperationMember("removeProperty", 1, (self, args) => StyleMember(self, style =>
            {
                WebIdl.Require(args, 1, "CSSStyleDeclaration", "removeProperty");
                return style.Block.RemoveProperty(WebIdl.DomString(args[0]));
            }, _ => throw ComputedStyleReadOnly("execute 'removeProperty' on"))),
            .. ArrayIteration(withForEach: false),
        ]);
        yield return new InterfaceDefinition("DOMStringMap", null, 0, null, []);
    }

    /// <summary>The members of HTMLOrSVGElement and ElementCSSInlineStyle that HTMLElement and SVGElement share.</summary>
    private IEnumerable<InterfaceMember> HtmlOrSvgMembers() =>
    [
        new AttributeMember("style", self => Wrap(_styles.GetValue(This<Element>(self), key => new StyleData(key,
                new StyleDeclarationBlock(() => key.GetAttribute("style") ?? string.Empty, text => key.SetAttribute("style", text), ParseCss, CssNames)))),
            (self, value) => This<Element>(self).SetAttribute("style", WebIdl.DomString(value))),
        new AttributeMember("dataset", self => Wrap(_datasets.GetValue(This<Element>(self), key => new DatasetData(key)))),
        // tabIndex, focus() and blur() of HTMLOrSVGElement (HTML 6.6.3 and 6.6.4) through the engine's focus hooks, as
        // Jint's (#1571; Blazor focuses the heading after each navigation).
        new AttributeMember("tabIndex", self => (double)FocusOperations.TabIndex(This<Element>(self)),
            (self, value) => FocusOperations.SetTabIndex(This<Element>(self), Operations.ToInt32(value))),
        new OperationMember("focus", 0, (self, _) =>
        {
            FocusOperations.Focus(This<Element>(self));
            return Undefined.Value;
        }),
        new OperationMember("blur", 0, (self, _) =>
        {
            FocusOperations.Blur(This<Element>(self));
            return Undefined.Value;
        }),
    ];

    // The forms whose reset() runs now (HTML: locked for reset).
    private readonly HashSet<Element> _lockedForReset = [];

    /// <summary>A listed element of the form: a form control or a form-associated custom element once it is custom.</summary>
    private static bool IsListedElement(Element element) =>
        element.IsHtml && element.LocalName is "button" or "fieldset" or "input" or "object" or "output" or "select" or "textarea"
        || FormValidation.IsFormAssociatedCustomElement(element) && element.CustomElementState == CustomElementState.Custom;

    private static bool IsFormControl(Element form, Element element) => IsListedElement(element) && FormValidation.FormOwner(element) == form
        && !(element.LocalName == "input" && FormValidation.InputType(element) == "image");

    private static bool TranslateEnabled(Element element)
    {
        for (Element? current = element; current is not null; current = current.ParentElement)
        {
            switch (current.GetAttribute("translate")?.ToLowerInvariant())
            {
                case "yes" or "":
                    return true;
                case "no":
                    return false;
            }
        }

        return true;
    }

    private AttributeMember Reflected(ReflectedAttribute attribute) => new(attribute.Name,
        self => AttributeReflection.Get(This<Element>(self), attribute),
        (self, value) =>
        {
            var element = This<Element>(self);
            switch (attribute.Kind)
            {
                case ReflectKind.Bool:
                    AttributeReflection.SetBool(element, attribute.Name, WebIdl.Boolean(value));
                    break;
                case ReflectKind.UnsignedLong:
                    AttributeReflection.SetUnsignedLong(element, attribute.Name, UnsignedLong(value));
                    break;
                default:
                    AttributeReflection.SetText(element, attribute.Name, WebIdl.DomString(value));
                    break;
            }
        });

    /// <summary>innerHTML, outerHTML and the insertAdjacent methods of Element, on the host's parser and serializer.</summary>
    private IEnumerable<InterfaceMember> MarkupMembers() =>
    [
        new AttributeMember("innerHTML", self => Realm.Host.SerializeNode(This<Element>(self), includeNode: false), (self, value) =>
        {
            var target = This<Element>(self);
            MarkupOperations.ReplaceChildren(target, Realm.Host.ParseFragment(NullToEmpty(value), target));
        }),
        new AttributeMember("outerHTML", self => Realm.Host.SerializeNode(This<Element>(self), includeNode: true), (self, value) =>
        {
            var target = This<Element>(self);
            var markup = NullToEmpty(value);
            MarkupOperations.ReplaceWithMarkup(target, context => Realm.Host.ParseFragment(markup, context));
        }),
        new OperationMember("insertAdjacentHTML", 2, (self, args) =>
        {
            var target = This<Element>(self);
            WebIdl.Require(args, 2, "Element", "insertAdjacentHTML");
            var where = Position(WebIdl.DomString(args[0]), "insertAdjacentHTML");
            var markup = WebIdl.DomString(args[1]);
            var context = MarkupOperations.InsertAdjacentHtmlContext(target, where)
                ?? throw new DomException("NoModificationAllowedError", "Failed to execute 'insertAdjacentHTML': the element has no parent element.");
            MarkupOperations.InsertAdjacent(target, where, Realm.Host.ParseFragment(markup, context));
            return Undefined.Value;
        }),
        new OperationMember("insertAdjacentElement", 2, (self, args) =>
        {
            var target = This<Element>(self);
            WebIdl.Require(args, 2, "Element", "insertAdjacentElement");
            // The arguments are converted before the steps (WebIDL): a non-element is a TypeError before the position's SyntaxError.
            var whereText = WebIdl.DomString(args[0]);
            if (args[1] is not HostObject { Target: Element inserted } wrapper || wrapper.Bindings != this)
            {
                throw Operations.TypeError("Failed to execute 'insertAdjacentElement' on 'Element': parameter 2 is not of type 'Element'.");
            }

            var where = Position(whereText, "insertAdjacentElement");

            return Wrap(MarkupOperations.InsertAdjacent(target, where, inserted));
        }),
        new OperationMember("insertAdjacentText", 2, (self, args) =>
        {
            var target = This<Element>(self);
            WebIdl.Require(args, 2, "Element", "insertAdjacentText");
            var where = Position(WebIdl.DomString(args[0]), "insertAdjacentText");
            MarkupOperations.InsertAdjacent(target, where, target.NodeDocument.CreateTextNode(WebIdl.DomString(args[1])));
            return Undefined.Value;
        }),
    ];

    private static string Position(string where, string method) =>
        MarkupOperations.Position(where) ?? throw new DomException("SyntaxError", MarkupOperations.PositionError(method, where));

    /// <summary>The host's parse of a declaration block as the shared style steps take it.</summary>
    private IReadOnlyList<CssDeclaration> ParseCss(string text) =>
        [.. Realm.Host.ParseStyleDeclarations(text).Select(declaration => new CssDeclaration(declaration.Property, declaration.Value, declaration.Important))];

    /// <summary>The indexed and named properties of a CSSStyleDeclaration: the declarations' properties by index, the known CSS properties by camelCase or dashed name.</summary>
    private NamedObject StyleObject(JsObject prototype, StyleData style) => new(prototype, style, this,
        key => JsObject.IsIndex(key) ? style.Block.Item(long.Parse(key, System.Globalization.CultureInfo.InvariantCulture))
            : style.Block.Names.PropertyName(key) is { } name ? style.Block.GetPropertyValue(name) : null,
        (key, value) =>
        {
            if (JsObject.IsIndex(key))
            {
                // The indexed properties are read-only.
                return true;
            }

            if (style.Block.Names.PropertyName(key) is not { } name)
            {
                return false;
            }

            style.Block.SetProperty(name, NullToEmpty(value), string.Empty);
            return true;
        },
        _ => false,
        () => Enumerable.Range(0, style.Block.Count).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    private NamedObject DatasetObject(JsObject prototype, DatasetData dataset) => new(prototype, dataset, this,
        key => dataset.Owner.GetAttribute(DatasetNames.AttributeName(key)),
        (key, value) =>
        {
            if (!DatasetNames.IsValidPropertyName(key))
            {
                throw DomError("SyntaxError", $"Failed to set the '{key}' property on 'DOMStringMap': '{key}' is not a valid property name.");
            }

            Guard(() =>
            {
                dataset.Owner.SetAttribute(DatasetNames.AttributeName(key), WebIdl.DomString(value));
                return Undefined.Value;
            });
            return true;
        },
        key => dataset.Owner.HasAttribute(DatasetNames.AttributeName(key)) && dataset.Owner.RemoveAttribute(DatasetNames.AttributeName(key)),
        () => DatasetNames.Of(dataset.Owner));
}
