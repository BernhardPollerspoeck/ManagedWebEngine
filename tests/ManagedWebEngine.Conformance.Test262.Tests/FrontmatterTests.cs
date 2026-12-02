namespace ManagedWebEngine.Conformance.Test262.Tests;

public sealed class FrontmatterTests
{
    [Fact]
    public void Inline_lists_flags_and_negative_are_read()
    {
        var meta = Frontmatter.Parse("""
            // Copyright
            /*---
            esid: sec-x
            description: >
              A test: with a colon
            includes: [compareArray.js, propertyHelper.js]
            flags: [onlyStrict, async]
            features: [Symbol, BigInt]
            negative:
              phase: parse
              type: SyntaxError
            ---*/
            $DONOTEVALUATE();
            """);

        Assert.Equal(["compareArray.js", "propertyHelper.js"], meta.Includes);
        Assert.True(meta.OnlyStrict);
        Assert.True(meta.Async);
        Assert.False(meta.NoStrict);
        Assert.Equal(["Symbol", "BigInt"], meta.Features);
        Assert.Equal("parse", meta.NegativePhase);
        Assert.Equal("SyntaxError", meta.NegativeType);
    }

    [Fact]
    public void Block_lists_are_read()
    {
        var meta = Frontmatter.Parse("""
            /*---
            includes:
              - asyncHelpers.js
              - compareArray.js
            flags:
              - noStrict
              - raw
            features:
              - async-iteration
            ---*/
            """);

        Assert.Equal(["asyncHelpers.js", "compareArray.js"], meta.Includes);
        Assert.True(meta.NoStrict);
        Assert.True(meta.Raw);
        Assert.Equal(["async-iteration"], meta.Features);
        Assert.Null(meta.NegativeType);
    }

    [Theory]
    [InlineData("module", true, false)]
    [InlineData("CanBlockIsTrue", false, true)]
    [InlineData("CanBlockIsFalse", false, true)]
    public void Module_and_CanBlock_flags_are_recognised(string flag, bool module, bool canBlock)
    {
        var meta = Frontmatter.Parse($"/*---\nflags: [{flag}]\n---*/");

        Assert.Equal(module, meta.Module);
        Assert.Equal(canBlock, meta.CanBlock);
    }

    [Fact]
    public void A_file_without_frontmatter_has_no_metadata()
    {
        var meta = Frontmatter.Parse("var x = 1;");

        Assert.Empty(meta.Includes);
        Assert.Empty(meta.Flags);
        Assert.Null(meta.NegativePhase);
    }
}
