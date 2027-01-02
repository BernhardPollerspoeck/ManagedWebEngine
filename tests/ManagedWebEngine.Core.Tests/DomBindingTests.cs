using System.Text;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The DOM bindings per interface group, through the real stack: the AngleSharp parser builds the document, Jint runs the
/// script, Core's script runner answers the selector operations with the AngleSharp CSS parser and style engine.
/// </summary>
public sealed class DomBindingTests
{
    private const string Page = """
        <!DOCTYPE html>
        <html><head><title> The  page </title></head>
        <body><div id="main" class="box wide"><p class="a">one</p><p class="b">two</p><!--note--><a href="next.html">link</a></div>
        <img src="/img/x.png" alt="x" width="40"><input type="CHECKBOX" checked></body></html>
        """;

    [Fact]
    public void InnerHTML_and_setHTMLUnsafe_of_elements_and_shadow_roots_make_one_record_each()
    {
        // The setters replace all children with the parsed fragment (DOM "replace all", #1614): one childList record each.
        var log = Run("""
            const main = document.getElementById('main');
            main.innerHTML = '<u>0</u>';
            const observer = new MutationObserver(() => {});
            observer.observe(main, { childList: true });
            main.innerHTML = '<b>x</b><i>y</i>';
            const host = document.createElement('div');
            main.append(host);
            const root = host.attachShadow({ mode: 'open' });
            observer.observe(root, { childList: true });
            root.innerHTML = '<p>1</p>';
            root.innerHTML = '<p>2</p><p>3</p>';
            root.setHTMLUnsafe('');
            main.setHTMLUnsafe('<s>z</s>');
            log(observer.takeRecords().map(r => r.target.nodeName + ' +' + r.addedNodes.length + ' -' + r.removedNodes.length).join(', '));
            """).Log;

        Assert.Equal(["DIV +2 -1, DIV +1 -0, #document-fragment +1 -0, #document-fragment +2 -1, #document-fragment +0 -2, DIV +1 -3"], log);
    }

    [Fact]
    public void ImportNode_copies_a_node_of_another_document_into_this_one_and_leaves_the_node_where_it_is()
    {
        // DOM standard 4.5 (#1654): TodoMVC-WebComponents of Speedometer imports its templates' content with importNode.
        var log = Run("""
            const template = document.createElement('template');
            document.body.append(template);
            const content = template.content;
            const one = content.ownerDocument.createElement('li');
            one.className = 'a';
            one.append('one');
            const two = content.ownerDocument.createElement('li');
            two.append('two');
            content.append(one, two);
            const copy = document.importNode(content, true);
            log(content.ownerDocument !== document, copy !== content && copy.ownerDocument === document, copy.nodeName);
            log(copy.firstChild.ownerDocument === document && copy.firstChild.className === 'a', [...copy.childNodes].map(n => n.textContent).join(','));
            log(content.childNodes.length);
            const shallow = document.importNode(content.firstChild);
            log(shallow.ownerDocument === document && shallow.getAttribute('class') === 'a', shallow.childNodes.length);
            try { document.importNode(document, true); } catch (e) { log(e.name); }
            try { document.importNode(); } catch (e) { log(e.name); }
            """).Log;

        Assert.Equal(["true true #document-fragment", "true one,two", "2", "true 0", "NotSupportedError", "TypeError"], log);
    }

    [Fact]
    public void InitCustomEvent_sets_type_flags_and_detail_of_an_event_createEvent_made_and_changes_nothing_while_it_is_dispatched()
    {
        // DOM standard 2.4 (#1654): Svelte's custom events are made with createEvent('CustomEvent') and initCustomEvent.
        var log = Run("""
            const e = document.createEvent('CustomEvent');
            log(e.detail === null, e.type === '');
            e.initCustomEvent('hello', true, true, { n: 1 });
            log(e.type, e.bubbles, e.cancelable, e.detail.n);
            document.body.addEventListener('hello', ev => {
              ev.initCustomEvent('changed', false, false, 2);
              log(ev.type, ev.bubbles, ev.detail.n);
            });
            log(document.body.dispatchEvent(e));
            e.initCustomEvent('again');
            log(e.type, e.bubbles, e.cancelable, e.detail);
            try { e.initCustomEvent(); } catch (x) { log(x.name); }
            """).Log;

        Assert.Equal(["true true", "hello true true 1", "hello true 1", "true", "again false false null", "TypeError"], log);
    }

    [Fact]
    public void Console_assert_logs_an_error_only_for_a_false_condition()
    {
        // Speedometer's runner asserts before it reads its result (#1614).
        var log = Run("""
            console.assert(true, 'no');
            console.assert(false, 'x', 2);
            console.assert(0);
            """).Log;

        Assert.Equal(["Error: Assertion failed: x 2", "Error: Assertion failed"], log);
    }

    [Fact]
    public void ReplaceChildren_replaces_all_children_and_checks_the_hierarchy_first()
    {
        // ParentNode.replaceChildren (DOM standard, #1614) on an element, a document fragment and a document.
        var log = Run("""
            const main = document.getElementById('main');
            const keep = main.firstElementChild;
            main.replaceChildren(keep, 'text', document.createElement('i'));
            log(main.childNodes.length, main.firstChild === keep, main.childNodes[1].data, main.lastChild.tagName);
            main.replaceChildren();
            log(main.childNodes.length);
            const fragment = document.createDocumentFragment();
            fragment.append('a', 'b');
            main.replaceChildren(fragment);
            log(main.childNodes.length, main.textContent, fragment.childNodes.length);
            const holder = document.createDocumentFragment();
            holder.append(document.createElement('p'));
            holder.replaceChildren('only');
            log(holder.childNodes.length, holder.textContent);
            try { main.replaceChildren(document.body); } catch (e) { log(e.name, main.childNodes.length); }
            try { document.replaceChildren(document.createElement('p')); } catch (e) { log(e.name); }
            document.createElement('div').replaceChildren(document.createTextNode('x'));
            const doc = document.implementation.createHTMLDocument('t');
            doc.replaceChildren();
            log(doc.childNodes.length, doc.documentElement);
            doc.replaceChildren(doc.createElement('html'));
            log(doc.childNodes.length, doc.documentElement.tagName, doc.body);
            log(typeof Document.prototype.replaceChildren, typeof DocumentFragment.prototype.replaceChildren, typeof Element.prototype.replaceChildren);
            """).Log;

        Assert.Equal(
        [
            "3 true text I",
            "0",
            "2 ab 0",
            "1 only",
            "HierarchyRequestError 2",
            "HierarchyRequestError",
            "0 null",
            "1 HTML null",
            "function function function",
        ], log);
    }

