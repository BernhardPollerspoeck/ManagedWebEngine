using ManagedWebEngine.Wasm;
using ManagedWebEngine.Wasm.Compiler;

namespace ManagedWebEngine.Conformance.WasmSpec.Tests;

/// <summary>The runner against the own compiler, with small scripts.</summary>
public sealed class WastRunnerTests
{
    private readonly WastRunner _runner = new(new WasmCompilerEngine(), TimeSpan.FromSeconds(10));

    [Theory]
    [InlineData("unreachable executed", WasmTrapKind.Unreachable)]
    [InlineData("out of bounds memory access", WasmTrapKind.MemoryOutOfBounds)]
    [InlineData("undefined element", WasmTrapKind.TableOutOfBounds)]
    [InlineData("uninitialized element 2", WasmTrapKind.NullReference)]
    [InlineData("null function reference", WasmTrapKind.NullReference)]
    [InlineData("integer divide by zero", WasmTrapKind.IntegerDivideByZero)]
    [InlineData("indirect call type mismatch", WasmTrapKind.IndirectCallTypeMismatch)]
    public void A_trap_message_names_its_kind(string message, WasmTrapKind kind)
    {
        Assert.Equal(kind, ErrorKinds.TrapKind(message));
        Assert.True(ErrorKinds.TrapMatches(new WasmRuntimeError(kind, "any wording"), message));
        Assert.False(ErrorKinds.TrapMatches(new WasmRuntimeError(WasmTrapKind.IntegerOverflow), message));
    }

    [Fact]
    public void A_trap_without_a_kind_in_the_contract_matches_by_its_message()
    {
        Assert.Null(ErrorKinds.TrapKind("cast failure"));
        Assert.True(ErrorKinds.TrapMatches(new WasmRuntimeError(WasmTrapKind.Unreachable, "cast failure"), "cast failure"));
        Assert.False(ErrorKinds.TrapMatches(new WasmRuntimeError(WasmTrapKind.Unreachable), "cast failure"));
    }

    [Fact]
    public void Returns_and_traps_pass_and_a_wrong_result_or_trap_kind_fails()
    {
        var outcome = _runner.Run("""
            (module
              (func (export "add") (param i32 i32) (result i32) (i32.add (local.get 0) (local.get 1)))
              (func (export "div") (param i32) (result i32) (i32.div_u (i32.const 1) (local.get 0))))
            (assert_return (invoke "add" (i32.const 1) (i32.const 2)) (i32.const 3))
            (assert_trap (invoke "div" (i32.const 0)) "integer divide by zero")
            (assert_return (invoke "add" (i32.const 1) (i32.const 2)) (i32.const 4))
            (assert_trap (invoke "div" (i32.const 0)) "integer overflow")
            """);

        Assert.Equal([true, true, false, false], outcome.Assertions.Select(a => a.Passed));
        Assert.Equal(4, outcome.Total);
        Assert.Contains("expected i32:4, got i32:3", outcome.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_errors_match_by_kind_and_malformed_text_is_not_counted()
    {
        var outcome = _runner.Run("""
            (assert_invalid (module (func (result i32) (i64.const 0))) "type mismatch")
            (assert_malformed (module binary "\00asm" "\02\00\00\00") "unknown binary version")
            (assert_malformed (module binary "\00asm" "\01\00\00\00") "this module is fine")
            (assert_malformed (module quote "(func (i32.const nan))") "unknown operator")
            """);

        Assert.Equal([true, true, false], outcome.Assertions.Select(a => a.Passed));
        Assert.Equal(1, outcome.TextFormatOnly);
    }

    [Fact]
    public void Register_spectest_and_unlinkable_imports()
    {
        var outcome = _runner.Run("""
            (module $A (func (export "seven") (result i32) (i32.const 7)))
            (register "a" $A)
            (module $B
              (import "a" "seven" (func $seven (result i32)))
              (import "spectest" "global_i32" (global $g i32))
              (import "spectest" "print_i32" (func (param i32)))
              (func (export "sum") (result i32) (i32.add (call $seven) (global.get $g))))
            (assert_return (invoke "sum") (i32.const 673))
            (assert_return (invoke $A "seven") (i32.const 7))
            (assert_unlinkable (module (import "a" "missing" (func))) "unknown import")
            (assert_unlinkable (module (import "a" "seven" (func (param i32)))) "incompatible import type")
            """);

        Assert.All(outcome.Assertions, a => Assert.True(a.Passed, a.Note));
        Assert.Equal(4, outcome.Total);
    }

    [Fact]
    public void A_test_that_hangs_is_interrupted_and_fails()
    {
        var runner = new WastRunner(new WasmCompilerEngine(), TimeSpan.FromMilliseconds(200));

        var outcome = runner.Run("""
            (module (func (export "spin") (loop $l (br $l))) (func (export "one") (result i32) (i32.const 1)))
            (assert_return (invoke "spin"))
            (assert_return (invoke "one") (i32.const 1))
            """);

        Assert.Equal([false, true], outcome.Assertions.Select(a => a.Passed));
        Assert.Contains("timeout", outcome.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Assertions_after_a_module_that_does_not_compile_fail_and_name_the_cause()
    {
        var outcome = _runner.Run("""
            (module (func (export "one") (result i32) (i32.const 1)))
            (module (func (export "bad") (result i32) (i64.const 1)))
            (assert_return (invoke "one") (i32.const 1))
            """);

        Assert.False(outcome.Assertions.Single().Passed);
        Assert.Contains("first failed command: line 2: module: compile error Invalid", outcome.Note, StringComparison.Ordinal);
    }
}
