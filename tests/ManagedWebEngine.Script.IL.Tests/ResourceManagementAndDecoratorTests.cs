namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// Explicit resource management (using, await using, DisposableStack, AsyncDisposableStack, SuppressedError) and
/// decorators with auto-accessors (#1470).
/// </summary>
public sealed class ResourceManagementAndDecoratorTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public ResourceManagementAndDecoratorTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    /// <summary>Runs the script, then the host's event loop; the console lines.</summary>
    private string Run(string script)
    {
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        _host.RunEventLoop(_realm);
        return string.Join("\n", _host.Lines);
    }

    [Fact]
    public void UsingDisposesInReverseOrderOnEveryExitOfTheBlock()
    {
        var output = Run("""
            var log = [];
            function res(name) { return { [Symbol.dispose]() { log.push('dispose ' + name); } }; }
            function f() {
              using a = res('a'), b = res('b');
              using c = null;
              log.push('body');
              return 'returned';
            }
            log.push(f());
            for (using x of [res('x1'), res('x2')]) { log.push('iteration'); }
            outer: { using y = res('y'); break outer; }
            console.log(log.join(', '));
            """);
        Assert.Equal("body, dispose b, dispose a, returned, iteration, dispose x1, iteration, dispose x2, dispose y", output);
    }

    [Fact]
    public void DisposalErrorsBecomeSuppressedErrorsAndBadValuesThrowTypeErrors()
    {
        var output = Run("""
            function thrower(e) { return { [Symbol.dispose]() { throw e; } }; }
            try {
              { using a = thrower('first'), b = thrower('second'); throw 'body'; }
            } catch (e) {
              console.log(e instanceof SuppressedError, e.error, e.suppressed instanceof SuppressedError, e.suppressed.error, e.suppressed.suppressed);
            }
            try { { using bad = {}; } } catch (e) { console.log(e instanceof TypeError); }
            try { { using bad = 1; } } catch (e) { console.log(e instanceof TypeError); }
            var s = new SuppressedError('e', 's', 'msg');
            console.log(s.name, s.message, s.error, s.suppressed, Object.prototype.hasOwnProperty.call(s, 'message'), SuppressedError.length);
            """);
        Assert.Equal("true first true second body\ntrue\ntrue\nSuppressedError msg e s true 3", output);
    }

    [Fact]
    public void AwaitUsingAwaitsEachDisposalAndFallsBackToSymbolDispose()
    {
        var output = Run("""
            var log = [];
            async function f() {
              {
                await using a = { async [Symbol.asyncDispose]() { await null; log.push('async a'); } };
                await using b = { [Symbol.dispose]() { log.push('sync b'); } };
                await using c = null;
                log.push('body');
              }
              log.push('after block');
            }
            f().then(() => console.log(log.join(', ')));
            """);
        Assert.Equal("body, sync b, async a, after block", output);
    }

    [Fact]
    public void DisposableStacksUseAdoptDeferMoveAndDispose()
    {
        var output = Run("""
            var log = [];
            var stack = new DisposableStack();
            stack.use({ [Symbol.dispose]() { log.push('use'); } });
            console.log(stack.adopt(5, v => log.push('adopt ' + v)));
            stack.defer(() => log.push('defer'));
            var moved = stack.move();
            console.log(stack.disposed, moved.disposed);
            try { stack.use(null); } catch (e) { console.log(e instanceof ReferenceError); }
            moved[Symbol.dispose]();
            moved.dispose();
            console.log(log.join(', '), moved.disposed, Object.prototype.toString.call(moved));
            try { DisposableStack(); } catch (e) { console.log(e instanceof TypeError); }
            var asyncStack = new AsyncDisposableStack();
            asyncStack.defer(async () => { await null; log.push('async defer'); });
            asyncStack.use({ [Symbol.dispose]() { log.push('async use'); } });
            asyncStack.disposeAsync().then(() => console.log(log.slice(3).join(', '), asyncStack.disposed));
            """);
        Assert.Equal("5\ntrue false\ntrue\ndefer, adopt 5, use true [object DisposableStack]\ntrue\nasync use, async defer true", output);
    }

    [Fact]
    public void IteratorsDisposeThroughTheirReturnMethod()
    {
        var output = Run("""
            var log = [];
            function* g() { try { yield 1; yield 2; } finally { log.push('closed'); } }
            var it = g();
            it.next();
            it[Symbol.dispose]();
            console.log(log.join(), it.next().done, typeof Symbol.dispose, typeof Symbol.asyncDispose, Symbol.dispose.description);
            """);
        Assert.Equal("closed true symbol symbol Symbol.dispose", output);
    }

    [Fact]
    public void DecoratorsReplaceMethodsAccessorsFieldsAndClasses()
    {
        var output = Run("""
            var log = [];
            function logged(value, context) {
              log.push(context.kind + ' ' + String(context.name) + (context.static ? ' static' : '') + (context.private ? ' private' : ''));
              context.addInitializer(function () { log.push('init ' + context.name); });
              if (context.kind === 'method') return function (...args) { return 'decorated ' + value.apply(this, args); };
              if (context.kind === 'field') return initial => initial * 10;
              if (context.kind === 'accessor') return { get() { return value.get.call(this) + 1; }, init: v => v * 2 };
              if (context.kind === 'getter') return function () { return value.call(this) + '!'; };
            }
            function tagged(value, context) {
              log.push(context.kind + ' ' + context.name);
              return class extends value { tag() { return 'tagged'; } };
            }
            @tagged
            class C {
              @logged method() { return 'method'; }
              @logged static run() { return 'static'; }
              @logged field = 4;
              @logged accessor count = 5;
              @logged get name() { return 'name'; }
              @logged #hidden() { return 'hidden'; }
              callHidden() { return this.#hidden(); }
            }
            var c = new C();
            console.log(c.method(), C.run(), c.field, c.count, c.name, c.callHidden(), c.tag());
            c.count = 1;
            console.log(c.count);
            console.log(log.join(', '));
            """);
        Assert.Equal(
            "decorated method decorated static 40 11 name! decorated hidden tagged\n2\n" +
            "method run static, method method, accessor count, getter name, method #hidden private, field field, class C, " +
            "init run, init method, init count, init name, init #hidden, init field",
            output);
    }

    [Fact]
    public void AutoAccessorsAreAGetterAndSetterOverPrivateStorage()
    {
        var output = Run("""
            class C {
              accessor x = 1;
              static accessor #y = 'y';
              static readY() { return C.#y; }
              accessor
              z;
            }
            var c = new C();
            var desc = Object.getOwnPropertyDescriptor(C.prototype, 'x');
            c.x = 2;
            console.log(typeof desc.get, typeof desc.set, desc.get.name, c.x, Object.keys(c).join(), C.readY(), 'accessor' in c, 'z' in c);
            """);
        Assert.Equal("function function get x 2 accessor,z y true true", output);
    }
}
