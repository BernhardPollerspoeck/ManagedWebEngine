using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>The extended DOM of the own engine (#1496): Range, StaticRange, Selection, TreeWalker, NodeIterator and shadow DOM.</summary>
public sealed class ExtendedDomTests
{
    private static string Run(string script)
    {
        var document = new Document(Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException());
        var html = document.AppendChild(document.CreateElement("html"));
        html.AppendChild(document.CreateElement("head"));
        html.AppendChild(document.CreateElement("body"));
        var host = new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://example.test/page.html", host) { Document = document });
        var result = realm.Evaluate(new ScriptSource(script, "extended-dom.js"));
        Assert.True(result.Error is null, result.Error?.Message);
        host.RunEventLoop(realm);
        return string.Join("|", host.Lines);
    }

    [Fact]
    public void Ranges_and_the_selection_work_on_the_tree()
    {
        Assert.Equal("Range|true|llo wo|P|2|1|true|-1|he|Range|1|lo|true|forward|StaticRange|3|TypeError|IndexSizeError", Run("""
            const p = document.createElement('p');
            const b = document.createElement('b');
            b.textContent = 'big ';
            p.append('hello ', b, 'world');
            document.body.append(p);
            const range = document.createRange();
            console.log(Object.prototype.toString.call(range).slice(8, -1));
            console.log(range instanceof AbstractRange && range.collapsed);
            range.setStart(p.firstChild, 2);
            range.setEnd(p.lastChild, 2);
            console.log(range.toString().replace('big ', ''));
            console.log(range.commonAncestorContainer.tagName);
            console.log(Range.END_TO_END);
            console.log(range.compareBoundaryPoints(Range.START_TO_START, new Range()));
            console.log(range.intersectsNode(b));
            console.log(range.comparePoint(p.firstChild, 0));
            const clone = range.cloneRange();
            clone.collapse(true);
            clone.setStart(p.firstChild, 0);
            console.log(clone.toString());
            const selection = getSelection();
            selection.addRange(clone);
            console.log(Object.prototype.toString.call(selection.getRangeAt(0)).slice(8, -1));
            console.log(selection.rangeCount);
            selection.setBaseAndExtent(p.firstChild, 3, p.firstChild, 5);
            console.log(selection.toString());
            console.log(document.getSelection() === selection);
            console.log(selection.direction);
            const staticRange = new StaticRange({ startContainer: p, startOffset: 0, endContainer: p, endOffset: 3 });
            console.log(Object.prototype.toString.call(staticRange).slice(8, -1));
            console.log(staticRange.endOffset);
            try { range.setStart({}, 0); } catch (e) { console.log(e.name); }
            try { range.setStart(p, 9); } catch (e) { console.log(e.name); }
            """));
    }

    [Fact]
    public void Tree_walkers_and_node_iterators_follow_the_filter()
    {
        Assert.Equal("A,B,C|C,B|1|A,C|true|TypeError", Run("""
            const root = document.createElement('div');
            for (const name of ['a', 'b', 'c']) {
              const element = document.createElement('span');
              element.id = name.toUpperCase();
              element.append(name);
              root.append(element);
            }
            const walker = document.createTreeWalker(root, NodeFilter.SHOW_ELEMENT);
            const ids = [];
            for (let node = walker.nextNode(); node; node = walker.nextNode()) ids.push(node.id);
            console.log(ids.join(','));
            const back = [];
            for (let node = walker.currentNode; node && node !== root; node = walker.previousNode()) back.push(node.id);
            console.log(back.slice(0, 2).join(','));
            console.log(NodeFilter.SHOW_ELEMENT);
            const iterator = document.createNodeIterator(root, NodeFilter.SHOW_ELEMENT,
              { acceptNode: (node) => node.id === 'B' ? NodeFilter.FILTER_SKIP : NodeFilter.FILTER_ACCEPT });
            const seen = [];
            for (let node = iterator.nextNode(); node; node = iterator.nextNode()) if (node !== root) seen.push(node.id);
            console.log(seen.join(','));
            console.log(walker instanceof TreeWalker && iterator instanceof NodeIterator);
            try { new TreeWalker(); } catch (e) { console.log(e.name); }
            """));
    }

    [Fact]
    public void Shadow_roots_slot_their_host_children_and_adopt_constructed_sheets()
    {
        Assert.Equal("ShadowRoot|open|true|true|SLOT|x|1|null|closed|1|true|IndexSizeError|TypeError|resolved", Run("""
            const host = document.createElement('div');
            const child = document.createElement('span');
            child.slot = 'x';
            host.append(child);
            document.body.append(host);
            const root = host.attachShadow({ mode: 'open' });
            console.log(Object.prototype.toString.call(root).slice(8, -1));
            console.log(root.mode);
            console.log(host.shadowRoot === root && root.host === host);
            const slot = document.createElement('slot');
            slot.name = 'x';
            root.append(slot);
            console.log(slot instanceof HTMLSlotElement && root instanceof DocumentFragment);
            console.log(child.assignedSlot.tagName);
            console.log(child.slot);
            console.log(slot.assignedNodes().length);
            const closedHost = document.createElement('p');
            const closed = closedHost.attachShadow({ mode: 'closed' });
            console.log(String(closedHost.shadowRoot));
            console.log(closed.mode);
            const sheet = new CSSStyleSheet();
            sheet.replaceSync('p { color: red }');
            root.adoptedStyleSheets = [sheet];
            console.log(root.adoptedStyleSheets.length);
            console.log(root.adoptedStyleSheets[0] === sheet && sheet instanceof StyleSheet);
            try { new CSSStyleSheet().deleteRule(5); } catch (e) { console.log(e.name); }
            try { root.adoptedStyleSheets = [{}]; } catch (e) { console.log(e.name); }
            sheet.replace('b { color: blue }').then(s => console.log(s === sheet ? 'resolved' : 'other'));
            """));
    }
}
