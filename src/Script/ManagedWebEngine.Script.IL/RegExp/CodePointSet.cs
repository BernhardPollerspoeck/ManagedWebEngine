using System.Collections.Concurrent;
using System.Globalization;

namespace ManagedWebEngine.Script.IL;

/// <summary>A set of code points as sorted, disjoint, non-adjacent inclusive ranges: the classes of the translator.</summary>
internal sealed class CodePointSet
{
    public const int MaxCodePoint = 0x10FFFF;

    private static readonly ConcurrentDictionary<string, CodePointSet> Categories = new(StringComparer.Ordinal);
    private static byte[]? s_categoryOf;

    public CodePointSet()
    {
    }

    public CodePointSet(IEnumerable<(int Low, int High)> ranges)
    {
        foreach (var (low, high) in ranges)
        {
            Ranges.Add((low, high));
        }

        Normalize();
    }

    public List<(int Low, int High)> Ranges { get; } = [];

    public bool IsEmpty => Ranges.Count == 0;

    public static CodePointSet Of(params (int Low, int High)[] ranges) => new(ranges);

    public static readonly CodePointSet Digits = Of(('0', '9'));

    public static readonly CodePointSet WordChars = Of(('0', '9'), ('A', 'Z'), ('_', '_'), ('a', 'z'));

    /// <summary>WhiteSpace and LineTerminator of ECMAScript 2025 (12.2, 12.3): what \s matches.</summary>
    public static readonly CodePointSet Spaces = Of((0x09, 0x0D), (0x20, 0x20), (0xA0, 0xA0), (0x1680, 0x1680), (0x2000, 0x200A),
        (0x2028, 0x2029), (0x202F, 0x202F), (0x205F, 0x205F), (0x3000, 0x3000), (0xFEFF, 0xFEFF));

    public static readonly CodePointSet LineTerminators = Of((0x0A, 0x0A), (0x0D, 0x0D), (0x2028, 0x2029));

    public void Add(int low, int high)
    {
        Ranges.Add((low, high));
        Normalize();
    }

    public void AddSet(CodePointSet other)
    {
        Ranges.AddRange(other.Ranges);
        Normalize();
    }

    public CodePointSet Complement(int max = MaxCodePoint)
    {
        var result = new CodePointSet();
        var next = 0;
        foreach (var (low, high) in Ranges)
        {
            if (low > max)
            {
                break;
            }

            if (low > next)
            {
                result.Ranges.Add((next, low - 1));
            }

            next = high + 1;
        }

        if (next <= max)
        {
            result.Ranges.Add((next, max));
        }

        return result;
    }

    public CodePointSet Intersect(CodePointSet other) => Complement().Union(other.Complement()).Complement();

    public CodePointSet Subtract(CodePointSet other) => Intersect(other.Complement());

    public CodePointSet Union(CodePointSet other)
    {
        var result = new CodePointSet(Ranges);
        result.AddSet(other);
        return result;
    }

    public CodePointSet Clip(int low, int high) => Intersect(Of((low, high)));

    public bool Contains(int codePoint) => Ranges.Any(r => r.Low <= codePoint && codePoint <= r.High);

    private void Normalize()
    {
        Ranges.Sort((a, b) => a.Low.CompareTo(b.Low));
        var merged = new List<(int Low, int High)>();
        foreach (var range in Ranges)
        {
            if (merged.Count > 0 && range.Low <= merged[^1].High + 1)
            {
                merged[^1] = (merged[^1].Low, Math.Max(merged[^1].High, range.High));
            }
            else
            {
                merged.Add(range);
            }
        }

        Ranges.Clear();
        Ranges.AddRange(merged);
    }

