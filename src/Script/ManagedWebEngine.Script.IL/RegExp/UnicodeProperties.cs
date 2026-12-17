using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The Unicode properties of RegExp's <c>\p{..}</c> (ECMAScript 2025, 22.2.2.9, tables 67 to 70): General_Category, Script,
/// Script_Extensions, the binary properties and, with the v flag, the properties of strings, from the Unicode 17.0.0 tables of
/// UnicodeProperties.Generated.cs (the version of the vendored test262), parsed on first use and kept per process.
/// </summary>
internal static partial class UnicodeProperties
{
    private static readonly ConcurrentDictionary<string, CodePointSet?> Sets = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (CodePointSet, HashSet<string>)?> StringSets = new(StringComparer.Ordinal);

    /// <summary>The short names of the binary properties (PropertyAliases.txt) to their long names.</summary>
    private static readonly Dictionary<string, string> BinaryAliases = new(StringComparer.Ordinal)
    {
        ["AHex"] = "ASCII_Hex_Digit", ["Alpha"] = "Alphabetic", ["Bidi_C"] = "Bidi_Control", ["Bidi_M"] = "Bidi_Mirrored",
        ["CI"] = "Case_Ignorable", ["CWCF"] = "Changes_When_Casefolded", ["CWCM"] = "Changes_When_Casemapped",
        ["CWL"] = "Changes_When_Lowercased", ["CWKCF"] = "Changes_When_NFKC_Casefolded", ["CWT"] = "Changes_When_Titlecased",
        ["CWU"] = "Changes_When_Uppercased", ["DI"] = "Default_Ignorable_Code_Point", ["Dep"] = "Deprecated", ["Dia"] = "Diacritic",
        ["EComp"] = "Emoji_Component", ["EMod"] = "Emoji_Modifier", ["EBase"] = "Emoji_Modifier_Base", ["EPres"] = "Emoji_Presentation",
        ["ExtPict"] = "Extended_Pictographic", ["Ext"] = "Extender", ["Gr_Base"] = "Grapheme_Base", ["Gr_Ext"] = "Grapheme_Extend",
        ["Hex"] = "Hex_Digit", ["IDSB"] = "IDS_Binary_Operator", ["IDST"] = "IDS_Trinary_Operator", ["IDC"] = "ID_Continue",
        ["IDS"] = "ID_Start", ["Ideo"] = "Ideographic", ["Join_C"] = "Join_Control", ["LOE"] = "Logical_Order_Exception",
        ["Lower"] = "Lowercase", ["NChar"] = "Noncharacter_Code_Point", ["Pat_Syn"] = "Pattern_Syntax", ["Pat_WS"] = "Pattern_White_Space",
        ["QMark"] = "Quotation_Mark", ["RI"] = "Regional_Indicator", ["STerm"] = "Sentence_Terminal", ["SD"] = "Soft_Dotted",
        ["Term"] = "Terminal_Punctuation", ["UIdeo"] = "Unified_Ideograph", ["Upper"] = "Uppercase", ["VS"] = "Variation_Selector",
        ["space"] = "White_Space", ["XIDC"] = "XID_Continue", ["XIDS"] = "XID_Start",
    };

    /// <summary>Every General_Category name and alias (PropertyValueAliases.txt, gc) to the short values it stands for.</summary>
    private static readonly Dictionary<string, string[]> CategoryNames = BuildCategoryNames();

