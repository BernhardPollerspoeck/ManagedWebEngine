using System.Text;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Custom elements from script through the real stack (#1244): define upgrades the parser's elements in document order,
/// createElement constructs directly, the lifecycle callbacks run in the specified order when the binding returns, and a
/// throwing constructor is reported and leaves the element failed.
/// </summary>
public sealed class CustomElementTests
{
    private const string Page = """
        <!DOCTYPE html>
        <html><head><title>t</title></head>
        <body><x-item id="one" label="a"></x-item><div><x-item id="two"></x-item></div><button is="fancy-button" id="b">b</button></body></html>
        """;

    [Fact]
    public void Define_upgrades_existing_elements_in_document_order_with_attribute_and_connected_callbacks()
    {
        var log = Run("""
            log('before', document.getElementById('one').matches(':defined'), document.getElementById('one') instanceof HTMLElement);
            customElements.whenDefined('x-item').then(c => log('whenDefined', c === XItem));
            class XItem extends HTMLElement {
              static observedAttributes = ['label'];
              constructor() { super(); log('constructor', this.id); }
              connectedCallback() { log('connected', this.id); }
              attributeChangedCallback(name, oldValue, newValue) { log('attribute', this.id, name, oldValue, newValue); }
            }
            customElements.define('x-item', XItem);
            const one = document.getElementById('one');
            log('after', one instanceof XItem, one.matches(':defined'), customElements.get('x-item') === XItem, customElements.getName(XItem));
            """);

        Assert.Equal(
        [
            "before false true",
            "constructor one",
            "attribute one label null a",
            "connected one",
            "constructor two",
            "connected two",
            "after true true true x-item",
            "whenDefined true",
        ], log);
    }

    [Fact]
    public void Created_elements_are_constructed_directly_and_get_their_callbacks_when_the_binding_returns()
    {
        var log = Run("""
            class XCounter extends HTMLElement {
              static get observedAttributes() { return ['count']; }
              constructor() { super(); this.created = true; }
              connectedCallback() { log('connected', this.isConnected); }
              disconnectedCallback() { log('disconnected', this.isConnected); }
              attributeChangedCallback(name, oldValue, newValue) { log('attribute', name, oldValue, newValue); }
            }
            customElements.define('x-counter', XCounter);
            const counter = document.createElement('x-counter');
            log('created', counter instanceof XCounter, counter.created, counter.localName, counter.matches(':defined'));
            counter.setAttribute('count', '1');
            counter.setAttribute('other', 'x');
            document.body.appendChild(counter);
            log('appended');
            counter.remove();
            log('removed');
            const direct = new XCounter();
            log('new', direct.localName, direct instanceof HTMLElement);
            try { new HTMLElement(); } catch (e) { log(e.name); }
            try { customElements.define('x-counter', class extends HTMLElement {}); } catch (e) { log(e.name); }
            try { customElements.define('nodash', class extends HTMLElement {}); } catch (e) { log(e.name); }
            """);

        Assert.Equal(
        [
            "created true true x-counter true",
            "attribute count null 1",
            "connected true",
            "appended",
            "disconnected false",
            "removed",
            "new x-counter true",
            "TypeError",
            "NotSupportedError",
            "SyntaxError",
        ], log);
    }

    [Fact]
    public void Moving_into_another_document_runs_disconnected_then_adopted()
    {
        var log = Run("""
            const template = document.createElement('template');
            class XMoved extends HTMLElement {
              disconnectedCallback() { log('disconnected'); }
              adoptedCallback(oldDocument, newDocument) {
                log('adopted', oldDocument === document, newDocument === template.content.ownerDocument);
              }
            }
            customElements.define('x-moved', XMoved);
            const moved = document.body.appendChild(document.createElement('x-moved'));
            template.content.appendChild(moved);
            log('moved', moved.ownerDocument === document);
            """);

        Assert.Equal(["disconnected", "adopted true true", "moved false"], log);
    }

    [Fact]
    public void The_registry_uses_the_realm_intrinsics_not_replaced_globals()
    {
        var log = Run("""
            const RealPromise = Promise;
            window.Promise = function FakePromise() {};
            window.Reflect = {};
            window.Array = function FakeArray() {};
            const pending = customElements.whenDefined('x-late');
            log('pending', pending instanceof RealPromise);
            class XLate extends HTMLElement {
              static observedAttributes = ['a'];
              attributeChangedCallback(name) { log('attribute', name); }
            }
            customElements.define('x-late', XLate);
            log('getName', customElements.getName(XLate));
            customElements.whenDefined('x-late').then(c => log('resolved', c === XLate));
            document.createElement('x-late').setAttribute('a', '1');
            """);

        Assert.Equal(["pending true", "getName x-late", "attribute a", "resolved true"], log);
    }

    [Fact]
    public void Customized_built_ins_are_upgraded_from_the_parser_and_created_with_is()
    {
        var log = Run("""
            class FancyButton extends HTMLButtonElement {
              constructor() { super(); this.fancy = true; }
            }
            customElements.define('fancy-button', FancyButton, { extends: 'button' });
            const parsed = document.getElementById('b');
            log(parsed instanceof FancyButton, parsed.fancy, parsed.localName);
            const created = document.createElement('button', { is: 'fancy-button' });
            log(created instanceof FancyButton, created instanceof HTMLButtonElement, created.fancy);
            const plain = document.createElement('button');
            log(plain instanceof FancyButton);
            try { customElements.define('bad-extends', class extends HTMLElement {}, { extends: 'nonsense' }); } catch (e) { log(e.name); }
            """);

        Assert.Equal(["true true button", "true true true", "false", "NotSupportedError"], log);
    }

    [Fact]
    public void InnerHTML_and_cloneNode_upgrade_and_a_throwing_constructor_leaves_a_failed_element()
    {
        var log = Run("""
            class XCell extends HTMLElement {
              constructor() { super(); log('constructor', this.getAttribute('n')); }
            }
            customElements.define('x-cell', XCell);
            const host = document.createElement('div');
            document.body.appendChild(host);
            host.innerHTML = '<x-cell n="3"></x-cell>';
            const clone = host.firstChild.cloneNode();
            log('clone', clone instanceof XCell);
            class XBroken extends HTMLElement {
              constructor() { super(); throw new Error('broken'); }
            }
            customElements.define('x-broken', XBroken);
            const broken = document.createElement('x-broken');
            log('broken', broken instanceof XBroken, broken instanceof HTMLUnknownElement, broken.matches(':defined'), broken.matches(':not(:defined)'));
            host.innerHTML = '<x-broken></x-broken>';
            log('still running', host.firstChild.matches(':defined'));
            """);

        Assert.Equal(
        [
            "constructor 3",
            "constructor 3",
            "clone true",
            "Error: Uncaught Error: broken\n    at XBroken (https://dom.test/page.html:12:34)\n    at createElement (https://dom.test/page.html:12:14)\n    at https://dom.test/page.html:15:16",
            "broken false true false true",
            "Error: Uncaught Error: broken\n    at XBroken (https://dom.test/page.html:12:34)\n    at set innerHTML (https://dom.test/page.html:12:14)",
            "still running false",
        ], log);
    }

    [Fact]
    public void Markup_inserts_its_nodes_with_their_effects_in_tree_order()
    {
        // The parser builds each subtree detached and inserts it once (#1621): the connected callbacks, the ids and the
        // mutation records come in tree order, as inserting node by node did.
        var log = Run("""
            class XOrder extends HTMLElement {
              connectedCallback() { log('connected', this.id); }
            }
            customElements.define('x-order', XOrder);
            const host = document.createElement('div');
            document.body.appendChild(host);
            new MutationObserver(records => {
              for (const r of records) { log('record', r.target === host, [...r.addedNodes].map(n => n.id).join(',')); }
            }).observe(host, { childList: true, subtree: true });
            host.innerHTML = '<x-order id="a"><x-order id="k"><x-order id="c"></x-order></x-order></x-order><x-order id="d"><div id="k"></div></x-order>';
            log('byId', document.getElementById('k').localName);
            const parsed = new DOMParser().parseFromString('<div id="p"><span id="q"></span></div><span id="q" class="second"></span>', 'text/html');
            log('parsed', parsed.getElementById('q').className === '', parsed.querySelectorAll('[id]').length);
            host.insertAdjacentHTML('beforeend', '<x-order id="e"><x-order id="f"></x-order></x-order>');
            """);

        Assert.Equal(
        [
            "connected a",
            "connected k",
            "connected c",
            "connected d",
            "byId x-order",
            "parsed true 3",
            "connected e",
            "connected f",
            "record true a,d",
            "record true e",
        ], log);
    }

    private static List<string> Run(string script)
    {
        var url = Url.TryParse("https://dom.test/page.html", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        var document = new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes(Page), new HtmlParseOptions(url)).Document;
        var cssParser = new AngleSharpCssParser();
        var log = new List<string>();
        using var runner = new ScriptRunner(new JintScriptEngine(), document, new AngleSharpHtmlParser(), cssParser, new AngleSharpStyleEngine(cssParser),
            ScriptLimits.Default, (level, text, _, _) => log.Add(level == Host.ConsoleLevel.Log ? text : $"{level}: {text}"),
            (_, _) => null, (_, _) => null,
            (_, _) => Task.FromException<ScriptResponse>(new InvalidOperationException("No network in this test.")),
            _ => Task.FromResult<ScriptSource?>(null));
        runner.Run(new ScriptSource("function log(...args) { console.log(args.map(String).join(' ')); }\n" + script, url.Href));
        return log;
    }
}
