namespace ManagedWebEngine.Wasm;

/// <summary>
/// The WebAssembly engine: compiles and validates modules and instantiates them. Thread-safe: modules may be compiled,
/// validated and instantiated from several threads at once.
/// </summary>
public interface IWasmEngine
{
    /// <summary>Decodes, validates and compiles a module in the binary format; throws <see cref="WasmCompileError"/>.</summary>
    IWasmModule Compile(ReadOnlySpan<byte> bytes);

    /// <summary>Decodes and validates a module without compiling it; null when it is valid, else the error.</summary>
    WasmCompileError? Validate(ReadOnlySpan<byte> bytes);

    /// <summary>
    /// Instantiates a module: resolves every import through <paramref name="imports"/>, creates its memories, tables and
    /// globals, applies the active segments and runs the start function. Throws <see cref="WasmLinkError"/> for a missing
    /// or mismatched import and <see cref="WasmRuntimeError"/> for a trap during the segments or the start function.
    /// <paramref name="interrupt"/> stops the instance's running calls; null gives the instance its own.
    /// </summary>
    IWasmInstance Instantiate(IWasmModule module, WasmImportResolver imports, WasmInterrupt? interrupt = null);

    /// <summary>A host function that modules can import (and that tables can hold).</summary>
    IWasmFunction CreateFunction(WasmFunctionType type, WasmHostCallback callback);

    /// <summary>A standalone memory (WebAssembly.Memory in JS); throws <see cref="ArgumentException"/> for invalid limits.</summary>
    IWasmMemory CreateMemory(WasmMemoryType type);

    /// <summary>A standalone table with every element set to <paramref name="initial"/>.</summary>
    IWasmTable CreateTable(WasmTableType type, WasmValue initial);

    /// <summary>A standalone global.</summary>
    IWasmGlobal CreateGlobal(WasmGlobalType type, WasmValue value);

    /// <summary>
    /// A standalone exception tag (WebAssembly.Tag in JS): a new identity, so it matches only itself in a catch clause.
    /// Throws <see cref="ArgumentException"/> when the type has results or a parameter type the engine does not support.
    /// </summary>
    IWasmTag CreateTag(WasmTagType type);
}

/// <summary>Resolves one import of a module; null when the import is missing (a link error).</summary>
public delegate IWasmExtern? WasmImportResolver(WasmImportDescriptor import);

/// <summary>An import of a module: its module and field name and its type.</summary>
public sealed record WasmImportDescriptor(string Module, string Name, WasmExternType Type)
{
    public WasmExternKind Kind => Type.Kind;
}

/// <summary>An export of a module: its name and type.</summary>
public sealed record WasmExportDescriptor(string Name, WasmExternType Type)
{
    public WasmExternKind Kind => Type.Kind;
}

/// <summary>A custom section of a module: its name and contents.</summary>
public sealed record WasmCustomSection(string Name, ReadOnlyMemory<byte> Contents);

/// <summary>
/// A compiled module. Immutable and shareable: one module may be instantiated on several threads (for example in workers).
/// It is unloaded with the last reference to it and its instances.
/// </summary>
public interface IWasmModule
{
    IReadOnlyList<WasmImportDescriptor> Imports { get; }

    IReadOnlyList<WasmExportDescriptor> Exports { get; }

    IReadOnlyList<WasmCustomSection> CustomSections { get; }
}

/// <summary>
/// An instance of a module. An instance runs on one thread at a time (the thread that calls its functions), unless its
/// memory is shared; only its <see cref="Interrupt"/> may be used from any thread.
/// </summary>
public interface IWasmInstance
{
    IWasmModule Module { get; }

    /// <summary>The exports by name, in the module's order.</summary>
    IReadOnlyDictionary<string, IWasmExtern> Exports { get; }

    /// <summary>Stops the instance's running call at the next loop back-edge or call.</summary>
    WasmInterrupt Interrupt { get; }
}

/// <summary>
/// The interrupt of running WebAssembly code. <see cref="Request"/> may be called from any thread: the running call
/// throws <see cref="WasmInterruptedError"/> at its next loop back-edge or call. The request stays until
/// <see cref="Reset"/>. One interrupt may be shared by several instances (for example all instances of a realm).
/// </summary>
public sealed class WasmInterrupt
{
    private volatile bool _requested;

    public bool IsRequested => _requested;

    public void Request() => _requested = true;

    public void Reset() => _requested = false;
}

/// <summary>
/// Whether the current thread may block in memory.atomic.wait32/wait64 (threads). A thread may block unless its owner
/// says otherwise: the host clears <see cref="MayBlock"/> on a window's thread, where a wait traps with
/// <see cref="WasmTrapKind.WaitNotAllowed"/> as in browsers; workers may block.
/// </summary>
public static class WasmThread
{
    [ThreadStatic]
    private static bool _blockingForbidden;

    public static bool MayBlock
    {
        get => !_blockingForbidden;
        set => _blockingForbidden = !value;
    }
}
