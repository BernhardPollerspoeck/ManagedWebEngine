using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Wasm.Compiler.Tests;

/// <summary>The validator (WebAssembly 2.0): invalid modules fail with the specification's "invalid" category and wording.</summary>
public sealed class ValidatorTests
{
    private static readonly WasmValueType I32 = WasmValueType.I32;

    private static WasmFunctionType Fn(WasmValueType[] parameters, params WasmValueType[] results) => new(parameters, results);

    private static string Invalid(WasmModuleBuilder builder)
    {
        var error = new WasmCompilerEngine().Validate(builder.Build());
        Assert.NotNull(error);
        Assert.Equal(WasmCompileErrorKind.Invalid, error.Kind);
        return error.Reason;
    }

    private static string InvalidBody(WasmFunctionType type, WasmCode body, Action<WasmModuleBuilder>? setup = null)
    {
        var builder = new WasmModuleBuilder();
        setup?.Invoke(builder);
        builder.AddFunction(type, body);
        return Invalid(builder);
    }

    [Fact]
    public void Operand_types_must_match()
    {
        Assert.Equal("type mismatch", InvalidBody(Fn([], I32), new WasmCode().I64Const(1)));
        Assert.Equal("type mismatch", InvalidBody(Fn([], I32), new WasmCode().I32Const(1).F32Const(1).Op(0x6A)));
        Assert.Equal("type mismatch", InvalidBody(Fn([]), new WasmCode().Op(0x6A)));
        Assert.Equal("type mismatch", InvalidBody(Fn([]), new WasmCode().I32Const(1)));
        Assert.Equal("type mismatch", InvalidBody(Fn([], I32), new WasmCode().I32Const(1).If(0x7F).I32Const(2).End()));
        Assert.Equal("type mismatch", InvalidBody(Fn([]), new WasmCode().Op(0xD0, 0x70).Op(0xD0, 0x70).I32Const(1).Op(0x1B).Op(0x1A)));
    }

    [Fact]
    public void Code_after_an_unconditional_branch_is_stack_polymorphic()
    {
        var builder = new WasmModuleBuilder();
        builder.AddFunction(Fn([], I32), new WasmCode().Op(0x00).Op(0x6A));
        builder.AddFunction(Fn([], I32), new WasmCode().Block(0x7F).I32Const(1).Br(0).Op(0x1A).Op(0x1A).End());

        Assert.Null(new WasmCompilerEngine().Validate(builder.Build()));
        Assert.Equal("type mismatch", InvalidBody(Fn([], I32), new WasmCode().Op(0x00).I64Const(1).Op(0x6A)));
    }

    [Fact]
    public void Indices_must_exist()
    {
        Assert.Equal("unknown local", InvalidBody(Fn([]), new WasmCode().LocalGet(0).Op(0x1A)));
        Assert.Equal("unknown global", InvalidBody(Fn([]), new WasmCode().GlobalGet(0).Op(0x1A)));
        Assert.Equal("unknown function", InvalidBody(Fn([]), new WasmCode().Call(7)));
        Assert.Equal("unknown label", InvalidBody(Fn([]), new WasmCode().Br(1)));
        Assert.Equal("unknown table", InvalidBody(Fn([]), new WasmCode().I32Const(0).CallIndirect(0)));
        Assert.Equal("unknown memory 0", InvalidBody(Fn([], I32), new WasmCode().I32Const(0).Memory(0x28, 2)));
        Assert.Equal("unknown type", InvalidBody(Fn([]), new WasmCode().Block(0x09).End()));
        Assert.Equal("unknown elem segment", InvalidBody(Fn([]), new WasmCode().Prefixed(13, 0)));
    }

    [Fact]
    public void Memory_rules()
    {
        void Memory(WasmModuleBuilder b) => b.AddMemory(new WasmMemoryType(new WasmLimits(1)));

        Assert.Equal("alignment must not be larger than natural", InvalidBody(Fn([], I32), new WasmCode().I32Const(0).Memory(0x28, 3), Memory));

        var tooLarge = new WasmModuleBuilder();
        tooLarge.AddMemory(new WasmMemoryType(new WasmLimits(65537)));
        Assert.StartsWith("memory size must be at most 65536 pages", Invalid(tooLarge));

        var minAboveMax = new WasmModuleBuilder();
        minAboveMax.AddMemory(new WasmMemoryType(new WasmLimits(2, 1)));
        Assert.Equal("size minimum must not be greater than maximum", Invalid(minAboveMax));

        var two = new WasmModuleBuilder();
        two.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        two.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        Assert.Equal("multiple memories", Invalid(two));
    }