    /// <summary>
    /// The code points of a Unicode property escape the runtime can answer: General_Category values (through
    /// <see cref="CharUnicodeInfo"/>, the runtime's Unicode version) and the binary properties Any, ASCII and Assigned.
    /// Null for the rest (Script, Script_Extensions, the other binary properties): .NET has no data for them.
    /// </summary>
    public static CodePointSet? Property(string name, string? value)
    {
        if (value is null)
        {
            switch (name)
            {
                case "Any":
                    return Of((0, MaxCodePoint));
                case "ASCII":
                    return Of((0, 0x7F));
                case "Assigned":
                    return CategorySet("Cn")!.Complement();
                case "ASCII_Hex_Digit" or "AHex":
                    return Of(('0', '9'), ('A', 'F'), ('a', 'f'));
                case "Hex_Digit" or "Hex":
                    return Of(('0', '9'), ('A', 'F'), ('a', 'f'), (0xFF10, 0xFF19), (0xFF21, 0xFF26), (0xFF41, 0xFF46));
                case "White_Space" or "space":
                    return Of((0x09, 0x0D), (0x20, 0x20), (0x85, 0x85), (0xA0, 0xA0), (0x1680, 0x1680), (0x2000, 0x200A), (0x2028, 0x2029),
                        (0x202F, 0x202F), (0x205F, 0x205F), (0x3000, 0x3000));
                case "Pattern_White_Space" or "Pat_WS":
                    return Of((0x09, 0x0D), (0x20, 0x20), (0x85, 0x85), (0x200E, 0x200F), (0x2028, 0x2029));
                case "Join_Control" or "Join_C":
                    return Of((0x200C, 0x200D));
                case "Bidi_Control" or "Bidi_C":
                    return Of((0x061C, 0x061C), (0x200E, 0x200F), (0x202A, 0x202E), (0x2066, 0x2069));
                case "Regional_Indicator" or "RI":
                    return Of((0x1F1E6, 0x1F1FF));
                case "Noncharacter_Code_Point" or "NChar":
                    var nonCharacters = Of((0xFDD0, 0xFDEF));
                    for (var plane = 0; plane <= 0x10; plane++)
                    {
                        nonCharacters.Add((plane << 16) | 0xFFFE, (plane << 16) | 0xFFFF);
                    }

                    return nonCharacters;
            }

            return CategorySet(name);
        }

        return name is "General_Category" or "gc" ? CategorySet(value) : null;
    }

    /// <summary>The strings of a property of strings the translator knows (with the v flag): Emoji_Keycap_Sequence.</summary>
    public static HashSet<string>? PropertyStrings(string name) => name == "Emoji_Keycap_Sequence"
        ? new HashSet<string>("#*0123456789".Select(c => c + "\uFE0F\u20E3"), StringComparer.Ordinal)
        : null;

    private static readonly Dictionary<string, UnicodeCategory[]> CategoryNames = BuildCategoryNames();

