using ManagedWebEngine.Wasm;
using ManagedWebEngine.Wasm.Compiler;

namespace ManagedWebEngine.Contracts.Tests.Wasm;

/// <summary>The WebAssembly contract against the own compiler to IL.</summary>
public sealed class WasmCompilerEngineContractTests : WasmEngineContract
{
    protected override IWasmEngine CreateEngine() => new WasmCompilerEngine();
}
