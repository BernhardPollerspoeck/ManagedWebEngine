namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// The library proposals of #1468: RegExp.escape, Math.sumPrecise, Uint8Array Base64 and hex, Error.isError, upsert,
/// JSON.parse with source, Iterator.concat and Iterator.zip/zipKeyed, run through the contract.
/// </summary>
public sealed class LibraryProposalTests
{
    private readonly TestHost _host = new();

    private string Run(string script)
    {
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));
        var result = realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    [Fact]
    public void RegExpEscapeMatchesTheTextLiterally()
    {
        var output = Run("""
            console.log(RegExp.escape('1+1=2? a.b'));
            console.log(new RegExp(RegExp.escape('(x)*[y]')).test('a(x)*[y]b'));
            try { RegExp.escape(1); } catch (e) { console.log(e.name); }
            """);
        Assert.Equal("""
            \x31\+1\x3d2\?\x20a\.b
            true
            TypeError
            """, output);
    }

    [Fact]
    public void SumPreciseAddsExactlyAndRoundsOnce()
    {
        var output = Run("""
            console.log(Math.sumPrecise([1e20, 0.1, -1e20]), [1e20, 0.1, -1e20].reduce((a, b) => a + b));
            console.log(Math.sumPrecise([0.1, 0.2]), Object.is(Math.sumPrecise([]), -0), Math.sumPrecise([Infinity, -Infinity]));
            console.log(Math.sumPrecise([1e308, 1e308, -1e308]));
            try { Math.sumPrecise([1, '2']); } catch (e) { console.log(e.name); }
            """);
        Assert.Equal("""
            0.1 0
            0.30000000000000004 true NaN
            1e+308
            TypeError
            """, output);
    }

    [Fact]
    public void Uint8ArrayConvertsToAndFromBase64AndHex()
    {
        var output = Run("""
            var bytes = Uint8Array.fromBase64('SGVsbG8gV29ybGQ=');
            console.log(bytes.length, bytes.toHex(), bytes.toBase64({ omitPadding: true }));
            console.log(new Uint8Array([251, 255]).toBase64({ alphabet: 'base64url' }), Uint8Array.fromHex('cafe').join(','));
            var target = new Uint8Array(4);
            var result = target.setFromBase64('AQID BAUG');
            console.log(result.read, result.written, target.join(','));
            try { Uint8Array.fromBase64('AQ=', { lastChunkHandling: 'strict' }); } catch (e) { console.log(e.name); }
            try { Uint8Array.fromHex('abc'); } catch (e) { console.log(e.name); }
            """);
        Assert.Equal("""
            11 48656c6c6f20576f726c64 SGVsbG8gV29ybGQ
            -_8= 202,254
            4 3 1,2,3,0
            SyntaxError
            SyntaxError
            """, output);
    }

    [Fact]
    public void ErrorIsErrorAndUpsert()
    {
        var output = Run("""
            console.log(Error.isError(new TypeError()), Error.isError({ __proto__: Error.prototype }), Error.isError(1));
            var map = new Map([['a', 1]]);
            var calls = 0;
            console.log(map.getOrInsert('a', 2), map.getOrInsert('b', 3), map.getOrInsertComputed('c', k => { calls++; return k + '!'; }));
            console.log(map.getOrInsertComputed('c', () => { calls++; }), calls, [...map.keys()].join(','));
            var key = {};
            var weak = new WeakMap();
            console.log(weak.getOrInsert(key, 1), weak.getOrInsertComputed(key, () => 2));
            try { weak.getOrInsert(1, 1); } catch (e) { console.log(e.name); }
            """);
        Assert.Equal("""
            true false false
            1 3 c!
            c! 1 a,b,c
            1 1
            TypeError
            """, output);
    }

    [Fact]
    public void JsonParseGivesTheReviverTheSourceText()
    {
        var output = Run("""
            var sources = [];
            JSON.parse('{"a": 1.0, "b": [12345678901234567890, "x"]}', (key, value, context) => {
              sources.push(key + '=' + context.source);
              return value;
            });
            console.log(sources.join(' '));
            var raw = JSON.rawJSON('12345678901234567890');
            console.log(JSON.stringify({ n: raw }), JSON.isRawJSON(raw), JSON.isRawJSON({}), Object.isFrozen(raw));
            try { JSON.rawJSON('{}'); } catch (e) { console.log(e.name); }
            """);
        Assert.Equal("""
            a=1.0 0=12345678901234567890 1="x" b=undefined =undefined
            {"n":12345678901234567890} true false true
            SyntaxError
            """, output);
    }

    [Fact]
    public void IteratorConcatAndZip()
    {
        var output = Run("""
            console.log(Iterator.concat([1, 2], new Set([3]), 'ab'.split('')).toArray().join(','));
            console.log(JSON.stringify(Iterator.zip([[1, 2, 3], ['a', 'b']]).toArray()));
            console.log(JSON.stringify(Iterator.zip([[1, 2, 3], ['a']], { mode: 'longest', padding: [0, 'z'] }).toArray()));
            console.log(JSON.stringify(Iterator.zipKeyed({ x: [1, 2], y: [3, 4] }).toArray()));
            try { Iterator.zip([[1], [1, 2]], { mode: 'strict' }).toArray(); } catch (e) { console.log(e.name); }
            var reads = 0;
            var longer = { [Symbol.iterator]() { return this; }, next() { return { done: false, get value() { reads++; return 0; } }; }, return() { return {}; } };
            try { Iterator.zip([[1], longer], { mode: 'strict' }).toArray(); } catch (e) { console.log(e.name, reads); }
            var closed = [];
            function track(name) {
              return { [Symbol.iterator]() { return this; }, next() { return { value: name, done: false }; }, return() { closed.push(name); return {}; } };
            }
            var zipped = Iterator.zip([track('p'), track('q')]);
            zipped.next();
            zipped.return();
            console.log(closed.join(','));
            """);
        Assert.Equal("""
            1,2,3,a,b
            [[1,"a"],[2,"b"]]
            [[1,"a"],[2,"z"],[3,"z"]]
            [{"x":1,"y":3},{"x":2,"y":4}]
            TypeError
            TypeError 1
            q,p
            """, output);
    }
}
