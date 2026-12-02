namespace ManagedWebEngine.Css;

/// <summary>
/// An expression of calc(), min(), max() and clamp() on lengths and percentages (CSS Values 4, 10).
/// As a specified value (<see cref="CssMath"/>) its lengths keep their units; in the computed style
/// (<see cref="LengthPercentage.Calc"/>) every length is in px and only the percentages are left for layout.
/// clamp(a, b, c) is max(a, min(b, c)); min() and max() with more arguments nest.
/// </summary>
public abstract record CalcNode
{
    /// <summary>The value in px with percentages taken of <paramref name="basis"/>; only for computed expressions (px and %).</summary>
    public abstract float Resolve(float basis);
}

public sealed record CalcLength(float Value, LengthUnit Unit) : CalcNode
{
    public override float Resolve(float basis) => Unit == LengthUnit.Px
        ? Value
        : throw new InvalidOperationException("Only computed expressions (px and %) can be resolved.");
}

public sealed record CalcPercentage(float Value) : CalcNode
{
    public override float Resolve(float basis) => Value / 100f * basis;
}

public sealed record CalcSum(CalcNode Left, CalcNode Right) : CalcNode
{
    public override float Resolve(float basis) => Left.Resolve(basis) + Right.Resolve(basis);
}

public sealed record CalcProduct(CalcNode Value, float Factor) : CalcNode
{
    public override float Resolve(float basis) => Value.Resolve(basis) * Factor;
}

public sealed record CalcMin(CalcNode Left, CalcNode Right) : CalcNode
{
    public override float Resolve(float basis) => Math.Min(Left.Resolve(basis), Right.Resolve(basis));
}

public sealed record CalcMax(CalcNode Left, CalcNode Right) : CalcNode
{
    public override float Resolve(float basis) => Math.Max(Left.Resolve(basis), Right.Resolve(basis));
}
