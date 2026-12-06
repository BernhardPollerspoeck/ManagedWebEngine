using System.Text;
using ManagedWebEngine.Css;

namespace ManagedWebEngine.Layout.Inline;

/// <summary>
/// Which characters stand upright in a vertical line (CSS Writing Modes 4 §5.1, UAX #50): with text-orientation mixed the
/// characters of Vertical_Orientation U and Tu (CJK, kana, Hangul, symbols) stand upright and the rest (R, Tr: Latin, digits,
/// brackets) is turned clockwise; upright sets every character upright, sideways and the sideways-* writing modes none.
/// </summary>
internal static partial class VerticalOrientation
{
    /// <summary>True when the code point stands upright under text-orientation mixed (Vertical_Orientation U or Tu).</summary>
    public static bool IsUpright(int codePoint)
    {
        var index = Array.BinarySearch(UprightStarts, codePoint);
        if (index < 0)
        {
            index = ~index - 1;
        }

        return index >= 0 && codePoint <= UprightEnds[index];
    }

    /// <summary>True when the character at <paramref name="index"/> of <paramref name="text"/> stands upright in <paramref name="style"/>.</summary>
    public static bool IsUpright(ComputedStyle style, string text, int index)
    {
        if (style.WritingMode is WritingMode.SidewaysRl or WritingMode.SidewaysLr || style.TextOrientation == TextOrientation.Sideways
            || (uint)index >= (uint)text.Length)
        {
            return false;
        }

        if (style.TextOrientation == TextOrientation.Upright)
        {
            return true;
        }

        return Rune.TryGetRuneAt(text, index, out var rune) && IsUpright(rune.Value);
    }
}
