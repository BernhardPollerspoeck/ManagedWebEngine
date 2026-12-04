using ManagedWebEngine.Wasm;
using ManagedWebEngine.Wasm.Text;

namespace ManagedWebEngine.Contracts.Tests.Wasm;

/// <summary>The GC part of the WebAssembly contract (#1257): modules written as WAT and compiled with the engine.</summary>
public abstract partial class WasmEngineContract
{
    private static readonly WasmValueType AnyRef = WasmValueType.Ref(new WasmHeapType(WasmHeapKind.Any), true);

    private IWasmInstance Wat(string text, WasmImportResolver? imports = null) => Wat(CreateEngine(), text, imports);

    private static IWasmInstance Wat(IWasmEngine engine, string text, WasmImportResolver? imports = null) =>
        engine.Instantiate(engine.Compile(WatParser.ParseToBinary(text)), imports ?? (_ => null));

    [Fact]
    public void Structs_are_allocated_read_and_written_with_packed_and_reference_fields()
    {
        var instance = Wat("""
            (module
              (type $point (struct (field $x (mut i32)) (field $y (mut f64)) (field $b (mut i8)) (field $r (mut anyref))))
              (func (export "f") (result i32 f64 i32 i32 i32)
                (local $p (ref null $point))
                (local.set $p (struct.new $point (i32.const 7) (f64.const 2.5) (i32.const -1) (ref.i31 (i32.const 3))))
                (struct.set $point $x (local.get $p) (i32.add (struct.get $point $x (local.get $p)) (i32.const 1)))
                (struct.get $point $x (local.get $p))
                (struct.get $point $y (local.get $p))
                (struct.get_s $point $b (local.get $p))
                (struct.get_u $point $b (local.get $p))
                (ref.is_null (struct.get $point $r (struct.new_default $point))))
              (func (export "null") (result i32) (struct.get $point $x (ref.null $point))))
            """);

        var results = Call(instance, "f");

        Assert.Equal([8, 2.5, -1, 255, 1], [results[0].AsI32(), results[1].AsF64(), results[2].AsI32(), results[3].AsI32(), results[4].AsI32()]);
        var error = Assert.Throws<WasmRuntimeError>(() => Call(instance, "null"));
        Assert.Equal(WasmTrapKind.NullReference, error.Trap);
        Assert.Equal("null structure reference", error.Message);
    }

    [Fact]
    public void Arrays_are_created_filled_copied_and_initialised_from_segments()
    {
        var instance = Wat("""
            (module
              (type $bytes (array (mut i8)))
              (type $longs (array (mut i64)))
              (type $refs (array (mut anyref)))
              (data $d "\01\02\03\04")
              (elem $e anyref (item (ref.i31 (i32.const 5))) (item (ref.null any)))
              (func (export "data") (result i32)
                (array.get_u $bytes (array.new_data $bytes $d (i32.const 1) (i32.const 3)) (i32.const 2)))
              (func (export "init") (result i32)
                (local $a (ref $bytes))
                (local.set $a (array.new_default $bytes (i32.const 4)))
                (array.init_data $bytes $d (local.get $a) (i32.const 1) (i32.const 0) (i32.const 2))
                (array.get_u $bytes (local.get $a) (i32.const 2)))
              (func (export "fill_copy") (result i64 i32)
                (local $a (ref $longs))
                (local.set $a (array.new $longs (i64.const 1) (i32.const 8)))
                (array.fill $longs (local.get $a) (i32.const 2) (i64.const 9) (i32.const 3))
                (array.copy $longs $longs (local.get $a) (i32.const 0) (local.get $a) (i32.const 1) (i32.const 6))
                (i64.add
                  (i64.add (array.get $longs (local.get $a) (i32.const 0)) (array.get $longs (local.get $a) (i32.const 1)))
                  (i64.add (array.get $longs (local.get $a) (i32.const 2)) (array.get $longs (local.get $a) (i32.const 3))))
                (array.len (local.get $a)))
              (func (export "fixed") (result i32 i64)
                (local $a (ref $longs))
                (local.set $a (array.new_fixed $longs 3 (i64.const 1) (i64.const 2) (i64.const 3)))
                (array.len (local.get $a))
                (array.get $longs (local.get $a) (i32.const 2)))
              (func (export "elem") (result i32)
                (i31.get_s (ref.cast (ref i31)
                  (array.get $refs (array.new_elem $refs $e (i32.const 0) (i32.const 2)) (i32.const 0)))))
              (func (export "out_of_bounds") (result i64)
                (array.get $longs (array.new_default $longs (i32.const 2)) (i32.const 2))))
            """);

        Assert.Equal(4, Call(instance, "data").Single().AsI32());
        Assert.Equal(2, Call(instance, "init").Single().AsI32());
        var filled = Call(instance, "fill_copy");
        Assert.Equal(1 + 9 + 9 + 9, filled[0].AsI64());
        Assert.Equal(8, filled[1].AsI32());
        var fixedArray = Call(instance, "fixed");
        Assert.Equal((3, 3L), (fixedArray[0].AsI32(), fixedArray[1].AsI64()));
        Assert.Equal(5, Call(instance, "elem").Single().AsI32());
        Assert.Equal(WasmTrapKind.ArrayOutOfBounds, Assert.Throws<WasmRuntimeError>(() => Call(instance, "out_of_bounds")).Trap);
    }