    [Fact]
    public void Document_members_find_the_tree_and_title_reads_and_writes()
    {
        var (log, document) = Run("""
            log(document.documentElement.tagName, document.head.tagName, document.body.tagName, document.title);
            log(document.getElementById('main').className, document.getElementById('none'));
            log(document.getElementsByTagName('p').length, document.getElementsByClassName('box wide').length);
            log(document.doctype.name, document.nodeType, document.nodeName, document.compatMode, document.URL);
            document.title = 'New title';
            log(document.title, document instanceof Document, document instanceof Node);
            """);

        Assert.Equal(
        [
            "HTML HEAD BODY The page",
            "box wide null",
            "2 1",
            "html 9 #document CSS1Compat https://dom.test/page.html",
            "New title true true",
        ], log);
        Assert.Equal("New title", document.Title);
    }

    [Fact]
    public void BaseURI_is_the_document_url_or_the_first_base_element_with_an_href()
    {
        // Blazor's navigation manager reads document.baseURI (#1258).
        var (log, _) = Run("""
            const main = document.getElementById('main');
            log(document.baseURI, main.baseURI, main.firstChild.firstChild.baseURI);
            const empty = document.createElement('base');
            document.head.appendChild(empty);
            const base = document.createElement('base');
            base.setAttribute('href', '/app/');
            document.head.appendChild(base);
            log(document.baseURI, main.baseURI, document.createElement('p').baseURI);
            base.setAttribute('href', 'https://other.test/x/');
            empty.setAttribute('href', 'sub/');
            log(document.baseURI);
            """);

        Assert.Equal(
        [
            "https://dom.test/page.html https://dom.test/page.html https://dom.test/page.html",
            "https://dom.test/app/ https://dom.test/app/ https://dom.test/app/",
            "https://dom.test/sub/",
        ], log);
    }

    [Fact]
    public void Svg_elements_have_the_svg_interfaces()
    {
        // Blazor's link interception checks instanceof SVGAElement on every click (#1258).
        var (log, _) = Run("""
            const ns = 'http://www.w3.org/2000/svg';
            const svg = document.createElementNS(ns, 'svg'), a = document.createElementNS(ns, 'a'), circle = document.createElementNS(ns, 'circle');
            log(svg instanceof SVGSVGElement, svg instanceof SVGGraphicsElement, a instanceof SVGAElement, a instanceof SVGElement);
            log(circle instanceof SVGElement, circle instanceof SVGAElement, circle instanceof HTMLElement, circle instanceof Element);
            log(document.createElement('a') instanceof SVGAElement, document.querySelector('a') instanceof HTMLAnchorElement);
            try { new SVGElement(); } catch (e) { log(e.name); }
            """);

        Assert.Equal(["true true true true", "true false false true", "false true", "TypeError"], log);
    }

    [Fact]
    public void Svg_elements_have_style_and_dataset_and_svg_creates_a_zero_rect()
    {
        // hCaptcha sets svg.style.display and failed on the TypeError (#1448).
        var (log, _) = Run("""
            const ns = 'http://www.w3.org/2000/svg';
            const svg = document.createElementNS(ns, 'svg'), circle = document.createElementNS(ns, 'circle');
            document.body.appendChild(svg).appendChild(circle);
            log(svg.style instanceof CSSStyleDeclaration, svg.style === svg.style, circle.style.length);
            svg.style.display = 'block';
            circle.style.setProperty('fill', 'red');
            log(svg.getAttribute('style'), circle.getAttribute('style'));
            svg.dataset.hcaptchaWidgetId = 'w1';
            log(svg.getAttribute('data-hcaptcha-widget-id'), svg.dataset.hcaptchaWidgetId, svg.dataset === svg.dataset);
            const rect = svg.createSVGRect();
            log(rect instanceof DOMRect, rect.x, rect.y, rect.width, rect.height, typeof circle.createSVGRect);
            """);

        Assert.Equal(
        [
            "true true 0",
            "display: block; fill: red;",
            "w1 w1 true",
            "true 0 0 0 0 undefined",
        ], log);
    }

    [Fact]
    public void Document_scripts_is_a_live_collection_of_the_html_script_elements()
    {
        var (log, _) = Run("""
            const scripts = document.scripts;
            log(scripts instanceof HTMLCollection, scripts === document.scripts, scripts.length);
            const first = document.head.appendChild(document.createElement('script'));
            first.id = 'one';
            document.body.appendChild(document.createElementNS('http://www.w3.org/2000/svg', 'script'));
            document.body.appendChild(document.createElement('script'));
            log(scripts.length, scripts[0] === first, scripts.namedItem('one') === first);
            first.remove();
            log(scripts.length);
            """);

        Assert.Equal(["true true 0", "2 true true", "1"], log);
    }

    [Fact]
    public void Iframe_reflects_allow_frameBorder_and_scrolling()
    {
        var (log, _) = Run("""
            const iframe = document.createElement('iframe');
            log(JSON.stringify([iframe.allow, iframe.frameBorder, iframe.scrolling]));
            iframe.allow = 'fullscreen; camera';
            iframe.frameBorder = 0;
            iframe.scrolling = 'no';
            log(iframe.getAttribute('allow'), iframe.getAttribute('frameborder'), iframe.getAttribute('scrolling'));
            iframe.setAttribute('frameborder', '1');
            log(iframe.frameBorder, iframe.outerHTML);
            """);

        Assert.Equal(
        [
            "[\"\",\"\",\"\"]",
            "fullscreen; camera 0 no",
            "1 <iframe allow=\"fullscreen; camera\" frameborder=\"1\" scrolling=\"no\"></iframe>",
        ], log);
    }

