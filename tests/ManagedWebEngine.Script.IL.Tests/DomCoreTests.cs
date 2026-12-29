using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>The DOM core bindings of the own engine (#1474) over a document built in the test: tree, attributes, lists, reflection, dataset.</summary>
public sealed class DomCoreTests
{
    private static string Run(string script, Action<Document>? setUp = null)
    {
        var document = new Document(Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException());
        var html = document.AppendChild(document.CreateElement("html"));
        html.AppendChild(document.CreateElement("head"));
        html.AppendChild(document.CreateElement("body"));
        setUp?.Invoke(document);
        var host = new TestHost();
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
}
