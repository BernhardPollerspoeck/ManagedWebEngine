using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>The DOM core bindings of the own engine (#1474) over a document built in the test: tree, attributes, lists, reflection, dataset.</summary>
public sealed class DomCoreTests
{
    private static string Run(string script, Action<Document>? setUp = null, TestHost? testHost = null, string contentType = "text/html")
    {
        var document = new Document(Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException(), contentType);
        var html = document.AppendChild(document.CreateElement("html"));
        html.AppendChild(document.CreateElement("head"));
        html.AppendChild(document.CreateElement("body"));
        setUp?.Invoke(document);
        var host = testHost ?? new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://example.test/page.html", host) { Document = document });
        var result = realm.Evaluate(new ScriptSource(script, "dom.js"));
        Assert.True(result.Error is null, result.Error?.Message);
        return string.Join("|", host.Lines);
    }

    [Fact]
    public void Nodes_are_built_moved_and_read_through_the_tree()
    {
        Assert.Equal("BODY|true|2|a,b|HTMLDivElement|true|1|text|8|3", Run("""
            const body = document.body;
            const div = document.createElement('div');
            const span = document.createElement('span');
            body.append(div, 'tail');
            div.appendChild(span);
            span.before('a');
            span.after(document.createTextNode('b'));
            span.remove();
            console.log(body.tagName);
            console.log(div.parentNode === body && body.firstChild === div);
            console.log(body.childNodes.length);
            console.log([...div.childNodes].map(n => n.data).join(','));
            console.log(Object.prototype.toString.call(div).slice(8, -1));
            console.log(div instanceof HTMLElement && div instanceof Element && div instanceof Node && div instanceof EventTarget);
            console.log(body.children.length);
            console.log(body.lastChild.nodeName === '#text' ? 'text' : 'no');
            console.log(document.createComment('c').nodeType);
            console.log(Node.TEXT_NODE);
            """));
    }

    [Fact]
    public void A_node_keeps_one_wrapper_in_its_slot_or_beside_a_slot_another_engine_holds()
    {
        object foreign = new();
        Document? tree = null;
        Assert.Equal("true|7|true|true|true|true", Run("""
            const div = document.createElement('div');
            div.mark = 7;
            document.body.append(div);
            console.log(document.body.firstChild === div);
            console.log(document.body.firstChild.mark);
            document.head.mark = 'head';
            console.log(document.head === document.documentElement.firstChild && document.head.mark === 'head');
            const event = new Event('x');
            let seen = null;
            document.body.addEventListener('x', e => { seen = e; });
            document.body.dispatchEvent(event);
            console.log(seen === event);
            const target = new EventTarget();
            target.addEventListener('y', function () { console.log(this === target); });
            target.dispatchEvent(new Event('y'));
            console.log(document.createElement('p') !== document.createElement('p'));
            """, document =>
        {
            tree = document;
            // The head's slot is held by another engine's wrapper (Jint's bindings keep theirs there too).
            document.DocumentElement!.FirstChild!.ScriptWrapper = foreign;
        }));
        Assert.Same(foreign, tree!.DocumentElement!.FirstChild!.ScriptWrapper);
        Assert.NotNull(tree.Body!.FirstChild!.ScriptWrapper);
    }

    [Fact]
    public void CreateEvent_makes_an_uninitialized_event_of_the_legacy_interface_name_that_initEvent_initializes() =>
        // As Jint's (DOM standard 4.5, #1582): the name is ASCII case-insensitive, an unknown one throws NotSupportedError.
        Assert.Equal("Event||false|InvalidStateError|true|true|true|1|true|false|CustomEvent|MouseEvent|true|KeyboardEvent|NotSupportedError", Run("""
            const event = document.createEvent('HTMLEvents');
            console.log(Object.prototype.toString.call(event).slice(8, -1));
            console.log(event.type);
            console.log(event.bubbles);
            try { document.body.dispatchEvent(event); } catch (e) { console.log(e.name); }
            event.initEvent('ping', true, true);
            console.log(event.bubbles && event.cancelable && event.type === 'ping');
            let calls = 0;
            document.body.addEventListener('ping', e => { calls++; e.cancelBubble = true; console.log(e.cancelBubble); });
            document.documentElement.addEventListener('ping', () => calls++);
            console.log(document.body.dispatchEvent(event));
            console.log(calls);
            event.initEvent('ping', false, false);
            console.log(event.cancelBubble === false && !event.bubbles);
            console.log(event.defaultPrevented);
            console.log(document.createEvent('customevent').constructor.name);
            console.log(document.createEvent('MouseEvents').constructor.name);
            console.log(document.createEvent('UIEvents') instanceof UIEvent);
            console.log(document.createEvent('KeyboardEvent').constructor.name);
            try { document.createEvent('NoSuchEvent'); } catch (e) { console.log(e.name); }
            """));

    [Fact]
    public void Click_fires_an_untrusted_bubbling_click_but_not_at_a_disabled_control_or_inside_its_own_click() =>
        // HTML 6.4.6 (#1582): a synthetic MouseEvent that bubbles, is cancelable and composed; a nested click() of the same
        // element while its click runs does nothing.
        Assert.Equal("click:MouseEvent:false:true:true:true|body|1|0", Run("""
            const div = document.createElement('div');
            document.body.append(div);
            let count = 0;
            div.addEventListener('click', e => {
              count++;
              console.log([e.type, e.constructor.name, e.isTrusted, e.bubbles, e.cancelable, e.composed].join(':'));
              div.click();
            });
            document.body.addEventListener('click', e => console.log(e.currentTarget.tagName.toLowerCase()));
            div.click();
            console.log(count);
            const button = document.createElement('button');
            button.disabled = true;
            document.body.append(button);
            let disabledCount = 0;
            button.addEventListener('click', () => disabledCount++);
            button.click();
            console.log(disabledCount);
            """));

    [Fact]
    public void CreateProcessingInstruction_makes_a_processing_instruction_node() =>
        // As Jint's (DOM standard 4.5, #1582): its target is its nodeName, data with "?>" throws InvalidCharacterError.
        Assert.Equal("7|xml-stylesheet|xml-stylesheet|href=\"a.css\"|true|ProcessingInstruction|InvalidCharacterError|InvalidCharacterError", Run("""
            const pi = document.createProcessingInstruction('xml-stylesheet', 'href="a.css"');
            console.log(pi.nodeType);
            console.log(pi.target);
            console.log(pi.nodeName);
            console.log(pi.data);
            console.log(pi instanceof ProcessingInstruction && pi instanceof CharacterData && pi instanceof Node);
            console.log(Object.prototype.toString.call(pi).slice(8, -1));
            try { document.createProcessingInstruction('x', 'a?>b'); } catch (e) { console.log(e.name); }
            try { document.createProcessingInstruction('a b', 'a'); } catch (e) { console.log(e.name); }
            """));

    [Fact]
    public void ElementFromPoint_answers_with_the_element_the_host_s_hit_test_finds()
    {
        // As Jint's (CSSOM View 5.1, #1652): the host's hit test at the point of the viewport, null where it finds none.
        Document? page = null;
        var host = new TestHost { HitTest = (x, y) => x == 10 && y == 20 ? page?.Body : null };
        Assert.Equal("BODY|null|TypeError", Run("""
            console.log(document.elementFromPoint(10, '20').tagName);
            console.log(document.elementFromPoint(500, 500));
            try { document.elementFromPoint(1); } catch (e) { console.log(e.name); }
            """, setUp: document => page = document, testHost: host));
    }

    [Fact]
    public void Open_empties_the_document_and_returns_it_or_opens_a_window_with_three_arguments() =>
        // HTML 8.4.1 (#1652): the children go and the document is in no-quirks mode; with three arguments it is window.open.
        Assert.Equal("null|true|0|CSS1Compat|true|1", Run("""
            console.log(document.open('https://example.test/popup.html', 'popup', ''));
            console.log(document.body !== null);
            const opened = document.open();
            console.log(document.childNodes.length);
            console.log(document.compatMode);
            console.log(opened === document);
            document.append(document.createElement('html'));
            console.log(document.open('text/html', 'replace').childNodes.length === 0 ? 1 : 0);
            """, setUp: document => document.Mode = DocumentMode.Quirks));

    [Fact]
    public void Open_throws_on_an_xml_document() =>
        Assert.Equal("InvalidStateError|1", Run("""
            try { document.open(); } catch (e) { console.log(e.name); }
            console.log(document.childNodes.length);
            """, contentType: "application/xhtml+xml"));

    [Fact]
    public void The_global_says_whether_the_realm_is_cross_origin_isolated() =>
        // As in Jint (#1571): a getter on the global; this realm is not isolated, so it has no SharedArrayBuffer either.
        Assert.Equal("false|true|undefined", Run("""
            console.log(self.crossOriginIsolated);
            console.log(Object.getOwnPropertyDescriptor(globalThis, 'crossOriginIsolated').enumerable);
            console.log(typeof SharedArrayBuffer === 'function' ? 'function' : 'undefined');
            """));

    [Fact]
    public void InnerText_and_outerText_put_text_and_line_breaks_in_place_of_the_children_or_the_element()
    {
        // The getter is the host's rendered text (the test host's is textContent); the setters as Jint's (#1571).
        Assert.Equal("a|TEXT,BR,TEXT,BR,TEXT|abc|xyz|1:xyz|NoModificationAllowedError", Run("""
            const div = document.createElement('div');
            document.body.append(div);
            div.append(document.createElement('b'));
            div.firstChild.textContent = 'a';
            console.log(div.innerText);
            div.innerText = 'a\r\nb\nc';
            console.log([...div.childNodes].map((n) => n.nodeName.replace('#', '').toUpperCase()).join(','));
            console.log(div.innerText);
            const p = document.createElement('p');
            p.append('x', document.createElement('span'), 'z');
            p.childNodes[1].outerText = 'y';
            console.log(p.childNodes.length === 1 ? p.firstChild.data : 'not merged');
            console.log(p.childNodes.length + ':' + p.textContent);
            try { document.createElement('i').outerText = 'q'; } catch (e) { console.log(e.name); }
            """));
    }

    [Fact]
    public void Focus_and_blur_go_through_the_engine_s_focus_hooks_and_activeElement_follows_them()
    {
        // The engine's focus hooks as the page sets them (#1571): buttons, inputs and elements with a tabindex take the focus.
        Assert.Equal("BODY|0|-1|5|BUTTON|true|BUTTON|BODY", Run("""
            const button = document.createElement('button');
            const div = document.createElement('div');
            document.body.append(button, div);
            console.log(document.activeElement.tagName);
            console.log(button.tabIndex);
            console.log(div.tabIndex);
            div.tabIndex = 5;
            console.log(div.getAttribute('tabindex'));
            button.focus();
            console.log(document.activeElement.tagName);
            document.createElement('input').focus();
            console.log(document.activeElement === button);
            div.blur();
            console.log(document.activeElement.tagName);
            button.blur();
            console.log(document.activeElement.tagName);
            """, document =>
            {
                Element? focused = null;
                document.FocusedElement = () => focused;
                document.IsFocusable = element => element.LocalName is "button" or "input" || element.HasAttribute("tabindex");
                document.FocusRequested = element => focused = element;
            }));
    }

    [Fact]
    public void Attributes_lists_reflection_and_dataset_go_to_the_element()
    {
        Assert.Equal("a b|true|b c|x c||https://example.test/x.png|7|true|data-foo-bar=1|fooBar|false|1|2", Run("""
            const img = document.createElement('img');
            img.className = 'a b';
            console.log(img.classList.value);
            console.log(img.classList.contains('b'));
            img.classList.remove('a'); img.classList.add('c');
            console.log(img.classList[0] + ' ' + img.classList[1]);
            img.classList.replace('b', 'x');
            console.log([...img.classList].join(' '));
            console.log(img.src);
            img.src = 'x.png';
            console.log(img.src);
            img.width = 7;
            console.log(img.getAttribute('width'));
            img.hidden = true;
            console.log(img.hasAttribute('hidden'));
            img.dataset.fooBar = '1';
            console.log('data-foo-bar=' + img.getAttribute('data-foo-bar'));
            console.log(Object.keys(img.dataset).join());
            delete img.dataset.fooBar;
            console.log(img.hasAttribute('data-foo-bar'));
            const list = document.getElementsByTagName('div');
            document.body.appendChild(document.createElement('div'));
            console.log(list.length);
            document.body.appendChild(document.createElement('div'));
            console.log(list.length);
            """));
    }

    [Fact]
    public void Dom_errors_and_events_reach_the_script()
    {
        Assert.Equal("HierarchyRequestError|3|clicked BODY 3|SyntaxError", Run("""
            try { document.body.appendChild(document.documentElement); } catch (e) { console.log(e.name); console.log(e.code); }
            document.body.addEventListener('click', e => console.log('clicked ' + e.currentTarget.tagName + ' ' + e.eventPhase));
            const child = document.createElement('p');
            document.body.appendChild(child);
            child.dispatchEvent(new Event('click', { bubbles: true }));
            try { child.classList.add(''); } catch (e) { console.log(e.name); }
            """));
    }

    [Fact]
    public void Members_answer_the_same_through_the_accessor_and_through_their_function_with_the_same_errors()
    {
        // #1622: a getter and a setter of the bindings answer a property access directly, without an argument array; the
        // accessor's function called with call(), and its errors, are the same as before.
        Assert.Equal(
            "DIV|DIV|function get nodeName() { [native code] }|0|a|b|TypeError:Illegal invocation|TypeError:Illegal invocation"
            + "|NoModificationAllowedError:true|NoModificationAllowedError:true|HierarchyRequestError:true|connected:x-e|after|P|DIV", Run("""
            const div = document.createElement('div');
            const nodeName = Object.getOwnPropertyDescriptor(Node.prototype, 'nodeName').get;
            const id = Object.getOwnPropertyDescriptor(Element.prototype, 'id');
            const outerText = Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'outerText');
            console.log(div.nodeName);
            console.log(nodeName.call(div, 'ignored'));
            console.log(nodeName.toString());
            console.log(nodeName.length);
            div.id = 'a';
            console.log(div.id);
            id.set.call(div, 'b', 'ignored');
            console.log(id.get.call(div));
            try { nodeName.call({}); } catch (e) { console.log(e.name + ':' + e.message); }
            try { Reflect.get(Node.prototype, 'nodeName', {}); } catch (e) { console.log(e.name + ':' + e.message); }
            try { div.outerText = 'x'; } catch (e) { console.log(e.name + ':' + (e instanceof DOMException)); }
            try { outerText.set.call(div, 'x'); } catch (e) { console.log(e.name + ':' + (e instanceof DOMException)); }
            try { document.body.appendChild(document.documentElement); } catch (e) { console.log(e.name + ':' + (e instanceof DOMException)); }
            customElements.define('x-e', class extends HTMLElement { connectedCallback() { console.log('connected:' + this.localName); } });
            document.body.append(document.createElement('x-e'));
            console.log('after');
            // An operation as an accessor's setter gets the value as its argument, an attribute's getter as its getter answers.
            Object.defineProperty(div, 'kid', { set: Node.prototype.appendChild, get: nodeName, configurable: true });
            div.kid = document.createElement('p');
            console.log(div.lastChild.nodeName);
            console.log(div.kid);
            """));
    }
}
