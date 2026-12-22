namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// WebIDL's integer conversions (WebIDL 3.2.4, ConvertToInt) on a number the engine already converted with ToNumber:
/// modulo for the plain types, with [EnforceRange] a TypeError for NaN, infinities and values out of range, with [Clamp]
/// rounding to even and clamping. A failed [EnforceRange] returns null; the binding throws its engine's TypeError.
/// </summary>
public static class WebIdlNumbers
{
    public static double? ToUnsignedShort(double x, bool enforceRange = false, bool clamp = false) => ConvertToInt(x, 16, false, enforceRange, clamp);

    public static double? ToShort(double x, bool enforceRange = false, bool clamp = false) => ConvertToInt(x, 16, true, enforceRange, clamp);

    public static double? ToUnsignedLong(double x, bool enforceRange = false, bool clamp = false) => ConvertToInt(x, 32, false, enforceRange, clamp);

    public static double? ToLong(double x, bool enforceRange = false, bool clamp = false) => ConvertToInt(x, 32, true, enforceRange, clamp);

    /// <summary>ConvertToInt(x, bitLength, signedness) for bit lengths up to 32.</summary>
    public static double? ConvertToInt(double x, int bitLength, bool signed, bool enforceRange = false, bool clamp = false)
    {
        var lower = signed ? -Math.Pow(2, bitLength - 1) : 0;
        var upper = signed ? Math.Pow(2, bitLength - 1) - 1 : Math.Pow(2, bitLength) - 1;
        if (x == 0)
        {
            return 0;
        }

        if (enforceRange)
        {
            if (double.IsNaN(x) || double.IsInfinity(x))
            {
                return null;
            }

            x = Math.Truncate(x);
            return x < lower || x > upper ? null : x + 0.0;
        }

        if (!double.IsNaN(x) && clamp)
        {
            return Math.Round(Math.Clamp(x, lower, upper), MidpointRounding.ToEven) + 0.0;
        }

        if (double.IsNaN(x) || double.IsInfinity(x))
        {
            return 0;
        }

        x = Math.Truncate(x);
        var modulo = Math.Pow(2, bitLength);
        x %= modulo;
        if (x < 0)
        {
            x += modulo;
        }

        return signed && x >= Math.Pow(2, bitLength - 1) ? x - modulo : x + 0.0;
    }
}
