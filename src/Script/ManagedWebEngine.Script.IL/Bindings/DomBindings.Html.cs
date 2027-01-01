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
            new OperationMember("add", 0, (self, args) => Guard(() =>
            {
                var list = This<TokenListData>(self);
                DomTokenListOperations.Add(list.Owner, list.AttributeName, [.. args.Select(WebIdl.DomString)]);
                return Undefined.Value;
            })),
            new OperationMember("remove", 0, (self, args) => Guard(() =>
            {
                var list = This<TokenListData>(self);
                DomTokenListOperations.Remove(list.Owner, list.AttributeName, [.. args.Select(WebIdl.DomString)]);
                return Undefined.Value;
            })),
            new OperationMember("toggle", 1, (self, args) => Guard(() =>
            {
                var list = This<TokenListData>(self);
                WebIdl.Require(args, 1, "DOMTokenList", "toggle");
                return DomTokenListOperations.Toggle(list.Owner, list.AttributeName, WebIdl.DomString(args[0]),
                    WebIdl.Arg(args, 1) is Undefined ? null : WebIdl.Boolean(args[1]));
            })),
            new OperationMember("replace", 2, (self, args) => Guard(() =>
            {
                var list = This<TokenListData>(self);
                WebIdl.Require(args, 2, "DOMTokenList", "replace");
                return DomTokenListOperations.Replace(list.Owner, list.AttributeName, WebIdl.DomString(args[0]), WebIdl.DomString(args[1]));
            })),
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

    // HTML's "click in progress flag" of each element whose click() runs, kept with the element for every realm that reaches it.
    private static readonly ConditionalWeakTable<Element, object> ClicksInProgress = new();

    private IEnumerable<InterfaceDefinition> HtmlInterfaceDefinitions()
    {
        yield return new InterfaceDefinition("HTMLElement", "Element", 0, null,
        [
            .. HtmlInterfaces.HtmlElementAttributes.Select(Reflected),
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
            // click() (HTML 6.4.6): nothing for a disabled form control or while the element's click is in progress, otherwise a
            // synthetic click, untrusted, that bubbles, is cancelable and composed.
            new OperationMember("click", 0, (self, _) =>
            {
                var element = This<Element>(self);
                if (element.LocalName is "button" or "input" or "select" or "textarea" or "fieldset" && FormValidation.IsDisabled(element)
                    || !ClicksInProgress.TryAdd(element, element))
                {
                    return Undefined.Value;
                }

                try
                {
                    element.DispatchEvent(new MouseEvent("click")
                    {
                        Bubbles = true, Cancelable = true, Composed = true, View = element.NodeDocument.DefaultView,
                    });
                }
                finally
                {
                    ClicksInProgress.Remove(element);
                }

                return Undefined.Value;
            }),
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

            if (definition.Name is "HTMLInputElement" or "HTMLTextAreaElement")
            {
                members.Add(new OperationMember("setRangeText", 1, (self, args) => Guard(() =>
                {
                    var ranged = args.Length > 2;
                    TextControlOperations.SetRangeText(SelectableState(This<Element>(self)), WebIdl.DomString(WebIdl.Arg(args, 0)),
                        ranged ? UnsignedLong(args[1]) : null, ranged ? UnsignedLong(args[2]) : null,
                        args.Length > 3 && args[3] is not Undefined ? WebIdl.DomString(args[3]) : "preserve");
                    return Undefined.Value;
                })));
            }

            yield return new InterfaceDefinition(definition.Name, definition.Parent, 0, null, members, HtmlConstructor: true);
        }

        // The form control state of a text control the selection API applies to (not the email and number inputs), created from
        // its value, as Jint's.
        static FormControlState SelectableState(Element element) =>
            !FormValidation.IsTextControl(element)
            || element.LocalName == "input" && AttributeReflection.EnumeratedType(element, "text") is "email" or "number"
                ? throw new DomException("InvalidStateError", $"The input element's type ('{AttributeReflection.EnumeratedType(element, "text")}') does not support selection.")
                : element.GetOrCreateFormState(element.LocalName == "textarea" ? element.TextContent ?? string.Empty : element.GetAttribute("value") ?? string.Empty);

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
            Guard(() =>
            {
                MarkupOperations.ReplaceChildren(target, Realm.Host.ParseFragment(NullToEmpty(value), target));
                return Undefined.Value;
            });
        }),
        new AttributeMember("outerHTML", self => Realm.Host.SerializeNode(This<Element>(self), includeNode: true), (self, value) =>
        {
            var target = This<Element>(self);
            var markup = NullToEmpty(value);
            Guard(() =>
            {
                MarkupOperations.ReplaceWithMarkup(target, context => Realm.Host.ParseFragment(markup, context));
                return Undefined.Value;
            });
        }),
        new OperationMember("insertAdjacentHTML", 2, (self, args) => Guard(() =>
        {
            var target = This<Element>(self);
            WebIdl.Require(args, 2, "Element", "insertAdjacentHTML");
            var where = Position(WebIdl.DomString(args[0]), "insertAdjacentHTML");
            var markup = WebIdl.DomString(args[1]);
            var context = MarkupOperations.InsertAdjacentHtmlContext(target, where)
                ?? throw new DomException("NoModificationAllowedError", "Failed to execute 'insertAdjacentHTML': the element has no parent element.");
            MarkupOperations.InsertAdjacent(target, where, Realm.Host.ParseFragment(markup, context));
            return Undefined.Value;
        })),
        new OperationMember("insertAdjacentElement", 2, (self, args) => Guard(() =>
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
        })),
        new OperationMember("insertAdjacentText", 2, (self, args) => Guard(() =>
        {
            var target = This<Element>(self);
            WebIdl.Require(args, 2, "Element", "insertAdjacentText");
            var where = Position(WebIdl.DomString(args[0]), "insertAdjacentText");
            MarkupOperations.InsertAdjacent(target, where, target.NodeDocument.CreateTextNode(WebIdl.DomString(args[1])));
            return Undefined.Value;
        })),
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
