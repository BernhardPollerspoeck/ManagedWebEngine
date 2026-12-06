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
    /// The memory's bytes themselves (the JS API's <c>Memory.buffer</c> is an ArrayBuffer over this array, not a copy). For an
    /// unshared memory exactly <see cref="Length"/> long; growing replaces the array with a new, longer one, and the old one
    /// keeps its old contents and is no longer the memory. A shared memory has one array for its whole life, as long as its
    /// maximum: its first <see cref="Length"/> bytes are the memory, growing makes more of it the memory, and the rest is zero
    /// unless a host wrote there (its <c>Memory.buffer</c> is a growable SharedArrayBuffer over this array; growing that buffer
    /// from script lets script write past the memory's length, and those bytes show in the pages a later grow adds).
    /// </summary>
    byte[] Bytes => throw new NotSupportedException("This memory does not expose its bytes.");

    /// <summary>
    /// The waiter list that memory.atomic.wait32/wait64 and memory.atomic.notify of a shared memory use, so that waits and
    /// notifies of another runtime on the same bytes (JavaScript's <c>Atomics.wait</c> and <c>Atomics.notify</c>) wake those of
    /// WebAssembly and the reverse. Null until a host sets it; then the memory's own waiters keep being notified too. Only a
    /// shared memory takes one, and only once.
    /// </summary>
    IWasmWaiterList? WaiterList
    {
        get => null;
        set => throw new NotSupportedException("This memory does not take a waiter list.");
    }
}

/// <summary>
/// The waiters of a shared memory by byte address (<see cref="IWasmMemory.WaiterList"/>), which another runtime may share.
/// Every member is thread-safe.
/// </summary>
public interface IWasmWaiterList
{
    /// <summary>Adds a waiter of the byte <paramref name="address"/>, the newest; returns it for <see cref="Wait"/> and <see cref="Remove"/>.</summary>
    object Add(long address);

    /// <summary>Blocks up to <paramref name="milliseconds"/> until a notify of its address reaches <paramref name="waiter"/>; true once it has.</summary>
    bool Wait(object waiter, int milliseconds);

    /// <summary>
    /// Removes <paramref name="waiter"/> from the waiters of <paramref name="address"/>, notified or not; returns whether a notify
    /// had reached it. Once this returns, no notify reaches the waiter any more. A waiter that leaves without having been woken
    /// (a different value, a timeout, an interrupt) but was notified passes the notify on with <see cref="Notify"/>, so the notify
    /// still wakes as many waiters as it counted.
    /// </summary>
    bool Remove(long address, object waiter);

    /// <summary>Notifies at most <paramref name="count"/> waiters of the byte <paramref name="address"/>, oldest first; returns how many.</summary>
    int Notify(long address, int count);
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
