namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>The standard library's edge cases (#1409): sort stability, JSON round trips, number formatting and more.</summary>
public sealed class StandardLibraryTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public StandardLibraryTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    private string Eval(string expression)
    {
        _host.Lines.Clear();
        var result = _realm.Evaluate(new ScriptSource($"console.log(String({expression}));", "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    [Fact]
    public void SortIsStableWithAComparatorAndPutsUndefinedLast()
    {
        Assert.Equal("1a,1b,1c,2a,2b,3a", Eval("""
            [{k: 2, v: '2a'}, {k: 1, v: '1a'}, {k: 3, v: '3a'}, {k: 1, v: '1b'}, {k: 2, v: '2b'}, {k: 1, v: '1c'}]
                .sort(function (x, y) { return x.k - y.k; }).map(function (e) { return e.v; })
            """));
        Assert.Equal("1,10,2,b,,", Eval("[undefined, 'b', 2, 10, , 1].sort().join()"));
        Assert.Equal("6", Eval("[undefined, 'b', 2, 10, , 1].sort().length"));
        Assert.Equal("3,2,1|1,2,3", Eval("(function () { var a = [1, 2, 3]; var b = a.toSorted(function (x, y) { return y - x; }); return b + '|' + a; })()"));
        Assert.Equal("TypeError", _realm.Evaluate(new ScriptSource("[1, 2].sort(1);", "sort.js")).Error?.Name);
    }

    [Theory]
    [InlineData("[1, 2, 3, 4, 5].splice(1, 2) + '|' + (function () { var a = [1, 2, 3, 4, 5]; a.splice(1, 2, 'x', 'y', 'z'); return a; })()", "2,3|1,x,y,z,4,5")]
    [InlineData("[1, [2, [3, [4]]]].flat(Infinity)", "1,2,3,4")]
    [InlineData("[1, 2].flatMap(function (x) { return [x, x * 2]; })", "1,2,2,4")]
    [InlineData("[1, 2, 3, 4, 5].copyWithin(0, 3)", "4,5,3,4,5")]
    [InlineData("[1, 2, 3].reduceRight(function (a, b) { return a + '-' + b; })", "3-2-1")]
    [InlineData("[1, 2, 3, 2].lastIndexOf(2) + ',' + [NaN].includes(NaN) + ',' + [NaN].indexOf(NaN)", "3,true,-1")]
    [InlineData("[5, 12, 8, 130].findLast(function (x) { return x > 10; }) + ',' + [5, 12].findLastIndex(function (x) { return x > 100; })", "130,-1")]
    [InlineData("[1, 2, 3].with(-1, 9) + '|' + [1, 2, 3].toReversed() + '|' + [1, 2, 3].toSpliced(1, 1)", "1,2,9|3,2,1|1,3")]
    [InlineData("[1, 2, 3].at(-1) + ',' + Array.of(7, 8).length + ',' + Array.from('ab').join('+')", "3,2,a+b")]
    [InlineData("(function () { var a = [1, 2, 3]; a.unshift(0); a.shift(); a.shift(); a.length = 1; return a + '|' + a.length; })()", "2|1")]
    public void ArrayMethods(string expression, string expected) => Assert.Equal(expected, Eval(expression));

    [Theory]
    // Symbol.species (#1467): map, filter, slice, splice, concat, flat and flatMap make their result with the species constructor.
    [InlineData("(function () { class A extends Array {} var a = A.from([1, 2, 3]); return [a.map(function (x) { return x; }) instanceof A, a.filter(Boolean) instanceof A, a.slice(1) instanceof A, a.splice(0, 1) instanceof A, a.concat([4]) instanceof A, a.flat() instanceof A, a.flatMap(function (x) { return x; }) instanceof A]; })()", "true,true,true,true,true,true,true")]
    [InlineData("(function () { class A extends Array { static get [Symbol.species]() { return Array; } } var a = new A(1, 2); return [Array[Symbol.species] === Array, a.map(function (x) { return x; }) instanceof A, Array.isArray(a.slice())]; })()", "true,false,true")]
    [InlineData("(function () { var a = [1]; a.constructor = { [Symbol.species]: 5 }; try { a.map(function (x) { return x; }); } catch (e) { return e.name; } })()", "TypeError")]
    // Symbol.isConcatSpreadable (#1467): an array-like that says so is spread, an array that says not is one element.
    [InlineData("(function () { var o = { length: 2, 0: 'a', 1: 'b', [Symbol.isConcatSpreadable]: true }; var n = [1, 2]; n[Symbol.isConcatSpreadable] = false; var r = [0].concat(o, n); return r.length + ':' + r[1] + r[2] + ':' + (r[3] === n); })()", "4:ab:true")]
    // Symbol.unscopables (#1467): Array.prototype's list, a null-prototype object.
    [InlineData("(function () { var u = Array.prototype[Symbol.unscopables]; return [Object.getPrototypeOf(u) === null, u.flat, u.toSorted, u.push, Object.getOwnPropertyDescriptor(Array.prototype, Symbol.unscopables).writable]; })()", "true,true,true,,false")]
    public void ArraySymbolProtocols(string expression, string expected) => Assert.Equal(expected, Eval(expression));

    [Theory]
    [InlineData("JSON.stringify({a: [1, 'x', true, null], b: {c: undefined, d: function () {}}, e: -0})", """{"a":[1,"x",true,null],"b":{},"e":0}""")]
    [InlineData("JSON.stringify(JSON.parse('{\"a\":[1,2,{\"b\":\"\\\\u00e9\\\\n\"}],\"c\":1e3}'))", """{"a":[1,2,{"b":"é\n"}],"c":1000}""")]
    [InlineData("JSON.stringify({a: 1, b: [2]}, null, 2)", "{\n  \"a\": 1,\n  \"b\": [\n    2\n  ]\n}")]
    [InlineData("JSON.stringify({a: 1, b: 2, c: 3}, ['c', 'a'])", """{"c":3,"a":1}""")]
    [InlineData("JSON.stringify({a: 1, b: 'x'}, function (k, v) { return typeof v === 'number' ? v * 10 : v; })", """{"a":10,"b":"x"}""")]
    [InlineData("JSON.stringify({ toJSON: function (key) { return 'key:' + key; } })", "\"key:\"")]
    [InlineData("JSON.stringify('\\uD800\\uDC00\\uDEAD')", "\"𐀀\\udead\"")]
    [InlineData("JSON.parse('[1, 2, 3]', function (k, v) { return typeof v === 'number' ? v + 1 : v; })", "2,3,4")]
    [InlineData("JSON.stringify(new Number(5)) + JSON.stringify(new String('s')) + JSON.stringify(NaN)", "5\"s\"null")]
    public void JsonRoundTrips(string expression, string expected) => Assert.Equal(expected, Eval(expression));

    [Fact]
    public void JsonErrors()
    {
        Assert.Equal("TypeError", _realm.Evaluate(new ScriptSource("var o = {}; o.self = o; JSON.stringify(o);", "cycle.js")).Error?.Name);
        Assert.Equal("SyntaxError", _realm.Evaluate(new ScriptSource("JSON.parse('{a: 1}');", "bad.js")).Error?.Name);
        Assert.Equal("SyntaxError", _realm.Evaluate(new ScriptSource("JSON.parse('[1,]');", "trailing.js")).Error?.Name);
        Assert.Equal("SyntaxError", _realm.Evaluate(new ScriptSource("JSON.parse('01');", "zero.js")).Error?.Name);
    }

    [Theory]
    [InlineData("(1.005).toFixed(2)", "1.00")]
    [InlineData("(1.45).toFixed(1)", "1.4")]
    [InlineData("(0.5).toFixed(0) + ',' + (1.5).toFixed(0) + ',' + (-1.5).toFixed(0)", "1,2,-2")]
    [InlineData("(1e21).toFixed(2) + ',' + (123.456).toFixed(10)", "1e+21,123.4560000000")]
    [InlineData("(0.000001).toFixed(7) + ',' + (-0.0000001).toFixed(2)", "0.0000010,-0.00")]
    [InlineData("(123.456).toPrecision(4) + ',' + (0.00001).toPrecision(1) + ',' + (1e21).toPrecision(3) + ',' + (123456).toPrecision(2)", "123.5,0.00001,1.00e+21,1.2e+5")]
    [InlineData("(123456).toExponential(2) + ',' + (0).toExponential() + ',' + (1.5e-7).toExponential() + ',' + (25).toExponential(0)", "1.23e+5,0e+0,1.5e-7,3e+1")]
    [InlineData("(255).toString(16) + ',' + (-255).toString(2) + ',' + (0.5).toString(2) + ',' + (255).toString(36)", "ff,-11111111,0.1,73")]
    [InlineData("(1/3).toString(3) + ',' + (-0.75).toString(4)", "0.1,-0.3")]
    [InlineData("[Number.isSafeInteger(2 ** 53), Number.isSafeInteger(2 ** 53 - 1), Number.isInteger(5.0), Number.isFinite('5')]", "false,true,true,false")]
    [InlineData("[5e-7, 1e21, 123456789012345680000, 0.1 + 0.2, -1e-7]", "5e-7,1e+21,123456789012345680000,0.30000000000000004,-1e-7")]
    public void NumberFormatting(string expression, string expected) => Assert.Equal(expected, Eval(expression));

    [Theory]
    [InlineData("'abc'.padStart(6, '12') + '|' + 'abc'.padEnd(5) + '|'", "121abc|abc  |")]
    [InlineData("'  x \\u00a0'.trim() + '|' + '  x '.trimStart() + '|' + ' x  '.trimEnd() + '|'", "x|x | x|")]
    [InlineData("'ab'.repeat(3) + ',' + 'abc'.startsWith('b', 1) + ',' + 'abc'.endsWith('b', 2) + ',' + 'abc'.includes('c')", "ababab,true,true,true")]
    [InlineData("'abc'.at(-1) + ',' + '\\uD83D\\uDE00'.codePointAt(0) + ',' + String.fromCodePoint(0x1F600).length", "c,128512,2")]
    [InlineData("'aXbXc'.replace('X', '[$&]') + ',' + 'aXbXc'.replaceAll('X', '-') + ',' + 'a,b,,c'.split(',', 3).length", "a[X]bXc,a-b-c,3")]
    [InlineData("'\\u0041\\u030A'.normalize() === '\\u00C5'", "true")]
    [InlineData("'a\\uD800b'.isWellFormed() + ',' + ('a\\uD800b'.toWellFormed() === 'a\\uFFFDb')", "false,true")]
    public void StringMethods(string expression, string expected) => Assert.Equal(expected, Eval(expression));

    [Theory]
    [InlineData("Object.entries({a: 1, b: 2}).join(';') + '|' + Object.values({a: 1, b: 2})", "a,1;b,2|1,2")]
    [InlineData("JSON.stringify(Object.assign({a: 1}, {b: 2}, null, {a: 3}))", """{"a":3,"b":2}""")]
    [InlineData("(function () { var o = Object.seal({a: 1}); o.a = 2; o.b = 3; return [Object.isSealed(o), Object.isFrozen(o), o.a, o.b, Object.hasOwn(o, 'a')]; })()", "true,false,2,,true")]
    [InlineData("Object.getOwnPropertyDescriptors({get x() { return 1; }}).x.get !== undefined", "true")]
    [InlineData("Function('return this')() === globalThis", "true")]
    [InlineData("({ foo(a) { return a; } }).foo.toString() + '|' + Object.getOwnPropertyDescriptor({ get x() { return 1; } }, 'x').get.toString()", "foo(a) { return a; }|get x() { return 1; }")]
    [InlineData("[Math.abs(Math.log1p(1e-5) / (1e-5 - 5e-11 + 1e-15 / 3 - 2.5e-21) - 1) < 4e-16, Math.abs(Math.expm1(1e-5) / (1e-5 + 5e-11 + 1e-15 / 6 + 1e-20 / 24) - 1) < 4e-16, Math.log1p(-1), Math.expm1(-Infinity), Math.log1p(-Infinity)]", "true,true,-Infinity,-1,NaN")]
    [InlineData("new Function('a', 'b', 'return a + b')(2, 3)", "5")]
    [InlineData("(function f(a) { return a; }).toString()", "function f(a) { return a; }")]
    [InlineData("Math.max.toString()", "function max() { [native code] }")]
    [InlineData("[Math.cbrt(27), Math.hypot(3, 4), Math.clz32(1), Math.imul(3, -4), Math.sign(-3), Math.trunc(-4.7), Math.round(-2.5), Math.round(2.5)]", "3,5,31,-12,-1,-4,-2,3")]
    [InlineData("encodeURIComponent('a b&\\u00e9') + ' ' + encodeURI('http://x/a b?c=d#e') + ' ' + decodeURIComponent('%E2%82%AC') + ' ' + decodeURI('%23%41')", "a%20b%26%C3%A9 http://x/a%20b?c=d#e € %23A")]
    [InlineData("escape('a b\\u0100') + ',' + unescape('%u0100%20')", "a%20b%u0100,Ā ")]
    [InlineData("new Error('x', {cause: 42}).cause + ',' + ('cause' in new Error('y')) + ',' + new TypeError('bad').stack.split('\\n')[0]", "42,false,TypeError: bad")]
    public void ObjectFunctionMathUriAndErrors(string expression, string expected) => Assert.Equal(expected, Eval(expression));

    [Fact]
    public void UriAndFunctionErrors()
    {
        Assert.Equal("URIError", _realm.Evaluate(new ScriptSource("encodeURIComponent('\\uD800');", "uri.js")).Error?.Name);
        Assert.Equal("URIError", _realm.Evaluate(new ScriptSource("decodeURIComponent('%C3');", "uri2.js")).Error?.Name);
        Assert.Equal("SyntaxError", _realm.Evaluate(new ScriptSource("new Function('}); (function () {');", "inject.js")).Error?.Name);
        Assert.Equal("SyntaxError", _realm.Evaluate(new ScriptSource("Function('a)', '');", "params.js")).Error?.Name);
        Assert.Equal("SyntaxError", _realm.Evaluate(new ScriptSource("Function('/*', '*/){');", "comment.js")).Error?.Name);
        Assert.Equal("TypeError", _realm.Evaluate(new ScriptSource("'use strict'; Object.preventExtensions([1, 2]).unshift(0);", "unshift.js")).Error?.Name);
    }

    [Fact]
    public void DeepRecursionInBuiltinsIsARangeError()
    {
        // Building a million nested objects alone takes about 2 s; on a busy test machine the default 5 s time limit
        // stopped the script before JSON.stringify reached the stack check. The time limit is not what this test checks.
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host)
        {
            Limits = ScriptLimits.Default with { Timeout = TimeSpan.FromSeconds(60) },
        });

        // Without the stack check these end the process with a StackOverflowException.
        Assert.Equal("RangeError", realm.Evaluate(new ScriptSource("JSON.parse('['.repeat(1000000) + ']'.repeat(1000000));", "parse.js")).Error?.Name);
        Assert.Equal("RangeError", realm.Evaluate(new ScriptSource("var o = {}; for (var i = 0; i < 1000000; i++) o = {a: o}; JSON.stringify(o);", "stringify.js")).Error?.Name);
        Assert.Equal("RangeError", realm.Evaluate(new ScriptSource("var a = []; a.push(a); a.flat(Infinity);", "flat.js")).Error?.Name);
    }
}
