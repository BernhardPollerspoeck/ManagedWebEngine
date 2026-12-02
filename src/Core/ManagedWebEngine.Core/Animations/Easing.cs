using ManagedWebEngine.Css;

namespace ManagedWebEngine.Core.Animations;

/// <summary>The easing functions of CSS Easing 1: input progress in, output progress out.</summary>
internal static class Easing
{
    /// <summary>
    /// The output progress of <paramref name="function"/> at <paramref name="progress"/>. <paramref name="before"/> is the
    /// before flag of steps() (CSS Easing 1, §3.1.1): set while the animation is in its before phase.
    /// </summary>
    public static double Apply(EasingFunction function, double progress, bool before = false) => function switch
    {
        CubicBezierEasing bezier => CubicBezier(bezier, progress),
        StepsEasing steps => Steps(steps, progress, before),
        _ => progress,
    };

    private static double Steps(StepsEasing steps, double progress, bool before)
    {
        var count = steps.Steps;
        var current = Math.Floor(progress * count);
        if (steps.Position is StepPosition.JumpStart or StepPosition.JumpBoth)
        {
            current++;
        }

        if (before && Math.Abs(progress * count % 1) < 1e-12)
        {
            current--;
        }

        if (progress >= 0 && current < 0)
        {
            current = 0;
        }

        var jumps = steps.Position switch
        {
            StepPosition.JumpNone => count - 1,
            StepPosition.JumpBoth => count + 1,
            _ => count,
        };
        if (progress <= 1 && current > jumps)
        {
            current = jumps;
        }

        return current / jumps;
    }

    // y for the x = progress of the curve through (0,0), (x1,y1), (x2,y2), (1,1); outside [0, 1] the end tangents continue.
    private static double CubicBezier(CubicBezierEasing curve, double progress)
    {
        double x1 = curve.X1, y1 = curve.Y1, x2 = curve.X2, y2 = curve.Y2;
        if (progress <= 0)
        {
            var slope = x1 > 0 ? y1 / x1 : y1 == 0 && x2 > 0 ? y2 / x2 : 0;
            return slope * progress;
        }

        if (progress >= 1)
        {
            var slope = x2 < 1 ? (y2 - 1) / (x2 - 1) : x2 == 1 && y1 != 1 && x1 < 1 ? (y1 - 1) / (x1 - 1) : 0;
            return 1 + slope * (progress - 1);
        }

        // Newton's method on x(t), then bisection if it does not converge.
        var t = progress;
        for (var i = 0; i < 8; i++)
        {
            var error = Bezier(x1, x2, t) - progress;
            if (Math.Abs(error) < 1e-7)
            {
                return Bezier(y1, y2, t);
            }

            var derivative = BezierDerivative(x1, x2, t);
            if (Math.Abs(derivative) < 1e-6)
            {
                break;
            }

            t -= error / derivative;
        }

        double low = 0, high = 1;
        t = progress;
        for (var i = 0; i < 60; i++)
        {
            var x = Bezier(x1, x2, t);
            if (Math.Abs(x - progress) < 1e-7)
            {
                break;
            }

            if (x < progress)
            {
                low = t;
            }
            else
            {
                high = t;
            }

            t = (low + high) / 2;
        }

        return Bezier(y1, y2, t);
    }

    private static double Bezier(double p1, double p2, double t) => ((((1 - 3 * p2 + 3 * p1) * t) + (3 * p2 - 6 * p1)) * t + 3 * p1) * t;

    private static double BezierDerivative(double p1, double p2, double t) => (3 * (1 - 3 * p2 + 3 * p1) * t + 2 * (3 * p2 - 6 * p1)) * t + 3 * p1;
}