    [Fact]
    public void I31_references_hold_31_bits_and_compare_by_value()
    {
        var instance = Wat("""
            (module
              (func (export "f") (result i32 i32 i32 i32 i32)
                (ref.eq (ref.i31 (i32.const 100000)) (ref.i31 (i32.const 100000)))
                (ref.eq (ref.i31 (i32.const 1)) (ref.i31 (i32.const 2)))
                (i31.get_s (ref.i31 (i32.const -1)))
                (i31.get_u (ref.i31 (i32.const -1)))
                (i31.get_s (ref.i31 (i32.const 0x40000000)))))
            """);

        Assert.Equal([1, 0, -1, 0x7FFFFFFF, -0x40000000], Call(instance, "f").Select(v => v.AsI32()));
    }

    [Fact]
    public void Casts_and_branches_on_casts_follow_the_declared_subtypes()
    {
        var instance = Wat("""
            (module
              (type $shape (sub (struct (field i32))))
              (type $circle (sub final $shape (struct (field i32) (field f64))))
              (type $rect (sub $shape (struct (field i32) (field f64) (field f64))))
              (func $make (param $circle i32) (result (ref $shape))
                (if (result (ref $shape)) (local.get $circle)
                  (then (struct.new $circle (i32.const 1) (f64.const 2)))
                  (else (struct.new $rect (i32.const 2) (f64.const 3) (f64.const 4)))))
              (func (export "is_circle") (param i32) (result i32) (ref.test (ref $circle) (call $make (local.get 0))))
              (func (export "radius") (param i32) (result f64)
                (block $other (result (ref $shape))
                  (br_on_cast_fail $other (ref $shape) (ref $circle) (call $make (local.get 0)))
                  (return (struct.get $circle 1)))
                (drop)
                (f64.const -1))
              (func (export "kind") (param i32) (result i32)
                (struct.get $rect 0 (ref.cast (ref $rect) (call $make (local.get 0))))))
            """);

        Assert.Equal(1, Call(instance, "is_circle", WasmValue.I32(1)).Single().AsI32());
        Assert.Equal(0, Call(instance, "is_circle", WasmValue.I32(0)).Single().AsI32());
        Assert.Equal(2, Call(instance, "radius", WasmValue.I32(1)).Single().AsF64());
        Assert.Equal(-1, Call(instance, "radius", WasmValue.I32(0)).Single().AsF64());
        Assert.Equal(2, Call(instance, "kind", WasmValue.I32(0)).Single().AsI32());
        Assert.Equal(WasmTrapKind.CastFailure, Assert.Throws<WasmRuntimeError>(() => Call(instance, "kind", WasmValue.I32(1))).Trap);
    }

    [Fact]
    public void Casts_and_subtypes_hold_across_two_modules_with_equivalent_types()
    {
        var engine = CreateEngine();
        var a = Wat(engine, """
            (module
              (rec (type $node (sub (struct (field i32) (field (ref null $node))))))
              (type $special (sub $node (struct (field i32) (field (ref null $node)) (field i64))))
              (func (export "make_special") (param i32) (result anyref) (struct.new $special (local.get 0) (ref.null $node) (i64.const 9)))
              (func (export "make_node") (param i32) (result anyref) (struct.new $node (local.get 0) (ref.null $node)))
              (func (export "first") (param (ref null $node)) (result i32) (struct.get $node 0 (local.get 0))))
            """);
        WasmImportResolver fromA = d => d.Module == "a" ? a.Exports[d.Name] : null;

        // The second module declares the same types at other indices; they are equivalent by structure.
        var b = Wat(engine, """
            (module
              (type $unrelated (struct (field f32)))
              (rec (type $node (sub (struct (field i32) (field (ref null $node))))))
              (type $special (sub $node (struct (field i32) (field (ref null $node)) (field i64))))
              (import "a" "make_special" (func $make_special (param i32) (result anyref)))
              (import "a" "make_node" (func $make_node (param i32) (result anyref)))
              (import "a" "first" (func $first (param (ref null $node)) (result i32)))
              (func (export "special_is_special") (result i32) (ref.test (ref $special) (call $make_special (i32.const 1))))
              (func (export "node_is_special") (result i32) (ref.test (ref $special) (call $make_node (i32.const 1))))
              (func (export "special_is_node") (result i32) (ref.test (ref $node) (call $make_special (i32.const 1))))
              (func (export "special_is_unrelated") (result i32) (ref.test (ref $unrelated) (call $make_special (i32.const 1))))
              (func (export "first") (param i32) (result i32) (call $first (ref.cast (ref $special) (call $make_special (local.get 0))))))
            """, fromA);

        Assert.Equal(1, Call(b, "special_is_special").Single().AsI32());
        Assert.Equal(0, Call(b, "node_is_special").Single().AsI32());
        Assert.Equal(1, Call(b, "special_is_node").Single().AsI32());
        Assert.Equal(0, Call(b, "special_is_unrelated").Single().AsI32());
        Assert.Equal(42, Call(b, "first", WasmValue.I32(42)).Single().AsI32());

        // A function whose parameter is another (not equivalent) type does not link.
        Assert.Throws<WasmLinkError>(() => Wat(engine, """
            (module
              (type $node (struct (field i64)))
              (import "a" "first" (func (param (ref null $node)) (result i32))))
            """, fromA));
    }

