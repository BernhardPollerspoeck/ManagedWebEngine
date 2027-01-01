namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// Proper tail calls in strict code (#1587): a call in tail position replaces the frame of the function that makes it, so a
/// recursion far deeper than the recursion limit runs; a call elsewhere still counts against the limit, and the frames of
/// Error.prototype.stack and of the debugger are the ones that remain.
/// </summary>
public sealed class TailCallTests
{
    private readonly TestHost _host = new();

    // Far below the 100000 calls of the scripts: a tail call that took a frame would stop at the limit. No time limit: the
    // scripts' 100000 calls (the for-in line's with a key list per call) ran past the default 5 s on a busy machine; the
    // statement limit, a count of the realm's own, stops a runaway script instead, the same on every machine.
    private IScriptRealm Realm(IScriptDebugHost? debugger = null) => new ILScriptEngine().CreateRealm(
        new ScriptRealmOptions("https://site.test/", _host)
        {
            Limits = new ScriptLimits { MaxRecursionDepth = 100, Timeout = null, MaxStatements = 1_000_000 },
            Debugger = debugger,
        });

    [Theory]
    [InlineData("return f(n - 1);")]
    [InlineData("return (f(n - 1));")]
    [InlineData("return true ? f(n - 1) : 0;")]
    [InlineData("return false ? 0 : f(n - 1);")]
    [InlineData("return n && f(n - 1);")]
    [InlineData("return null || f(n - 1);")]
    [InlineData("return null ?? f(n - 1);")]
    [InlineData("return 0, f(n - 1);")]
    [InlineData("return o.f(n - 1);")]
    [InlineData("return o['f'](n - 1);")]
    [InlineData("return f.call(null, n - 1);")]
    [InlineData("return t`${n - 1}`;")]
    [InlineData("{ label: if (n) { switch (n) { case 1: default: return f(n - 1); } } }")]
    [InlineData("for (let i = 0; ;) { while (true) { return f(n - 1); } }")]
    [InlineData("for (const k in { a: 1 }) { return f(n - 1); }")]
    [InlineData("try { throw 1; } catch (e) { return f(n - 1); }")]
    [InlineData("try { } finally { return f(n - 1); }")]
    [InlineData("try { } catch (e) { } finally { try { } finally { return f(n - 1); } }")]
    [InlineData("return g(n);")]
    [InlineData("return arrow(n);")]
    public void ACallInTailPositionOfStrictCodeTakesNoFrame(string tail)
    {
        // f recurses 100000 times through the tail position under test (f.call goes through a built-in, which takes a frame:
        // it is a tail call only of f itself, so that line runs only 50 deep); g and arrow recurse mutually with f.
        var depth = tail.Contains(".call", StringComparison.Ordinal) ? 50 : 100000;
        var result = Realm().Evaluate(new ScriptSource(
            "'use strict';\n"
            + "var calls = 0;\n"
            + "var o = { f };\n"
            + "function t(strings, n) { return f(n); }\n"
            + "function g(n) { return f(n - 1); }\n"
            + "var arrow = n => n === 0 ? f(0) : f(n - 1);\n"
            + "function f(n) {\n"
            + "  calls++;\n"
            + "  if (n === 0) { return 'done'; }\n"
            + $"  {tail}\n"
            + "}\n"
            + $"console.log(f({depth}), calls > {depth});", "https://site.test/app.js"));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("done true", _host.Lines.Single());
    }

    [Theory]
    // Sloppy code has no proper tail calls.
    [InlineData("", "return f(n - 1);")]
    // Not in tail position: the result is used, a finally or a for-of's iterator close runs after the call, a try block.
    [InlineData("'use strict';", "return 1 + f(n - 1);")]
    [InlineData("'use strict';", "f(n - 1); return;")]
    [InlineData("'use strict';", "try { return f(n - 1); } finally { }")]
    [InlineData("'use strict';", "try { return f(n - 1); } catch (e) { throw e; }")]
    [InlineData("'use strict';", "try { throw 1; } catch (e) { return f(n - 1); } finally { }")]
    [InlineData("'use strict';", "for (const x of [1]) { return f(n - 1); }")]
    [InlineData("'use strict';", "return new f(n - 1);")]
    [InlineData("'use strict';", "return f?.(n - 1);")]
    public void AnyOtherCallStillCountsAgainstTheRecursionLimit(string directive, string call)
    {
        var result = Realm().Evaluate(new ScriptSource(
            $"{directive}\nfunction f(n) {{\n  if (n === 0) {{ return 'done'; }}\n  {call}\n}}\nf(100000);", "https://site.test/app.js"));

        Assert.Equal("RangeError", result.Error?.Name);
        Assert.Contains("Maximum call stack size exceeded", result.Error!.Message);
    }

