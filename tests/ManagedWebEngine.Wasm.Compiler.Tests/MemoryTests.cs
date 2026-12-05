using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ManagedWebEngine.Wasm.Compiler.Tests;

/// <summary>
/// The linear memory in a pinned managed array (#1253): its limit of whole pages in the largest array, and the address compiled
/// code reads, which follows the array when the memory grows.
/// </summary>
public sealed class MemoryTests
{
    [Fact]
    public void The_limit_is_the_whole_pages_of_the_largest_managed_array()
    {
        Assert.Equal(32767u, Memory.MaximumPages);
        Assert.Throws<OutOfMemoryException>(() => new Memory(new WasmMemoryType(new WasmLimits(Memory.MaximumPages + 1))));
        Assert.Throws<OutOfMemoryException>(() => new WasmCompilerEngine().CreateMemory(new WasmMemoryType(new WasmLimits(Memory.MaximumPages + 1))));
    }

    [Fact]
    public void Growing_beyond_the_limit_fails_without_allocating_even_when_the_declared_maximum_is_higher()
    {
        var memory = new Memory(new WasmMemoryType(new WasmLimits(0, WasmMemoryType.MaximumPages)));

        Assert.Equal(-1, memory.Grow(Memory.MaximumPages + 1));
        Assert.Equal(0u, memory.Pages);
        Assert.Empty(memory.Bytes);
    }

    [Fact]
    public unsafe void Base_points_at_the_current_array_also_after_growing()
    {
        var memory = new Memory(new WasmMemoryType(new WasmLimits(1, 3)));
        var before = memory.Bytes;
        before[5] = 7;

        Assert.True(memory.Base == Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(before)));
        Assert.Equal(1, memory.Grow(1));

        var after = memory.Bytes;
        Assert.NotSame(before, after);
        Assert.True(memory.Base == Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(after)));
        Assert.Equal(2 * WasmMemoryType.PageSize, memory.Length);
        Assert.Equal(after.LongLength, memory.Length);
        Assert.Equal(7, memory.Base[5]);
    }
}
