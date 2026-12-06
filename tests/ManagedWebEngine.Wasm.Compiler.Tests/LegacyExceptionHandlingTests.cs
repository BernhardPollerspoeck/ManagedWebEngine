using ManagedWebEngine.Wasm.Text;

namespace ManagedWebEngine.Wasm.Compiler.Tests;

/// <summary>
/// The legacy exception handling (try, catch, catch_all, delegate, rethrow) as toolchains such as Emscripten with
/// -fwasm-exceptions emit it: catching by tag and with catch_all, delegate, rethrow, exceptions crossing to and from the
/// host (the JS API's WebAssembly.Exception is a <see cref="WasmTagException"/>), traps and interrupts passing every try,
/// and the legacy form next to try_table in one module.
/// </summary>
public sealed class LegacyExceptionHandlingTests
{
    private readonly WasmCompilerEngine _engine = new();

    private IWasmInstance Instantiate(string wat, Func<WasmImportDescriptor, IWasmExtern?>? imports = null) =>
        _engine.Instantiate(_engine.Compile(WatParser.ParseToBinary(wat)), i => imports?.Invoke(i));

    private static WasmValue[] Call(IWasmInstance instance, string name, params WasmValue[] arguments) =>
        ((IWasmFunction)instance.Exports[name]).Invoke(arguments);

    [Fact]
    public void Catch_by_tag_receives_the_values_and_catch_all_catches_any_tag()
    {
        var instance = Instantiate("""
            (module
              (tag $pair (param i32 f64))
              (tag $other (param i64))
              (func (export "pair") (param i32) (result f64) (local $f f64)
                (try (result f64)
                  (do (local.get 0) (f64.const 2.5) (throw $pair))
                  (catch $other (drop) (f64.const -1))
                  (catch $pair (local.set $f) (f64.convert_i32_s) (local.get $f) (f64.add))))
              (func (export "all") (param i32) (result i32)
                (try (result i32)
                  (do
                    (if (local.get 0) (then (i64.const 7) (throw $other)))
                    (i32.const 1))
                  (catch $pair (drop) (drop) (i32.const 2))
                  (catch_all (i32.const 3)))))
            """);

        Assert.Equal(42.5, Call(instance, "pair", WasmValue.I32(40)).Single().AsF64());
        Assert.Equal(1, Call(instance, "all", WasmValue.I32(0)).Single().AsI32());
        Assert.Equal(3, Call(instance, "all", WasmValue.I32(1)).Single().AsI32());
    }

    [Fact]
    public void Delegate_hands_the_exception_to_an_outer_try_or_to_the_caller()
    {
        var instance = Instantiate("""
            (module
              (tag $e (export "e"))
              (func (export "to-outer-try") (result i32)
                (try $outer (result i32)
                  (do
                    (try (result i32)
                      (do
                        (try (result i32)
                          (do (try (do (throw $e)) (delegate $outer)) (i32.const 0))
                          ;; skipped: the delegate goes past this try to $outer.
                          (catch_all (i32.const 1))))
                      (catch_all (i32.const 2))))
                  (catch $e (i32.const 3))))
              (func (export "to-block") (result i32)
                (try (result i32)
                  (do
                    (block $b
                      (try (do (try (do (throw $e)) (delegate $b))) (catch_all (unreachable))))
                    (i32.const 0))
                  (catch_all (i32.const 4))))
              (func (export "to-caller") (result i32)
                (try (result i32)
                  (do (try (do (throw $e)) (delegate 1)) (i32.const 0))
                  (catch_all (i32.const 5)))))
            """);

        Assert.Equal(3, Call(instance, "to-outer-try").Single().AsI32());
        Assert.Equal(4, Call(instance, "to-block").Single().AsI32());
        var thrown = Assert.Throws<WasmTagException>(() => Call(instance, "to-caller"));
        Assert.Same(instance.Exports["e"], thrown.Tag);
    }

    [Fact]
    public void Rethrow_from_catch_and_catch_all_throws_the_caught_exception_object_again()
    {
        var tag = _engine.CreateTag(new WasmTagType(new WasmFunctionType([WasmValueType.I32], [])));
        var original = new WasmTagException(tag, WasmValue.I32(9));
        var host = _engine.CreateFunction(new WasmFunctionType([], []), (_, _) => throw original);
        var instance = Instantiate("""
            (module
              (import "host" "throw" (func $throw))
              (import "host" "tag" (tag $t (param i32)))
              (func (export "from-catch")
                (try (do (call $throw)) (catch $t (drop) (rethrow 0))))
              (func (export "from-catch-all")
                (try (do (call $throw)) (catch_all (rethrow 0))))
              (func (export "outer-from-inner") (result i32)
                (try (result i32)
                  (do
                    (try (do (call $throw))
                      (catch_all
                        ;; The inner try catches the outer handler's exception, then rethrows it.
                        (try (do (rethrow 1)) (catch $t (drop) (rethrow 1)))))
                    (i32.const 0))
                  (catch $t))))
            """, i => i.Name == "tag" ? tag : host);

        Assert.Same(original, Assert.Throws<WasmTagException>(() => Call(instance, "from-catch")));
        Assert.Same(original, Assert.Throws<WasmTagException>(() => Call(instance, "from-catch-all")));
        Assert.Equal(9, Call(instance, "outer-from-inner").Single().AsI32());
    }