    [Fact]
    public void ATailCallKeepsTheOrderAndTheThisOfTheCallee()
    {
        var result = Realm().Evaluate(new ScriptSource(
            "'use strict';\n"
            + "var log = [];\n"
            + "var sloppyThis = new Function('return this === globalThis;');\n"
            + "function callsSloppy() { return sloppyThis(); }\n"
            + "function target() { log.push('target'); return 'value'; }\n"
            + "function withFinally() { try { return target(); } finally { log.push('finally'); } }\n"
            + "function inFinally() { try { log.push('try'); } finally { return target(); } }\n"
            + "function Made() { return make(); }\n"
            + "function make() { return { made: true }; }\n"
            + "function Primitive() { return one(); }\n"
            + "function one() { return 1; }\n"
            + "class C { constructor() { return make(); } }\n"
            + "class D { m(n) { return n ? this.m(n - 1) : this instanceof D; } }\n"
            + "async function later() { return 'async'; }\n"
            + "function callsAsync() { return later(); }\n"
            + "function* gen() { yield 'gen'; }\n"
            + "function callsGenerator() { return gen(); }\n"
            + "function callsClass() { return C(); }\n"
            + "console.log(withFinally(), inFinally(), log.join());\n"
            + "console.log(callsSloppy(), new Made().made, new Primitive() instanceof Primitive, new C().made, new (class extends C {})().made);\n"
            + "console.log(new D().m(100000), callsAsync() instanceof Promise, callsGenerator().next().value);\n"
            + "try { callsClass(); } catch (e) { console.log(e.constructor.name); }", "https://site.test/app.js"));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(
            [
                // Not a tail call: the callee runs before the finally block. In the finally block it is one.
                "value value target,finally,try,target",
                "true true true true true",
                "true true gen",
                "TypeError",
            ],
            _host.Lines);
    }

    [Fact]
    public void TheFramesOfErrorStackAndTheDebuggerAreTheOnesThatRemain()
    {
        var debugHost = new FrameRecordingDebugHost();
        var realm = Realm(debugHost);

        var result = realm.Evaluate(new ScriptSource(
            "'use strict';\n"
            + "function down(n) {\n"
            + "  if (n === 0) { debugger; return new Error('e').stack; }\n"
            + "  return down(n - 1);\n"
            + "}\n"
            + "function start() { return down(100000); }\n"
            + "var stack = start();\n"
            + "console.log(stack);", "https://site.test/app.js"));

        Assert.True(result.Succeeded, result.Error?.Message);
        // start's frame went to down by its tail call, and each of down's frames to the next down.
        Assert.Equal(["down", string.Empty], debugHost.Frames.Single());
        // With sequence points a frame is where its statement starts.
        Assert.Equal("Error: e\n    at down (https://site.test/app.js:3:35)\n    at https://site.test/app.js:7:13", _host.Lines.Single());
        // The debugger's frames are all gone once the script ended.
        Assert.True(realm.Evaluate(new ScriptSource("'use strict'; (function f() { debugger; })();", "https://site.test/next.js")).Succeeded);
        Assert.Equal(["f", string.Empty], debugHost.Frames[1]);
    }

    [Fact]
    public void AClassFieldInitializerIsNoTailPosition()
    {
        // The initializer keeps its frame (an anonymous one at its line) below the frame of the function it calls.
        var result = Realm().Evaluate(new ScriptSource(
            "'use strict';\n"
            + "function inner() { return new Error('e').stack; }\n"
            + "class K {\n  x = inner();\n}\n"
            + "console.log(new K().x);", "https://site.test/app.js"));

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("Error: e\n    at inner (https://site.test/app.js:2:27)\n    at https://site.test/app.js:4:7\n    at K (https://site.test/app.js:1:1)\n    at https://site.test/app.js:6:13",
            _host.Lines.Single());
    }

    private sealed class FrameRecordingDebugHost : IScriptDebugHost
    {
        public List<string[]> Frames { get; } = [];

        public void ScriptParsed(ScriptInfo script)
        {
        }

        public ScriptResumeAction Paused(IScriptPause pause)
        {
            Frames.Add([.. pause.CallFrames.Select(frame => frame.FunctionName)]);
            return ScriptResumeAction.Resume;
        }
    }
}