    [Fact]
    public void Memory_init_without_a_data_count_section_is_malformed()
    {
        var builder = new WasmModuleBuilder { WriteDataCount = false };
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        builder.AddPassiveData([1]);
        builder.AddFunction(Fn([]), new WasmCode().I32Const(0).I32Const(0).I32Const(1).Prefixed(8, 0, 0));

        var error = new WasmCompilerEngine().Validate(builder.Build());

        Assert.Equal(WasmCompileErrorKind.Malformed, error?.Kind);
        Assert.Equal("data count section required", error?.Reason);
    }

    [Fact]
    public void Globals_and_constant_expressions()
    {
        var immutable = new WasmModuleBuilder();
        var g = immutable.AddGlobal(new WasmGlobalType(I32, false), new WasmCode().I32Const(1));
        immutable.AddFunction(Fn([]), new WasmCode().I32Const(2).GlobalSet((uint)g));
        Assert.Equal("global is immutable", Invalid(immutable));

        var mismatch = new WasmModuleBuilder();
        mismatch.AddGlobal(new WasmGlobalType(I32, false), new WasmCode().I64Const(1));
        Assert.Equal("type mismatch", Invalid(mismatch));

        // Extended constant expressions (WebAssembly 3.0): i32/i64 add, sub and mul are constant, division is not.
        var extended = new WasmModuleBuilder();
        extended.AddGlobal(new WasmGlobalType(I32, false), new WasmCode().I32Const(1).I32Const(2).Op(0x6A));
        Assert.Null(new WasmCompilerEngine().Validate(extended.Build()));

        var notConstant = new WasmModuleBuilder();
        notConstant.AddGlobal(new WasmGlobalType(I32, false), new WasmCode().I32Const(1).I32Const(2).Op(0x6D));
        Assert.Equal("constant expression required", Invalid(notConstant));

        var leftOver = new WasmModuleBuilder();
        leftOver.AddGlobal(new WasmGlobalType(I32, false), new WasmCode().I32Const(1).I32Const(2));
        Assert.Equal("type mismatch", Invalid(leftOver));

        // A global may read the immutable globals before it (WebAssembly 3.0), not the ones after it.
        var earlier = new WasmModuleBuilder();
        earlier.AddGlobal(new WasmGlobalType(I32, false), new WasmCode().I32Const(1));
        earlier.AddGlobal(new WasmGlobalType(I32, false), new WasmCode().GlobalGet(0));
        Assert.Null(new WasmCompilerEngine().Validate(earlier.Build()));

        var later = new WasmModuleBuilder();
        later.AddGlobal(new WasmGlobalType(I32, false), new WasmCode().GlobalGet(1));
        later.AddGlobal(new WasmGlobalType(I32, false), new WasmCode().I32Const(1));
        Assert.Equal("unknown global", Invalid(later));
    }

    [Fact]
    public void Function_references_must_be_declared()
    {
        var undeclared = new WasmModuleBuilder();
        undeclared.AddFunction(Fn([], WasmValueType.FuncRef), new WasmCode().Op(0xD2).U32(0));
        Assert.Equal("undeclared function reference", Invalid(undeclared));

        var declared = new WasmModuleBuilder();
        declared.AddFunction(Fn([], WasmValueType.FuncRef), new WasmCode().Op(0xD2).U32(0));
        declared.AddDeclarativeElements(0);
        Assert.Null(new WasmCompilerEngine().Validate(declared.Build()));
    }

    [Fact]
    public void Module_level_rules()
    {
        var duplicate = new WasmModuleBuilder();
        duplicate.AddFunction(Fn([]), new WasmCode());
        duplicate.Export("a", WasmExternKind.Function, 0);
        duplicate.Export("a", WasmExternKind.Function, 0);
        Assert.Equal("duplicate export name", Invalid(duplicate));

        var start = new WasmModuleBuilder();
        start.SetStart(start.AddFunction(Fn([I32]), new WasmCode()));
        Assert.Equal("start function", Invalid(start));

        var element = new WasmModuleBuilder();
        element.AddFunction(Fn([]), new WasmCode());
        element.AddTable(new WasmTableType(WasmValueType.ExternRef, new WasmLimits(1)));
        element.AddActiveElements(0, 0, 0);
        Assert.Equal("type mismatch", Invalid(element));

        var table = new WasmModuleBuilder();
        table.AddTable(new WasmTableType(WasmValueType.FuncRef, new WasmLimits(10_000_001)));
        Assert.Equal("table size must be at most 10000000 elements", Invalid(table));

        var export = new WasmModuleBuilder();
        export.Export("m", WasmExternKind.Memory, 0);
        Assert.Equal("unknown memory", Invalid(export));
    }
}
