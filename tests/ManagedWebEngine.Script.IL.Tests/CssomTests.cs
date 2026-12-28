using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>The CSSOM of the own engine (#1576, as Jint's CssomBinding): style sheets, rule lists, media lists and the rule interfaces.</summary>
public sealed class CssomTests
{
    private static string Run(string css, string script)
    {
        var document = new Document(Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException());
        var html = document.AppendChild(document.CreateElement("html"));
        var head = html.AppendChild(document.CreateElement("head"));
        html.AppendChild(document.CreateElement("body"));
        var style = head.AppendChild(document.CreateElement("style"));
        ((Element)style).SetAttribute("media", "screen");
        style.AppendChild(document.CreateTextNode(css));
        var host = new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://example.test/page.html", host) { Document = document });
        var result = realm.Evaluate(new ScriptSource(script, "cssom.js"));
        Assert.True(result.Error is null, result.Error?.Message);
        host.RunEventLoop(realm);
        return string.Join("|", host.Lines);
    }

    [Fact]
    public void Document_style_sheets_show_their_rules_as_rule_objects()
    {
        Assert.Equal(
            "1|true|CSSStyleSheet|text/css|true|screen|3|CSSStyleRule|1|p|red|true|true|true|CSSMediaRule|4|print|1|CSSKeyframesRule|7|spin|2|0%|true|true",
            Run("p { color: red } @media print { b { color: blue } } @keyframes spin { from { color: red } to { color: blue } }", """
            const sheets = document.styleSheets;
            console.log(sheets.length);
            const sheet = sheets[0];
            console.log(sheets.item(0) === sheet && document.head.firstChild.sheet === sheet);
            console.log(Object.prototype.toString.call(sheet).slice(8, -1));
            console.log(sheet.type);
            console.log(sheet.ownerNode === document.head.firstChild);
            console.log(sheet.media.mediaText);
            const rules = sheet.cssRules;
            console.log(rules.length);
            const p = rules[0];
            console.log(Object.prototype.toString.call(p).slice(8, -1));
            console.log(p.type);
            console.log(p.selectorText);
            console.log(p.style.color);
            console.log(p.style.parentRule === p && p.parentStyleSheet === sheet && p.parentRule === null);
            console.log(rules === sheet.cssRules && rules[0] === p && p instanceof CSSRule);
            console.log(CSSRule.STYLE_RULE === 1 && p.STYLE_RULE === 1);
            const media = rules[1];
            console.log(Object.prototype.toString.call(media).slice(8, -1));
            console.log(media.type);
            console.log(media.media.mediaText);
            console.log(media.cssRules.length);
            const keyframes = rules[2];
            console.log(Object.prototype.toString.call(keyframes).slice(8, -1));
            console.log(keyframes.type);
            console.log(keyframes.name);
            console.log(keyframes.length);
            console.log(keyframes.cssRules[0].keyText);
            console.log(keyframes.findRule('to') === keyframes.cssRules[1]);
            console.log(media.cssRules[0].parentRule === media && media instanceof CSSGroupingRule && media instanceof CSSConditionRule);
            """));
    }

    [Fact]
    public void Rules_change_through_insert_delete_and_their_style()
    {
        Assert.Equal("0|2|i|b|1|SyntaxError|2|-1|3|i|2|1|0|green|i { color: green; }|IndexSizeError|SecurityError-free|screen, print|1|NotFoundError|2|a,b",
            Run("b { color: red }", """
            const sheet = document.styleSheets[0];
            console.log(sheet.insertRule('i { color: blue }'));
            console.log(sheet.cssRules.length);
            console.log(sheet.cssRules[0].selectorText);
            console.log(sheet.cssRules[1].selectorText);
            console.log(sheet.insertRule('u { color: blue }', 1));
            try { sheet.insertRule(':bogus { color: red }'); } catch (e) { console.log(e.name); }
            sheet.deleteRule(1);
            console.log(sheet.cssRules.length);
            console.log(sheet.addRule('s', 'color: red'));
            console.log(sheet.rules.length);
            console.log(sheet.cssRules[0].selectorText);
            sheet.removeRule(2);
            console.log(sheet.cssRules.length);
            sheet.cssRules[0].selectorText = ':bogus';
            sheet.cssRules[0].style.color = 'green';
            sheet.deleteRule(1);
            console.log(sheet.cssRules.length);
            console.log(sheet.cssRules[0].selectorText === 'i' ? 0 : 1);
            console.log(sheet.cssRules[0].style.getPropertyValue('color'));
            console.log(sheet.cssRules[0].cssText);
            try { sheet.deleteRule(7); } catch (e) { console.log(e.name); }
            console.log(sheet.ownerNode ? 'SecurityError-free' : '');
            sheet.media.appendMedium('print');
            console.log(document.head.firstChild.getAttribute('media'));
            sheet.media.deleteMedium('screen');
            console.log(sheet.media.length);
            try { sheet.media.deleteMedium('tv'); } catch (e) { console.log(e.name); }
            sheet.insertRule('@layer a, b;');
            const layers = sheet.cssRules[0];
            console.log(sheet.cssRules.length);
            console.log(layers.nameList.join(','));
            """));
    }

    [Fact]
    public void Constructed_sheets_and_shadow_roots_list_their_sheets()
    {
        Assert.Equal("0|1|true|NotAllowedError|1|CSSStyleRule|true|example.test|TypeError", Run(string.Empty, """
            const host = document.createElement('div');
            document.body.append(host);
            const root = host.attachShadow({ mode: 'open' });
            console.log(root.styleSheets.length);
            const style = document.createElement('style');
            style.textContent = 'p { color: red }';
            root.append(style);
            console.log(root.styleSheets.length);
            console.log(root.styleSheets[0] === style.sheet && document.styleSheets.length === 1);
            try { style.sheet.replaceSync('b {}'); } catch (e) { console.log(e.name); }
            const sheet = new CSSStyleSheet({ media: 'print' });
            sheet.replaceSync('a { color: red }');
            console.log(sheet.cssRules.length);
            console.log(Object.prototype.toString.call(sheet.cssRules[0]).slice(8, -1));
            console.log(sheet.media.mediaText === 'print' && sheet.ownerNode === null);
            console.log(document.domain);
            try { Object.getOwnPropertyDescriptor(CSSRule.prototype, 'type').get.call({}); } catch (e) { console.log(e.name); }
            """));
    }
}
