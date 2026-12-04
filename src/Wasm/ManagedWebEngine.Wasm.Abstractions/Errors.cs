namespace ManagedWebEngine.Wasm;

/// <summary>The base of every WebAssembly error of the engine.</summary>
public abstract class WasmException : Exception
{
    protected WasmException(string message) : base(message)
    {
    }
}

/// <summary>The specification's error categories of a module that does not compile.</summary>
public enum WasmCompileErrorKind
{
    /// <summary>The binary is malformed (decoding fails).</summary>
    Malformed,
    /// <summary>The module decodes but is invalid (validation fails).</summary>
    Invalid,
    /// <summary>The module uses a feature the engine does not compile yet; <see cref="WasmCompileError.Feature"/> names it.</summary>
    Unsupported,
}

/// <summary>A module that does not decode, does not validate or uses an unsupported feature (CompileError in JS).</summary>
public sealed class WasmCompileError : WasmException
{
    public WasmCompileError(WasmCompileErrorKind kind, string message, long offset = -1, string? feature = null)
        : base(offset >= 0 ? $"{message} (at byte {offset})" : message)
    {
        Kind = kind;
        Reason = message;
        Offset = offset;
        Feature = feature;
    }

    public WasmCompileErrorKind Kind { get; }

    /// <summary>The message without the offset, in the wording of the specification's tests (e.g. "type mismatch").</summary>
    public string Reason { get; }

    /// <summary>The byte offset in the module where the error was found, or -1.</summary>
    public long Offset { get; }

    /// <summary>For <see cref="WasmCompileErrorKind.Unsupported"/>: the feature (e.g. "SIMD", "exception handling").</summary>
    public string? Feature { get; }
}

/// <summary>An import that is missing or does not match its declared type (LinkError in JS).</summary>
public sealed class WasmLinkError : WasmException
{
    public WasmLinkError(string message) : base(message)
    {
    }
}

/// <summary>The kinds of trap.</summary>
public enum WasmTrapKind
{
    Unreachable,
    /// <summary>A memory access, memory.init/copy/fill or an active data segment outside the memory.</summary>
    MemoryOutOfBounds,
    /// <summary>A table access, table.init/copy/fill, an active element segment or call_indirect outside the table.</summary>
    TableOutOfBounds,
    IntegerDivideByZero,
    IntegerOverflow,
    /// <summary>A trapping float-to-int conversion of NaN.</summary>
    InvalidConversionToInteger,
    IndirectCallTypeMismatch,
    /// <summary>A null reference where a function is needed (an uninitialized table element in call_indirect).</summary>
    NullReference,
    /// <summary>The call stack is exhausted (see <see cref="WasmExhaustionError"/>).</summary>
    CallStackExhausted,
    /// <summary>An atomic access (or memory.atomic.wait/notify) at an address that is not a multiple of its size (threads).</summary>
    UnalignedAtomic,
    /// <summary>memory.atomic.wait32/wait64 on a memory that is not shared.</summary>
    ExpectedSharedMemory,
    /// <summary>memory.atomic.wait32/wait64 on a thread that may not block (see <see cref="WasmThread.MayBlock"/>), such as a window's thread.</summary>
    WaitNotAllowed,
}

/// <summary>A trap (RuntimeError in JS).</summary>
public class WasmRuntimeError : WasmException
{
    public WasmRuntimeError(WasmTrapKind trap) : this(trap, DefaultMessage(trap))
    {
    }

    public WasmRuntimeError(WasmTrapKind trap, string message) : base(message)
    {
        Trap = trap;
    }

    public WasmTrapKind Trap { get; }

    private static string DefaultMessage(WasmTrapKind trap) => trap switch
    {
        WasmTrapKind.Unreachable => "unreachable",
        WasmTrapKind.MemoryOutOfBounds => "out of bounds memory access",
        WasmTrapKind.TableOutOfBounds => "out of bounds table access",
        WasmTrapKind.IntegerDivideByZero => "integer divide by zero",
        WasmTrapKind.IntegerOverflow => "integer overflow",
        WasmTrapKind.InvalidConversionToInteger => "invalid conversion to integer",
        WasmTrapKind.IndirectCallTypeMismatch => "indirect call type mismatch",
        WasmTrapKind.NullReference => "uninitialized element",
        WasmTrapKind.CallStackExhausted => "call stack exhausted",
        WasmTrapKind.UnalignedAtomic => "unaligned atomic",
        WasmTrapKind.ExpectedSharedMemory => "expected shared memory",
        WasmTrapKind.WaitNotAllowed => "atomics wait not allowed on this thread",
        _ => trap.ToString(),
    };
}

/// <summary>
/// The call stack is exhausted: too deep a recursion. A RuntimeError in JS; the engine checks the depth itself and never
/// lets the process's stack overflow.
/// </summary>
public sealed class WasmExhaustionError : WasmRuntimeError
{
    public WasmExhaustionError() : base(WasmTrapKind.CallStackExhausted)
    {
    }
}

/// <summary>A running call was stopped through its <see cref="WasmInterrupt"/> (for example by the script timeout).</summary>
public sealed class WasmInterruptedError : WasmException
{
    public WasmInterruptedError() : base("The WebAssembly call was interrupted.")
    {
    }
}
