using ManagedWebEngine.Wasm;
using ManagedWebEngine.Wasm.Text;

namespace ManagedWebEngine.Conformance.WasmSpec.Tests;

public sealed class ValueMatcherTests
{
    [Theory]
    [InlineData(0x7fc00000, true, true)]
    [InlineData(unchecked((int)0xffc00000), true, true)]
    [InlineData(0x7fc00001, false, true)]
    [InlineData(0x7fa00000, false, false)]
    [InlineData(0x3f800000, false, false)]
    public void F32_nan_patterns(int bits, bool canonical, bool arithmetic)
    {
        Assert.Equal(canonical, ValueMatcher.IsCanonicalNan(bits));
        Assert.Equal(arithmetic, ValueMatcher.IsArithmeticNan(bits));
        var value = WasmValue.F32(BitConverter.Int32BitsToSingle(bits));
        Assert.Equal(canonical, ValueMatcher.Matches(value, new WastValue("f32", [], "nan:canonical")));
        Assert.Equal(arithmetic, ValueMatcher.Matches(value, new WastValue("f32", [], "nan:arithmetic")));
    }

    [Theory]
    [InlineData(0x7ff8000000000000, true, true)]
    [InlineData(unchecked((long)0xfff8000000000000), true, true)]
    [InlineData(0x7ff8000000000001, false, true)]
    [InlineData(0x7ff4000000000000, false, false)]
    public void F64_nan_patterns(long bits, bool canonical, bool arithmetic)
    {
        Assert.Equal(canonical, ValueMatcher.IsCanonicalNan(bits));
        Assert.Equal(arithmetic, ValueMatcher.IsArithmeticNan(bits));
    }

    [Fact]
    public void A_v128_result_is_compared_lane_by_lane_with_a_nan_pattern_per_lane()
    {
        // f32x4: lane 0 canonical NaN, lane 1 1.0, lanes 2 and 3 arithmetic NaN.
        var actual = WasmValue.V128(0x3f800000_7fc00000, unchecked((long)0xffc00001_7fc00005));
        var expected = new WastValue("v128", [.. new byte[4], .. BitConverter.GetBytes(1.0f), .. new byte[8]])
        {
            Shape = "f32x4",
            LanePatterns = ["nan:canonical", null, "nan:arithmetic", "nan:arithmetic"],
        };
        Assert.True(ValueMatcher.Matches(actual, expected));

        var wrongLane = expected with { LanePatterns = ["nan:canonical", null, "nan:canonical", "nan:arithmetic"] };
        Assert.False(ValueMatcher.Matches(actual, wrongLane));
    }

    [Fact]
    public void Numbers_match_bit_for_bit_and_by_type()
    {
        Assert.True(ValueMatcher.Matches(WasmValue.I32(-1), new WastValue("i32", BitConverter.GetBytes(uint.MaxValue))));
        Assert.False(ValueMatcher.Matches(WasmValue.I64(-1), new WastValue("i32", BitConverter.GetBytes(uint.MaxValue))));
        Assert.False(ValueMatcher.Matches(WasmValue.F32(-0.0f), new WastValue("f32", BitConverter.GetBytes(0.0f))));
    }

    [Fact]
    public void An_argument_keeps_its_nan_payload()
    {
        var value = ValueMatcher.ToValue(new WastValue("f32", BitConverter.GetBytes(unchecked((int)0xff80f1e2))), WasmValueType.F32);

        Assert.Equal(unchecked((int)0xff80f1e2), (int)value.Bits);
    }

    [Fact]
    public void References_match_null_host_index_and_either()
    {
        var host = WasmValue.ExternRef(new HostReference(3));
        Assert.True(ValueMatcher.Matches(host, new WastValue("ref.extern", []) { HostIndex = 3 }));
        Assert.False(ValueMatcher.Matches(host, new WastValue("ref.extern", []) { HostIndex = 4 }));
        Assert.True(ValueMatcher.Matches(WasmValue.FuncRef(null), new WastValue("ref.null", []) { HeapType = "func" }));
        Assert.False(ValueMatcher.Matches(WasmValue.FuncRef(null), new WastValue("ref.func", [])));

        var either = new WastResult([new WastValue("i32", BitConverter.GetBytes(1)), new WastValue("i32", BitConverter.GetBytes(2))]);
        Assert.True(ValueMatcher.Matches(WasmValue.I32(2), either));
        Assert.False(ValueMatcher.Matches(WasmValue.I32(3), either));
    }
}