    private static Dictionary<string, string[]> BuildCategoryNames()
    {
        var names = new Dictionary<string, string[]>(StringComparer.Ordinal);
        void Name(string[] values, params string[] aliases)
        {
            foreach (var alias in aliases)
            {
                names[alias] = values;
            }
        }

        Name(["Cc"], "Cc", "Control", "cntrl");
        Name(["Cf"], "Cf", "Format");
        Name(["Cn"], "Cn", "Unassigned");
        Name(["Co"], "Co", "Private_Use");
        Name(["Cs"], "Cs", "Surrogate");
        Name(["Cc", "Cf", "Cn", "Co", "Cs"], "C", "Other");
        Name(["Ll"], "Ll", "Lowercase_Letter");
        Name(["Lm"], "Lm", "Modifier_Letter");
        Name(["Lo"], "Lo", "Other_Letter");
        Name(["Lt"], "Lt", "Titlecase_Letter");
        Name(["Lu"], "Lu", "Uppercase_Letter");
        Name(["Ll", "Lt", "Lu"], "LC", "Cased_Letter");
        Name(["Ll", "Lm", "Lo", "Lt", "Lu"], "L", "Letter");
        Name(["Mc"], "Mc", "Spacing_Mark");
        Name(["Me"], "Me", "Enclosing_Mark");
        Name(["Mn"], "Mn", "Nonspacing_Mark");
        Name(["Mc", "Me", "Mn"], "M", "Mark", "Combining_Mark");
        Name(["Nd"], "Nd", "Decimal_Number", "digit");
        Name(["Nl"], "Nl", "Letter_Number");
        Name(["No"], "No", "Other_Number");
        Name(["Nd", "Nl", "No"], "N", "Number");
        Name(["Pc"], "Pc", "Connector_Punctuation");
        Name(["Pd"], "Pd", "Dash_Punctuation");
        Name(["Pe"], "Pe", "Close_Punctuation");
        Name(["Pf"], "Pf", "Final_Punctuation");
        Name(["Pi"], "Pi", "Initial_Punctuation");
        Name(["Po"], "Po", "Other_Punctuation");
        Name(["Ps"], "Ps", "Open_Punctuation");
        Name(["Pc", "Pd", "Pe", "Pf", "Pi", "Po", "Ps"], "P", "Punctuation", "punct");
        Name(["Sc"], "Sc", "Currency_Symbol");
        Name(["Sk"], "Sk", "Modifier_Symbol");
        Name(["Sm"], "Sm", "Math_Symbol");
        Name(["So"], "So", "Other_Symbol");
        Name(["Sc", "Sk", "Sm", "So"], "S", "Symbol");
        Name(["Zl"], "Zl", "Line_Separator");
        Name(["Zp"], "Zp", "Paragraph_Separator");
        Name(["Zs"], "Zs", "Space_Separator");
        Name(["Zl", "Zp", "Zs"], "Z", "Separator");
        return names;
    }

    /// <summary>
    /// The code points of <c>\p{name}</c> (value null) or <c>\p{name=value}</c>; null for a name or value ECMAScript does not
    /// define (a SyntaxError of the pattern).
    /// </summary>
    public static CodePointSet? Lookup(string name, string? value) =>
        Sets.GetOrAdd(value is null ? name : name + "=" + value, _ => Build(name, value));

    private static CodePointSet? Build(string name, string? value)
    {
        if (value is null)
        {
            switch (name)
            {
                case "Any":
                    return CodePointSet.Of((0, CodePointSet.MaxCodePoint));
                case "ASCII":
                    return CodePointSet.Of((0, 0x7F));
                case "Assigned":
                    return Parse(CategoryRanges["Cn"]).Complement();
            }

            var binary = BinaryAliases.GetValueOrDefault(name, name);
            return BinaryRanges.TryGetValue(binary, out var ranges) ? Parse(ranges) : Category(name);
        }

        return name switch
        {
            "General_Category" or "gc" => Category(value),
            "Script" or "sc" => ScriptAliases.TryGetValue(value, out var script) ? Parse(ScriptRanges[script]) : null,
            "Script_Extensions" or "scx" => ScriptAliases.TryGetValue(value, out var script)
                ? Parse(ScriptExtensionRanges.GetValueOrDefault(script, string.Empty)) : null,
            _ => null,
        };
    }

    private static CodePointSet? Category(string name)
    {
        if (!CategoryNames.TryGetValue(name, out var values))
        {
            return null;
        }

        var set = new CodePointSet();
        foreach (var value in values)
        {
            set.AddSet(Parse(CategoryRanges[value]));
        }

        return set;
    }

    /// <summary>A property of strings (v flag only): its single code points and its sequences; null for another name.</summary>
    public static (CodePointSet CodePoints, HashSet<string> Strings)? LookupStrings(string name) => StringSets.GetOrAdd(name, BuildStrings);

    private static (CodePointSet, HashSet<string>)? BuildStrings(string name)
    {
        var parts = name == "RGI_Emoji" ? StringRanges.Keys.ToArray() : StringRanges.ContainsKey(name) ? [name] : null;
        if (parts is null)
        {
            return null;
        }

        var codePoints = new CodePointSet();
        var strings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            var (ranges, sequences) = StringRanges[part];
            codePoints.AddSet(Parse(ranges));
            foreach (var sequence in sequences.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var builder = new StringBuilder();
                foreach (var hex in sequence.Split(' '))
                {
                    builder.Append(char.ConvertFromUtf32(int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
                }

                strings.Add(builder.ToString());
            }
        }

        return (codePoints, strings);
    }

    private static CodePointSet Parse(string ranges)
    {
        var list = new List<(int, int)>();
        foreach (var range in ranges.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var dash = range.IndexOf('-', StringComparison.Ordinal);
            var low = int.Parse(dash < 0 ? range : range[..dash], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var high = dash < 0 ? low : int.Parse(range[(dash + 1)..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            list.Add((low, high));
        }

        return new CodePointSet(list);
    }
}
