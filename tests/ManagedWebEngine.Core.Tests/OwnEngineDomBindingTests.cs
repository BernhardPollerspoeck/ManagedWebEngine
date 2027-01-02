using System.Text;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The DOM core bindings of the own engine (Script.IL, #1474) through the real stack, as <see cref="DomBindingTests"/> does
/// for Jint: the AngleSharp parser builds the document, Core's script runner answers the selector, markup and style
/// operations. One page per interface group.
/// </summary>
public sealed class OwnEngineDomBindingTests
{
    private const string Page = """
        <!DOCTYPE html>
        <html><head><title>Own</title></head>
        <body><div id="main" class="box"><p id="one" class="a">one</p><p class="b" name="second">two</p><!--note--></div><span id="s">x</span></body></html>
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
            """);

        Assert.Equal(["DIV +2 -1, DIV +1 -0, #document-fragment +1 -0, #document-fragment +2 -1, #document-fragment +0 -2, DIV +1 -3"], log);
    }

    [Fact]
    public void Console_assert_logs_an_error_only_for_a_false_condition()
    {
        // Speedometer's runner asserts before it reads its result (#1614).
        var log = Run("""
            console.assert(true, 'no');
            console.assert(false, 'x', 2);
            console.assert(0);
            """);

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
            """);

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
    public void Markup_reads_and_writes_html()
    {
        var log = Run("""
            const main = document.getElementById('main');
            log(main.innerHTML);
            main.innerHTML = '<b>bold</b> text';
            log(main.childNodes.length, main.firstChild.tagName, main.outerHTML);
            const s = document.getElementById('s');
            s.insertAdjacentHTML('beforebegin', '<i>before</i>');
            s.insertAdjacentText('afterbegin', 'start-');
            s.insertAdjacentElement('beforeend', document.createElement('em'));
            log(s.previousSibling.outerHTML, s.innerHTML);
            try { s.insertAdjacentHTML('middle', 'x'); } catch (e) { log(e.name); }
            try { s.insertAdjacentElement('middle', 'no element'); } catch (e) { log(e.name); }
            s.outerHTML = '<u id="u">replaced</u>';
            log(document.getElementById('u').textContent, document.getElementById('s'));
            const template = document.createElement('template');
            template.innerHTML = '<p>in template</p>';
            log(template.childNodes.length, template.content.firstChild.textContent);
            """);

        Assert.Equal(
        [
            """<p id="one" class="a">one</p><p class="b" name="second">two</p><!--note-->""",
            """2 B <div id="main" class="box"><b>bold</b> text</div>""",
            "<i>before</i> start-x<em></em>",
            "SyntaxError",
            "TypeError",
            "replaced null",
            "0 in template",
        ], log);
    }

    [Fact]
    public void Style_reads_and_writes_the_style_attribute()
    {
        var log = Run("""
            const p = document.getElementById('one');
            p.style.color = 'red';
            p.style.setProperty('margin-left', '4px', 'important');
            log(p.getAttribute('style'));
            log(p.style.color, p.style.marginLeft, p.style.getPropertyPriority('margin-left'), p.style.length, p.style[0]);
            p.style.removeProperty('color');
            p.style.unknownThing = 'kept';
            log(p.style.cssText, p.style.unknownThing, p.getAttribute('style'));
            p.style.cssText = 'display: none';
            log(p.style.display, p.style.item(0), [...p.style].join());
            """);

        Assert.Equal(
        [
            "color: red; margin-left: 4px !important;",
            "red 4px important 2 color",
            "margin-left: 4px !important; kept margin-left: 4px !important;",
            "none display display",
        ], log);
    }

    [Fact]
    public void Attributes_character_data_and_collections_follow_the_dom()
    {
        var log = Run("""
            const p = document.getElementById('one');
            const attrs = p.attributes;
            log(attrs.length, attrs[0].name, attrs.getNamedItem('CLASS').value, attrs.item(1) === p.getAttributeNode('class'));
            const id = p.getAttributeNode('id');
            p.removeAttribute('id');
            p.setAttribute('id', 'again');
            log(id.ownerElement, id.value, p.getAttributeNode('id') === id, p.getAttributeNode('id').ownerElement === p);
            try { attrs.item(); } catch (e) { log(e.name); }
            try { Object.defineProperty(attrs, '0', { value: 1 }); } catch (e) { log(e.name); }
            const text = p.firstChild;
            text.appendData('-more');
            text.insertData(0, '>');
            text.replaceData(1, 3, 'ONE');
            log(text.data, text.substringData(1, 3), text.length);
            try { text.substringData(99, 1); } catch (e) { log(e.name); }
            const tail = text.splitText(4);
            log(text.data, tail.data, tail.wholeText, p.childNodes.length);
            const main = document.getElementById('main');
            const second = main.children[1];
            log(main.children.namedItem('second') === second, main.children.namedItem('again') === main.children[0]);
            log(p.compareDocumentPosition(second), second.compareDocumentPosition(p), main.compareDocumentPosition(p));
            const fragment = document.createDocumentFragment();
            fragment.append(document.createElement('div'), 'text');
            fragment.firstChild.id = 'inside';
            log(fragment.childNodes.length, fragment.getElementById('inside') === fragment.firstChild, fragment.querySelector('#inside').id);
            log(document.querySelectorAll('p').length, [...document.querySelectorAll('p')].map(e => e.className).join());
            """);

        Assert.Equal(
        [
            "2 id a true",
            "null one false true",
            "TypeError",
            "TypeError",
            ">ONE-more ONE 9",
            "IndexSizeError",
            ">ONE -more >ONE-more 2",
            "true true",
            "4 2 20",
            "2 true inside",
            "2 a,b",
        ], log);
    }

    [Fact]
    public void Nullable_node_arguments_take_undefined_and_a_removed_attr_keeps_its_last_value()
    {
        var log = Run("""
            const main = document.getElementById('main');
            const added = main.insertBefore(document.createElement('hr'), undefined);
            log(main.lastChild === added, main.contains(undefined), main.isSameNode(undefined));
            const p = document.getElementById('one');
            p.setAttribute('x', '1');
            const x = p.getAttributeNode('x');
            p.setAttribute('x', '2');
            p.removeAttribute('x');
            p.setAttribute('x', '3');
            log(x.value, x.ownerElement, p.getAttributeNode('x').value);
            """);

        Assert.Equal(["true false false", "2 null 3"], log);
    }

    [Fact]
    public void SetRangeText_replaces_a_range_of_the_value_and_checks_its_arguments()
    {
        // setRangeText of input and textarea (#1607); the own engine has no value or selection attributes of text controls yet,
        // so the replaced value shows in the rendering only (the WPT reftests of textfieldselection) and here its errors, a call with two
        // arguments included.
        var log = Run("""
            const input = document.createElement('input');
            input.setAttribute('value', 'Hello');
            input.setRangeText('abaner', 1, 4);
            document.createElement('textarea').setRangeText('x', 0, 0, 'select');
            log('replaced');
            try { input.setRangeText('z', 3, 1); } catch (e) { log(e.name); }
            try { input.setRangeText('z', 0, 1, 'sideways'); } catch (e) { log(e.name); }
            try { input.setRangeText('z', 1); } catch (e) { log(e.name); }
            const mail = document.createElement('input');
            mail.setAttribute('type', 'email');
            try { mail.setRangeText('z'); } catch (e) { log(e.name); }
            """);

        Assert.Equal(["replaced", "IndexSizeError", "TypeError", "TypeError", "InvalidStateError"], log);
    }

    [Fact]
    public void Select_options_lists_the_option_children_and_those_of_its_optgroups_live()
    {
        // select.options (#1607): an option in another element of the select is not in the list.
        var log = Run("""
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

    private static List<string> Run(string script)
    {
        var url = Url.TryParse("https://dom.test/page.html", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        var document = new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes(Page), new HtmlParseOptions(url)).Document;
        var cssParser = new AngleSharpCssParser();
        var log = new List<string>();
        using var runner = new ScriptRunner(new ILScriptEngine(), document, new AngleSharpHtmlParser(), cssParser, new AngleSharpStyleEngine(cssParser),
            ScriptLimits.Default, (level, text, _, _) => log.Add(level == Host.ConsoleLevel.Log ? text : $"{level}: {text}"),
            (_, _) => null, (_, _) => null,
            (_, _) => Task.FromException<ScriptResponse>(new InvalidOperationException("No network in this test.")),
            _ => Task.FromResult<ScriptSource?>(null));
        runner.Run(new ScriptSource("function log(...args) { console.log(args.map(String).join(' ')); }\n" + script, url.Href));
        return log;
    }
}
