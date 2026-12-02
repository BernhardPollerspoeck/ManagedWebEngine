using ManagedWebEngine.Core.Animations;
using ManagedWebEngine.Css;

namespace ManagedWebEngine.Core.Tests.Animations;

public sealed class EasingTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.25, 0.25)]
    [InlineData(1, 1)]
    public void Linear_returns_its_input(double input, double output) => Assert.Equal(output, Easing.Apply(EasingFunction.Linear, input), 6);

    [Fact]
    public void Ease_follows_its_cubic_bezier_curve()
    {
        Assert.Equal(0, Easing.Apply(EasingFunction.Ease, 0), 6);
        Assert.Equal(1, Easing.Apply(EasingFunction.Ease, 1), 6);
        Assert.Equal(0.8024, Easing.Apply(EasingFunction.Ease, 0.5), 3);
        Assert.Equal(0.3153, Easing.Apply(EasingFunction.EaseIn, 0.5), 3);
        Assert.Equal(0.5, Easing.Apply(EasingFunction.EaseInOut, 0.5), 3);
    }

    [Fact]
    public void Cubic_bezier_with_overshoot_and_outside_the_unit_interval()
    {
        var back = new CubicBezierEasing(0.5f, -0.5f, 0.5f, 1.5f);

        Assert.True(Easing.Apply(back, 0.1) < 0);
        Assert.True(Easing.Apply(back, 0.9) > 1);
        // Before 0 the tangent at the start continues: slope y1 / x1 = -1.
        Assert.Equal(0.1, Easing.Apply(back, -0.1), 6);
    }

    [Theory]
    [InlineData(StepPosition.JumpEnd, 0.0, 0.0)]
    [InlineData(StepPosition.JumpEnd, 0.3, 0.25)]
    [InlineData(StepPosition.JumpEnd, 0.99, 0.75)]
    [InlineData(StepPosition.JumpEnd, 1.0, 1.0)]
    [InlineData(StepPosition.JumpStart, 0.0, 0.25)]
    [InlineData(StepPosition.JumpStart, 0.3, 0.5)]
    [InlineData(StepPosition.JumpNone, 0.0, 0.0)]
    [InlineData(StepPosition.JumpNone, 0.3, 1.0 / 3)]
    [InlineData(StepPosition.JumpNone, 0.99, 1.0)]
    [InlineData(StepPosition.JumpBoth, 0.0, 0.2)]
    [InlineData(StepPosition.JumpBoth, 0.99, 0.8)]
    public void Steps_jump_at_their_position(StepPosition position, double input, double output) =>
        Assert.Equal(output, Easing.Apply(new StepsEasing(4, position), input), 6);

    [Fact]
    public void Steps_with_the_before_flag_stay_one_step_lower_at_a_step_edge() =>
        Assert.Equal(0, Easing.Apply(EasingFunction.StepStart, 0, before: true), 6);
}
