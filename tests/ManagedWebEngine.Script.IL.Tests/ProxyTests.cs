namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>Proxy and Reflect (#1415): the traps the language and the built-ins hit, in spec order, and the invariant checks.</summary>
public sealed class ProxyTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public ProxyTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    private string Run(string script)
    {
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    private string? ErrorName(string script) => _realm.Evaluate(new ScriptSource(script, "error.js")).Error?.Name;

    /// <summary>A proxy over { a: 1, b: 2 } whose every trap logs its name (and the key) and forwards to Reflect.</summary>
    private const string Logging = """
        var log = [];
        var handler = {};
        ['get', 'set', 'has', 'deleteProperty', 'ownKeys', 'getOwnPropertyDescriptor', 'defineProperty', 'getPrototypeOf',
          'setPrototypeOf', 'isExtensible', 'preventExtensions'].forEach(function (name) {
          handler[name] = function (target, key) {
            log.push(typeof key === 'string' && name !== 'setPrototypeOf' ? name + ':' + key : name);
            return Reflect[name].apply(null, arguments);
          };
        });
        var p = new Proxy({ a: 1, b: 2 }, handler);
        function take() { var result = log.join(); log = []; return result; }
        """;

    [Fact]
    public void ALoggingProxyObservesTheBuiltInsInSpecOrder()
    {
        var output = Run(Logging + """
            Object.keys(p); console.log(take());
            JSON.stringify(p); console.log(take());
            var { a, ...rest } = p; console.log(take(), a, JSON.stringify(rest));
            var copy = { ...p }; console.log(take(), JSON.stringify(copy));
            var seen = []; for (var k in p) { seen.push(k); } console.log(take(), seen.join());
            p.c = 3; console.log(take());
            delete p.c; var has = 'c' in p; console.log(take(), has);
            """);
        Assert.Equal(
            """
            ownKeys,getOwnPropertyDescriptor:a,getOwnPropertyDescriptor:b
            get:toJSON,ownKeys,getOwnPropertyDescriptor:a,getOwnPropertyDescriptor:b,get:a,get:b
            get:a,ownKeys,getOwnPropertyDescriptor:b,get:b 1 {"b":2}
            ownKeys,getOwnPropertyDescriptor:a,get:a,getOwnPropertyDescriptor:b,get:b {"a":1,"b":2}
            ownKeys,getOwnPropertyDescriptor:a,getOwnPropertyDescriptor:b,getPrototypeOf a,b
            set:c,getOwnPropertyDescriptor:c,defineProperty:c
            deleteProperty:c,has:c false
            """.ReplaceLineEndings("\n"),
            output);
    }

    [Fact]
    public void CallableRevocableAndReflect()
    {
        var output = Run("""
            var f = new Proxy(function (x) { return x * 2; }, { apply: function (t, self, args) { return t(args[0]) + 1; } });
            class Base { constructor(v) { this.v = v; } }
            var C = new Proxy(Base, { construct: function (t, args, nt) { return Reflect.construct(t, [args[0] * 10], nt); } });
            var r = Proxy.revocable({}, {});
            r.revoke();
            var revoked;
            try { r.proxy.x; } catch (e) { revoked = e instanceof TypeError; }
            console.log(f(3), typeof f, typeof new Proxy({}, {}), new C(4).v, new C(1) instanceof Base, revoked,
              Reflect.ownKeys({ b: 1, a: 2, 1: 0 }).join(), Reflect.has({ x: 1 }, 'x'), Reflect.getPrototypeOf([]) === Array.prototype,
              Reflect.defineProperty(Object.freeze({}), 'x', { value: 1 }), Reflect.set({}, 'y', 2), Array.isArray(new Proxy([], {})),
              Object.prototype.toString.call(Reflect), Reflect.setPrototypeOf(Object.prototype, {}));
            """);
        Assert.Equal("7 function object 40 true true 1,b,a true true false true true [object Reflect] false", output);
        Assert.Equal("TypeError", ErrorName("Proxy({}, {});"));
        Assert.Equal("TypeError", ErrorName("new Proxy(1, {});"));
        Assert.Equal("TypeError", ErrorName("new (new Proxy(() => 0, {}))();"));
    }

    [Fact]
    public void SuperAndBindGoThroughTheInternalMethods()
    {
        var output = Run("""
            var log = [];
            var base = new Proxy({ x: 1 }, {
              get: function (t, k, r) { log.push('get:' + String(k)); return Reflect.get(t, k, r); },
              set: function (t, k, v, r) { log.push('set:' + String(k)); return Reflect.set(t, k, v, r); },
            });
            var o = { read() { return super.x; }, write() { super.y = 2; return this.y; } };
            Object.setPrototypeOf(o, base);
            var read = o.read(), written = o.write();
            class A { static s() { return 'static'; } }
            class B extends new Proxy(A, { get: function (t, k, r) { log.push('static:' + String(k)); return Reflect.get(t, k, r); } }) {
              static t() { return super.s(); }
            }
            var fromStatic = B.t();
            var bound = new Proxy(function () { return this; }, {
              getPrototypeOf: function (t) { log.push('getPrototypeOf'); return Function.prototype; },
            }).bind(7);
            console.log(read, written, Object.prototype.hasOwnProperty.call(o, 'y'), fromStatic, typeof bound.call, Object.getPrototypeOf(bound) === Function.prototype,
              log.join());
            """);
        Assert.Equal("1 2 true static function true get:x,set:y,static:prototype,static:s,getPrototypeOf", output);
        Assert.Equal("RangeError", ErrorName("Reflect.apply(function () {}, null, { length: 2 ** 32 });"));
    }

    [Theory]
    [InlineData("var t = {}; Object.defineProperty(t, 'x', { value: 1 }); new Proxy(t, { get: function () { return 2; } }).x;")]
    [InlineData("var t = {}; Object.defineProperty(t, 'x', { value: 1 }); 'x' in new Proxy(t, { has: function () { return false; } });")]
    [InlineData("var t = {}; Object.defineProperty(t, 'x', { value: 1, configurable: false }); delete new Proxy(t, { deleteProperty: function () { return true; } }).x;")]
    [InlineData("Object.keys(new Proxy(Object.preventExtensions({ a: 1 }), { ownKeys: function () { return []; } }));")]
    [InlineData("Object.keys(new Proxy({}, { ownKeys: function () { return ['a', 'a']; } }));")]
    [InlineData("Object.isExtensible(new Proxy({}, { isExtensible: function () { return false; } }));")]
    [InlineData("Object.preventExtensions(new Proxy({}, { preventExtensions: function () { return true; } }));")]
    [InlineData("Object.getPrototypeOf(new Proxy(Object.preventExtensions({}), { getPrototypeOf: function () { return Array.prototype; } }));")]
    [InlineData("Object.getOwnPropertyDescriptor(new Proxy({}, { getOwnPropertyDescriptor: function () { return { value: 1, configurable: false }; } }), 'x');")]
    [InlineData("Object.defineProperty(new Proxy(Object.preventExtensions({}), { defineProperty: function () { return true; } }), 'x', { value: 1 });")]
    [InlineData("new (new Proxy(function () {}, { construct: function () { return 1; } }))();")]
    public void InvariantViolationsThrowTypeError(string script) => Assert.Equal("TypeError", ErrorName(script));
}
