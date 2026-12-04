using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Wasm.Compiler.Tests;

/// <summary>The decoder of the binary format: malformed modules fail with the specification's "malformed" category.</summary>
public sealed class DecoderTests
{
    private static readonly byte[] Header = [0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00];

    private static WasmCompileError Malformed(byte[] bytes)
    {
        var error = Assert.Throws<WasmCompileError>(() => ModuleDecoder.Decode(bytes));
        Assert.Equal(WasmCompileErrorKind.Malformed, error.Kind);
        return error;
    }

    public static TheoryData<byte[], string> MalformedModules() => new()
    {
        { [], "unexpected end" },
        { [0x00, 0x61, 0x73, 0x6E, 0x01, 0x00, 0x00, 0x00], "magic header not detected" },
        { [0x00, 0x61, 0x73, 0x6D, 0x02, 0x00, 0x00, 0x00], "unknown binary version" },
        { [0x00, 0x61, 0x73, 0x6D, 0x01, 0x00], "unexpected end" },
        // A section whose size runs past the end of the module.
        { [.. Header, 0x01, 0x10, 0x00], "unexpected end" },
        // An unknown section id.
        { [.. Header, 0x0E, 0x00], "malformed section id" },
        // The type section after the function section.
        { [.. Header, 0x03, 0x01, 0x00, 0x01, 0x01, 0x00], "unexpected content after last section" },
        // A section that holds more than its contents.
        { [.. Header, 0x01, 0x02, 0x00, 0x00], "section size mismatch" },
        // A u32 with six bytes, and a fifth byte with bits above 32.
        { [.. Header, 0x01, 0x06, 0x80, 0x80, 0x80, 0x80, 0x80, 0x00], "integer representation too long" },
        { [.. Header, 0x01, 0x05, 0x80, 0x80, 0x80, 0x80, 0x10], "integer too large" },
        // A function type with a value type that does not exist.
        { [.. Header, 0x01, 0x05, 0x01, 0x60, 0x01, 0x10, 0x00], "malformed value type" },
        { [.. Header, 0x01, 0x04, 0x01, 0x61, 0x00, 0x00], "malformed function type" },
        // One function declared, no code section.
        { [.. Header, 0x01, 0x04, 0x01, 0x60, 0x00, 0x00, 0x03, 0x02, 0x01, 0x00], "function and code section have inconsistent lengths" },
        // A data count of 1 without data.
        { [.. Header, 0x0C, 0x01, 0x01], "data count and data section have inconsistent lengths" },
        // A name that is not UTF-8.
        { [.. Header, 0x00, 0x02, 0x01, 0xFF], "malformed UTF-8 encoding" },
        // A mutability flag of 2.
        { [.. Header, 0x06, 0x06, 0x01, 0x7F, 0x02, 0x41, 0x00, 0x0B], "malformed mutability" },
        // An import of kind 5.
        { [.. Header, 0x02, 0x05, 0x01, 0x00, 0x00, 0x05, 0x00], "malformed import kind" },
        // Too many locals.
        { [.. Header, 0x01, 0x04, 0x01, 0x60, 0x00, 0x00, 0x03, 0x02, 0x01, 0x00, 0x0A, 0x0A, 0x01, 0x08, 0x02, 0x80, 0xAD, 0xE2, 0x04, 0x7F, 0x00, 0x0B], "too many locals" },
    };

    [Theory]
    [MemberData(nameof(MalformedModules))]
    public void Malformed_modules_fail_to_decode(byte[] bytes, string reason)
    {
        Assert.Equal(reason, Malformed(bytes).Reason);
    }

    [Fact]
    public void An_empty_module_decodes()
    {
        var module = ModuleDecoder.Decode(Header);

        Assert.Empty(module.Functions);
        Assert.Empty(module.CustomSections);
    }

    [Fact]
    public void Every_section_decodes_into_the_index_spaces()
    {
        var builder = new WasmModuleBuilder();
        var type = new WasmFunctionType([WasmValueType.I32], [WasmValueType.I64]);
        builder.ImportFunction("m", "f", type);
        builder.ImportGlobal("m", "g", new WasmGlobalType(WasmValueType.F32, false));
        builder.AddFunction(type, new WasmCode().LocalGet(0).Op(0xAC));
        builder.AddTable(new WasmTableType(WasmValueType.ExternRef, new WasmLimits(1, 5)));
        builder.AddMemory(new WasmMemoryType(new WasmLimits(2, 3)));
        builder.AddGlobal(new WasmGlobalType(WasmValueType.I64, true), new WasmCode().I64Const(-9));
        builder.Export("f", WasmExternKind.Function, 1);
        builder.SetStart(0);
        builder.AddPassiveElements(1);
        builder.AddActiveData(8, [1, 2]);
        builder.AddPassiveData([3]);
        builder.AddCustomSection("c", [9]);

        var module = ModuleDecoder.Decode(builder.Build());

        Assert.Equal(1, module.ImportedFunctions);
        Assert.Equal([type, type], module.Functions);
        Assert.Equal([new WasmGlobalType(WasmValueType.F32, false), new WasmGlobalType(WasmValueType.I64, true)], module.GlobalTypes);
        Assert.Equal(-9, module.Globals[0].Init.Value);
        Assert.Equal(new WasmLimits(1, 5), module.Tables[0].Limits);
        Assert.Equal(new WasmLimits(2, 3), module.Memories[0].Limits);
        Assert.Equal(0u, module.Start);
        Assert.Equal(SegmentMode.Passive, module.Elements[0].Mode);
        Assert.Equal([SegmentMode.Active, SegmentMode.Passive], module.Data.Select(d => d.Mode));
        Assert.Equal(2u, module.DataCount);
        Assert.Equal("c", module.CustomSections[0].Name);
        Assert.Equal("f", module.Exports[0].Name);
    }

    [Theory]
    [InlineData(new byte[] { 0x7F }, -1L)]
    [InlineData(new byte[] { 0x80, 0x7F }, -128L)]
    [InlineData(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x07 }, int.MaxValue)]
    [InlineData(new byte[] { 0x80, 0x80, 0x80, 0x80, 0x78 }, int.MinValue)]
    public void Signed_leb128_decodes(byte[] bytes, long expected)
    {
        Assert.Equal(expected, new WasmReader(bytes, 0, bytes.Length).S32());
    }

    [Fact]
    public void Signed_leb128_with_bits_beyond_its_width_is_malformed()
    {
        byte[] bytes = [0x80, 0x80, 0x80, 0x80, 0x70];

        var error = Assert.Throws<WasmCompileError>(() => new WasmReader(bytes, 0, bytes.Length).S32());

        Assert.Equal("integer too large", error.Reason);
    }
}