    [Fact]
    public void Create_methods_make_nodes_of_the_right_interfaces()
    {
        var (log, _) = Run("""
            const div = document.createElement('DIV');
            const text = document.createTextNode('t');
            const comment = document.createComment('c');
            const fragment = document.createDocumentFragment();
            log(div.tagName, div.localName, div instanceof HTMLDivElement, div instanceof HTMLElement, div instanceof Element);
            log(text.nodeType, text.data, text instanceof Text, text instanceof CharacterData, comment.nodeType, comment.nodeName);
            log(fragment.nodeType, fragment instanceof DocumentFragment, div.ownerDocument === document, div.parentNode);
            try { document.createElement('1x'); } catch (e) { log(e.name, e instanceof DOMException, e instanceof Error); }
            """);

        Assert.Equal(
        [
            "DIV div true true true",
            "3 t true true 8 #comment",
            "11 true true null",
            "InvalidCharacterError true true",
        ], log);
    }

    [Fact]
    public void A_class_extends_DocumentFragment_as_in_GitHubs_bundle_and_new_DocumentFragment_works()
    {
        // GitHub's sign-in page (#1402): class extends (globalThis.DocumentFragment || EventTarget).
        var (log, _) = Run("""
            class Base extends (globalThis.DocumentFragment || EventTarget) { constructor() { super(); this.kind = 'base'; } }
            const fragment = new Base();
            fragment.append(document.createElement('b'), 'text');
            log(fragment instanceof Base, fragment instanceof DocumentFragment, fragment.nodeType, fragment.childNodes.length,
              fragment.ownerDocument === document, fragment.kind);
            document.body.append(fragment);
            log(fragment.childNodes.length, document.body.lastChild.nodeName, document.body.lastChild.previousSibling.nodeName);
            log(new DocumentFragment().nodeName, Object.getPrototypeOf(new DocumentFragment()) === DocumentFragment.prototype);
            try { DocumentFragment(); } catch (e) { log(e.name); }
            """);

        Assert.Equal(["true true 11 2 true base", "0 #text B", "#document-fragment true", "TypeError"], log);
    }

    [Fact]
    public void ReportError_fires_a_cancelable_error_event_at_the_window_and_logs_unless_canceled()
    {
        var (log, _) = Run("""
            addEventListener('error', (e) => log(e instanceof ErrorEvent, e.cancelable, e.message, e.filename, e.lineno, e.colno, e.error.message));
            onerror = (message, filename, lineno, colno, error) => { log('onerror', message, lineno, error.message); return error.message === 'canceled'; };
            reportError(new Error('x'));
            reportError(new Error('canceled'));
            log(typeof self.reportError);
            """);

        Assert.Equal(
        [
            "true true Uncaught Error: x https://dom.test/page.html 4 1 x",
            "onerror Uncaught Error: x 4 x",
            "Error: Uncaught Error: x\n    at https://dom.test/page.html:4:13",
            "true true Uncaught Error: canceled https://dom.test/page.html 5 1 canceled",
            "onerror Uncaught Error: canceled 5 canceled",
            "function",
        ], log);
    }

    [Fact]
    public void Tree_mutation_methods_change_the_dom_and_hierarchy_errors_are_DOMExceptions()
    {
        var (log, document) = Run("""
            const main = document.getElementById('main');
            const span = document.createElement('span');
            main.appendChild(span);
            main.insertBefore(document.createTextNode('first'), main.firstChild);
            const old = main.querySelector('p.b');
            main.replaceChild(document.createElement('em'), old);
            main.removeChild(main.querySelector('a'));
            log(main.childNodes.length, main.firstChild.data, main.lastChild.tagName, old.parentNode);
            span.append('x', document.createElement('b'));
            span.prepend('<');
            span.before('before');
            span.after(document.createElement('i'));
            log(span.textContent, span.previousSibling.data, span.nextSibling.tagName, span.childNodes.length);
            span.replaceWith('gone');
            main.lastChild.remove();
            log(main.contains(span), document.contains(main), main.lastChild.data);
            try { main.appendChild(document); } catch (e) { log(e.name, e.code); }
            try { main.removeChild(document.body); } catch (e) { log(e.name); }
            try { main.appendChild('x'); } catch (e) { log(e instanceof TypeError); }
            """);

        Assert.Equal(
        [
            "5 first SPAN null",
            "<x before I 3",
            "false true gone",
            "HierarchyRequestError 3",
            "NotFoundError",
            "true",
        ], log);
        var main = document.GetElementById("main")!;
        Assert.Equal(["first", "one"], new[] { main.FirstChild!.TextContent!, main.FirstChild!.NextSibling!.TextContent! });
    }

    [Fact]
    public void CloneNode_copies_attributes_and_children_only_when_deep()
    {
        var (log, _) = Run("""
            const main = document.getElementById('main');
            const shallow = main.cloneNode();
            const deep = main.cloneNode(true);
            log(shallow.id, shallow.className, shallow.childNodes.length, shallow.parentNode, shallow === main);
            log(deep.childNodes.length, deep.querySelector('p.b').textContent, deep.firstChild === main.firstChild);
            log(document.getElementById('main') === main);
            """);

        Assert.Equal(["main box wide 0 null false", "4 two false", "true"], log);
    }

    [Fact]
    public void The_same_node_is_always_the_same_object()
    {
        var (log, _) = Run("""
            const main = document.getElementById('main');
            log(main === document.body.firstChild, main.firstChild === main.childNodes[0], main.childNodes === main.childNodes);
            log(main.children === main.children, main.classList === main.classList, main.attributes === main.attributes);
            log(document.querySelector('p') === document.getElementsByTagName('p')[0], document.body.parentNode === document.documentElement);
            """);

        Assert.Equal(["true true true", "true true true", "true true"], log);
    }

