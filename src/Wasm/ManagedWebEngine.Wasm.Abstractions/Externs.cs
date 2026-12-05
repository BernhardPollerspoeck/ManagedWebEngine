namespace ManagedWebEngine.Wasm;

/// <summary>Something a module imports or exports: a function, table, memory, global or tag.</summary>
public interface IWasmExtern
{
    WasmExternType ExternType { get; }
}

/// <summary>
/// The body of a host function: reads the arguments and writes every result. An exception it throws passes through the
/// WebAssembly frames to the caller of the export unchanged; WebAssembly code catches only a <see cref="WasmTagException"/>
/// (by its tag, or with catch_all), never another exception.
/// </summary>
public delegate void WasmHostCallback(ReadOnlySpan<WasmValue> arguments, Span<WasmValue> results);

/// <summary>A callable function: an export of an instance, a host function, or a function reference read from a table.</summary>
public interface IWasmFunction : IWasmExtern
{
    WasmFunctionType Type { get; }

    /// <summary>
    /// Calls the function on the calling thread. Throws <see cref="WasmRuntimeError"/> for a trap (and
    /// <see cref="WasmExhaustionError"/> when the call stack is exhausted), <see cref="WasmInterruptedError"/> when the
    /// instance's interrupt was requested, or <see cref="ArgumentException"/> when the arguments do not match the type.
    /// </summary>
    WasmValue[] Invoke(params ReadOnlySpan<WasmValue> arguments);
}

/// <summary>
/// A linear memory. Its bytes live in a pinned managed array (<see cref="Bytes"/>, #1253), so a memory has at most just under
/// 2 GiB; every access by WebAssembly code is bounds-checked. A span handed out stays valid only until the memory grows.
/// </summary>
public interface IWasmMemory : IWasmExtern
{
    WasmMemoryType Type { get; }

    /// <summary>The current size in pages of 64 KiB.</summary>
    uint Pages { get; }

    /// <summary>The current size in bytes.</summary>
    long Length { get; }

    /// <summary>Grows the memory by <paramref name="deltaPages"/> pages; returns the old size in pages, or -1 when it cannot grow.</summary>
    long Grow(uint deltaPages);

    /// <summary>The bytes from <paramref name="offset"/> on; throws <see cref="ArgumentOutOfRangeException"/> outside the memory.</summary>
    Span<byte> GetSpan(long offset, int length);

    /// <summary>
    /// The memory's bytes themselves, exactly <see cref="Length"/> long (the JS API's <c>Memory.buffer</c> is an ArrayBuffer over
    /// this array, not a copy). Growing replaces the array with a new, longer one; the old one keeps its old contents and is
    /// no longer the memory.
    /// </summary>
    byte[] Bytes => throw new NotSupportedException("This memory does not expose its bytes.");
}

/// <summary>A table of references.</summary>
public interface IWasmTable : IWasmExtern
{
    WasmTableType Type { get; }

    uint Size { get; }

    /// <summary>The element at <paramref name="index"/>; throws <see cref="ArgumentOutOfRangeException"/> outside the table.</summary>
    WasmValue Get(uint index);

    /// <summary>Sets the element at <paramref name="index"/>; the value must have the table's element type.</summary>
    void Set(uint index, WasmValue value);

    /// <summary>Grows the table by <paramref name="delta"/> elements set to <paramref name="initial"/>; returns the old size, or -1.</summary>
    long Grow(uint delta, WasmValue initial);
}

/// <summary>A global variable.</summary>
public interface IWasmGlobal : IWasmExtern
{
    WasmGlobalType Type { get; }

    /// <summary>The value; setting an immutable global throws <see cref="InvalidOperationException"/>.</summary>
    WasmValue Value { get; set; }
}

/// <summary>
/// An exception tag (exception handling): a module's own tag, an imported one or one the host created with
/// <see cref="IWasmEngine.CreateTag"/>. Tags compare by reference: a catch clause matches a
/// <see cref="WasmTagException"/> whose <see cref="WasmTagException.Tag"/> is the same object.
/// </summary>
public interface IWasmTag : IWasmExtern
{
    WasmTagType Type { get; }
}
