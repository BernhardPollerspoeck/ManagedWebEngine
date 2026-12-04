using BenchmarkDotNet.Attributes;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Wasm;
using ManagedWebEngine.Wasm.Compiler;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The WebAssembly compiler's speed: a bitwise CRC-32 over 64 KiB of linear memory, as a module built in code, against the
/// same loop in C#. Compiled to IL and JIT-compiled, the module runs close to the C# loop (every memory access is still
/// bounds-checked); an interpreter would be one to two orders of magnitude slower.
/// </summary>
[MemoryDiagnoser]
public class WasmBenchmarks
{
    private const int Length = 65536;
    private byte[] _data = [];
    private IWasmFunction _crc = null!;

    [GlobalSetup]
    public void Setup()
    {
        _data = new byte[Length];
        new Random(1250).NextBytes(_data);
        var engine = new WasmCompilerEngine();
        var instance = engine.Instantiate(engine.Compile(CrcModule()), _ => null);
        _data.CopyTo(((IWasmMemory)instance.Exports["memory"]).GetSpan(0, Length));
        _crc = (IWasmFunction)instance.Exports["crc32"];
        if (_crc.Invoke(WasmValue.I32(Length))[0].AsI32() != (int)CSharpCrc32())
        {
            throw new InvalidOperationException("The module's CRC differs from the C# CRC.");
        }
    }

    [Benchmark(Description = "CRC-32 of 64 KiB, WebAssembly (IL compiler)")]
    public int WasmCrc32() => _crc.Invoke(WasmValue.I32(Length))[0].AsI32();

    [Benchmark(Baseline = true, Description = "CRC-32 of 64 KiB, C#")]
    public uint CSharpCrc32()
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in _data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
            }
        }

        return ~crc;
    }

    /// <summary>(func (param $len i32) (result i32) (local $crc i32) (local $i i32) (local $k i32)) over memory 0.</summary>
    private static byte[] CrcModule()
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        builder.Export("memory", WasmExternKind.Memory, 0);
        var body = new WasmCode()
            .I32Const(-1).LocalSet(1)
            .Block().Loop()
            .LocalGet(2).LocalGet(0).Op(0x4F).BrIf(1) // i >= len: done
            .LocalGet(1).LocalGet(2).Memory(0x2D).Op(0x73).LocalSet(1) // crc ^= mem[i]
            .I32Const(8).LocalSet(3)
            .Loop()
            .LocalGet(1).I32Const(1).Op(0x76) // crc >>> 1
            .I32Const(unchecked((int)0xEDB88320)).I32Const(0).LocalGet(1).I32Const(1).Op(0x71).Op(0x6B).Op(0x71)
            .Op(0x73).LocalSet(1)
            .LocalGet(3).I32Const(1).Op(0x6B).LocalTee(3).BrIf(0)
            .End()
            .LocalGet(2).I32Const(1).Op(0x6A).LocalSet(2)
            .Br(0).End().End()
            .LocalGet(1).I32Const(-1).Op(0x73);
        builder.AddExportedFunction("crc32", new WasmFunctionType([WasmValueType.I32], [WasmValueType.I32]), body,
            WasmValueType.I32, WasmValueType.I32, WasmValueType.I32);
        return builder.Build();
    }
}