    [Fact]
    public void Traversal_and_node_properties_follow_the_standard()
    {
        var (log, _) = Run("""
            const main = document.getElementById('main');
            const p = main.firstElementChild;
            log(main.nodeName, main.nodeType, p.nextElementSibling.textContent, p.previousElementSibling, main.childElementCount);
            log(main.children.length, main.childNodes.length, main.lastElementChild.tagName, p.parentElement === main);
            log(main.childNodes[2].nodeValue, main.childNodes[2].nodeType, main.nodeValue, document.textContent);
            log(p.firstChild.nodeName, p.textContent, main.hasChildNodes(), p.firstChild.hasChildNodes(), p.isConnected);
            p.textContent = 'replaced';
            log(p.childNodes.length, p.firstChild.data, document.createElement('x').isConnected, p.getRootNode() === document);
            log(Node.ELEMENT_NODE, main.TEXT_NODE, Node.COMMENT_NODE, Array.from(main.children).map(e => e.tagName).join());
            """);

        Assert.Equal(
        [
            "DIV 1 two null 3",
            "3 4 A true",
            "note 8 null null",
            "#text one true false true",
            "1 replaced false true",
            "1 3 8 P,P,A",
        ], log);
    }

    [Fact]
    public void Attribute_methods_id_className_and_attributes_reflect_the_dom()
    {
        var (log, document) = Run("""
            const main = document.getElementById('main');
            main.setAttribute('data-x', '1');
            main.setAttribute('ID', 'renamed');
            log(main.getAttribute('data-x'), main.hasAttribute('data-x'), main.id, main.getAttribute('missing'));
            main.removeAttribute('data-x');
            main.className = 'one two';
            log(main.hasAttribute('data-x'), main.getAttribute('class'), main.getAttributeNames().join());
            log(main.attributes.length, main.attributes[0].name, main.attributes.getNamedItem('class').value);
            const attr = main.attributes.getNamedItem('class');
            attr.value = 'three';
            log(main.className, attr.ownerElement === main, attr === main.getAttributeNode('class'));
            log(main.toggleAttribute('hidden'), main.hidden, main.toggleAttribute('hidden', true));
            try { main.setAttribute('a b', ''); } catch (e) { log(e.name); }
            """);

        Assert.Equal(
        [
            "1 true renamed null",
            "false one two id,class",
            "2 id one two",
            "three true true",
            "true true true",
            "InvalidCharacterError",
        ], log);
        Assert.Equal("three", document.GetElementById("renamed")!.GetAttribute("class"));
    }

    [Fact]
    public void ClassList_is_a_live_DOMTokenList()
    {
        var (log, _) = Run("""
            const main = document.getElementById('main');
            const list = main.classList;
            log(list.length, list[0], list.item(1), list.contains('box'), list.value);
            list.add('x', 'box');
            list.remove('wide');
            log(main.className, list.toggle('x'), list.toggle('y'), list.toggle('y', true), main.className);
            log(list.replace('box', 'z'), list.replace('nope', 'q'), main.className, [...list].join('|'));
            try { list.add(''); } catch (e) { log(e.name); }
            try { list.add('a b'); } catch (e) { log(e.name); }
            main.className = 'fresh';
            log(list.length, list[0]);
            """);

        Assert.Equal(
        [
            "2 box wide true box wide",
            "box x false true true box y",
            "true false z y z|y",
            "SyntaxError",
            "InvalidCharacterError",
            "1 fresh",
        ], log);
    }

    [Fact]
    public void Part_is_a_live_DOMTokenList_of_the_part_attribute()
    {
        var (log, _) = Run("""
            const main = document.getElementById('main');
            const list = main.part;
            log(list.length, list.value === '', list === main.part, main.hasAttribute('part'));
            list.add('label', 'icon');
            log(main.getAttribute('part'), list.contains('icon'), list.contains('box'), main.className);
            main.part = 'a b a';
            log(list.length, [...list].join('|'), String(list), list.toggle('b'), main.getAttribute('part'));
            list.replace('a', 'c');
            main.setAttribute('part', main.getAttribute('part') + ' d');
            log(list.length, list.item(1));
            """);

        Assert.Equal(["0 true true false", "label icon true false box wide", "2 a|b a b a false a", "2 d"], log);
    }

    [Fact]
    public void Selector_queries_matches_and_closest_use_the_style_engine()
    {
        var (log, _) = Run("""
            const main = document.getElementById('main');
            const a = document.querySelector('div.box > a[href]');
            log(a.textContent, document.querySelectorAll('p').length, main.querySelectorAll('.a, .b').length);
            log(a.matches('#main a'), a.matches('p'), a.closest('.box') === main, a.closest('p'), a.closest('a') === a);
            const all = document.querySelectorAll('p');
            main.appendChild(document.createElement('p'));
            log(all.length, document.querySelectorAll('p').length, document.getElementsByTagName('p').length);
            try { document.querySelectorAll('p:::'); } catch (e) { log(e.name, e.code); }
            try { a.matches('['); } catch (e) { log(e.name); }
            try { a.closest(''); } catch (e) { log(e.name); }
            """);

        Assert.Equal(["link 2 2", "true false true null true", "2 3 3", "SyntaxError 12", "SyntaxError", "SyntaxError"], log);
    }

    [Fact]
    public void Live_collections_follow_the_tree()
    {
        var (log, _) = Run("""
            const main = document.getElementById('main');
            const children = main.children;
            const nodes = main.childNodes;
            const ps = document.getElementsByTagName('P');
            const boxes = document.getElementsByClassName('a');
            log(children.length, nodes.length, ps.length, boxes.length, ps.item(5), ps[7], children.namedItem('nothing'));
            const p = document.createElement('p');
            p.className = 'a';
            main.appendChild(p);
            log(children.length, nodes.length, ps.length, boxes.length, children[3] === p, nodes.item(4) === p);
            let seen = 0;
            nodes.forEach(() => seen++);
            log(seen, ps instanceof HTMLCollection, nodes instanceof NodeList, Object.keys(children).join());
            """);

        Assert.Equal(["3 4 2 1 null undefined null", "4 5 3 2 true true", "5 true true 0,1,2,3"], log);
    }