    private static Dictionary<string, UnicodeCategory[]> BuildCategoryNames()
    {
        var names = new Dictionary<string, UnicodeCategory[]>(StringComparer.Ordinal);
        void Name(UnicodeCategory[] categories, params string[] aliases)
        {
            foreach (var alias in aliases)
            {
                names[alias] = categories;
            }
        }

        Name([UnicodeCategory.Control], "Cc", "Control", "cntrl");
        Name([UnicodeCategory.Format], "Cf", "Format");
        Name([UnicodeCategory.OtherNotAssigned], "Cn", "Unassigned");
        Name([UnicodeCategory.PrivateUse], "Co", "Private_Use");
        Name([UnicodeCategory.Surrogate], "Cs", "Surrogate");
        Name([UnicodeCategory.Control, UnicodeCategory.Format, UnicodeCategory.OtherNotAssigned, UnicodeCategory.PrivateUse, UnicodeCategory.Surrogate], "C", "Other");
        Name([UnicodeCategory.LowercaseLetter], "Ll", "Lowercase_Letter");
        Name([UnicodeCategory.ModifierLetter], "Lm", "Modifier_Letter");
        Name([UnicodeCategory.OtherLetter], "Lo", "Other_Letter");
        Name([UnicodeCategory.TitlecaseLetter], "Lt", "Titlecase_Letter");
        Name([UnicodeCategory.UppercaseLetter], "Lu", "Uppercase_Letter");
        Name([UnicodeCategory.LowercaseLetter, UnicodeCategory.TitlecaseLetter, UnicodeCategory.UppercaseLetter], "LC", "Cased_Letter");
        Name([UnicodeCategory.LowercaseLetter, UnicodeCategory.ModifierLetter, UnicodeCategory.OtherLetter, UnicodeCategory.TitlecaseLetter, UnicodeCategory.UppercaseLetter], "L", "Letter");
        Name([UnicodeCategory.SpacingCombiningMark], "Mc", "Spacing_Mark");
        Name([UnicodeCategory.EnclosingMark], "Me", "Enclosing_Mark");
        Name([UnicodeCategory.NonSpacingMark], "Mn", "Nonspacing_Mark");
        Name([UnicodeCategory.SpacingCombiningMark, UnicodeCategory.EnclosingMark, UnicodeCategory.NonSpacingMark], "M", "Mark", "Combining_Mark");
        Name([UnicodeCategory.DecimalDigitNumber], "Nd", "Decimal_Number", "digit");
        Name([UnicodeCategory.LetterNumber], "Nl", "Letter_Number");
        Name([UnicodeCategory.OtherNumber], "No", "Other_Number");
        Name([UnicodeCategory.DecimalDigitNumber, UnicodeCategory.LetterNumber, UnicodeCategory.OtherNumber], "N", "Number");
        Name([UnicodeCategory.ConnectorPunctuation], "Pc", "Connector_Punctuation");
        Name([UnicodeCategory.DashPunctuation], "Pd", "Dash_Punctuation");
        Name([UnicodeCategory.ClosePunctuation], "Pe", "Close_Punctuation");
        Name([UnicodeCategory.FinalQuotePunctuation], "Pf", "Final_Punctuation");
        Name([UnicodeCategory.InitialQuotePunctuation], "Pi", "Initial_Punctuation");
        Name([UnicodeCategory.OtherPunctuation], "Po", "Other_Punctuation");
        Name([UnicodeCategory.OpenPunctuation], "Ps", "Open_Punctuation");
        Name([UnicodeCategory.ConnectorPunctuation, UnicodeCategory.DashPunctuation, UnicodeCategory.ClosePunctuation, UnicodeCategory.FinalQuotePunctuation,
            UnicodeCategory.InitialQuotePunctuation, UnicodeCategory.OtherPunctuation, UnicodeCategory.OpenPunctuation], "P", "Punctuation", "punct");
        Name([UnicodeCategory.CurrencySymbol], "Sc", "Currency_Symbol");
        Name([UnicodeCategory.ModifierSymbol], "Sk", "Modifier_Symbol");
        Name([UnicodeCategory.MathSymbol], "Sm", "Math_Symbol");
        Name([UnicodeCategory.OtherSymbol], "So", "Other_Symbol");
        Name([UnicodeCategory.CurrencySymbol, UnicodeCategory.ModifierSymbol, UnicodeCategory.MathSymbol, UnicodeCategory.OtherSymbol], "S", "Symbol");
        Name([UnicodeCategory.LineSeparator], "Zl", "Line_Separator");
        Name([UnicodeCategory.ParagraphSeparator], "Zp", "Paragraph_Separator");
        Name([UnicodeCategory.SpaceSeparator], "Zs", "Space_Separator");
        Name([UnicodeCategory.LineSeparator, UnicodeCategory.ParagraphSeparator, UnicodeCategory.SpaceSeparator], "Z", "Separator");
        return names;
    }

    private static CodePointSet? CategorySet(string name)
    {
        if (!CategoryNames.TryGetValue(name, out var categories))
        {
            return null;
        }

        return Categories.GetOrAdd(name, _ =>
        {
            var table = s_categoryOf ??= BuildCategoryTable();
            var wanted = new bool[32];
            foreach (var category in categories)
            {
                wanted[(int)category] = true;
            }

            var set = new CodePointSet();
            var start = -1;
            for (var c = 0; c <= MaxCodePoint + 1; c++)
            {
                var inside = c <= MaxCodePoint && wanted[table[c]];
                if (inside && start < 0)
                {
                    start = c;
                }
                else if (!inside && start >= 0)
                {
                    set.Ranges.Add((start, c - 1));
                    start = -1;
                }
            }

            return set;
        });
    }

    private static byte[] BuildCategoryTable()
    {
        var table = new byte[MaxCodePoint + 1];
        for (var c = 0; c <= MaxCodePoint; c++)
        {
            table[c] = (byte)CharUnicodeInfo.GetUnicodeCategory(c);
        }

        return table;
    }
}