    [Fact]
    public void An_exception_of_the_host_is_caught_by_catch_all_and_one_of_the_module_reaches_the_host()
    {
        // A WebAssembly.Exception thrown by a JavaScript import arrives as a WasmTagException of the JS tag.
        var jsTag = _engine.CreateTag(new WasmTagType(new WasmFunctionType([], [])));
        var js = _engine.CreateFunction(new WasmFunctionType([], []), (_, _) => throw new WasmTagException(jsTag));
        var instance = Instantiate("""
            (module
              (import "js" "throw" (func $js))
              (tag $mine (export "mine") (param i32))
              (tag $unused)
              (func (export "catch-js") (result i32)
                (try (result i32) (do (call $js) (i32.const 0)) (catch_all (i32.const 1))))
              (func (export "throw-to-js") (param i32)
                (try (do (local.get 0) (throw $mine)) (catch $unused))))
            """, _ => js);

        Assert.Equal(1, Call(instance, "catch-js").Single().AsI32());
        var thrown = Assert.Throws<WasmTagException>(() => Call(instance, "throw-to-js", WasmValue.I32(17)));
        Assert.Same(instance.Exports["mine"], thrown.Tag);
        Assert.Equal(17, thrown.Payload.Single().AsI32());
    }

    [Fact]
    public void Traps_host_exceptions_and_interrupts_pass_every_legacy_try()
    {
        var host = _engine.CreateFunction(new WasmFunctionType([], []), (_, _) => throw new InvalidOperationException("host"));
        var instance = Instantiate("""
            (module
              (import "host" "fail" (func $fail))
              (func (export "trap") (result i32)
                (try (result i32) (do (unreachable)) (catch_all (i32.const 1))))
              (func (export "divide") (param i32) (result i32)
                (try (result i32)
                  (do (try (result i32) (do (i32.div_s (i32.const 1) (local.get 0))) (delegate 0)))
                  (catch_all (i32.const -1))))
              (func (export "host") (try (do (call $fail)) (catch_all)))
              (func (export "spin") (try (do (loop $l (br $l))) (catch_all))))
            """, _ => host);

        Assert.Equal(WasmTrapKind.Unreachable, Assert.Throws<WasmRuntimeError>(() => Call(instance, "trap")).Trap);
        Assert.Equal(1, Call(instance, "divide", WasmValue.I32(1)).Single().AsI32());
        Assert.Throws<WasmRuntimeError>(() => Call(instance, "divide", WasmValue.I32(0)));
        Assert.Equal("host", Assert.Throws<InvalidOperationException>(() => Call(instance, "host")).Message);
        instance.Interrupt.Request();
        Assert.Throws<WasmInterruptedError>(() => Call(instance, "spin"));
    }

    [Fact]
    public void Legacy_try_and_try_table_work_together_in_one_module()
    {
        var instance = Instantiate("""
            (module
              (tag $e (param i32))
              (func $count (param i32) (result i32)
                ;; A tail call inside a legacy try leaves the try first, so the callee's exception reaches the caller.
                (if (i32.eqz (local.get 0)) (then (i32.const 100) (throw $e)))
                (try (result i32)
                  (do (return_call $count (i32.sub (local.get 0) (i32.const 1))))
                  (catch_all (i32.const -1))))
              (func (export "tail") (param i32) (result i32)
                (try (result i32) (do (call $count (local.get 0))) (catch $e)))
              (func (export "table-in-try") (result i32)
                (try (result i32)
                  (do
                    (block $h (result i32)
                      (try_table (catch $e $h) (i32.const 5) (throw $e))
                      (i32.const 0))
                    (i32.const 10) (i32.add)
                    (throw $e))
                  (catch $e (i32.const 1) (i32.add))))
              (func (export "try-in-table") (result i32)
                (block $h (result i32)
                  (try_table (result i32) (catch $e $h)
                    (try (result i32)
                      (do (i32.const 7) (throw $e))
                      (catch $e (i32.const 2) (i32.mul) (throw $e))))))
              (func (export "delegate-to-table") (result i32)
                (block $h (result i32)
                  (try_table $t (catch $e $h)
                    (try (do (try (do (i32.const 3) (throw $e)) (delegate $t))) (catch_all (unreachable))))
                  (i32.const 0))))
            """);

        Assert.Equal(100, Call(instance, "tail", WasmValue.I32(100_000)).Single().AsI32());
        Assert.Equal(16, Call(instance, "table-in-try").Single().AsI32());
        Assert.Equal(14, Call(instance, "try-in-table").Single().AsI32());
        Assert.Equal(3, Call(instance, "delegate-to-table").Single().AsI32());
    }
}
