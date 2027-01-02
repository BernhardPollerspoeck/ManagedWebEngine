namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>RegExp on .NET's Regex (#1412): the translation rules, the RegExp object, the String methods and the time limit.</summary>
public sealed class RegExpTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public RegExpTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    private string Eval(string expression)
    {
        _host.Lines.Clear();
        var result = _realm.Evaluate(new ScriptSource($"console.log(String({expression}));", "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    [Theory]
    // \d, \w, \s and \b are JavaScript's ASCII classes, not .NET's Unicode ones.
    [InlineData(@"/\d/.test('٣') + ',' + /\d/.test('7')", "false,true")]
    [InlineData(@"/\w/.test('é') + ',' + /^\w+$/.test('a_Z9')", "false,true")]
    [InlineData(@"/\s/.test('﻿') + ',' + /\s/.test('\u0085') + ',' + /\S/.test(' ')", "true,false,false")]
    [InlineData(@"'café bar'.replace(/\b/g, '|')", "|caf|é |bar|")]
    // . without s stops at every JavaScript line terminator; with s it does not.
    [InlineData(@"/^.$/.test('\u2028') + ',' + /^.$/s.test('\u2028') + ',' + /^.$/.test('\r')", "false,true,false")]
    // $ without m is the end of the input (.NET's $ also matches before a final \n), ^ and $ with m see \r and \u2029.
    [InlineData(@"/a$/.test('a\n') + ',' + /a$/m.test('a\u2029b') + ',' + /^b/m.test('a\rb')", "false,true,true")]
    // u and v: a surrogate pair is one code point for ., classes, ranges and quantifiers.
    [InlineData(@"/^.$/u.test('😀') + ',' + /^.$/.test('😀') + ',' + /^[😀-😂]$/u.test('😁') + ',' + /^😀{2}$/u.test('😀😀')", "true,false,true,true")]
    [InlineData(@"/\uD83D/u.test('😀') + ',' + /\uD83D/.test('😀') + ',' + /^[^a]$/u.test('😀')", "false,true,true")]
    // Case-insensitive matching: the Kelvin sign folds to k only with u.
    [InlineData(@"/\u212A/i.test('k') + ',' + /\u212A/iu.test('k') + ',' + /ABC/i.test('abc')", "false,true,true")]
    // A backreference to a group that did not take part matches empty; so does a forward reference.
    [InlineData(@"/(a)?\1b/.exec('b')[0] + ',' + /\1(a)/.exec('a')[0] + ',' + /(a)\1/.test('aa')", "b,a,true")]
    // Annex B without u: legacy octal escapes, \8 as itself, a lone { and } as literals, \c without a letter.
    [InlineData(@"/\101/.test('A') + ',' + /\8/.test('8') + ',' + /a{,2}/.test('a{,2}') + ',' + /\c1/.test('\\c1')", "true,true,true,true")]
    // Lookbehind, named groups with groups, match indices.
    [InlineData(@"/(?<=\$)\d+/.exec('cost $42')[0] + ',' + /(?<y>\d{4})-(?<m>\d\d)/.exec('2026-12').groups.m", "42,12")]
    [InlineData(@"/a(?<z>b)?/d.exec('xab').indices.join(';') + ',' + /a(b)?/d.exec('a').indices[1]", "1,3;2,3,undefined")]
    // Unicode property escapes from the Unicode 17 tables: General_Category (also astral), Script, Script_Extensions, binary
    // properties and, with v, properties of strings.
    [InlineData(@"/^\p{Script=Greek}+$/u.test('αβγ') + ',' + /\p{sc=Grek}/u.test('a') + ',' + /^\p{scx=Deva}$/u.test('\u0964') + ',' + /^\p{Script=Devanagari}$/u.test('\u0964')", "true,false,true,false")]
    [InlineData(@"/^\p{Alphabetic}+$/u.test('aä文') + ',' + /^\p{Emoji_Presentation}$/u.test('😀') + ',' + /^\p{RGI_Emoji}$/v.test('👍🏽') + ',' + /^\p{RGI_Emoji_Flag_Sequence}$/v.test('🇦🇹')", "true,true,true,true")]
    [InlineData(@"(function () { try { new RegExp('\\p{Script=Klingon}', 'u'); } catch (e) { return e.name; } })()", "SyntaxError")]
    [InlineData(@"/^\p{Lu}+$/u.test('ÄBΓ') + ',' + /\p{L}/u.test('1') + ',' + /^\p{Lu}$/u.test('𝐀') + ',' + /^\P{L}$/u.test('😀')", "true,false,true,true")]
    // v: set operations and string disjunctions.
    [InlineData(@"/^[\p{L}--[a-z]]+$/v.test('ABä') + ',' + /^[\p{L}--[a-z]]+$/v.test('Ab') + ',' + /^[[a-z]&&[^aeiou]]+$/v.test('xyz')", "true,false,true")]
    [InlineData(@"/^[\q{abc|d}x]+$/v.test('abcxd') + ',' + /^[\q{abc}]$/v.test('ab')", "true,false")]
    // \b under i: without u the Kelvin sign and ſ are no word characters, with u they are.
    [InlineData(@"/\b/i.test('\u212A') + ',' + /\b/iu.test('\u212A') + ',' + /a\B/i.test('a\u017F')", "false,true,false")]
    // Modifiers: i on for a part of the pattern.
    [InlineData(@"/a(?i:b)c/.test('aBc') + ',' + /a(?i:b)c/.test('aBC')", "true,false")]
    public void TranslationRules(string expression, string expected) => Assert.Equal(expected, Eval(expression));

    [Theory]
    [InlineData(@"(function () { var r = /a/g; r.exec('aa'); var first = r.lastIndex; r.exec('aa'); var second = r.lastIndex; r.exec('aa'); return [first, second, r.lastIndex]; })()", "1,2,0")]
    [InlineData(@"(function () { var r = /b/y; return [r.test('ab'), (r.lastIndex = 1, r.test('ab')), r.lastIndex]; })()", "false,true,2")]
    [InlineData(@"/a/gimsuyd.flags + ',' + new RegExp('a/b', 'v').source + ',' + String(new RegExp('')) + ',' + RegExp.prototype.global", "dgimsuy,a\\/b,/(?:)/,undefined")]
    [InlineData(@"(function () { try { new RegExp('(', ''); } catch (e) { return e.name; } })() + ',' + (function () { try { new RegExp('a', 'gg'); } catch (e) { return e.name; } })()", "SyntaxError,SyntaxError")]
    [InlineData(@"Object.prototype.toString.call(/a/) + ',' + (/a/ !== /a/) + ',' + (RegExp(/x/g) instanceof RegExp)", "[object RegExp],true,true")]
    [InlineData(@"(function () { var ok = new RegExp('{', '').test('{'); try { new RegExp('{', 'u'); } catch (e) { return ok + ',' + e.name; } })() + ',' + /{/.test('{')", "true,SyntaxError,true")]
    [InlineData(@"(/a/g.global === true) + ',' + (/a/.global === false) + ',' + typeof /a/y.sticky + ',' + 'a1b2'.split(/\d/).length + ',' + 'a1b2'.split(/\d/).length", "true,true,boolean,3,3")]
    public void TheRegExpObject(string expression, string expected) => Assert.Equal(expected, Eval(expression));

    [Theory]
    [InlineData(@"'2026-12-17'.replace(/(?<y>\d+)-(?<m>\d+)-(?<d>\d+)/, '$<d>.$<m>.$<y> $1 $$ $0')", "17.12.2026 2026 $ $0")]
    [InlineData(@"'aXbXc'.replace(/x/gi, function (m, i) { return i; })", "a1b3c")]
    [InlineData(@"'http://h/a.js'.replace(/[-\/\\^$*+?.()|[\]{}]/g, '\\$&') + ' ' + 'abc'.replace(/(b)|z/g, '[$1$2$`$\'$$]')", @"http:\/\/h\/a\.js a[b$2ac$]c")]
    [InlineData(@"'abc'.replace(/(?:)/g, '-') + ' ' + '\ud83d\ude00x'.replace(/(?:)/gu, '|') + ' ' + 'a.b'.replace(/(\.)|z/g, function (m, g, i, s) { return typeof g + i + s.length; })", "-a-b-c- |\ud83d\ude00|x| astring13b")]
    [InlineData(@"(function () { var r = /a/g; r.lastIndex = 5; var out = 'aXa'.replace(r, 'b'); return out + ',' + r.lastIndex + ',' + RegExp.lastMatch + ',' + RegExp['$`']; })()", "bXb,0,a,aX")]
    [InlineData(@"(function () { var r = /a/g; r.exec = function (s) { return null; }; return 'aaa'.replace(r, 'b'); })()", "aaa")]
    [InlineData(@"(function () { var r = /a/g; Object.defineProperty(r, 'lastIndex', { writable: false }); try { 'a'.replace(r, 'b'); } catch (e) { return e.name; } })()", "TypeError")]
    [InlineData(@"(function () { var r = /a/g, seen = []; var out = 'aaa'.replace(r, function (m, i) { seen.push(r.lastIndex); return i; }); return out + ',' + seen.join(''); })()", "012,000")]
    [InlineData(@"'a1b22c'.split(/(\d+)/) + '|' + 'abc'.split(/(?:)/) + '|' + 'a,b,c'.split(/,/, 2)", "a,1,b,22,c|a,b,c|a,b")]
    [InlineData(@"'a1b2'.match(/\d/g) + '|' + 'a1b2'.match(/(\d)/).index + '|' + 'abc'.search(/c/) + '|' + 'abc'.match(/z/g)", "1,2|1|2|null")]
    [InlineData(@"Array.from('a1b2'.matchAll(/[a-z](\d)/g), function (m) { return m[1] + '@' + m.index; }).join()", "1@0,2@2")]
    [InlineData(@"'aaa'.replaceAll(/a/g, 'b') + ',' + (function () { try { 'a'.replaceAll(/a/, 'b'); } catch (e) { return e.name; } })()", "bbb,TypeError")]
    [InlineData(@"'x'.replace({ [Symbol.replace]: function (s, r) { return s + r; } }, '!')", "x!")]
    public void TheStringMethods(string expression, string expected) => Assert.Equal(expected, Eval(expression));

    [Fact]
    public void ACatastrophicPatternStopsWhenTheRealmIsCancelled()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host)
        {
            Limits = new ScriptLimits { Timeout = null },
            Cancellation = cancellation.Token,
        });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = realm.Evaluate(new ScriptSource("/^(a+)+$/.test('a'.repeat(40) + 'b');", "redos.js"));
        Assert.Equal(ScriptErrorKind.Limit, result.Error?.Kind);
        Assert.Contains("cancelled", result.Error!.Message);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void ACatastrophicPatternStopsAtTheTimeLimit()
    {
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host) { Limits = new ScriptLimits { Timeout = TimeSpan.FromMilliseconds(300) } });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = realm.Evaluate(new ScriptSource("/^(a+)+$/.test('a'.repeat(40) + 'b');", "redos.js"));
        Assert.Equal(ScriptErrorKind.Limit, result.Error?.Kind);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        // A catch in the script cannot swallow it, and the realm stays usable.
        Assert.Equal(ScriptErrorKind.Limit, realm.Evaluate(new ScriptSource("try { /(x+x+)+y/.exec('x'.repeat(40)); } catch (e) {}", "catch.js")).Error?.Kind);
        _host.Lines.Clear();
        Assert.True(realm.Evaluate(new ScriptSource("console.log(/b+/.exec('abbc')[0]);", "next.js")).Succeeded);
        Assert.Equal("bb", _host.Lines.Single());
    }

    [Theory]
    // The legacy static properties (#1467): updated by every match of a RegExp made by RegExp itself.
    [InlineData(@"(function () { /(b)(c)?(d)/.exec('abdx'); return [RegExp.$1, RegExp.$2, RegExp.$3, RegExp.$4, RegExp.lastMatch, RegExp['$&'], RegExp.lastParen, RegExp.leftContext, RegExp['$`'], RegExp.rightContext, RegExp.input, RegExp.$_].join('|'); })()", "b||d||bd|bd|d|a|a|x|abdx|abdx")]
    [InlineData(@"(function () { 'xay'.replace(/a/, ''); RegExp.input = 'set'; return RegExp.leftContext + RegExp['$_'] + RegExp[""$'""]; })()", "xsety")]
    [InlineData(@"(function () { var d = Object.getOwnPropertyDescriptor(RegExp, '$1'); return [typeof d.get, d.set, d.enumerable, d.configurable]; })()", "function,,false,true")]
    // Only on RegExp itself; after a match of a subclass instance the properties are invalidated, and compile refuses it.
    [InlineData(@"(function () { try { Object.getOwnPropertyDescriptor(RegExp, 'lastMatch').get.call({}); } catch (e) { return e.name; } })()", "TypeError")]
    [InlineData(@"(function () { class R extends RegExp {} var r = new R('a'); r.exec('a'); var names = []; try { RegExp.$1; } catch (e) { names.push(e.name); } try { r.compile('b'); } catch (e) { names.push(e.name); } /c/.exec('c'); return names + ',' + RegExp.lastMatch; })()", "TypeError,TypeError,c")]
    [InlineData(@"(function () { var r = /a/g; r.compile('b+', 'i'); return r.source + r.flags + r.test('xBB'); })()", "b+itrue")]
    public void LegacyFeatures(string expression, string expected) => Assert.Equal(expected, Eval(expression));
}