    [Fact]
    public void Html_interfaces_are_chosen_by_local_name_and_reflect_their_attributes()
    {
        var (log, _) = Run("""
            const a = document.querySelector('a');
            const img = document.querySelector('img');
            const input = document.querySelector('input');
            log(a instanceof HTMLAnchorElement, img instanceof HTMLImageElement, input instanceof HTMLInputElement,
              document.body instanceof HTMLBodyElement, document.createElement('section').constructor === HTMLElement);
            log(a.href, img.src, img.alt, img.width, img.height, input.type, input.checked, input.disabled);
            img.width = 64;
            input.checked = false;
            a.href = '/root';
            log(img.getAttribute('width'), input.hasAttribute('checked'), input.checked, a.href, a.getAttribute('href'));
            document.body.title = 'tip';
            document.body.hidden = true;
            log(document.body.getAttribute('title'), document.body.hasAttribute('hidden'), document.body.lang === '');
            const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
            log(svg instanceof Element, svg instanceof HTMLElement, svg.namespaceURI, svg.tagName);
            log(Object.prototype.toString.call(a), typeof HTMLDivElement);
            try { new Node(); } catch (e) { log(e instanceof TypeError); }
            """);

        Assert.Equal(
        [
            "true true true true true",
            "https://dom.test/next.html https://dom.test/img/x.png x 40 0 checkbox true false",
            // checked writes the checkedness of the form control state (#1180); the checked attribute stays the default.
            "64 true false https://dom.test/root /root",
            "tip true true",
            "true false http://www.w3.org/2000/svg svg",
            "[object HTMLAnchorElement] function",
            "true",
        ], log);
    }

    [Fact]
    public void CharacterData_methods_edit_the_text()
    {
        var (log, document) = Run("""
            const text = document.querySelector('p').firstChild;
            text.appendData('!');
            text.insertData(0, '>');
            text.replaceData(1, 3, 'ONE');
            log(text.data, text.length, text.substringData(1, 3));
            text.deleteData(0, 1);
            text.data = text.data + '?';
            log(text.data, text.nodeValue, text.textContent, text.parentNode.textContent);
            try { text.substringData(99, 1); } catch (e) { log(e.name); }
            """);

        Assert.Equal([">ONE! 5 ONE", "ONE!? ONE!? ONE!? ONE!?", "IndexSizeError"], log);
        Assert.Equal("ONE!?", document.GetElementById("main")!.FirstChild!.TextContent);
    }

