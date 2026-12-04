using ManagedWebEngine.Wasm;

namespace ManagedWebEngine.Conformance.WasmSpec;

/// <summary>
/// The suite's host module <c>spectest</c>: the print functions (which print nothing), the globals global_i32/i64/f32/f64
/// (666 and 666.6), a table of 10 to 20 funcrefs, a memory of 1 to 2 pages and, where the engine has shared memories, a
/// shared memory of 1 to 2 pages.
/// </summary>
internal static class SpecTestModule
{
    public static Dictionary<string, IWasmExtern> Create(IWasmEngine engine)
    {
        var externs = new Dictionary<string, IWasmExtern>(StringComparer.Ordinal);
        void Print(string name, params WasmValueType[] parameters) =>
            externs[name] = engine.CreateFunction(new WasmFunctionType(parameters, []), static (_, _) => { });

        Print("print");
        Print("print_i32", WasmValueType.I32);
        Print("print_i64", WasmValueType.I64);
        Print("print_f32", WasmValueType.F32);
        Print("print_f64", WasmValueType.F64);
        Print("print_i32_f32", WasmValueType.I32, WasmValueType.F32);
        Print("print_f64_f64", WasmValueType.F64, WasmValueType.F64);
        externs["global_i32"] = engine.CreateGlobal(new WasmGlobalType(WasmValueType.I32, false), WasmValue.I32(666));
        externs["global_i64"] = engine.CreateGlobal(new WasmGlobalType(WasmValueType.I64, false), WasmValue.I64(666));
        externs["global_f32"] = engine.CreateGlobal(new WasmGlobalType(WasmValueType.F32, false), WasmValue.F32(666.6f));
        externs["global_f64"] = engine.CreateGlobal(new WasmGlobalType(WasmValueType.F64, false), WasmValue.F64(666.6));
        externs["table"] = engine.CreateTable(new WasmTableType(WasmValueType.FuncRef, new WasmLimits(10, 20)), WasmValue.FuncRef(null));
        externs["memory"] = engine.CreateMemory(new WasmMemoryType(new WasmLimits(1, 2)));
        try
        {
            externs["shared_memory"] = engine.CreateMemory(new WasmMemoryType(new WasmLimits(1, 2), Shared: true));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or WasmException)
        {
            // No shared memories yet (threads): the modules that import it fail to link.
        }

        return externs;
    }
}
