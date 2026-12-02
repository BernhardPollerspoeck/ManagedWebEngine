namespace ManagedWebEngine.Css;

/// <summary>
/// An easing function (CSS Easing 1): linear, cubic-bezier() or steps(). The keywords are resolved by the parser:
/// ease, ease-in, ease-out and ease-in-out to their cubic Bézier curves, step-start and step-end to steps().
/// </summary>
public abstract record EasingFunction
{
    public static EasingFunction Linear { get; } = new LinearEasing();

    public static EasingFunction Ease { get; } = new CubicBezierEasing(0.25f, 0.1f, 0.25f, 1);

    public static EasingFunction EaseIn { get; } = new CubicBezierEasing(0.42f, 0, 1, 1);

    public static EasingFunction EaseOut { get; } = new CubicBezierEasing(0, 0, 0.58f, 1);

    public static EasingFunction EaseInOut { get; } = new CubicBezierEasing(0.42f, 0, 0.58f, 1);

    public static EasingFunction StepStart { get; } = new StepsEasing(1, StepPosition.JumpStart);

    public static EasingFunction StepEnd { get; } = new StepsEasing(1, StepPosition.JumpEnd);
}

/// <summary>The keyword linear: output equals input.</summary>
public sealed record LinearEasing : EasingFunction;

/// <summary>cubic-bezier(x1, y1, x2, y2); X1 and X2 are between 0 and 1.</summary>
public sealed record CubicBezierEasing(float X1, float Y1, float X2, float Y2) : EasingFunction;

/// <summary>steps(n, position); start is JumpStart, end is JumpEnd. Steps is at least 1 (at least 2 for JumpNone).</summary>
public sealed record StepsEasing(int Steps, StepPosition Position) : EasingFunction;

public enum StepPosition : byte { JumpEnd, JumpStart, JumpNone, JumpBoth }

public enum AnimationDirection : byte { Normal, Reverse, Alternate, AlternateReverse }

public enum AnimationFillMode : byte { None, Forwards, Backwards, Both }

public enum AnimationPlayState : byte { Running, Paused }