    [Fact]
    public void Gc_references_are_opaque_values_the_host_holds_passes_back_and_tests_for_null()
    {
        var instance = Wat("""
            (module
              (type $box (struct (field i32)))
              (func (export "box") (param i32) (result (ref null $box)) (struct.new $box (local.get 0)))
              (func (export "unbox") (param (ref null $box)) (result i32) (struct.get $box 0 (local.get 0)))
              (func (export "maybe") (param i32) (result anyref)
                (if (result anyref) (local.get 0) (then (ref.i31 (i32.const 1))) (else (ref.null any))))
              (func (export "externalize") (param anyref) (result externref) (extern.convert_any (local.get 0)))
              (func (export "internalize") (param externref) (result anyref) (any.convert_extern (local.get 0))))
            """);

        var boxed = Call(instance, "box", WasmValue.I32(5)).Single();
        Assert.False(boxed.IsNull);
        Assert.Equal(5, Call(instance, "unbox", boxed).Single().AsI32());
        Assert.True(Call(instance, "maybe", WasmValue.I32(0)).Single().IsNull);
        Assert.False(Call(instance, "maybe", WasmValue.I32(1)).Single().IsNull);

        // Through externref and back, the reference stays the same object.
        var external = Call(instance, "externalize", WasmValue.Reference(AnyRef, boxed.AsReference())).Single();
        var back = Call(instance, "internalize", external).Single();
        Assert.Same(boxed.AsReference(), back.AsReference());
        Assert.Equal(5, Call(instance, "unbox", WasmValue.Reference(boxed.Type, back.AsReference())).Single().AsI32());

        // A host object is not a struct of the module.
        Assert.Throws<ArgumentException>(() => Call(instance, "unbox", WasmValue.Reference(boxed.Type, new object())));
    }

    [Fact]
    public void Allocation_heavy_loops_do_not_leak_and_memory_falls_back_after_a_collection()
    {
        var instance = Wat("""
            (module
              (type $node (struct (field (mut (ref null $node))) (field (mut i64))))
              (type $bytes (array (mut i8)))
              (global $keep (mut (ref null $node)) (ref.null $node))
              (func (export "churn") (param $n i32)
                (loop $next
                  (drop (array.new_default $bytes (i32.const 65536)))
                  (br_if $next (local.tee $n (i32.sub (local.get $n) (i32.const 1))))))
              (func (export "build") (param $n i32)
                (local $head (ref null $node))
                (loop $next
                  (local.set $head (struct.new $node (local.get $head) (i64.extend_i32_u (local.get $n))))
                  (br_if $next (local.tee $n (i32.sub (local.get $n) (i32.const 1)))))
                (global.set $keep (local.get $head)))
              (func (export "release") (global.set $keep (ref.null $node))))
            """);
        const long MiB = 1024 * 1024;
        static long Settled()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            return GC.GetTotalMemory(true);
        }

        var before = Settled();
        Call(instance, "churn", WasmValue.I32(16_384));
        var afterChurn = Settled();
        Call(instance, "build", WasmValue.I32(1_000_000));
        var built = Settled();
        Call(instance, "release");
        var released = Settled();

        // 1 GiB went through the loop without staying; the kept list of a million nodes is freed once released.
        Assert.True(afterChurn - before < 200 * MiB, $"{(afterChurn - before) / MiB} MiB stayed after the loop");
        Assert.True(built - before > 60 * MiB, $"the list holds only {(built - before) / MiB} MiB");
        Assert.True(built - released > 60 * MiB, $"only {(built - released) / MiB} MiB fell back");
    }

    [Fact]
    public void Gc_types_and_instructions_are_validated()
    {
        var engine = CreateEngine();
        string? Reason(string text) => engine.Validate(WatParser.ParseToBinary(text))?.Reason;

        Assert.Equal("field is immutable", Reason("""
            (module (type $t (struct (field i32))) (func (param (ref $t)) (struct.set $t 0 (local.get 0) (i32.const 1))))
            """));
        Assert.StartsWith("sub type", Reason("""
            (module (type $a (struct)) (type $b (sub $a (struct))))
            """));
        Assert.Equal("type mismatch", Reason("""
            (module (type $a (struct (field i32))) (type $b (struct (field i64)))
              (func (param (ref $a)) (result (ref $b)) (local.get 0)))
            """));
        Assert.Null(Reason("""
            (module (type $a (sub (struct (field i32)))) (type $b (sub $a (struct (field i32) (field i64))))
              (func (param (ref $b)) (result (ref $a)) (local.get 0)))
            """));
    }
}
