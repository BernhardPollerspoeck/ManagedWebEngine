using BenchmarkDotNet.Attributes;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Wasm;
using ManagedWebEngine.Wasm.Compiler;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The WebAssembly compiler's SIMD: the wrapping sum of the i32 values in 64 KiB of linear memory, as two modules built in
/// code, one with an i32x4 accumulator (v128.load, i32x4.add, four lanes per step) and one scalar (i32.load, i32.add).
/// </summary>
[MemoryDiagnoser]
public class WasmSimdBenchmarks
{
    private const int Length = 65536;
    private IWasmFunction _simd = null!;
    private IWasmFunction _scalar = null!;

    [GlobalSetup]
    public void Setup()
    {
        var data = new byte[Length];
        new Random(1254).NextBytes(data);
        var engine = new WasmCompilerEngine();
        _simd = Load(engine, SumModule(simd: true), data);
        _scalar = Load(engine, SumModule(simd: false), data);
        if (WasmSimdSum() != WasmScalarSum())
        {
            throw new InvalidOperationException("The SIMD sum differs from the scalar sum.");
        }
    }

    [Benchmark(Description = "Sum of 16384 i32, WebAssembly SIMD (i32x4)")]
    public int WasmSimdSum() => _simd.Invoke(WasmValue.I32(Length))[0].AsI32();

    [Benchmark(Baseline = true, Description = "Sum of 16384 i32, WebAssembly scalar")]
    public int WasmScalarSum() => _scalar.Invoke(WasmValue.I32(Length))[0].AsI32();

    private static IWasmFunction Load(WasmCompilerEngine engine, byte[] module, byte[] data)
    {
        var instance = engine.Instantiate(engine.Compile(module), _ => null);
        data.CopyTo(((IWasmMemory)instance.Exports["memory"]).GetSpan(0, Length));
        return (IWasmFunction)instance.Exports["sum"];
    }

    /// <summary>(func (param $len i32) (result i32) (local $acc v128 or i32) (local $i i32)) over memory 0.</summary>
    private static byte[] SumModule(bool simd)
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        builder.Export("memory", WasmExternKind.Memory, 0);
        var body = new WasmCode()
            .Block().Loop()
            .LocalGet(2).LocalGet(0).Op(0x4F).BrIf(1) // i >= len: done
            .LocalGet(1).LocalGet(2);
        if (simd)
        {
            body.Op(0xFD).U32(0).U32(4).U32(0) // v128.load
                .Op(0xFD).U32(174) // i32x4.add
                .LocalSet(1)
                .LocalGet(2).I32Const(16).Op(0x6A).LocalSet(2)
                .Br(0).End().End();
            for (var lane = 0; lane < 4; lane++)
            {
                body.LocalGet(1).Op(0xFD).U32(27).Op((byte)lane); // i32x4.extract_lane
                if (lane > 0)
                {
                    body.Op(0x6A);
                }
            }
        }
        else
        {
            body.Memory(0x28, 2).Op(0x6A).LocalSet(1)
                .LocalGet(2).I32Const(4).Op(0x6A).LocalSet(2)
                .Br(0).End().End()
                .LocalGet(1);
        }

        builder.AddExportedFunction("sum", new WasmFunctionType([WasmValueType.I32], [WasmValueType.I32]), body,
            simd ? WasmValueType.V128 : WasmValueType.I32, WasmValueType.I32);
        return builder.Build();
    }
}
