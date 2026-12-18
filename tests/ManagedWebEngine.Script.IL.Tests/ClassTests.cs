namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>Classes (#1407): declarations and expressions, fields, private names, static blocks, super, new.target.</summary>
public sealed class ClassTests
{
    private readonly TestHost _host = new();
    private readonly IScriptRealm _realm;

    public ClassTests() => _realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));

    private string Run(string script)
    {
        var result = _realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    private ScriptError Fail(string script) =>
        _realm.Evaluate(new ScriptSource(script, "fail.js")).Error ?? throw new Xunit.Sdk.XunitException("The script did not fail: " + script);

    [Fact]
    public void DeclarationsExpressionsMethodsAccessorsAndStatics()
    {
        var output = Run("""
            class Point {
              constructor(x, y) { this.x = x; this.y = y; }
              sum() { return this.x + this.y; }
              get both() { return this.x + ',' + this.y; }
              set both(v) { this.x = v; this.y = v; }
              static origin() { return new Point(0, 0); }
              static get kind() { return 'point'; }
              ['comp' + 'uted']() { return 'c'; }
              2() { return 'two'; }
            }
            var p = new Point(1, 2);
            var before = p.sum() + ' ' + p.both;
            p.both = 7;
            var Anon = class {};
            var Named = class Inner { who() { return Inner.name; } };
            var desc = Object.getOwnPropertyDescriptor(Point.prototype, 'sum');
            console.log(before, p.both, Point.origin().sum(), Point.kind, p.computed(), p[2](), typeof Point, Point.name, Point.length,
              Anon.name, new Named().who(), Named.name, desc.enumerable, desc.writable, Object.keys(Point.prototype).length,
              p instanceof Point, Point.prototype.constructor === Point, Object.getOwnPropertyDescriptor(Point, 'prototype').writable);
            """);
        Assert.Equal("3 1,2 7,7 0 point c two function Point 2 Anon Inner Inner false true 0 true true false", output);
    }

    [Fact]
    public void PublicAndPrivateFieldsMethodsAccessorsAndStaticBlocks()
    {
        var output = Run("""
            var log = [];
            class Counter {
              count = 1;
              #secret = 41;
              static instances = 0;
              static #registry = [];
              ['dyn' + 1] = 'd';
              arrow = () => this.count;
              named = function () {};
              static { Counter.instances = 10; log.push('static block ' + this.instances); }
              constructor() { Counter.instances++; Counter.#registry.push(this); }
              #bump() { return ++this.#secret; }
              get #doubled() { return this.#secret * 2; }
              set #doubled(v) { this.#secret = v / 2; }
              reveal() { return this.#bump() + ':' + this.#doubled; }
              setDoubled(v) { this.#doubled = v; return this.#secret; }
              compound() { this.#secret += 8; this.#secret++; return this.#secret; }
              static has(o) { return #secret in o; }
              static count() { return Counter.#registry.length; }
              static #hidden() { return 'hidden'; }
              static callHidden() { return Counter.#hidden(); }
            }
            var c = new Counter();
            new Counter();
            console.log(log.join(), c.count, c.dyn1, c.arrow(), c.named.name, c.reveal(), c.setDoubled(100), c.compound(), Counter.has(c), Counter.has({}),
              Counter.instances, Counter.count(), Counter.callHidden(), Object.keys(c).join('|'));
            """);
        Assert.Equal("static block 10 1 d 1 named 42:84 50 59 true false 12 2 hidden count|dyn1|arrow|named", output);
    }

    [Fact]
    public void ExtendsSuperAndNewTarget()
    {
        var output = Run("""
            class Animal {
              constructor(name) { this.name = name; this.made = new.target.name; }
              speak() { return this.name + ' makes a sound'; }
              static create(name) { return new this(name); }
              get kind() { return 'animal'; }
            }
            class Dog extends Animal {
              legs = 4;
              constructor(name) { super(name + '!'); this.after = this.legs; }
              speak() { return super.speak() + ' (woof)'; }
              get kind() { return 'dog/' + super.kind; }
              static create(name) { return super.create(name); }
            }
            class Puppy extends Dog {}
            function F() { return new.target === F; }
            var d = new Dog('Rex');
            var p = Puppy.create('Bit');
            var obj = { greet() { return 'hi from ' + super.greet(); } };
            Object.setPrototypeOf(obj, { greet() { return 'proto'; } });
            class N extends null { constructor() { return Object.create(N.prototype); } }
            console.log(d.speak(), d.kind, d.made, d.after, p.name, p.made, p.legs, p instanceof Animal, F(), new F() instanceof F,
              obj.greet(), Object.getPrototypeOf(Dog) === Animal, Object.getPrototypeOf(N.prototype), new N() instanceof N);
            """);
        Assert.Equal("Rex! makes a sound (woof) dog/animal Dog 4 Bit! Puppy 4 true false true hi from proto true null true", output);
        // The fields of a derived class run after super() bound this, so an arrow made before super() sees it there.
        Assert.EndsWith("true", Run("""
            var probe;
            class Base {}
            class Derived extends Base { seen = probe(); constructor() { probe = () => this; super(); } }
            var d2 = new Derived();
            console.log(d2.seen === d2);
            """));
    }

    [Fact]
    public void SubclassingBuiltIns()
    {
        var output = Run("""
            class MyError extends Error {
              constructor(message) { super(message); this.name = 'MyError'; }
            }
            class Stack extends Array {
              peek() { return this[this.length - 1]; }
            }
            class Bag extends Object {}
            var e = new MyError('broken');
            var s = new Stack();
            s.push(1, 2, 3);
            s[5] = 6;
            var short = s.length;
            s.length = 1;
            console.log(e instanceof MyError, e instanceof Error, e.message, String(e), e.stack.split('\n')[0],
              Object.prototype.toString.call(e), Array.isArray(s), short, s.length, s.peek(), s instanceof Stack, new Bag() instanceof Bag);
            """);
        Assert.Equal("true true broken MyError: broken MyError: broken [object Error] true 6 1 1 true true", output);
    }

    [Fact]
    public void FunctionToStringOfClassesAndFunctions()
    {
        var output = Run("""
            class A { m() { return 1; } static /* c */ s() {} static get g() { return 1; } static #p() {} static p() { return A.#p; } }
            function f(a, b) { return a; }
            console.log(A.toString(), '|', f.toString(), '|', A.prototype.m.toString(), '|', A.s.toString(), '|',
              Object.getOwnPropertyDescriptor(A, 'g').get.toString(), '|', A.p().toString());
            """);
        Assert.Equal("class A { m() { return 1; } static /* c */ s() {} static get g() { return 1; } static #p() {} static p() { return A.#p; } } | "
            + "function f(a, b) { return a; } | m() { return 1; } | s() {} | get g() { return 1; } | #p() {}", output);
    }

    [Fact]
    public void ErrorStackIsMadeWhenFirstRead()
    {
        var output = Run("""
            class MyError extends Error { constructor(m) { super(m); this.name = 'MyError'; } }
            var e = new MyError('broken');
            e.message = 'changed';
            var first = e.stack.split('\n')[0];
            e.message = 'later';
            var plain = new TypeError('t');
            var thrown; try { null.x; } catch (x) { thrown = x; }
            console.log(first, '|', e.stack.split('\n')[0], '|', plain.stack.split('\n')[0], '|', thrown.stack.split('\n')[0].slice(0, 9),
              '|', Object.getOwnPropertyNames(new Error('m')).join());
            """);
        Assert.Equal("MyError: changed | MyError: changed | TypeError: t | TypeError | stack,message", output);
    }

    [Fact]
    public void TheFunctionConstructorAndExtendsFunction()
    {
        var output = Run("""
            var add = new Function('a', 'b', 'return a + b;');
            var called = Function('return 7')();
            class Fn extends Function { describe() { return 'fn ' + this.name; } }
            var made = new Fn('x', 'return x * 2;');
            console.log(add(2, 3), called, add.toString().split('\n').join(' '), made(21), made instanceof Fn, made instanceof Function, made.describe());
            """);
        Assert.Equal("5 7 function anonymous(a,b ) { return a + b; } 42 true true fn anonymous", output);
        Assert.Equal("SyntaxError", Fail("Function('}, function () {');").Name);
        // A syntax error in the body is a SyntaxError of the Function constructor that a catch sees.
        Assert.Equal("SyntaxError", Fail("try { new Function('var = 1;'); } catch (e) { throw e; }").Name);
    }

    [Fact]
    public void IndirectEvalRunsInTheGlobalScope()
    {
        var output = Run("""
            var geval = eval;
            var value = geval('var fromEval = 1; let local = 2; fromEval + local');
            function f() { var fromEval = 'shadow'; return (0, eval)('fromEval'); }
            console.log(value, fromEval, typeof local, f(), geval(5), (0, eval)('"use strict"; var strictVar = 1; strictVar'), typeof strictVar);
            """);
        Assert.Equal("3 1 undefined 1 5 1 undefined", output);
        Assert.Equal("SyntaxError", Fail("(0, eval)('super.x');").Name);
        // The host may refuse to compile strings (a Content Security Policy without 'unsafe-eval').
        _host.StringCompilationRefusal = "Refused to evaluate a string as JavaScript";
        Assert.Equal("EvalError: Refused to evaluate a string as JavaScript", Fail("(0, eval)('1');").Message);
        Assert.Equal("EvalError", Fail("new Function('return 1');").Name);
        _host.StringCompilationRefusal = null;
        // Function declarations are checked before any is made; eval's globals can be deleted.
        Assert.Equal("1 undefined true", Run("""
            var made; try { (0, eval)('function before() {} function NaN() {}'); } catch (e) { made = e instanceof TypeError ? 1 : 0; }
            (0, eval)('var deletable = 1;');
            console.log(made, typeof before, delete globalThis.deletable);
            """).Split('\n')[^1]);
    }

    [Theory]
    [InlineData("class A {} A();", "TypeError", "Class constructor A cannot be invoked without 'new'")]
    [InlineData("class A extends Object { constructor() { this.x = 1; super(); } } new A();", "ReferenceError", "Must call super constructor in derived class")]
    [InlineData("class A extends Object { constructor() { } } new A();", "ReferenceError", "Must call super constructor in derived class")]
    [InlineData("class A extends Object { constructor() { super(); super(); } } new A();", "ReferenceError", "Super constructor may only be called once")]
    [InlineData("class A extends Object { constructor() { super(); return 1; } } new A();", "TypeError", "Derived constructors may only return object or undefined")]
    [InlineData("class A { #x = 1; static get(o) { return o.#x; } } A.get({});", "TypeError", "Cannot read private member #x from an object whose class did not declare it")]
    [InlineData("class A { #x = 1; static set(o) { o.#x = 2; } } A.set({});", "TypeError", "Cannot write private member #x to an object whose class did not declare it")]
    [InlineData("class A { #m() {} static set(o) { o.#m = 2; } } A.set(new A());", "TypeError", "Private method '#m' is not writable")]
    [InlineData("class A { get #g() { return 1; } static set(o) { o.#g = 2; } } A.set(new A());", "TypeError", "'#g' was defined without a setter")]
    [InlineData("class A { #x; static has(o) { return #x in o; } } A.has(1);", "TypeError", "Cannot use 'in' operator to search for '#x' in 1")]
    [InlineData("class B { constructor(o) { return o; } } class A extends B { #x = 1; } var o = {}; new A(o); new A(o);", "TypeError", "Cannot initialize #x twice on the same object")]
    [InlineData("class A extends 5 {}", "TypeError", "Class extends value 5 is not a constructor or null")]
    [InlineData("class A extends null { constructor() { super(); } } new A();", "TypeError", "Super constructor null of A is not a constructor")]
    [InlineData("class C extends null { m() { return super.x; } } C.prototype.m();", "TypeError", "Cannot read properties of null (reading 'x')")]
    [InlineData("class B { constructor(o) { return o; } } class A extends B { #x; } new A(Object.preventExtensions({}));", "TypeError", "Cannot define private field #x on a non-extensible object")]
    [InlineData("new C(); class C {}", "ReferenceError", "Cannot access 'C' before initialization")]
    [InlineData("class C extends C {}", "ReferenceError", "Cannot access 'C' before initialization")]
    [InlineData("class C { static m() { undeclared = 1; } } C.m();", "ReferenceError", "undeclared is not defined")]
    public void Errors(string script, string name, string message)
    {
        var error = Fail(script);
        Assert.Equal(name, error.Name);
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void DuplicatePrivateNamesAreASyntaxError()
    {
        var error = Fail("class A { #x; #x; }");
        Assert.Equal(ScriptErrorKind.Syntax, error.Kind);
        Assert.Equal("SyntaxError", error.Name);
    }
}
