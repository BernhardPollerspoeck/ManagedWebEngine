namespace ManagedWebEngine.Wasm.Text.Tests;

/// <summary>The script commands of the WAST reader.</summary>
public sealed class WastReaderTests
{
    [Fact]
    public void Modules_come_as_binary_bytes()
    {
        var commands = WastReader.Read("""
            (module $m (func (export "f") (result i32) (i32.const 1)))
            (module binary "\00asm" "\01\00\00\00")
            (module quote "(func)")
            (module definition $d (memory 1))
            (module instance $i $d)
            (register "lib" $m)
            """);

        var text = Assert.IsType<WastModuleCommand>(commands[0]);
        Assert.Equal("m", text.Module.Name);
        Assert.Equal(WatParser.ParseToBinary("(func (export \"f\") (result i32) (i32.const 1))"), text.Module.Bytes);
        Assert.Equal([0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00], Assert.IsType<WastModuleCommand>(commands[1]).Module.Bytes);
        Assert.Equal(WastModuleKind.Quote, Assert.IsType<WastModuleCommand>(commands[2]).Module.Kind);
        Assert.True(Assert.IsType<WastModuleCommand>(commands[3]).IsDefinition);
        Assert.Equal(new WastModuleInstance("i", "d", 5), commands[4]);
        Assert.Equal(new WastRegister("lib", "m", 6), commands[5]);
    }

    [Fact]
    public void Assertions_carry_actions_values_and_patterns()
    {
        var commands = WastReader.Read("""
            (assert_return (invoke $m "f" (i32.const -1) (f32.const 1.5)) (f64.const nan:canonical) (ref.null func) (ref.extern 3) (ref.struct))
            (assert_return (get "g") (v128.const f32x4 nan:arithmetic 1 2 3) (either (i32.const 1) (i32.const 2)))
            (assert_trap (invoke "t") "unreachable")
            (assert_trap (module (func $f unreachable) (start $f)) "unreachable")
            (assert_exhaustion (invoke "loop") "call stack exhausted")
            (assert_exception (invoke "throw"))
            (assert_invalid (module (func (result i32))) "type mismatch")
            (assert_unlinkable (module (import "x" "y" (func))) "unknown import")
            (assert_malformed (module quote "(func i32.frobnicate)") "unknown operator")
            """);

        var first = Assert.IsType<WastAssertReturn>(commands[0]);
        var invoke = Assert.IsType<WastInvoke>(first.Action);
        Assert.Equal("m", invoke.Module);
        Assert.Equal(BitConverter.GetBytes(uint.MaxValue), invoke.Arguments[0].Bits);
        Assert.Equal(BitConverter.GetBytes(1.5f), invoke.Arguments[1].Bits);
        Assert.Equal("nan:canonical", first.Results[0].Alternatives[0].Pattern);
        Assert.Equal("func", first.Results[1].Alternatives[0].HeapType);
        Assert.Equal(3u, first.Results[2].Alternatives[0].HostIndex);
        Assert.Equal("ref.struct", first.Results[3].Alternatives[0].Kind);

        var second = Assert.IsType<WastAssertReturn>(commands[1]);
        Assert.IsType<WastGet>(second.Action);
        Assert.Equal(["nan:arithmetic", null, null, null], second.Results[0].Alternatives[0].LanePatterns!);
        Assert.Equal(2, second.Results[1].Alternatives.Count);

        Assert.Equal("unreachable", Assert.IsType<WastAssertTrap>(commands[2]).Message);
        Assert.NotNull(Assert.IsType<WastAssertTrap>(commands[3]).Module);
        Assert.IsType<WastAssertExhaustion>(commands[4]);
        Assert.IsType<WastAssertException>(commands[5]);
        Assert.NotNull(Assert.IsType<WastAssertInvalid>(commands[6]).Module.Bytes);
        Assert.IsType<WastAssertUnlinkable>(commands[7]);
        var malformed = Assert.IsType<WastAssertMalformed>(commands[8]);
        Assert.True(malformed.Module.IsMalformed);
        Assert.Contains("unknown operator", malformed.Module.MalformedReason);
    }

    [Fact]
    public void Threads_and_waits()
    {
        var commands = WastReader.Read("""
            (module $Mem (memory 1 1 shared))
            (thread $T1 (shared (module $Mem))
              (register "mem" $Mem)
              (module (memory (import "mem" "shared") 1 1 shared))
              (assert_return (invoke "run")))
            (wait $T1)
            """);

        var thread = Assert.IsType<WastThread>(commands[1]);
        Assert.Equal("T1", thread.Name);
        Assert.Equal(["Mem"], thread.SharedModules);
        Assert.Equal(3, thread.Commands.Count);
        Assert.Equal(new WastWait("T1", 6), commands[2]);
    }
}
