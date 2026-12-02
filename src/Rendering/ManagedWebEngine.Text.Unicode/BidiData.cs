namespace ManagedWebEngine.Text.Unicode;

/// <summary>The Bidi_Class values of UAX #9.</summary>
internal enum BidiClass : byte
{
    L, R, AL, EN, ES, ET, AN, CS, NSM, BN, B, S, WS, ON, LRE, LRO, RLE, RLO, PDF, LRI, RLI, FSI, PDI,
}

/// <summary>Lookups in the generated Unicode bidi tables (BidiData.Generated.cs).</summary>
internal static partial class BidiData
{
    public static BidiClass ClassOf(int codePoint)
    {
        var index = Array.BinarySearch(RangeStarts, codePoint);
        return RangeClasses[index >= 0 ? index : ~index - 1];
    }

    /// <summary>The closing bracket of an opening paired bracket; null for every other code point.</summary>
    public static int? ClosingBracketOf(int codePoint)
    {
        foreach (var (open, close) in BracketPairs)
        {
            if (open == codePoint)
            {
                return close;
            }
        }

        return null;
    }

    public static bool IsClosingBracket(int codePoint)
    {
        foreach (var (_, close) in BracketPairs)
        {
            if (close == codePoint)
            {
                return true;
            }
        }

        return false;
    }
}
