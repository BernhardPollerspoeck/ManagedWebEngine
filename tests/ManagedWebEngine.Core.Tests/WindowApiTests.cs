using System.Collections.Concurrent;
using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Net;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The window and layout APIs (#1173) through the real stack: hand-built layouts with known boxes, the values script reads
/// from them, and the messages location and history send to the host (the test is the host).
/// </summary>
public sealed class WindowApiTests
{
    private const int Width = 300;
    private const int Height = 200;
    private const string PageUrl = "https://window.test/dir/page.html?q=1#top";
    private static readonly PageId Page = new(1);

    [Fact]
    public async Task Geometry_and_viewport_come_from_the_layout_and_reads_after_a_change_lay_out_again()
    {
        await using var session = await Session.OpenAsync("""
            <style>body{margin:0}#a{margin:20px;width:100px;height:50px;padding:10px;border:5px solid}
            #rel{position:relative;left:0;top:0;margin-left:40px;border:3px solid}#child{margin-left:7px;height:10px;width:20px}
            #scroller{width:100px;height:60px;overflow:auto;border:2px solid}#tall{height:300px}</style>
            <div id="a"></div><div id="rel"><div id="child"></div></div><div id="scroller"><div id="tall"></div></div>
            <script>
              const a = document.getElementById('a');
              const r = a.getBoundingClientRect();
              console.log('rect', r.x, r.y, r.width, r.height, r.right, r.bottom, a.getClientRects().length, r instanceof DOMRect);
              console.log('offset', a.offsetParent.localName, a.offsetLeft, a.offsetTop, a.offsetWidth, a.offsetHeight);
              console.log('client', a.clientLeft, a.clientTop, a.clientWidth, a.clientHeight);
              const child = document.getElementById('child');
              console.log('child', child.offsetParent.id, child.offsetLeft, child.offsetTop);
              const scroller = document.getElementById('scroller');
              scroller.scrollTop = 30;
              console.log('scroll', scroller.scrollTop, scroller.scrollHeight, scroller.clientHeight,
                document.getElementById('tall').getBoundingClientRect().y);
              a.style.width = '150px';
              console.log('changed', a.getBoundingClientRect().width, a.offsetWidth);
              console.log('window', innerWidth, innerHeight, devicePixelRatio, scrollX, scrollY);
              console.log('hidden', document.createElement('div').getBoundingClientRect().width);
            </script>
            """);

        var console = session.Console();

        Assert.Contains("rect 20 20 130 80 150 100 1 true", console);
        Assert.Contains("offset body 20 20 130 80", console);
        Assert.Contains("client 5 5 120 70", console);
        Assert.Contains("child rel 7 0", console);
        Assert.Contains("changed 180 180", console);
        Assert.Contains("window 300 200 1 0 0", console);
        Assert.Contains("hidden 0", console);
        // The tall child starts at the scroller's content edge (20 + 80 + 20 + 16 of the boxes above, 2 of its border), moved up by 30.
        Assert.Contains("scroll 30 300 60 108", console);
    }

    [Fact]
    public async Task Bounding_rect_of_a_clamped_box_has_the_clamped_height()
    {
        // line-clamp and -webkit-line-clamp (#1291): twenty words in 100px wrap to far more than three lines of 20px.
        await using var session = await Session.OpenAsync("""
            <style>body{margin:0}p{margin:0;width:100px;line-height:20px;font-size:16px}
            #legacy{display:-webkit-box;-webkit-box-orient:vertical;-webkit-line-clamp:3;overflow:hidden}
            #standard{line-clamp:2;overflow:hidden}</style>
            <p id="legacy">one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen</p>
            <p id="standard">one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen</p>
            <script>
              const legacy = document.getElementById('legacy').getBoundingClientRect();
              const standard = document.getElementById('standard').getBoundingClientRect();
              console.log('clamped', legacy.height, standard.y, standard.height);
            </script>
            """);

        Assert.Contains("clamped 60 60 40", session.Console());
    }

    [Fact]
    public async Task Bounding_rect_follows_the_projected_3D_transforms_with_depth_inside_preserve_3d()
    {
        // A carousel: the ring keeps its children in 3D, a child moved 100px towards the viewer of a 200px perspective is
        // drawn twice its size around the perspective origin (the centre of the 100x100 scene at 50, 50). Without
        // preserve-3d the ring flattens and the child's depth is lost.
        await using var session = await Session.OpenAsync("""
            <style>body{margin:0}.scene{width:100px;height:100px;perspective:200px}.ring{width:100px;height:100px}
            .item{width:50px;height:50px;margin-left:25px;transform:translateZ(100px)}.deep{transform-style:preserve-3d}
            #flip{width:40px;height:20px;transform:rotateY(180deg)}</style>
            <div class="scene"><div class="ring deep"><div class="item" id="kept"></div></div></div>
            <div class="scene"><div class="ring"><div class="item" id="flat"></div></div></div>
            <div id="flip"></div>
            <script>
              const r = id => { const b = document.getElementById(id).getBoundingClientRect(); return [b.x, b.y, b.width, b.height].map(Math.round).join(' '); };
              console.log('kept', r('kept'));
              console.log('flat', r('flat'));
              console.log('flip', r('flip'));
            </script>
            """);

        var console = session.Console();

        // Laid out at 25..75 by 0..50: around (50, 50) doubled to 0..100 by -50..50.
        Assert.Contains("kept 0 -50 100 100", console);
        Assert.Contains("flat 25 100 50 50", console);
        Assert.Contains("flip 0 200 40 20", console);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task Hit_testing_visibility_performance_now_and_promise_jobs_after_a_timer(string engine)
    {
        // Speedometer's runner calls elementFromPoint after every step (NewsSite-Nuxt on Script.IL, #1653).
        await using var session = await Session.OpenAsync("""
            <style>body{margin:0}#a{width:100px;height:50px}#b{margin-left:10px;width:40px;height:20px}#gone{display:none}
            #ghost{visibility:hidden;height:10px}</style>
            <div id="a"><div id="b"></div><div id="gone"><span id="inner">x</span></div></div><div id="ghost"></div>
            <script>
              console.log('point', document.elementFromPoint(20, 5).id, document.elementFromPoint(80, 40).id,
                document.elementsFromPoint(20, 5).map(e => e.id || e.localName).join(','));
              console.log('visible', document.getElementById('b').checkVisibility(), document.getElementById('gone').checkVisibility(),
                document.getElementById('inner').checkVisibility(), document.getElementById('ghost').checkVisibility(),
                document.getElementById('ghost').checkVisibility({ checkVisibilityCSS: true }));
              const t0 = performance.now(), t1 = performance.now();
              console.log('now', typeof t0, t0 >= 0, t1 >= t0, performance.timeOrigin > 0);
              setTimeout(() => Promise.resolve().then(() => console.log('then after timer')), 0);
            </script>
            """, engine: engine);

        // The reaction a timer callback queued runs in the timer's task, not only with the next script.
        for (var i = 0; i < 50 && !session.Console().Contains("then after timer"); i++)
        {
            await session.SyncAsync();
        }

        var console = session.Console();
        Assert.Contains("point b a b,a,body,html", console);
        Assert.Contains("visible true false false true false", console);
        Assert.Contains("now number true true true", console);
        Assert.Contains("then after timer", console);
    }

    [Fact]
    public async Task Evaluation_messages_answer_with_values_remote_objects_and_exceptions()
    {
        await using var session = await Session.OpenAsync("""<p id="p">Text</p>""");

        await session.SendAsync(new EvaluateScript(Page, 1, "document.getElementById('p').textContent", false, false, null));
        await session.SendAsync(new EvaluateScript(Page, 2, "document.getElementById('p')", false, false, "group"));
        await session.SendAsync(new EvaluateScript(Page, 3, "null.x", false, false, null));
        await session.SendAsync(new EvaluateScript(Page, 4, "new Promise(r => setTimeout(() => r(6 * 7), 1))", true, true, null));
        var answers = new Dictionary<long, ScriptEvaluated>();
        for (var i = 0; i < 50 && answers.Count < 4; i++)
        {
            foreach (var answer in (await session.SyncAsync()).OfType<ScriptEvaluated>())
            {
                answers[answer.RequestId] = answer;
            }
        }

        Assert.Equal(new RemoteValue("string", null, null, null, "\"Text\"", null, null), answers[1].Result);
        var node = answers[2].Result!.Value;
        Assert.Equal(("node", "HTMLParagraphElement", "p#p"), (node.Subtype, node.ClassName, node.Description));
        Assert.NotNull(node.ObjectId);
        Assert.Null(answers[3].Result);
        Assert.StartsWith("Uncaught TypeError", answers[3].Exception!.Value.Text, StringComparison.Ordinal);
        Assert.Equal("error", answers[3].Exception!.Value.Exception!.Value.Subtype);
        Assert.Equal("42", answers[4].Result!.Value.Json);

        await session.SendAsync(new CallScriptFunction(Page, 5, "function(suffix) { return this.textContent + suffix; }",
            new RemoteArgument(null, null, node.ObjectId), [new RemoteArgument("\"!\"", null, null)], true, false, null));
        await session.SendAsync(new GetRemoteProperties(Page, 6, node.ObjectId!, true));
        await session.SendAsync(new ReleaseRemoteObjects(Page, null, "group"));
        await session.SendAsync(new GetRemoteProperties(Page, 7, node.ObjectId!, true));
        var rest = await session.SyncAsync();

        Assert.Equal("\"Text!\"", rest.OfType<ScriptEvaluated>().Single(a => a.RequestId == 5).Result!.Value.Json);
        Assert.Null(rest.OfType<RemoteProperties>().Single(a => a.RequestId == 6).Exception);
        Assert.Equal("Could not find object with given id", rest.OfType<RemoteProperties>().Single(a => a.RequestId == 7).Exception!.Value.Text);
    }

    [Fact]
    public async Task InnerText_is_the_rendered_text_and_its_setters_put_br_for_line_breaks()
    {
        // #1403: the getter follows the layout's computed style; the setters replace the children or the element itself.
        await using var session = await Session.OpenAsync("""
            <div id="script">a<script>var hidden = 1;</script><style>p{}</style>b</div>
            <div id="none">one<span style="display:none">two</span> three<span style="visibility:hidden">four</span></div>
            <div id="blocks">  start <div>nested <div>deeper</div>after</div><p>para</p>end  </div>
            <div id="table"><table><tr><td>a</td><td> b </td></tr><tr><th>c</th><td>d</td></tr></table></div>
            <div id="br">line<br>next   text</div>
            <div id="upper" style="text-transform:uppercase">mixed Case</div>
            <div id="pre" style="white-space:pre">  keep   this  </div>
            <div style="display:none"><p id="hidden">  not <b>rendered</b>  </p></div>
            <div id="details"><details><summary>Question</summary><p id="answer">Answer</p></details><details open><summary>Open</summary>Shown</details></div>
            <div id="set"></div>
            <div id="outer">x<span id="inner">old</span>y</div>
            <script>
              const text = id => JSON.stringify(document.getElementById(id).innerText);
              console.log('script', text('script'));
              console.log('none', text('none'));
              console.log('blocks', text('blocks'));
              console.log('table', text('table'));
              console.log('br', text('br'));
              console.log('upper', text('upper'), JSON.stringify(document.getElementById('upper').outerText));
              console.log('pre', text('pre'));
              console.log('hidden', text('hidden'));
              console.log('details', text('details'), text('answer'));
              const set = document.getElementById('set');
              set.innerText = 'a\nb\r\nc';
              console.log('set', set.innerHTML, set.childNodes.length);
              set.innerText = null;
              console.log('null', JSON.stringify(set.innerHTML));
              const outer = document.getElementById('outer');
              document.getElementById('inner').outerText = 'new';
              console.log('outer', outer.innerHTML, outer.childNodes.length);
              try { document.createElement('span').outerText = 'x'; } catch (e) { console.log('detached', e.name); }
            </script>
            """);

        var console = session.Console();

        Assert.Contains("script \"ab\"", console);
        Assert.Contains("none \"one three\"", console);
        Assert.Contains("blocks \"start\\nnested\\ndeeper\\nafter\\n\\npara\\n\\nend\"", console);
        Assert.Contains("table \"a\\tb\\nc\\td\"", console);
        Assert.Contains("br \"line\\nnext text\"", console);
        Assert.Contains("upper \"MIXED CASE\" \"MIXED CASE\"", console);
        Assert.Contains("pre \"  keep   this  \"", console);
        Assert.Contains("hidden \"  not rendered  \"", console);
        // A closed details element renders only its summary; an element in its hidden part returns its text content.
        Assert.Contains("details \"Question\\nOpen\\nShown\" \"Answer\"", console);
        Assert.Contains("set a<br>b<br>c 5", console);
        Assert.Contains("null \"\"", console);
        Assert.Contains("outer xnewy 1", console);
        Assert.Contains("detached NoModificationAllowedError", console);
    }

    [Fact]
    public async Task Computed_style_is_live_and_reads_the_value_after_a_style_change()
    {
        await using var session = await Session.OpenAsync("""
            <style>#a{width:100px;color:rgb(255,0,0);--gap:4px}#a::before{content:'x';color:rgb(0,0,255)}</style>
            <div id="a"></div><span id="s"></span><svg id="g" width="20" height="10"></svg>
            <script>
              const a = document.getElementById('a');
              const style = getComputedStyle(a);
              console.log('before', style.color, style.getPropertyValue('color'), style.display, style.width, style.getPropertyValue('--gap'));
              a.style.color = 'rgb(0, 128, 0)';
              console.log('after', style.color, getComputedStyle(a).color, style instanceof CSSStyleDeclaration);
              console.log('pseudo', getComputedStyle(a, '::before').color);
              console.log('span', getComputedStyle(document.getElementById('s')).display, style.length > 50);
              try { style.color = 'red'; } catch (e) { console.log('readonly', e.name); }
              // An inline SVG's style (#1448): the cascade and the layout take it as an HTML element's.
              const svg = document.getElementById('g');
              const svgDisplay = getComputedStyle(svg).display;
              svg.style.display = 'block';
              svg.style.width = '30px';
              console.log('svg', svgDisplay, getComputedStyle(svg).display, svg.getBoundingClientRect().width);
            </script>
            """);

        var console = session.Console();

        Assert.Contains("before rgb(255, 0, 0) rgb(255, 0, 0) block 100px 4px", console);
        Assert.Contains("after rgb(0, 128, 0) rgb(0, 128, 0) true", console);
        Assert.Contains("pseudo rgb(0, 0, 255)", console);
        Assert.Contains("span inline true", console);
        Assert.Contains("readonly NoModificationAllowedError", console);
        Assert.Contains("svg inline block 30", console);
    }

    [Fact]
    public async Task Cssom_sheets_and_rules_change_style_and_layout_at_once()
    {
        await using var session = await Session.OpenAsync("""
            <link rel="stylesheet" href="/same.css"><link rel="stylesheet" href="https://other.test/x.css">
            <link rel="stylesheet" href="/moved.css">
            <style id="s" title="main">#a{width:100px} @media screen { #a { height: 10px } }</style>
            <div id="a"></div>
            <script>
              const a = document.getElementById('a'), s = document.getElementById('s').sheet, rules = s.cssRules;
              console.log('sheets', document.styleSheets.length, document.styleSheets[3] === s, s instanceof CSSStyleSheet,
                s.ownerNode.id, s.href, s.title, rules.length, rules === s.cssRules);
              console.log('rule', rules[0].type, rules[0] instanceof CSSStyleRule, rules[0].selectorText, rules[0].style.width,
                rules[0].cssText, rules[0].parentStyleSheet === s);
              console.log('media', rules[1] instanceof CSSMediaRule, rules[1] instanceof CSSGroupingRule, rules[1].media.mediaText,
                rules[1].conditionText, rules[1].cssRules[0].selectorText, rules[1].cssRules[0].parentRule === rules[1]);
              console.log('insert', s.insertRule('#a { width: 50px; }', 2), rules.length, getComputedStyle(a).width, a.offsetWidth);
              rules[2].style.width = '70px';
              console.log('style', getComputedStyle(a).width, rules[2].cssText);
              rules[2].selectorText = '#none';
              console.log('selector', getComputedStyle(a).width);
              s.deleteRule(2);
              console.log('delete', rules.length, getComputedStyle(a).width);
              for (const [text, index] of [['#a {}', 9], ['garbage', 0], ['@import url(x.css);', 1], ['#a {}', -1]]) {
                try { s.insertRule(text, index); } catch (e) { console.log('throws', text, e.name); }
              }
              try { s.deleteRule(5); } catch (e) { console.log('delete throws', e.name); }
              console.log('add', s.addRule('#a', 'height: 20px'), rules.length, getComputedStyle(a).height);
              s.removeRule(rules.length - 1);
              rules[1].insertRule('#a { height: 30px }', 1);
              console.log('group', rules[1].cssRules.length, getComputedStyle(a).height);
              s.disabled = true;
              console.log('disabled', getComputedStyle(a).width);
              s.disabled = false;
              const added = document.head.appendChild(document.createElement('style'));
              added.sheet.insertRule('#a { color: rgb(0, 0, 255) }');
              console.log('inserted', document.styleSheets.length, getComputedStyle(a).color);
              added.remove();
              console.log('removed', document.styleSheets.length, getComputedStyle(a).color, added.sheet);
              const links = document.querySelectorAll('link');
              console.log('same', links[0].sheet.href, links[0].sheet.cssRules.length, links[0].sheet.cssRules[0].selectorText);
              try { links[1].sheet.cssRules; } catch (e) { console.log('cross', e.name, links[1].sheet.href); }
              // The attribute now does not make the sheet loaded without CORS readable: the response decides.
              links[1].setAttribute('crossorigin', '');
              try { links[1].sheet.cssRules; } catch (e) { console.log('cross late', e.name); }
              // A redirect to another origin: the sheet's href is the requested URL, its target stays hidden.
              try { links[2].sheet.cssRules; } catch (e) { console.log('moved', e.name, links[2].sheet.href); }
              try { links[1].sheet.insertRule('#a {}'); } catch (e) { console.log('cross insert', e.name); }
              const c = new CSSStyleSheet({ media: 'print' });
              c.replaceSync('a { color: red } @keyframes k { from { opacity: 0 } to { opacity: 1 } }');
              console.log('constructed', c.cssRules.length, c.cssRules[1] instanceof CSSKeyframesRule, c.cssRules[1].name,
                c.cssRules[1].findRule('to').keyText, c.media.mediaText, c.ownerNode, c.href);
              const frame = c.cssRules[1].cssRules[1];
              frame.keyText = 'from';
              console.log('keytext', frame.keyText, c.cssRules[1].findRule('from') === frame);
              try { c.insertRule('@import url(x.css);'); } catch (e) { console.log('constructed import', e.name); }
              try { s.replaceSync(''); } catch (e) { console.log('replace owned', e.name); }
              console.log('domain', document.domain);
              document.domain = 'window.test';
              for (const domain of ['other.test', 'test']) {
                try { document.domain = domain; } catch (e) { console.log('domain throws', domain, e.name); }
              }
            </script>
            """);

        var console = session.Console();

        Assert.Contains("sheets 4 true true s null main 2 true", console);
        Assert.Contains("rule 1 true #a 100px #a { width: 100px; } true", console);
        Assert.Contains("media true true screen screen #a true", console);
        Assert.Contains("insert 2 3 50px 50", console);
        Assert.Contains("style 70px #a { width: 70px; }", console);
        Assert.Contains("selector 100px", console);
        Assert.Contains("delete 2 100px", console);
        Assert.Contains("throws #a {} IndexSizeError", console);
        Assert.Contains("throws garbage SyntaxError", console);
        Assert.Contains("throws @import url(x.css); HierarchyRequestError", console);
        Assert.Contains("delete throws IndexSizeError", console);
        Assert.Contains("add -1 3 20px", console);
        Assert.Contains("group 2 30px", console);
        // width: auto resolves to the used width (#1620): the viewport less the body's margins.
        Assert.Contains("disabled 284px", console);
        Assert.Contains("inserted 5 rgb(0, 0, 255)", console);
        Assert.Contains("removed 4 rgb(0, 0, 0) null", console);
        Assert.Contains("same https://window.test/same.css 2 #linked", console);
        Assert.Contains("cross SecurityError https://other.test/x.css", console);
        Assert.Contains("cross late SecurityError", console);
        Assert.Contains("moved SecurityError https://window.test/moved.css", console);
        Assert.Contains("cross insert SecurityError", console);
        Assert.Contains("constructed 2 true k 100% print null null", console);
        Assert.Contains("keytext 0% true", console);
        Assert.Contains("constructed import SyntaxError", console);
        Assert.Contains("replace owned NotAllowedError", console);
        Assert.Contains("domain window.test", console);
        Assert.Contains("domain throws other.test SecurityError", console);
        Assert.Contains("domain throws test SecurityError", console);
    }

    // Twenty divs of class f: a page large enough that a full restyle shows in the restyle counts of the sheet tests (#1616).
    private static readonly string Fillers = string.Concat(Enumerable.Repeat("<div class=\"f\">f</div>", 20));

    [Fact]
    public async Task A_style_element_a_script_inserts_into_the_head_restyles_only_the_elements_its_rules_can_match()
    {
        // #1616: the inserted element marks only its siblings and its parent, not the body after the head; its sheet is
        // appended at the end of the order, so the style engine restyles only the elements in the buckets of its rules. The
        // sheet of the style element with a media attribute stays the same wrapped sheet, so it is no change.
        await using var session = await Session.OpenAsync($$"""
            <style>div { color: rgb(255, 0, 0) }</style>
            <style media="screen">p { margin: 0 }</style>
            <div class="x">x</div>{{Fillers}}<p id="t">t</p>
            <script>
              window.colors = () => ['.x', '.f', '#t'].map(q => getComputedStyle(document.querySelector(q)).color).join(' ');
            </script>
            """);

        var head = await session.StyleStepAsync("head", """
            const added = document.createElement('style');
            added.textContent = '.x { color: rgb(0, 128, 0) } #t { color: rgb(0, 0, 255) }';
            document.head.appendChild(added)
            """);
        Assert.Null(head.Reason);
        Assert.InRange(head.Restyled, 1, 8);
        Assert.Contains("head rgb(0, 128, 0) rgb(255, 0, 0) rgb(0, 0, 255)", session.Console());
    }

    [Fact]
    public async Task Cssom_insert_and_delete_rule_restyle_only_the_elements_the_rule_can_match()
    {
        // #1616: insertRule and deleteRule hand the style engine the one rule that changed (the other parsed rules stay the
        // same objects), so it restyles only the elements in the rule's bucket; the styles are those a full recomputation
        // gives. Two changes between two style updates parse the sheet again and restyle the whole document.
        await using var session = await Session.OpenAsync($$"""
            <style id="s">div { color: rgb(255, 0, 0) }</style>
            <div class="x"><span id="xs">x</span></div>{{Fillers}}<p id="t">t</p><div id="host"></div>
            <script>
              window.s = document.getElementById('s').sheet;
              const root = document.getElementById('host').attachShadow({ mode: 'open' });
              // A style element in the shadow tree too: parsed once, it stays the same sheet for the style engine.
              root.innerHTML = '<style>b { font-weight: bold }</style><b>1</b><b>2</b><b>3</b><b>4</b><em id="e">e</em>';
              window.c = new CSSStyleSheet();
              c.replaceSync('b { color: rgb(255, 0, 0) }');
              root.adoptedStyleSheets = [c];
              window.colors = () => [document.querySelector('.x'), document.getElementById('xs'), document.getElementById('t'),
                document.querySelector('.f'), root.getElementById('e')]
                .map(e => getComputedStyle(e).color).join(' ');
            </script>
            """);
        // insertRule at the end of the element's sheet, its first CSSOM change: like an appended sheet.
        var appended = await session.StyleStepAsync("end", "s.insertRule('.x { color: rgb(0, 128, 0) }', 1)");
        Assert.Null(appended.Reason);
        Assert.InRange(appended.Restyled, 1, 4);

        // insertRule in the middle: the rule set is built again, only the p is restyled.
        var middle = await session.StyleStepAsync("middle", "s.insertRule('#t { color: rgb(0, 0, 255) }', 0)");
        Assert.Null(middle.Reason);
        Assert.InRange(middle.Restyled, 1, 4);

        // deleteRule of the .x rule (now the third).
        var deleted = await session.StyleStepAsync("delete", "s.deleteRule(2)");
        Assert.Null(deleted.Reason);
        Assert.InRange(deleted.Restyled, 1, 4);

        // insertRule into a constructed sheet a shadow root adopts.
        var shadow = await session.StyleStepAsync("shadow", "c.insertRule('em { color: rgb(0, 128, 0) }', 1)");
        Assert.Null(shadow.Reason);
        Assert.InRange(shadow.Restyled, 1, 4);

        // Two changes before the next style update: the sheet is parsed again as a whole.
        var twice = await session.StyleStepAsync("twice", "s.insertRule('.f { color: rgb(0, 0, 255) }', 2); s.cssRules[0].style.color = 'rgb(1, 2, 3)'");
        Assert.NotNull(twice.Reason);
        Assert.True(twice.Restyled >= 20, $"restyled {twice.Restyled}");

        var console = session.Console();
        Assert.Contains("end rgb(0, 128, 0) rgb(0, 128, 0) rgb(0, 0, 0) rgb(255, 0, 0) rgb(255, 0, 0)", console);
        Assert.Contains("middle rgb(0, 128, 0) rgb(0, 128, 0) rgb(0, 0, 255) rgb(255, 0, 0) rgb(255, 0, 0)", console);
        Assert.Contains("delete rgb(255, 0, 0) rgb(255, 0, 0) rgb(0, 0, 255) rgb(255, 0, 0) rgb(255, 0, 0)", console);
        Assert.Contains("shadow rgb(255, 0, 0) rgb(255, 0, 0) rgb(0, 0, 255) rgb(255, 0, 0) rgb(0, 128, 0)", console);
        Assert.Contains("twice rgb(255, 0, 0) rgb(255, 0, 0) rgb(1, 2, 3) rgb(0, 0, 255) rgb(0, 128, 0)", console);
    }

    [Fact]
    public async Task Cssom_rules_the_engine_drops_or_flattens_parse_the_sheet_again()
    {
        // #1616: the CSSOM keeps an @property rule the style engine's parser drops, and the parser flattens a nested rule
        // into two; the indexes of the CSSOM rules then do not match the parsed rules, so deleteRule and insertRule parse the
        // whole sheet again instead of removing or inserting the wrong parsed rule. A linked sheet's insertRule is taken
        // alone; disabling it restyles the whole document.
        await using var session = await Session.OpenAsync($$"""
            <style id="s">@property --x { syntax: '*'; inherits: false; } .a { color: rgb(255, 0, 0); & .b { color: rgb(0, 0, 255) } }</style>
            <link rel="stylesheet" href="/same.css">
            <div class="a"><span class="b">b</span></div><div class="c">c</div>{{Fillers}}<p id="linked">l</p>
            <script>
              window.s = document.getElementById('s').sheet;
              window.linked = document.querySelector('link').sheet;
              window.colors = () => ['.a', '.b', '.c', '#linked'].map(q => getComputedStyle(document.querySelector(q)).color).join(' ');
            </script>
            """);
        var dropped = await session.StyleStepAsync("dropped", "s.deleteRule(0)");
        Assert.NotNull(dropped.Reason);
        var nested = await session.StyleStepAsync("nested", "s.insertRule('.c { color: rgb(0, 128, 0) }', 1)");
        Assert.NotNull(nested.Reason);
        var linked = await session.StyleStepAsync("linked", "linked.insertRule('.c { color: rgb(0, 0, 255) }', linked.cssRules.length)");
        Assert.Null(linked.Reason);
        Assert.InRange(linked.Restyled, 1, 4);
        var disabled = await session.StyleStepAsync("disabled", "linked.disabled = true");
        Assert.Equal("a sheet was removed or disabled", disabled.Reason);
        Assert.True(disabled.Restyled >= 20, $"restyled {disabled.Restyled}");

        var console = session.Console();
        Assert.Contains("dropped rgb(255, 0, 0) rgb(0, 0, 255) rgb(0, 0, 0) rgb(1, 2, 3)", console);
        Assert.Contains("nested rgb(255, 0, 0) rgb(0, 0, 255) rgb(0, 128, 0) rgb(1, 2, 3)", console);
        Assert.Contains("linked rgb(255, 0, 0) rgb(0, 0, 255) rgb(0, 0, 255) rgb(1, 2, 3)", console);
        Assert.Contains("disabled rgb(255, 0, 0) rgb(0, 0, 255) rgb(0, 128, 0) rgb(0, 0, 0)", console);
    }

    [Fact]
    public async Task Cssom_rule_classes_shadow_sheets_and_a_changed_style_text()
    {
        await using var session = await Session.OpenAsync("""
            <base href="/sub/">
            <link rel="stylesheet" href="linked.css" media="screen" title="alt">
            <style id="s">@import url("imp.css") layer(base) screen; @font-face { font-family: X; src: url(x.woff2) }
              @supports (display: grid) { #a { color: rgb(0, 128, 0) } } @layer base { #a { width: 10px } } @layer one, two;
              @container card (width > 10px) { #a { color: red } } @page :first { margin: 1cm }
              #a { color: rgb(1, 1, 1); & span { color: rgb(2, 2, 2) } }</style>
            <style id="t">#c { width: 5px }</style>
            <div id="a"><span id="b"></span></div><p id="c"></p><div id="host"></div><p id="late"></p>
            <script>
              const s = document.getElementById('s').sheet, r = s.cssRules;
              console.log('import', r[0] instanceof CSSImportRule, r[0].href, r[0].media.mediaText, r[0].layerName, r[0].styleSheet);
              console.log('font', r[1] instanceof CSSFontFaceRule, r[1].type, r[1].cssText);
              r[1].style.setProperty('font-weight', 'bold');
              console.log('descriptors', r[1].style.getPropertyValue('src'), r[1].style.length, r[1].cssText);
              console.log('supports', r[2] instanceof CSSSupportsRule, r[2] instanceof CSSConditionRule, r[2].conditionText, r[2].type);
              console.log('layer', r[3] instanceof CSSLayerBlockRule, r[3].name, r[4] instanceof CSSLayerStatementRule, r[4].nameList.join());
              console.log('container', r[5] instanceof CSSContainerRule, r[5].containerName, r[5].containerQuery, r[5].conditionText);
              console.log('page', r[6] instanceof CSSPageRule, r[6].selectorText, r[6].style.length > 0, r[6].type);
              try { r[6].insertRule('a {}'); } catch (e) { console.log('page insert', e.name); }
              r[7].style.color = 'rgb(3, 3, 3)';
              console.log('nested', r[7].cssText, getComputedStyle(document.getElementById('a')).color,
                getComputedStyle(document.getElementById('b')).color);
              try { s.insertRule('@foo bar;'); } catch (e) { console.log('unknown', e.name); }
              console.log('property', s.insertRule('@property --x { syntax: "*"; inherits: false }', 1), r[1].type);
              const link = document.querySelector('link').sheet;
              console.log('link', link.media.mediaText, link.title, link.cssRules.length, link.cssRules[1].media.mediaText, link.href);
              const t = document.getElementById('t'), c = document.getElementById('c'), old = t.sheet;
              old.insertRule('#c { width: 6px }', 1);
              console.log('cssom', getComputedStyle(c).width);
              t.textContent = '#c { width: 7px }';
              console.log('text', getComputedStyle(c).width, t.sheet !== old, t.sheet.cssRules.length, document.styleSheets.length);
              t.sheet.insertRule('#c { width: 8px }', 1);
              console.log('cssom again', getComputedStyle(c).width);
              t.remove();
              document.head.append(t);
              console.log('reinserted', t.sheet.cssRules.length, getComputedStyle(c).width);
              t.setAttribute('media', 'print');
              console.log('media print', getComputedStyle(c).width);
              t.removeAttribute('media');
              const root = document.getElementById('host').attachShadow({ mode: 'open' });
              root.innerHTML = '<style>p { width: 8px }</style><p>x</p>';
              console.log('shadow', root.styleSheets.length, root.styleSheets[0].ownerNode === root.firstChild, document.styleSheets.length);
              root.styleSheets[0].insertRule('p { width: 9px }', 1);
              console.log('shadow rule', getComputedStyle(root.lastChild).width);
              const constructed = new CSSStyleSheet({ media: 'print' });
              constructed.replaceSync('p { width: 11px }');
              root.adoptedStyleSheets = [constructed];
              console.log('constructed print', getComputedStyle(root.lastChild).width);
              constructed.media.mediaText = 'screen';
              console.log('constructed screen', getComputedStyle(root.lastChild).width);
              // A style element a script inserts loads its @import; poll for the imported rule until it applies.
              const late = document.head.appendChild(document.createElement('style')), target = document.getElementById('late');
              late.textContent = '@import url("late.css");';
              (function poll() {
                if (getComputedStyle(target).color === 'rgb(4, 5, 6)') { console.log('import applied'); } else { setTimeout(poll, 10); }
              })();
            </script>
            """);

        // The @import of the inserted style element loads after the script: wait until the page reports it applied.
        for (var i = 0; i < 50 && !session.Console().Contains("import applied"); i++)
        {
            await session.SyncAsync();
        }

        var console = session.Console();

        Assert.Contains("import true imp.css screen base null", console);
        Assert.Contains("font true 5 @font-face { font-family: X; src: url(x.woff2) }", console);
        Assert.Contains("descriptors url(x.woff2) 3 @font-face { font-family: X; src: url(x.woff2); font-weight: bold; }", console);
        Assert.Contains("supports true true (display: grid) 12", console);
        Assert.Contains("layer true base true one,two", console);
        Assert.Contains("container true card (width > 10px) card (width > 10px)", console);
        Assert.Contains("page true :first true 6", console);
        Assert.Contains("page insert HierarchyRequestError", console);
        Assert.Contains("nested #a { color: rgb(3, 3, 3); & span { color: rgb(2, 2, 2) } } rgb(3, 3, 3) rgb(2, 2, 2)", console);
        Assert.Contains("unknown SyntaxError", console);
        Assert.Contains("property 1 0", console);
        Assert.Contains("link screen alt 2 print https://window.test/sub/linked.css", console);
        Assert.Contains("cssom 6px", console);
        Assert.Contains("text 7px true 1 3", console);
        Assert.Contains("cssom again 8px", console);
        Assert.Contains("reinserted 1 7px", console);
        Assert.Contains("media print 284px", console);
        Assert.Contains("shadow 1 true 3", console);
        Assert.Contains("shadow rule 9px", console);
        Assert.Contains("constructed print 9px", console);
        Assert.Contains("constructed screen 11px", console);
        Assert.Contains("import applied", console);
    }

    [Fact]
    public async Task Animation_frame_callbacks_run_once_per_frame_before_the_frame()
    {
        await using var session = await Session.OpenAsync("""
            <style>body{margin:0}#box{height:200px;background:rgb(255,0,0)}</style><div id="box"></div>
            <script>
              let count = 0;
              const cancelled = requestAnimationFrame(() => console.log('cancelled ran'));
              cancelAnimationFrame(cancelled);
              function step(time) {
                count++;
                console.log('raf', count, typeof time);
                document.getElementById('box').style.background = 'rgb(0,0,255)';
                if (count < 3) requestAnimationFrame(step);
              }
              requestAnimationFrame(step);
            </script>
            """);
        var pixels = await session.FramePixelsAsync();
        await session.FramePixelsAsync();
        await session.FramePixelsAsync();

        var sequence = session.All
            .Where(m => m is FrameReady || m is ConsoleMessage { Text: ['r', 'a', 'f', ..] })
            .Select(m => m is FrameReady ? "frame" : "raf")
            .ToList();
        Assert.Equal(3, sequence.Count(s => s == "raf"));
        for (var i = 0; i < sequence.Count; i++)
        {
            if (sequence[i] == "raf")
            {
                // Every callback is followed by the frame it ran before, never by another callback.
                Assert.Equal("frame", sequence[i + 1]);
            }
        }

        Assert.DoesNotContain("cancelled ran", session.Console());
        Assert.Contains("raf 1 number", session.Console());
        var offset = (10 * Width + 10) * 4;
        Assert.Equal((0, 0, 255), (pixels[offset + 2], pixels[offset + 1], pixels[offset]));
    }

    [Fact]
    public async Task Match_media_and_resize_and_scroll_events_follow_the_viewport()
    {
        await using var session = await Session.OpenAsync("""
            <style>body{margin:0}#tall{height:1000px}</style><div id="tall"></div>
            <script>
              const wide = matchMedia('(min-width: 400px)');
              console.log('media', wide.matches, matchMedia('(min-width: 250px)').matches, wide.media, wide instanceof EventTarget);
              wide.addEventListener('change', e => console.log('change', e.matches, wide.matches));
              addEventListener('resize', () => console.log('resize', innerWidth, innerHeight));
              addEventListener('scroll', () => console.log('scroll', scrollY));
              console.log('navigator', navigator.userAgent.includes('ManagedWebEngine'), navigator.onLine,
                navigator.language.length > 0, navigator.platform.length > 0);
              scrollTo(0, 120);
              console.log('scrolled', scrollY);
              scrollBy({ top: 10 });
            </script>
            """);
        Assert.Contains("media false true (min-width: 400px) true", session.Console());
        Assert.Contains("navigator true true true true", session.Console());

        await session.SendAsync(new Resize(Page, 500, Height, 1));
        await session.FramePixelsAsync(500);

        var console = session.Console();
        Assert.Contains("change true true", console);
        Assert.Contains("resize 500 200", console);
        Assert.Contains("scrolled 120", console);
        Assert.Contains("scroll 130", console);
        Assert.Equal(1, console.Count(line => line.StartsWith("resize", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Location_reads_every_part_and_asks_the_host_to_navigate()
    {
        await using var session = await Session.OpenAsync("""
            <script>
              console.log('parts', location.href, location.protocol, location.host, location.hostname, location.port,
                location.pathname, location.search, location.hash, location.origin, String(location));
              location.assign('other.html');
              location.replace('/root.html');
              location.href = 'https://elsewhere.test/';
              location.search = 'x=2';
              location.reload();
            </script>
            """);
        Assert.Contains("parts https://window.test/dir/page.html?q=1#top https: window.test window.test  /dir/page.html ?q=1 #top "
            + "https://window.test https://window.test/dir/page.html?q=1#top", session.Console());

        var requested = session.All.OfType<NavigationRequested>().ToList();

        Assert.Equal(
        [
            new NavigationRequested(Page, "https://window.test/dir/other.html", false),
            new NavigationRequested(Page, "https://window.test/root.html", true),
            new NavigationRequested(Page, "https://elsewhere.test/", false),
            new NavigationRequested(Page, "https://window.test/dir/page.html?x=2#top", false),
            new NavigationRequested(Page, PageUrl, true),
        ], requested);
    }

    [Fact]
    public async Task A_fragment_change_adds_a_history_entry_and_fires_hashchange()
    {
        await using var session = await Session.OpenAsync("""
            <style>body{margin:0}div{height:500px}</style><div></div><p id="end">end</p>
            <script>
              addEventListener('hashchange', e => console.log('hashchange', e.oldURL, e.newURL, location.hash, scrollY > 300));
              location.hash = 'end';
              location.hash = 'end';
              console.log('length', history.length);
            </script>
            """);
        var messages = session.All;

        // The second assignment names the URL the document already has: it replaces the entry, the length stays.
        Assert.Equal(
        [
            new HistoryEntryChanged(Page, "https://window.test/dir/page.html?q=1#end", null, false),
            new HistoryEntryChanged(Page, "https://window.test/dir/page.html?q=1#end", null, true),
        ], messages.OfType<HistoryEntryChanged>());
        Assert.Contains("length 2", session.Console());
        Assert.DoesNotContain(messages, m => m is NavigationRequested);
        Assert.Contains("hashchange https://window.test/dir/page.html?q=1#top https://window.test/dir/page.html?q=1#end #end true",
            session.Console());
    }

    [Fact]
    public async Task Push_state_and_back_go_through_the_host_and_popstate_brings_the_state_back()
    {
        await using var session = await Session.OpenAsync("""
            <script>
              addEventListener('popstate', e => console.log('popstate', JSON.stringify(e.state), location.pathname, JSON.stringify(history.state)));
              addEventListener('hashchange', () => console.log('hashchange', location.hash));
              addEventListener('load', () => {
                history.pushState({ n: 1 }, '', '/p1');
                console.log('pushed', location.href, history.state.n, history.length, history.state === history.state);
                history.replaceState({ n: 2 }, '');
                try { history.pushState(null, '', 'https://other.test/'); } catch (e) { console.log('cross', e.name); }
                history.back();
                history.go(2);
              });
              document.addEventListener('keydown', () => console.log('length', history.length));
            </script>
            """);
        var messages = session.All;
        Assert.Equal(
        [
            new HistoryEntryChanged(Page, "https://window.test/p1", "{\"n\":1}", false),
            new HistoryEntryChanged(Page, "https://window.test/p1", "{\"n\":2}", true),
        ], messages.OfType<HistoryEntryChanged>());
        Assert.Equal([-1, 2], messages.OfType<HistoryTraversalRequested>().Select(m => m.Delta));
        Assert.Contains("pushed https://window.test/p1 1 2 true", session.Console());
        Assert.Contains("cross SecurityError", session.Console());

        // The host went back to the first entry (no state), then forward to the pushed one with its state.
        await session.SendAsync(new SetHistoryLength(Page, 2));
        await session.SendAsync(new PopState(Page, PageUrl, null));
        await session.SendAsync(new PopState(Page, "https://window.test/p1", "{\"n\":2}"));
        await session.SendAsync(new PopState(Page, "https://window.test/p1#x", "{\"n\":3}"));
        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "a", "KeyA", Modifiers.None, false, 0));
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("popstate null /dir/page.html null", console);
        Assert.Contains("popstate {\"n\":2} /p1 {\"n\":2}", console);
        Assert.Contains("popstate {\"n\":3} /p1 {\"n\":3}", console);
        Assert.Contains("hashchange #x", console);
        Assert.Contains("length 2", console);
    }

    /// <summary>A page at <see cref="PageUrl"/> on the real stack; the test acts as the host.</summary>
    [Fact]
    public async Task Intersection_observer_reports_the_ratio_and_rectangles_of_a_target_scrolled_into_view()
    {
        await using var session = await Session.OpenAsync("""
            <style>body{margin:0}#spacer{height:400px}#target{width:100px;height:100px}
              #clip{overflow:hidden;height:20px}#hidden{height:100px;margin-top:40px}</style>
            <div id="spacer"></div><div id="target"></div><div id="clip"><div id="hidden"></div></div>
            <script>
              const r = (rect) => rect === null ? 'null' : [rect.x, rect.y, rect.width, rect.height].join(',');
              let entries = 0;
              const observer = new IntersectionObserver((list, self) => {
                for (const e of list) {
                  console.log('io', e.target.id, e.isIntersecting, e.intersectionRatio, r(e.boundingClientRect), r(e.intersectionRect),
                    r(e.rootBounds), typeof e.time, self === observer);
                }
                if (++entries === 1) scrollTo(0, 250);
              }, { threshold: [0, 0.5, 1] });
              console.log('options', observer.root, observer.rootMargin, observer.thresholds.join(','));
              observer.observe(document.getElementById('target'));
              const clipped = new IntersectionObserver(list => list.forEach(e => console.log('clipped', e.isIntersecting, e.intersectionRatio)));
              clipped.observe(document.getElementById('hidden'));
              const margin = new IntersectionObserver(list => list.forEach(e => console.log('margin', e.isIntersecting, r(e.rootBounds))),
                { rootMargin: '0px 0px 250px 0px' });
              margin.observe(document.getElementById('target'));
              try { new IntersectionObserver(() => {}, { threshold: 2 }); } catch (e) { console.log('threshold', e.name); }
              try { new IntersectionObserver(() => {}, { rootMargin: '1em' }); } catch (e) { console.log('margin error', e.name); }
            </script>
            """);
        for (var i = 0; i < 4; i++)
        {
            await session.FramePixelsAsync();
        }

        var console = session.Console();
        Assert.Contains("options null 0px 0px 0px 0px 0,0.5,1", console);
        Assert.Contains("threshold RangeError", console);
        Assert.Contains("margin error SyntaxError", console);
        // Below the 200 px viewport first, then scrolled by 250 px: 50 of its 100 px rows are visible.
        Assert.Contains("io target false 0 0,400,100,100 0,0,0,0 0,0,300,200 number true", console);
        Assert.Contains("io target true 0.5 0,150,100,100 0,150,100,50 0,0,300,200 number true", console);
        // Inside the viewport after the scroll, but cut off by its overflow: hidden container.
        Assert.Contains("clipped false 0", console);
        Assert.DoesNotContain("clipped true 0", console.Select(line => line[..Math.Min(line.Length, 14)]));
        // The root margin grows the viewport by 250 px at the bottom: the target intersects before the scroll.
        Assert.Contains("margin true 0,0,300,450", console);
    }

    [Fact]
    public async Task Resize_observer_reports_after_layout_changes_and_the_loop_limit_goes_to_the_console()
    {
        await using var session = await Session.OpenAsync("""
            <style>body{margin:0}#box{width:100px;height:50px;padding:10px;border:5px solid}#grow{height:10px;width:10px}</style>
            <div id="box"></div><div id="grow"></div>
            <script>
              const box = document.getElementById('box');
              let calls = 0;
              new ResizeObserver((entries, self) => {
                for (const e of entries) {
                  const c = e.contentRect, b = e.borderBoxSize[0], s = e.contentBoxSize[0], d = e.devicePixelContentBoxSize[0];
                  console.log('ro', e.target.id, c.x, c.y, c.width, c.height, b.inlineSize, b.blockSize, s.inlineSize, s.blockSize,
                    d.inlineSize, self instanceof ResizeObserver);
                }
                if (++calls === 1) box.style.width = '200px';
              }).observe(box);
              const border = new ResizeObserver(entries => console.log('border', entries[0].borderBoxSize[0].inlineSize));
              border.observe(box, { box: 'border-box' });
              const grow = document.getElementById('grow');
              new ResizeObserver(() => { grow.style.width = (grow.offsetWidth + 10) + 'px'; }).observe(grow);
              try { border.observe(box, { box: 'margin-box' }); } catch (e) { console.log('box', e.name); }
            </script>
            """);
        for (var i = 0; i < 3; i++)
        {
            await session.FramePixelsAsync();
        }

        var console = session.Console();
        Assert.Contains("box TypeError", console);
        Assert.Contains("ro box 10 10 100 50 130 80 100 50 100 true", console);
        Assert.Contains("ro box 10 10 200 50 230 80 200 50 200 true", console);
        Assert.Contains("border 130", console);
        Assert.Contains("border 230", console);
        Assert.Contains(Core.ScriptRunner.ResizeLoopError, console);
    }

    [Fact]
    public async Task Idle_callbacks_run_and_timed_out_ones_run_with_did_timeout()
    {
        await using var session = await Session.OpenAsync("""
            <script>
              const cancelled = requestIdleCallback(() => console.log('cancelled ran'));
              cancelIdleCallback(cancelled);
              requestIdleCallback(deadline => {
                const left = deadline.timeRemaining();
                console.log('idle', deadline.didTimeout, left > 0 && left <= 50, deadline instanceof IdleDeadline);
              });
              requestIdleCallback(deadline => console.log('timeout', deadline.didTimeout, deadline.timeRemaining()), { timeout: 1 });
              const start = performance.now();
              while (performance.now() - start < 30) {}
            </script>
            """);
        await session.FramePixelsAsync();
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("idle false true true", console);
        Assert.Contains("timeout true 0", console);
        Assert.DoesNotContain("cancelled ran", console);
    }

    [Fact]
    public async Task Parent_top_and_frames_are_the_window_itself_on_a_top_level_page()
    {
        await using var session = await Session.OpenAsync("""
            <script>
              console.log('top-level', parent === window, top === window, frames === window, self.parent === self, length, frameElement);
              parent = 5;
              console.log('replaced', parent);
              top = 6;
              console.log('top fixed', top === window);
            </script>
            """);
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("top-level true true true true 0 null", console);
        Assert.Contains("replaced 5", console);
        Assert.Contains("top fixed true", console);
    }

    [Fact]
    public async Task In_frames_parent_is_the_embedding_window_and_top_the_top_level_one()
    {
        await using var session = await Session.OpenAsync("""
            <script>console.log('page', length);</script>
            <iframe id="outer" srcdoc="<script>
              console.log('outer', parent !== window, top !== window, parent === top, typeof parent.postMessage, frameElement.id, parent.parent === parent, top.top === top, frames === window, length, parent.length);
            </script>
            <iframe srcdoc='&lt;script&gt;
              console.log(`inner ${parent !== top} ${parent.parent === top} ${top.top === top} ${parent.parent === parent.top} ${frameElement.localName} ${length} ${parent.length}`);
            &lt;/script&gt;'></iframe>"></iframe>
            """);
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("page 1", console);
        Assert.Contains("outer true true true function outer true true true 1 1", console);
        Assert.Contains("inner true true true true iframe 0 1", console);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task Cssom_changes_of_clones_media_lists_and_adopted_sheets_restyle_the_page(string engine)
    {
        // The causes of the four css/cssom reftests of #1606: a clone's style attribute, a style element's MediaList, the base
        // URL of insertRule in a constructed sheet and adoptedStyleSheets with concat and push; the pages name their elements
        // by id as globals (named access on the window).
        await using var session = await Session.OpenAsync("""
            <div id="wrapper" style="display: none"><div id="target" style="color: red">x</div></div>
            <style id="m" media="all">#m-target { color: rgb(255, 0, 0) }</style>
            <style media="screen">@font-face { font-family: M; src: url(media-font.woff2) } #m-target { font-family: M }</style>
            <div id="m-target">m</div><span>s</span><div id="host"></div><i id="addEventListener"></i><i id="toString"></i>
            <script>
              console.log('named', target === document.getElementById('target'), window.wrapper === document.getElementById('wrapper'),
                'host' in window, Object.hasOwn(window, 'host'), typeof window.nothingHere, (() => host.id)());
              try { nothingHere; } catch (e) { console.log('unnamed', e.name); }
              target.style.color = 'green';
              const clone = target.cloneNode(true);
              clone.style.color = 'blue';
              wrapper.appendChild(clone);
              wrapper.style.display = '';
              console.log('clone', getComputedStyle(target).color, getComputedStyle(clone).color, target.getAttribute('style'));

              const mTarget = document.getElementById('m-target');
              console.log('media before', getComputedStyle(mTarget).color);
              document.styleSheets[0].media.mediaText = 'not all';
              console.log('media after', document.styleSheets[0].media.mediaText, getComputedStyle(mTarget).color);

              const base = new CSSStyleSheet();
              base.insertRule(':root { background-image: url("img/green.png") }');
              const before = document.adoptedStyleSheets;
              console.log('adopted', before.length, before === document.adoptedStyleSheets);
              document.adoptedStyleSheets.push(base);
              console.log('pushed', document.adoptedStyleSheets.length, document.adoptedStyleSheets[0] === base);

              const sheet = new CSSStyleSheet();
              sheet.replaceSync('span { background-color: rgb(0, 128, 0) }');
              document.adoptedStyleSheets = document.adoptedStyleSheets.concat([sheet]);
              const shadow = host.attachShadow({ mode: 'open' });
              shadow.innerHTML = '<span>t</span>';
              shadow.adoptedStyleSheets = shadow.adoptedStyleSheets.concat([sheet]);
              console.log('concat', document.adoptedStyleSheets.length, shadow.adoptedStyleSheets.length,
                getComputedStyle(document.querySelector('span')).backgroundColor,
                getComputedStyle(shadow.firstChild).backgroundColor);
              try { document.adoptedStyleSheets.push(document.styleSheets[0]); } catch (e) { console.log('own sheet', e.name); }
              document.adoptedStyleSheets.length = 0;
              console.log('emptied', document.adoptedStyleSheets.length, getComputedStyle(document.querySelector('span')).backgroundColor);
              const held = document.adoptedStyleSheets;
              document.adoptedStyleSheets = [sheet];
              held.push(base);
              console.log('held', held === document.adoptedStyleSheets, held.length,
                document.adoptedStyleSheets[0] === sheet, document.adoptedStyleSheets[1] === base);
              const extra = new CSSStyleSheet();
              held.push(extra);
              console.log('delete', delete held[0], held.length, delete held[2], held.length, held[1] === base,
                Reflect.set(held, '5', extra), held.length);
              console.log('shadowed', typeof window.addEventListener, typeof window.toString);
            </script>
            """, engine: engine);

        var console = session.Console();

        Assert.Contains("named true true true false undefined host", console);
        Assert.Contains("unnamed ReferenceError", console);
        Assert.Contains("clone rgb(0, 128, 0) rgb(0, 0, 255) color: green;", console);
        // The root's background image of the sheet a script constructed loads against the document's URL before the load event.
        Assert.Contains("https://window.test/dir/img/green.png", session.Requests);
        // A style element's media attribute puts its rules into a media rule; its web fonts still load.
        Assert.Contains("https://window.test/dir/media-font.woff2", session.Requests);
        Assert.Contains("media before rgb(255, 0, 0)", console);
        Assert.Contains("media after not all rgb(0, 0, 0)", console);
        Assert.Contains("adopted 0 true", console);
        Assert.Contains("pushed 1 true", console);
        Assert.Contains("concat 2 1 rgb(0, 128, 0) rgb(0, 128, 0)", console);
        Assert.Contains("own sheet NotAllowedError", console);
        Assert.Contains("emptied 0 rgba(0, 0, 0, 0)", console);
        Assert.Contains("held true 2 true true", console);
        Assert.Contains("delete false 3 true 2 true false 2", console);
        Assert.Contains("shadowed function function", console);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_frame_message_to_its_parent_names_the_frame_as_source_and_the_reply_comes_from_the_parent(string engine)
    {
        await using var session = await Session.OpenAsync("""
            <script>
              onmessage = (e) => {
                console.log('top got', e.data, e.source !== window, e.source.parent === window, e.source.top === window);
                e.source.postMessage('back', '*');
              };
            </script>
            <iframe srcdoc="<script>
              onmessage = (e) => console.log('frame got', e.data, e.source === parent);
              parent.postMessage('hi', '*');
            </script>"></iframe>
            """, engine: engine);
        await session.FramePixelsAsync();
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("top got hi true true true", console);
        Assert.Contains("frame got back true", console);
    }

    [Fact]
    public async Task Content_window_and_frames_by_index_are_one_window_per_frame_and_null_without_a_frame()
    {
        await using var session = await Session.OpenAsync("""
            <iframe id="a" srcdoc="<p>a"></iframe>
            <iframe id="b" sandbox="allow-scripts" srcdoc="<p>b"></iframe>
            <script>
              const a = document.getElementById('a'), b = document.getElementById('b'), w = a.contentWindow;
              console.log('identity', w === a.contentWindow, w === frames[0], w === window[0], b.contentWindow === window[1],
                b.contentWindow !== w, window[2], 0 in window, 2 in window, a.contentDocument.URL);
              console.log('proxy', typeof w.postMessage, w.parent === window, w.top === window, w.closed, w.window === w,
                w.self === w, w.frames === w, w.length, typeof w.location.assign);
              console.log('detached', document.createElement('iframe').contentWindow);
              const cross = b.contentWindow;
              b.remove();
              console.log('removed', b.contentWindow, cross.closed, length, window[1]);
              document.body.appendChild(b);
              console.log('inserted again', b.contentWindow !== null, b.contentWindow !== cross, cross.closed, length);
            </script>
            """);
        await session.SyncAsync();

        var console = session.Console();
        // Before its srcdoc loaded, the frame shows its initial about:blank document (#1381).
        Assert.Contains("identity true true true true true undefined true false about:blank", console);
        Assert.Contains("proxy function true true false true true true 0 function", console);
        Assert.Contains("detached null", console);
        Assert.Contains("removed null true 1 undefined", console);
        // The same element inserted again gets a new frame (#1380); the window of the removed one stays closed.
        Assert.Contains("inserted again true true true 2", console);
    }

    [Theory]
    [InlineData("srcdoc=\"", "https://window.test")]
    [InlineData("src=\"data:text/html,", "null")]
    public async Task The_page_posts_to_a_frame_through_content_window_and_the_frame_answers_through_the_source(string frame, string frameOrigin)
    {
        await using var session = await Session.OpenAsync($$"""
            <script>
              onmessage = (e) => {
                console.log('page got', e.data, e.origin, e.source === frames[0], e.source === document.querySelector('iframe').contentWindow);
                if (e.data !== 'ready') return;
                const frame = document.querySelector('iframe').contentWindow;
                frame.postMessage('star', '*');
                frame.postMessage('exact', '{{frameOrigin}}' === 'null' ? '*' : '{{frameOrigin}}');
                frame.postMessage('dropped', 'https://other.test');
                try { frame.postMessage('invalid', 'no origin'); } catch (error) { console.log('invalid', error.name); }
              };
            </script>
            <iframe {{frame}}<script>
              onmessage = (e) => {
                console.log('frame got', e.data, e.origin, e.source === parent);
                e.source.postMessage('re-' + e.data, '*');
              };
              parent.postMessage('ready', '*');
            </script>"></iframe>
            """);
        await session.FramePixelsAsync();
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("frame got star https://window.test true", console);
        Assert.Contains("frame got exact https://window.test true", console);
        Assert.Contains($"page got ready {frameOrigin} true true", console);
        Assert.Contains($"page got re-star {frameOrigin} true true", console);
        Assert.Contains($"page got re-exact {frameOrigin} true true", console);
        Assert.Contains("invalid SyntaxError", console);
        Assert.DoesNotContain(console, line => line.Contains("dropped"));
    }

    [Fact]
    public async Task Setting_the_location_of_a_content_window_navigates_the_frame_and_keeps_its_window()
    {
        await using var session = await Session.OpenAsync("""
            <iframe srcdoc="<script>parent.postMessage('first document', '*');</script>"></iframe>
            <script>
              const kept = frames[0];
              onmessage = (e) => {
                console.log('page got', e.data, e.source === kept, kept === frames[0], kept === document.querySelector('iframe').contentWindow);
                if (e.data === 'first document') kept.location.href = 'data:text/html,<script>parent.postMessage(`second document`, `*`)<\/script>';
              };
            </script>
            """);
        await session.FramePixelsAsync();
        await session.SyncAsync();
        await session.FramePixelsAsync();
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("page got first document true true true", console);
        Assert.Contains("page got second document true true true", console);
    }

    [Fact]
    public async Task Script_IL_runs_a_parent_function_in_its_own_realm_and_takes_a_frame_range_and_the_form_members()
    {
        // #1638: a listener of the parent, called by the frame's dispatch, reads the parent's globals; a range of the frame's
        // document goes into the frame's selection; label.control, form, select(), images, defaultView and contentEditable.
        await using var session = await Session.OpenAsync("""
            <iframe id="f" srcdoc="<body><p id='p'>Some text</p><img><script>parent.postMessage('ready', '*');</script></body>"></iframe>
            <form id="form"><input id="i" value="hello"><label id="l" for="i">x</label></form>
            <script>
              var parentOnly = 'parent global';
              onmessage = () => {
                const d = document.getElementById('f').contentDocument;
                const p = d.getElementById('p');
                p.addEventListener('ping', () => console.log('heard', typeof parentOnly === 'string' ? parentOnly : 'missing'));
                p.dispatchEvent(new d.defaultView.CustomEvent('ping'));
                const range = d.createRange();
                range.setStart(p.firstChild, 0);
                range.setEnd(p.firstChild, 4);
                const selection = d.defaultView.getSelection();
                selection.removeAllRanges();
                selection.addRange(range);
                console.log('range', selection.toString(), d.images.length, document.images.length, document.defaultView === window);
                const input = document.getElementById('i'), label = document.getElementById('l');
                input.select();
                console.log('form', label.control === input, label.form === document.getElementById('form'), label.htmlFor,
                  input.form.id, input.selectionStart, input.selectionEnd, input.selectionDirection);
                input.setSelectionRange(1, 3, 'backward');
                console.log('selection', input.selectionStart, input.selectionEnd, input.selectionDirection);
                document.body.contentEditable = 'true';
                console.log('editable', document.body.contentEditable, label.isContentEditable);
              };
            </script>
            """, engine: "il");
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("heard parent global", console);
        Assert.Contains("range Some 1 0 true", console);
        Assert.Contains("form true true i form 0 5 forward", console);
        Assert.Contains("selection 1 3 backward", console);
        Assert.Contains("editable true true", console);
    }

    [Fact]
    public async Task The_page_reads_writes_and_calls_into_a_same_origin_frame_and_its_document()
    {
        await using var session = await Session.OpenAsync("""
            <iframe id="f" srcdoc="<body style='margin:0'><div id='box' style='margin:7px;width:30px;height:20px'></div><script>
              var counter = 1;
              function add(a, b) { return a + b + counter; }
              function callBack(f, v) { return f(v); }
              function fail() { null.x; }
              const box = document.getElementById('box');
              box.mark = 'frame-own';
              function own() { return document.getElementById('box').mark + ' ' + (document.getElementById('box') === box); }
              function rect() { const r = box.getBoundingClientRect(); return [r.x, r.y, r.width, r.height].join(); }
              box.addEventListener('ping', (e) => console.log('frame heard', e.detail));
              parent.postMessage('ready', '*');
            </script>"></iframe>
            <script>
              onmessage = () => {
                const iframe = document.getElementById('f'), w = iframe.contentWindow, d = iframe.contentDocument;
                const box = d.getElementById('box');
                console.log('doc', d === w.document, d === iframe.contentDocument, d.body.localName, d.querySelector('#box') === box,
                  box.ownerDocument === d, d.defaultView === w, box.ownerDocument.defaultView === w);
                console.log('read', w.counter, typeof w.add, w.add(2, 3), w['add'](1, 1), typeof w.requestAnimationFrame);
                w.counter = 10;
                w.fromParent = 'set';
                console.log('write', w.counter, w.add(0, 0), w.eval('typeof fromParent + fromParent'), w.callBack((x) => x * 2, 21));
                try { w.fail(); } catch (e) { console.log('error', e instanceof TypeError, e.name); }
                box.mark = 'parent';
                console.log('identity', w.own(), box.mark, box === d.getElementById('box'));
                box.addEventListener('ping', (e) => console.log('parent heard', e.detail, e.target === box));
                box.dispatchEvent(new CustomEvent('ping', { detail: 1 }));
                box.dispatchEvent(new w.CustomEvent('ping', { detail: 2 }));
                const click = new w.MouseEvent('click', { clientX: 5 });
                console.log('event', click.clientX, click instanceof MouseEvent, click.type);
                const r = box.getBoundingClientRect();
                console.log('rect', [r.x, r.y, r.width, r.height].join() === w.rect(), w.rect(), getComputedStyle(box).width);
              };
            </script>
            """);
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("doc true true body true true true true", console);
        Assert.Contains("read 1 function 6 3 function", console);
        Assert.Contains("write 10 10 stringset 42", console);
        Assert.Contains("error true TypeError", console);
        Assert.Contains("identity frame-own true parent true", console);
        Assert.Equal(["frame heard 1", "parent heard 1 true", "frame heard 2", "parent heard 2 true"],
            console.Where(line => line.Contains("heard")));
        Assert.Contains("event 5 true click", console);
        Assert.Contains("rect true 7,7,30,20 30px", console);
    }

    [Fact]
    public async Task A_same_origin_frame_reaches_its_parent_and_top_two_levels_down()
    {
        await using var session = await Session.OpenAsync("""
            <title>Top</title>
            <script>var greeting = 'hello'; function shout(s) { return s.toUpperCase(); } var got = [];</script>
            <iframe srcdoc="<script>
              console.log('outer', parent.greeting, parent.shout('a'), parent.document.title, frameElement.ownerDocument === parent.document,
                top.document === parent.document, frameElement.ownerDocument.defaultView === parent);
              parent.got.push('outer');
            </script>
            <iframe srcdoc='&lt;script&gt;
              console.log(`inner ${top.greeting} ${top.shout(`b`)} ${parent.parent === top} ${parent.document.body.localName} ${top.document.querySelector(`iframe`) === parent.frameElement}`);
              top.got.push(`inner`);
              top.postMessage(`done`, `*`);
            &lt;/script&gt;'></iframe>"></iframe>
            <script>onmessage = () => console.log('got', got.join());</script>
            """);
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("outer hello A Top true true true", console);
        Assert.Contains("inner hello B true body true", console);
        Assert.Contains("got outer,inner", console);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_cross_origin_frame_throws_a_security_error_beyond_its_restricted_window(string engine)
    {
        await using var session = await Session.OpenAsync("""
            <iframe src="data:text/html,<script>var secret = 1; parent.postMessage('ready', '*');</script>"></iframe>
            <script>
              onmessage = () => {
                const iframe = document.querySelector('iframe'), w = iframe.contentWindow;
                console.log('restricted', iframe.contentDocument, typeof w.postMessage, w.closed, w.parent === window, typeof w.location);
                try { Object.getPrototypeOf(w); Object.keys(w); 'postMessage' in w; console.log('reflect ok'); } catch (e) { console.log('reflect', e.name); }
                for (const access of [() => w.document, () => w.secret, () => { w.secret = 2; }, () => w.alert('x')]) {
                  try { access(); console.log('reached'); } catch (e) { console.log('blocked', e.name, e instanceof DOMException, e.message); }
                }
              };
            </script>
            """, engine: engine);
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("restricted null function false true object", console);
        Assert.Contains("reflect ok", console);
        Assert.Equal(4, console.Count(line =>
            line == "blocked SecurityError true Blocked a frame with origin \"https://window.test\" from accessing a cross-origin frame."));
        Assert.DoesNotContain("reached", console);
    }

    [Fact]
    public async Task A_frame_reaches_the_document_of_a_parent_without_scripts_of_its_own()
    {
        await using var session = await Session.OpenAsync("""
            <title>No scripts</title>
            <iframe srcdoc="<script>console.log('frame', parent.document.title, frameElement.ownerDocument === parent.document);</script>"></iframe>
            """);
        await session.SyncAsync();

        Assert.Contains("frame No scripts true", session.Console());
    }

    [Fact]
    public async Task A_sandboxed_frame_without_allow_same_origin_and_its_page_do_not_reach_each_other()
    {
        await using var session = await Session.OpenAsync("""
            <script>var secret = 'page'; function pageFunction() { return 'reached'; }</script>
            <iframe sandbox="allow-scripts" srcdoc="<script>
              var frameSecret = 'frame';
              const tries = [() => parent.document.body, () => parent.secret, () => parent.pageFunction(), () => top.document];
              for (const t of tries) { try { console.log('frame reached', t()); } catch (e) { console.log('frame blocked', e.name); } }
              console.log('frame element', frameElement);
              parent.postMessage('ready', '*');
            </script>"></iframe>
            <script>
              onmessage = () => {
                const iframe = document.querySelector('iframe');
                console.log('page', iframe.contentDocument);
                for (const t of [() => iframe.contentWindow.document, () => iframe.contentWindow.frameSecret]) {
                  try { console.log('page reached', t()); } catch (e) { console.log('page blocked', e.name); }
                }
              };
            </script>
            """);
        await session.SyncAsync();

        var console = session.Console();
        Assert.Equal(4, console.Count(line => line == "frame blocked SecurityError"));
        Assert.Contains("frame element null", console);
        Assert.Contains("page null", console);
        Assert.Equal(2, console.Count(line => line == "page blocked SecurityError"));
        Assert.DoesNotContain(console, line => line.Contains("reached"));
    }

    // Both engines (#1582): a same-origin frame's content window sends as the page (event.source is the page's window of the
    // frame and the frame's parent), and a kept content window is checked again once its frame navigated to another origin.
    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_same_origin_content_window_posts_as_its_caller_and_is_checked_again_after_a_cross_origin_navigation(string engine)
    {
        await using var session = await Session.OpenAsync("""
            <iframe srcdoc="<script>
              var value = 'same';
              onmessage = (e) => { console.log('frame got', e.data, e.source === parent); e.source.postMessage('re-' + e.data, '*'); };
              parent.postMessage('ready', '*');
            </script>"></iframe>
            <script>
              const iframe = document.querySelector('iframe');
              let kept, keptGetter, keptFunction;
              onmessage = (e) => {
                console.log('page got', e.data, e.source === iframe.contentWindow);
                if (e.data === 'ready') {
                  kept = iframe.contentWindow;
                  keptGetter = Object.getOwnPropertyDescriptor(kept, 'scrollY')?.get ?? (() => kept.scrollY);
                  keptFunction = kept.scrollTo;
                  console.log('same', kept.value, kept === iframe.contentWindow, kept.document === iframe.contentDocument);
                  kept.postMessage('ping', '*');
                } else if (e.data === 're-ping') {
                  kept.location.href = 'data:text/html,<script>parent.postMessage(`second`, `*`)<\/script>';
                } else {
                  try { console.log('after', kept.value); } catch (error) { console.log('after', error.name, iframe.contentDocument, kept === iframe.contentWindow); }
                  // What was taken from the frame's window before no longer reaches the next, cross-origin document.
                  try { console.log('kept getter reached', keptGetter.call(null)); } catch (error) { console.log('kept getter blocked'); }
                  try { keptFunction.call(null, 0, 10); console.log('kept function reached'); } catch (error) { console.log('kept function blocked'); }
                }
              };
            </script>
            """, engine: engine);
        await session.FramePixelsAsync();
        await session.SyncAsync();
        await session.FramePixelsAsync();
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("page got ready true", console);
        Assert.Contains("same same true true", console);
        Assert.Contains("frame got ping true", console);
        Assert.Contains("page got re-ping true", console);
        Assert.Contains("page got second true", console);
        Assert.Contains("after SecurityError null true", console);
        Assert.Contains("kept getter blocked", console);
        Assert.Contains("kept function blocked", console);
    }

    [Fact]
    public async Task A_kept_window_is_checked_again_after_its_frame_navigated_to_another_origin()
    {
        await using var session = await Session.OpenAsync("""
            <iframe srcdoc="<script>var value = 'same'; parent.postMessage('first', '*');</script>"></iframe>
            <script>
              const iframe = document.querySelector('iframe'), kept = frames[0];
              onmessage = (e) => {
                if (e.data === 'first') {
                  console.log('before', kept.value, iframe.contentDocument !== null);
                  kept.location.href = 'data:text/html,<script>parent.postMessage(`second`, `*`)<\/script>';
                  return;
                }
                try { console.log('after', kept.value); } catch (error) { console.log('after', error.name, iframe.contentDocument, kept === frames[0]); }
              };
            </script>
            """);
        await session.FramePixelsAsync();
        await session.SyncAsync();
        await session.FramePixelsAsync();
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("before same true", console);
        Assert.Contains("after SecurityError null true", console);
    }

    [Fact]
    public async Task An_endless_loop_in_a_frame_function_is_stopped_by_the_frame_limit_and_surfaces_in_the_page()
    {
        await using var session = await Session.OpenAsync("""
            <iframe srcdoc="<script>function spin() { for (;;) {} } function alive() { return 'alive'; } parent.postMessage('ready', '*');</script>"></iframe>
            <script>
              onmessage = () => {
                const w = frames[0];
                try { w.spin(); console.log('returned'); } catch (e) { console.log('stopped', e.message); }
                console.log('after', w.alive());
              };
            </script>
            """, new ScriptLimits { Timeout = TimeSpan.FromMilliseconds(300) });
        await session.SyncAsync();

        var console = session.Console();
        Assert.Contains("stopped The script ran longer than the time limit and was stopped.", console);
        Assert.Contains("after alive", console);
    }

    private sealed class Session : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private int _nextMarker = 100;

        private Session(IEngineConnection connection, ConcurrentQueue<string> requests)
        {
            _connection = connection;
            Requests = requests;
            _messages = connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        }

        /// <summary>Every message of the page so far.</summary>
        public List<EngineMessage> All { get; } = [];

        public List<string> Console() => All.OfType<ConsoleMessage>().Select(m => m.Text).ToList();

        /// <summary>The URLs the page requested, in order.</summary>
        public ConcurrentQueue<string> Requests { get; }

        /// <summary>The style engine of the first browsing context (the page's), once the page opened.</summary>
        public AngleSharpStyleEngine? StyleEngine { get; private set; }

        /// <summary>
        /// Runs <paramref name="script"/>, then logs <paramref name="name"/> with the page's <c>colors()</c> and renders a frame;
        /// returns how many elements the page's style engine restyled meanwhile and its last reason for a full restyle (#1616).
        /// </summary>
        public async Task<(long Restyled, string? Reason)> StyleStepAsync(string name, string script)
        {
            var before = StyleEngine!.TotalRestyledElements;
            await SendAsync(new EvaluateScript(Page, 1, script + "; console.log('" + name + "', colors())", false, false, null));
            await FramePixelsAsync();
            return (StyleEngine.TotalRestyledElements - before, StyleEngine.LastFullRestyleReason);
        }

        public static async Task<Session> OpenAsync(string html, ScriptLimits? limits = null, string engine = "jint")
        {
            AngleSharpStyleEngine? first = null;
            var http = new OnePage("<!DOCTYPE html>" + html);
            var services = Fakes.Services() with
            {
                Http = http,
                Html = new AngleSharpHtmlParser(),
                CssParser = new AngleSharpCssParser(),
                StyleEngine = parser =>
                {
                    var styles = new AngleSharpStyleEngine(parser);
                    Interlocked.CompareExchange(ref first, styles, null);
                    return styles;
                },
                Fonts = new HarfBuzzFontSystem(useSystemFonts: false),
                Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
                LineBreaker = new UnicodeLineBreaker(),
                BidiResolver = new UnicodeBidiResolver(),
                Layout = layout => new LayoutEngine(layout),
                FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                    new BlockFormattingContext(), new TableFormattingContext(), new BlockFormattingContext()),
                PaintPhase = new PaintPhase(),
                Paint = new SkiaPaintBackend(),
                Compositor = new LayerCompositor(new SkiaPaintBackend()),
                Script = engine == "il" ? new ILScriptEngine() : new JintScriptEngine(),
                ScriptLimits = limits ?? ScriptLimits.Default,
            };
            var session = new Session(InProcessEngine.Start(services), http.Requests);
            await session.SendAsync(new CreatePage(Page, Width, Height, 1));
            await session.SendAsync(new Navigate(Page, new NavigationId(1), PageUrl));
            while (await session.NextAsync() is not LoadStateChanged { State: LoadState.Complete })
            {
            }

            await session.FramePixelsAsync();
            session.StyleEngine = Volatile.Read(ref first);
            return session;
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        /// <summary>The pixels (BGRA8) of a frame rendered after every message sent so far.</summary>
        public async Task<byte[]> FramePixelsAsync(int width = Width)
        {
            await SyncAsync();
            await SendAsync(new Resize(Page, width, Height, 1));
            while (true)
            {
                if (await NextAsync(acknowledgeFrames: false) is FrameReady frame)
                {
                    var pixels = _connection.Frames.GetPixels(frame.Buffer).ToArray();
                    await SendAsync(new FrameAck(Page, frame.FrameId));
                    return pixels;
                }
            }
        }

        /// <summary>The page's messages until the engine handled every message sent so far (it answers in order).</summary>
        public async Task<List<EngineMessage>> SyncAsync()
        {
            var marker = new PageId(_nextMarker++);
            await SendAsync(new CreatePage(marker, 1, 1, 1));
            var seen = new List<EngineMessage>();
            while (true)
            {
                var message = await NextAsync();
                if (message is PageCreated created && created.Page == marker)
                {
                    return seen;
                }

                seen.Add(message);
            }
        }

        private async Task<EngineMessage> NextAsync(bool acknowledgeFrames = true)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var next = _messages.MoveNextAsync().AsTask();
            await Task.WhenAny(next, Task.Delay(Timeout.Infinite, timeout.Token).ContinueWith(_ => { }, TaskScheduler.Default));
            if (!next.IsCompleted || !await next)
            {
                throw new TimeoutException("No message from the engine.");
            }

            var message = _messages.Current;
            Assert.IsNotType<EngineFault>(message);
            if (message.Page == Page)
            {
                All.Add(message);
            }

            if (acknowledgeFrames && message is FrameReady frame)
            {
                await SendAsync(new FrameAck(Page, frame.FrameId));
            }

            return message;
        }

        public async ValueTask DisposeAsync()
        {
            await _messages.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    /// <summary>
    /// Serves the one page for every URL, except a style sheet for every URL ending in .css (the CSSOM tests' linked and
    /// imported sheets; late.css its own), and a redirect for /moved.css to the other origin's /target.css (the CSSOM tests' href).
    /// </summary>
    private sealed class OnePage(string html) : IHttpTransport
    {
        public const string LinkedSheet = "#linked { color: rgb(1, 2, 3) } @media print { #linked { color: red } }";

        public const string LateSheet = "#late { color: rgb(4, 5, 6) }";

        /// <summary>The URLs of the requests, in order.</summary>
        public ConcurrentQueue<string> Requests { get; } = new();

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.Url.Href);
            var css = request.Url.Href.Split('?')[0].EndsWith(".css", StringComparison.Ordinal);
            var moved = request.Url.Href == "https://window.test/moved.css";
            var late = request.Url.Href.EndsWith("/late.css", StringComparison.Ordinal);
            var image = request.Url.Href.EndsWith(".png", StringComparison.Ordinal);
            var headers = new HeaderList();
            headers.Add("Content-Type", css ? "text/css; charset=utf-8" : "text/html; charset=utf-8");
            if (moved)
            {
                headers.Add("Location", "https://other.test/target.css");
            }

            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                // An image is not found: the fake image decoder of the tests decodes none.
                Status = moved ? 302 : image ? 404 : 200,
                StatusText = moved ? "Found" : image ? "Not Found" : "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(late ? LateSheet : css ? LinkedSheet : html)),
            });
        }
    }
}