    [Fact]
    public void An_uncaught_DOMException_reaches_the_console_with_its_name()
    {
        var (log, _) = Run("document.body.removeChild(document.createElement('p'));");

        var line = Assert.Single(log);
        Assert.StartsWith("Error: Uncaught NotFoundError:", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Event_listeners_run_in_dispatch_order_with_once_signal_and_handlers()
    {
        var (log, _) = Run("""
            const main = document.getElementById('main'), p = main.querySelector('p');
            const order = [];
            window.addEventListener('ping', e => order.push('window-capture:' + e.eventPhase), true);
            addEventListener('ping', () => order.push('window'));
            main.addEventListener('ping', function (e) { order.push('main:' + (this === main) + ':' + (e.currentTarget === main)); });
            p.addEventListener('ping', { handleEvent(e) { order.push('p:' + e.eventPhase + ':' + (e.target === p)); } });
            p.addEventListener('ping', () => order.push('once'), { once: true });
            const controller = new AbortController();
            p.addEventListener('ping', () => order.push('signalled'), { signal: controller.signal });
            const event = new CustomEvent('ping', { bubbles: true, cancelable: true, detail: { n: 1 } });
            log(p.dispatchEvent(event), event.detail.n, event.isTrusted, event instanceof Event, event.eventPhase, event.currentTarget);
            controller.abort();
            log(controller.signal.aborted, controller.signal.reason.name);
            p.dispatchEvent(new Event('ping', { bubbles: true }));
            log(order.join(' '));
            p.addEventListener('click', e => { e.preventDefault(); throw new Error('boom'); });
            p.onclick = () => false;
            const click = new MouseEvent('click', { bubbles: true, cancelable: true, clientX: 5, ctrlKey: true, button: 2 });
            log(p.dispatchEvent(click), click.defaultPrevented, click.clientX, click.ctrlKey, click.button, typeof p.onclick);
            main.setAttribute('onclick', 'log("inline", event.type, this === main, tagName)');
            p.dispatchEvent(new MouseEvent('click', { bubbles: true }));
            log(typeof main.onclick, new KeyboardEvent('keydown', { key: 'a', code: 'KeyA', shiftKey: true }).getModifierState('Shift'));
            try { new Event(); } catch (e) { log(e instanceof TypeError); }
            try { Event('x'); } catch (e) { log(e instanceof TypeError); }
            log(window instanceof EventTarget, document instanceof EventTarget, new EventTarget() instanceof EventTarget);
            """);

        Assert.Equal(
        [
            "true 1 false true 0 null",
            "true AbortError",
            "window-capture:1 p:2:true once signalled main:true:true window window-capture:1 p:2:true main:true:true window",
            "Error: Uncaught Error: boom\n    at https://dom.test/page.html:17:62\n    at dispatchEvent (https://dom.test/page.html:17:29)\n    at https://dom.test/page.html:20:5",
            "false true 5 true 2 function",
            "Error: Uncaught Error: boom\n    at https://dom.test/page.html:17:62\n    at dispatchEvent (https://dom.test/page.html:17:29)\n    at https://dom.test/page.html:22:1",
            "inline click true DIV",
            "function true",
            "true",
            "true",
            "true true true",
        ], log);
    }

    [Fact]
    public void An_event_handler_attribute_that_closes_its_function_early_is_a_syntax_error_and_runs_nothing()
    {
        var (log, _) = Run("""
            const main = document.getElementById('main');
            main.setAttribute('onclick', "}; log('escaped'); function x() {");
            log(main.onclick);
            main.setAttribute('onclick', "log('handler', event.type)");
            main.dispatchEvent(new Event('click'));
            const controller = new AbortController();
            log(Object.getOwnPropertyNames(controller).length, controller.signal === controller.signal, controller.signal.aborted);
            """);

        Assert.Equal(
        [
            "Error: Uncaught SyntaxError: The event handler is not a valid function body.",
            "null",
            "handler click",
            "0 true false",
        ], log);
    }

    /// <summary>Runs <paramref name="script"/> on <see cref="Page"/>; <c>log(...)</c> joins its arguments with spaces.</summary>
    [Fact]
    public void InnerHTML_and_outerHTML_read_and_write_markup_and_inserted_scripts_do_not_run()
    {
        var (log, document) = Run("""
            const main = document.getElementById('main');
            log(main.querySelector('p.a').outerHTML, main.querySelector('a').innerHTML);
            main.innerHTML = '<span class="x">a &amp; b</span><script>log("ran")<' + '/script>';
            log(main.childNodes.length, main.firstChild.tagName, main.firstChild.textContent, main.lastChild.tagName);
            log(main.innerHTML);
            main.querySelector('span').outerHTML = '<em>1</em><em>2</em>';
            log(main.innerHTML);
            const loose = document.createElement('div');
            loose.outerHTML = '<p>ignored</p>';
            log(loose.outerHTML);
            try { document.documentElement.outerHTML = '<p>x</p>'; } catch (e) { log(e.name); }
            main.innerHTML = null;
            log(main.childNodes.length);
            """);

        Assert.Equal(
        [
            "<p class=\"a\">one</p> link",
            "2 SPAN a & b SCRIPT",
            "<span class=\"x\">a &amp; b</span><script>log(\"ran\")</script>",
            "<em>1</em><em>2</em><script>log(\"ran\")</script>",
            "<div></div>",
            "NoModificationAllowedError",
            "0",
        ], log);
        Assert.Null(document.GetElementById("main")!.FirstChild);
    }

    [Fact]
    public void Template_content_round_trips_through_innerHTML()
    {
        var (log, _) = Run("""
            const template = document.createElement('template');
            template.innerHTML = '<li class="row">one</li><li>two</li>';
            log(template.childNodes.length, template.content.childNodes.length, template.content.firstChild.className);
            log(template.innerHTML);
            const wrapper = document.createElement('div');
            wrapper.innerHTML = template.outerHTML;
            log(wrapper.firstChild.content.childNodes.length, wrapper.innerHTML === template.outerHTML);
            """);

        Assert.Equal(
        [
            "0 2 row",
            "<li class=\"row\">one</li><li>two</li>",
            "2 true",
        ], log);
    }

    [Fact]
    public void InsertAdjacent_methods_insert_at_all_four_positions()
    {
        var (log, _) = Run("""
            const main = document.getElementById('main');
            const p = main.querySelector('p.a');
            p.insertAdjacentHTML('beforeBegin', '<i>1</i>');
            p.insertAdjacentHTML('afterbegin', '<i>2</i>');
            p.insertAdjacentHTML('beforeend', '<i>3</i>');
            p.insertAdjacentHTML('AFTEREND', '<i>4</i>');
            log(main.querySelector('p.a').outerHTML, p.previousSibling.outerHTML, p.nextSibling.outerHTML);
            const b = document.createElement('b');
            log(p.insertAdjacentElement('afterend', b) === b, p.nextSibling === b);
            p.insertAdjacentText('beforeend', '!');
            log(p.textContent, p.lastChild.nodeType);
            const loose = document.createElement('div');
            log(loose.insertAdjacentElement('beforebegin', document.createElement('u')));
            try { p.insertAdjacentHTML('middle', 'x'); } catch (e) { log(e.name); }
            try { loose.insertAdjacentHTML('afterend', 'x'); } catch (e) { log(e.name); }
            document.body.insertAdjacentHTML('afterbegin', '<tr><td>cell</td></tr>');
            log(document.body.firstChild.nodeType, document.body.firstChild.textContent);
            """);

        Assert.Equal(
        [
            "<p class=\"a\"><i>2</i>one<i>3</i></p> <i>1</i> <i>4</i>",
            "true true",
            "2one3! 3",
            "null",
            "SyntaxError",
            "NoModificationAllowedError",
            "3 cell",
        ], log);
    }

    [Fact]
    public void Element_style_reads_and_writes_the_style_attribute()
    {
        var (log, document) = Run("""
            const main = document.getElementById('main');
            const style = main.style;
            log(style === main.style, style instanceof CSSStyleDeclaration, style.length, JSON.stringify(style.color));
            style.backgroundColor = 'rgb(0, 128, 0)';
            style['margin-top'] = '4px';
            style.setProperty('color', 'red', 'important');
            log(main.getAttribute('style'));
            log(style.length, style[0], style.item(1), style.getPropertyValue('background-color'), style.marginTop);
            log(style.getPropertyPriority('color'), style.getPropertyPriority('margin-top'));
            style.color = 'not a color';
            style.width = '';
            style.foo = 'bar';
            log(style.color, style.foo, main.getAttribute('style').includes('foo'));
            log(style.removeProperty('margin-top'), style.removeProperty('margin-top') === '', style.cssText);
            style.cssText = 'width: 10px; bogus: 1; height: 20px !important; --brand: #00f';
            log(main.getAttribute('style'), style.getPropertyValue('--brand'), style.height);
            style.cssFloat = 'left';
            style.webkitTransform = 'rotate(1deg)';
            log(style.float, style.cssFloat, 'paddingLeft' in style, 'nope' in style);
            main.setAttribute('style', 'COLOR: blue');
            log(style.color, style.cssText);
            main.style = 'width: 5px';
            log(style.cssText);
            """);

        Assert.Equal(
        [
            "true true 0 \"\"",
            "background-color: rgb(0, 128, 0); margin-top: 4px; color: red !important;",
            "3 background-color margin-top rgb(0, 128, 0) 4px",
            "important ",
            "red bar false",
            "4px true background-color: rgb(0, 128, 0); color: red !important;",
            "width: 10px; height: 20px !important; --brand: #00f; #00f 20px",
            "left left true false",
            "blue color: blue;",
            "width: 5px;",
        ], log);
        Assert.Equal("width: 5px", document.GetElementById("main")!.GetAttribute("style"));
    }

    [Fact]
    public void Dataset_maps_to_data_attributes()
    {
        var (log, document) = Run("""
            const main = document.getElementById('main');
            main.setAttribute('data-user-id', '7');
            const data = main.dataset;
            log(data === main.dataset, data instanceof DOMStringMap, data.userId, data.missing, 'userId' in data);
            data.fooBar = 42;
            data.x = 'y';
            log(main.getAttribute('data-foo-bar'), Object.keys(data).join(','));
            delete data.userId;
            log(main.hasAttribute('data-user-id'), JSON.stringify(data));
            try { data['bad-name'] = 1; } catch (e) { log(e.name); }
            """);

        Assert.Equal(
        [
            "true true 7 undefined true",
            "42 userId,fooBar,x",
            "false {\"fooBar\":\"42\",\"x\":\"y\"}",
            "SyntaxError",
        ], log);
        Assert.Equal("y", document.GetElementById("main")!.GetAttribute("data-x"));
    }

    [Fact]
    public void NodeFilter_has_the_constants_and_a_tree_walker_walks_in_every_direction()
    {
        // DOM traversal (#1432): the page's #main holds p.a "one", p.b "two", a comment "note" and a "link".
        var (log, _) = Run("""
            const name = n => n === null ? 'null' : n.nodeType === 1 ? n.tagName : n.nodeType === 3 ? '#' + n.data : '!' + n.data;
            log(NodeFilter.FILTER_ACCEPT, NodeFilter.FILTER_REJECT, NodeFilter.FILTER_SKIP, NodeFilter.SHOW_ALL,
              NodeFilter.SHOW_ELEMENT, NodeFilter.SHOW_TEXT, NodeFilter.SHOW_COMMENT);
            const main = document.getElementById('main');
            const all = document.createTreeWalker(main);
            log(all.root === main, all.whatToShow, all.filter, name(all.currentNode), all instanceof TreeWalker);
            log(name(all.firstChild()), name(all.nextSibling()), name(all.nextSibling()), name(all.lastChild()),
              name(all.nextSibling()), name(all.previousSibling()), name(all.parentNode()), name(all.lastChild()),
              name(all.firstChild()), name(all.nextSibling()), name(all.parentNode()), name(all.parentNode()), name(all.parentNode()));
            const elements = document.createTreeWalker(main, NodeFilter.SHOW_ELEMENT);
            const forward = [];
            for (let n = elements.nextNode(); n; n = elements.nextNode()) forward.push(name(n));
            const backward = [];
            for (let n = elements.previousNode(); n; n = elements.previousNode()) backward.push(name(n));
            log(forward.join(','), backward.join(','), name(elements.currentNode));
            elements.currentNode = main.querySelector('a');
            log(name(elements.previousSibling()), name(elements.previousSibling()), name(elements.previousSibling()));
            try { document.createTreeWalker(null); } catch (e) { log(e.name); }
            try { new TreeWalker(); } catch (e) { log(e.name); }
            """);

        Assert.Equal(
        [
            "1 2 3 4294967295 1 4 128",
            "true 4294967295 null DIV true",
            "P P !note null A !note DIV A #link null A DIV null",
            "P,P,A P,P,DIV DIV",
            "P P null",
            "TypeError",
            "TypeError",
        ], log);
    }

    [Fact]
    public void A_filter_rejects_a_subtree_skips_a_node_and_may_not_run_twice()
    {
        var (log, _) = Run("""
            const name = n => n.nodeType === 1 ? n.tagName : n.nodeType === 3 ? '#' + n.data : '!' + n.data;
            const walk = (walker) => { const seen = []; for (let n = walker.nextNode(); n; n = walker.nextNode()) seen.push(name(n)); return seen.join(','); };
            const body = document.body;
            log(walk(document.createTreeWalker(body, NodeFilter.SHOW_ELEMENT, n => n.id === 'main' ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_ACCEPT)));
            log(walk(document.createTreeWalker(body, NodeFilter.SHOW_ELEMENT, n => n.id === 'main' ? NodeFilter.FILTER_SKIP : NodeFilter.FILTER_ACCEPT)));
            const main = document.getElementById('main');
            log(walk(document.createTreeWalker(main, NodeFilter.SHOW_TEXT | NodeFilter.SHOW_COMMENT,
              { skip: 'two', acceptNode(n) { return n.data === this.skip ? NodeFilter.FILTER_SKIP : NodeFilter.FILTER_ACCEPT; } })));
            const nested = document.createTreeWalker(main, NodeFilter.SHOW_ALL, () => { nested.nextNode(); return NodeFilter.FILTER_ACCEPT; });
            try { nested.nextNode(); } catch (e) { log(e.name); }
            try { document.createTreeWalker(main, NodeFilter.SHOW_ALL, {}).nextNode(); } catch (e) { log(e.name); }
            """);

        Assert.Equal(["IMG,INPUT", "P,P,A,IMG,INPUT", "#one,!note,#link", "InvalidStateError", "TypeError"], log);
    }

    [Fact]
    public void A_node_iterator_goes_forward_and_back_around_its_reference_node()
    {
        var (log, _) = Run("""
            const name = n => n === null ? 'null' : n.nodeType === 1 ? n.tagName : '#' + n.data;
            const main = document.getElementById('main');
            const iterator = document.createNodeIterator(main, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT,
              n => n.nodeType === 3 && n.data === 'two' ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_ACCEPT);
            log(iterator.root === main, name(iterator.referenceNode), iterator.pointerBeforeReferenceNode, iterator.whatToShow,
              iterator instanceof NodeIterator);
            const forward = [];
            for (let n = iterator.nextNode(); n; n = iterator.nextNode()) forward.push(name(n));
            log(forward.join(','), name(iterator.referenceNode), iterator.pointerBeforeReferenceNode);
            log(name(iterator.previousNode()), iterator.pointerBeforeReferenceNode, name(iterator.previousNode()), name(iterator.nextNode()));
            iterator.detach();
            log(name(document.createNodeIterator(main).nextNode()));
            """);

        Assert.Equal(
        [
            "true DIV true 5 true",
            "DIV,P,#one,P,A,#link #link false",
            "#link true A A",
            "DIV",
        ], log);
    }

    [Fact]
    public void DOMParser_and_createHTMLDocument_make_html_documents()
    {
        var (log, _) = Run("""
            const parsed = new DOMParser().parseFromString('<title>T</title><p id="x">hi <b>there</b></p>', 'text/html');
            log(parsed instanceof Document, parsed !== document, parsed.title, parsed.getElementById('x').textContent, parsed.body.childNodes.length);
            for (const type of ['text/xml', 'application/xhtml+xml', 'text/plain']) {
              try { new DOMParser().parseFromString('<a/>', type); log('parsed', type); } catch (e) { log(e.name, type); }
            }
            const titled = document.implementation.createHTMLDocument('A <b> & c');
            log(titled.title, titled.documentElement.tagName, titled.head !== null, titled.body.childNodes.length, titled.doctype.name);
            const untitled = document.implementation.createHTMLDocument();
            log(untitled.querySelector('title'), untitled.body !== null, document.implementation === document.implementation,
              document.implementation.hasFeature());
            untitled.body.innerHTML = '<p>moved</p>';
            document.body.appendChild(untitled.body.firstChild);
            log(document.body.lastChild.textContent);
            """);

        Assert.Equal(
        [
            "true true T hi there 1",
            "TypeError text/xml",
            "TypeError application/xhtml+xml",
            "TypeError text/plain",
            "A <b> & c HTML true 0 html",
            "null true true true",
            "moved",
        ], log);
    }

    [Fact]
    public void A_bound_function_binds_again_and_calls_and_constructs_with_all_its_arguments()
    {
        // Jint 4.6.2 threw a TypeError without a message here; TinyMCE binds its walker's bound methods again (#1432).
        var (log, _) = Run("""
            function f(a, b, c) { return [this && this.k, a, b, c].join('/'); }
            const once = f.bind({ k: 1 }, 'a');
            const twice = once.bind({ k: 2 }, 'b');
            log(twice('c'), twice.name, twice.length, once.name, once.length, twice.bind(null)('x'));
            function Point(x, y) { this.sum = x + y; }
            const Bound = Point.bind(null, 1).bind(null, 2);
            const point = new Bound();
            log(point.sum, point instanceof Point, point instanceof Bound);
            log(Math.max.bind(null, 1).bind(null, 5)(3));
            """);

        Assert.Equal(["1/a/b/c bound bound f 1 bound f 2 1/a/b/x", "3 true true", "5"], log);
    }

    [Fact]
    public void Nonce_reads_and_writes_the_elements_cryptographic_nonce_and_a_clone_keeps_it()
    {
        // HTMLOrSVGElement's nonce (#1447): the content attribute sets the nonce, the IDL attribute does not reflect back.
        var (log, document) = Run("""
            const script = document.createElement('script');
            log(JSON.stringify(script.nonce), script.getAttribute('nonce'));
            script.setAttribute('nonce', 'abc');
            log(script.nonce);
            script.nonce = 'xyz';
            log(script.nonce, script.getAttribute('nonce'));
            const clone = script.cloneNode();
            log(clone.nonce, clone.getAttribute('nonce'));
            script.removeAttribute('nonce');
            log(JSON.stringify(script.nonce));
            const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
            svg.nonce = 'svg-nonce';
            log(svg.nonce, 'nonce' in document.createElementNS('urn:other', 'x'));
            document.body.appendChild(clone);
            """);

        Assert.Equal(
        [
            "\"\" null",
            "abc",
            "xyz abc",
            "xyz abc",
            "\"\"",
            "svg-nonce false",
        ], log);
        Assert.Equal("xyz", Assert.IsType<Element>(document.Body!.LastChild).Nonce);
    }

    [Fact]
    public void SetRangeText_replaces_a_range_of_the_value_and_moves_the_selection()
    {
        // setRangeText of input and textarea (#1607): the value and the selection modes, and its errors.
        var (log, _) = Run("""
            const input = document.createElement('input');
            input.value = 'Hello';
            input.setRangeText('abaner', 1, 4);
            const area = document.createElement('textarea');
            area.textContent = 'one two';
            area.setSelectionRange(4, 7);
            area.setRangeText('2');
            area.setRangeText('x', 0, 0, 'select');
            log(area.selectionStart, area.selectionEnd);
            area.setRangeText('y', 1, 1, 'end');
            log(area.selectionStart, area.selectionEnd);
            try { input.setRangeText('z', 3, 1); } catch (e) { log(e.name); }
            try { input.setRangeText('z', 0, 1, 'sideways'); } catch (e) { log(e.name); }
            try { input.setRangeText('z', 1); } catch (e) { log(e.name); }
            const mail = document.createElement('input');
            mail.type = 'email';
            try { mail.setRangeText('z'); } catch (e) { log(e.name); }
            log(input.value, area.value);
            """);

        Assert.Equal(
        [
            "0 1",
            "2 2",
            "IndexSizeError",
            "TypeError",
            "TypeError",
            "InvalidStateError",
            "Habanero xyone 2",
        ], log);
    }

    [Fact]
    public void Select_options_lists_the_option_children_and_those_of_its_optgroups_live()
    {
        // select.options (#1607): an option in another element of the select is not in the list.
        var (log, _) = Run("""
            const select = document.createElement('select');
            const a = document.createElement('option');
            a.textContent = 'a';
            select.appendChild(a);
            const group = document.createElement('optgroup');
            select.appendChild(group);
            const b = document.createElement('option');
            b.textContent = 'b';
            group.appendChild(b);
            select.appendChild(document.createElement('div')).appendChild(document.createElement('option'));
            const options = select.options;
            log(options.length, options[0].textContent, options[1].textContent, options === select.options);
            select.appendChild(document.createElement('option'));
            log(options.length);
            """);

        Assert.Equal(["2 a b true", "3"], log);
    }

    [Fact]
    public void SetRangeText_on_a_password_the_host_filled_works_on_the_empty_value_scripts_see()
    {
        // #1392, #1607: the hidden password is neither extended nor cut; the script's result is its own and readable.
        var document = new Document(Fakes.Url("https://dom.test/"));
        var input = document.CreateElement("input");
        input.SetAttribute("type", "password");
        var state = input.GetOrCreateFormState(string.Empty);
        state.SetValue("secret", 6);
        state.ValueHiddenFromScript = true;

        ManagedWebEngine.Script.Bindings.TextControlOperations.SetRangeText(input, () => string.Empty, 1, "x", null, null, "preserve");

        Assert.Equal("x", state.Value);
        Assert.False(state.ValueHiddenFromScript);
        Assert.Equal((0, 0), (state.SelectionStart, state.SelectionEnd));
    }

    private static (List<string> Log, Document Document) Run(string script)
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
        return (log, document);
    }
}
