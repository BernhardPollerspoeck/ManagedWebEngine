using System.Globalization;
using System.Text;

namespace ManagedWebEngine.Css;

/// <summary>
/// The text of a counter value in a list style (CSS Counter Styles 3), shared by the layout's counters and list markers and
/// the margin boxes of printed pages (#1455).
/// </summary>
public static class CounterFormat
{
    /// <summary>
    /// A counter value in a list style the engine knows; the alphabetic styles below 1 and roman outside 1 to 3999 fall
    /// back to decimal (CSS Counter Styles 3, §6).
    /// </summary>
    public static string Format(int value, ListStyleType type)
    {
        switch (type)
        {
            case ListStyleType.None:
                return string.Empty;
            case ListStyleType.Disc:
                return "•";
            case ListStyleType.Circle:
                return "◦";
            case ListStyleType.Square:
                return "▪";
            case ListStyleType.DisclosureOpen:
                return "▾";
            case ListStyleType.DisclosureClosed:
                return "▸";
            case ListStyleType.LowerAlpha or ListStyleType.UpperAlpha when value >= 1:
                var letters = new StringBuilder();
                for (long rest = value; rest > 0; rest = (rest - 1) / 26)
                {
                    letters.Insert(0, (char)((type == ListStyleType.LowerAlpha ? 'a' : 'A') + (int)((rest - 1) % 26)));
                }

                return letters.ToString();
            case ListStyleType.LowerRoman or ListStyleType.UpperRoman when value is >= 1 and <= 3999:
                ReadOnlySpan<int> values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
                string[] symbols = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
                var roman = new StringBuilder();
                var remaining = value;
                for (var i = 0; i < values.Length; i++)
                {
                    for (; remaining >= values[i]; remaining -= values[i])
                    {
                        roman.Append(symbols[i]);
                    }
                }

                return type == ListStyleType.LowerRoman ? roman.ToString().ToLowerInvariant() : roman.ToString();
            default:
                return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
