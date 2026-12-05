using System.Linq.Expressions;
using System.Reflection.Emit;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>An instance, and the context every compiled function gets as its first argument.</summary>
internal sealed class Instance(CompiledModule module, WasmInterrupt interrupt) : IWasmInstance
{
    internal readonly WasmInterrupt Interrupt = interrupt;
    internal Memory? Memory0;
    internal Table[] Tables = [];
    internal Global[] Globals = [];
    internal WasmFunction[] Functions = [];
    internal byte[][] Data = [];
    internal object?[][] Elements = [];
    /// <summary>The run-time types of the module's types by type index (<see cref="ModuleInfo.Rtts"/>), for allocations, casts and call_indirect.</summary>
    internal Rtt[] Rtts = [];
    internal IWasmTag[] Tags = [];

    public IWasmModule Module => module;

    public IReadOnlyDictionary<string, IWasmExtern> Exports { get; internal set; } = new Dictionary<string, IWasmExtern>();

    WasmInterrupt IWasmInstance.Interrupt => Interrupt;
}

/// <summary>
/// Function types and their CLR shapes. A function's delegate type takes its parameters and returns nothing, its one
/// result, or its results boxed in an object array: up to 16 parameters a Func/Action of the BCL, beyond that a delegate
/// type that System.Linq.Expressions creates and keeps itself. Nothing here is cached, so a module and its host
/// functions leave nothing behind when they are collected.
/// </summary>
internal static class Signatures
{
    public static Type ReturnType(WasmFunctionType type) => type.Results.Count switch
    {
        0 => typeof(void),
        1 => Values.ClrType(type.Results[0]),
        _ => typeof(object[]),
    };

    public static Type[] ParameterTypes(WasmFunctionType type) => [.. type.Parameters.Select(Values.ClrType)];

    public static Type DelegateType(WasmFunctionType type) => Expression.GetDelegateType([.. ParameterTypes(type), ReturnType(type)]);

    /// <summary>A delegate of the type's delegate type that boxes the arguments and calls the host callback.</summary>
    public static WasmFunction HostFunction(WasmFunctionType type, WasmHostCallback callback)
    {
        var adapter = BuildHostAdapter(type);
        return new WasmFunction(type, adapter.CreateDelegate(DelegateType(type), new HostThunk(type, callback)), ModuleTypes.HostRtt(type), null);
    }

    private static DynamicMethod BuildHostAdapter(WasmFunctionType type)
    {
        var parameters = ParameterTypes(type);
        var method = new DynamicMethod("wasm-host", ReturnType(type), [typeof(HostThunk), .. parameters], typeof(Instance).Module, true);
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4, parameters.Length);
        il.Emit(OpCodes.Newarr, typeof(object));
        for (var i = 0; i < parameters.Length; i++)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldarg, i + 1);
            if (parameters[i].IsValueType)
            {
                il.Emit(OpCodes.Box, parameters[i]);
            }

            il.Emit(OpCodes.Stelem_Ref);
        }

        il.Emit(OpCodes.Call, typeof(HostThunk).GetMethod(nameof(HostThunk.Call))!);
        var returnType = ReturnType(type);
        if (returnType == typeof(void))
        {
            il.Emit(OpCodes.Pop);
        }
        else if (returnType.IsValueType)
        {
            il.Emit(OpCodes.Unbox_Any, returnType);
        }
        else if (returnType == typeof(object[]))
        {
            il.Emit(OpCodes.Castclass, typeof(object[]));
        }

        il.Emit(OpCodes.Ret);
        return method;
    }
}
