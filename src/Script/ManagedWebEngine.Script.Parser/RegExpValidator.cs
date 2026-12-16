using System.Text;

namespace ManagedWebEngine.Script.Parser;

/// <summary>
/// The early errors of a regular expression literal's pattern (ECMAScript 2025, 22.2.1, and Annex B.1.2 without the u and
/// v flags): groups, named groups (duplicates only in different alternatives), lookbehind, modifiers, quantifiers,
/// escapes, character classes with the v flag's set operations and string disjunctions, and Unicode property escapes.
/// Script and Script_Extensions values are checked by their form, not against the Unicode list.
/// </summary>
internal sealed class RegExpValidator
{
    private const int CharSetNone = 0, CharSetOk = 1, CharSetString = 2;

    private static readonly HashSet<string> BinaryProperties = new(StringComparer.Ordinal)
    {
        "ASCII", "ASCII_Hex_Digit", "AHex", "Alphabetic", "Alpha", "Any", "Assigned", "Bidi_Control", "Bidi_C", "Bidi_Mirrored", "Bidi_M",
        "Case_Ignorable", "CI", "Cased", "Changes_When_Casefolded", "CWCF", "Changes_When_Casemapped", "CWCM", "Changes_When_Lowercased",
        "CWL", "Changes_When_NFKC_Casefolded", "CWKCF", "Changes_When_Titlecased", "CWT", "Changes_When_Uppercased", "CWU", "Dash",
        "Default_Ignorable_Code_Point", "DI", "Deprecated", "Dep", "Diacritic", "Dia", "Emoji", "Emoji_Component", "EComp",
        "Emoji_Modifier", "EMod", "Emoji_Modifier_Base", "EBase", "Emoji_Presentation", "EPres", "Extended_Pictographic", "ExtPict",
        "Extender", "Ext", "Grapheme_Base", "Gr_Base", "Grapheme_Extend", "Gr_Ext", "Hex_Digit", "Hex", "IDS_Binary_Operator", "IDSB",
        "IDS_Trinary_Operator", "IDST", "ID_Continue", "IDC", "ID_Start", "IDS", "Ideographic", "Ideo", "Join_Control", "Join_C",
        "Logical_Order_Exception", "LOE", "Lowercase", "Lower", "Math", "Noncharacter_Code_Point", "NChar", "Pattern_Syntax", "Pat_Syn",
        "Pattern_White_Space", "Pat_WS", "Quotation_Mark", "QMark", "Radical", "Regional_Indicator", "RI", "Sentence_Terminal", "STerm",
        "Soft_Dotted", "SD", "Terminal_Punctuation", "Term", "Unified_Ideograph", "UIdeo", "Uppercase", "Upper", "Variation_Selector",
        "VS", "White_Space", "space", "XID_Continue", "XIDC", "XID_Start", "XIDS",
    };

    private static readonly HashSet<string> StringProperties = new(StringComparer.Ordinal)
    {
        "Basic_Emoji", "Emoji_Keycap_Sequence", "RGI_Emoji_Modifier_Sequence", "RGI_Emoji_Flag_Sequence", "RGI_Emoji_Tag_Sequence",
        "RGI_Emoji_ZWJ_Sequence", "RGI_Emoji",
    };

    private static readonly HashSet<string> GeneralCategories = new(StringComparer.Ordinal)
    {
        "C", "Other", "Cc", "Control", "cntrl", "Cf", "Format", "Cn", "Unassigned", "Co", "Private_Use", "Cs", "Surrogate", "L", "Letter",
        "LC", "Cased_Letter", "Ll", "Lowercase_Letter", "Lm", "Modifier_Letter", "Lo", "Other_Letter", "Lt", "Titlecase_Letter", "Lu",
        "Uppercase_Letter", "M", "Mark", "Combining_Mark", "Mc", "Spacing_Mark", "Me", "Enclosing_Mark", "Mn", "Nonspacing_Mark", "N",
        "Number", "Nd", "Decimal_Number", "digit", "Nl", "Letter_Number", "No", "Other_Number", "P", "Punctuation", "punct", "Pc",
        "Connector_Punctuation", "Pd", "Dash_Punctuation", "Pe", "Close_Punctuation", "Pf", "Final_Punctuation", "Pi",
        "Initial_Punctuation", "Po", "Other_Punctuation", "Ps", "Open_Punctuation", "S", "Symbol", "Sc", "Currency_Symbol", "Sk",
        "Modifier_Symbol", "Sm", "Math_Symbol", "So", "Other_Symbol", "Z", "Separator", "Zl", "Line_Separator", "Zp",
        "Paragraph_Separator", "Zs", "Space_Separator",
    };

    private sealed class BranchId
    {
        public BranchId(BranchId? parent, BranchId? baseId)
        {
            Parent = parent;
            Base = baseId ?? this;
        }

        public BranchId? Parent { get; }

        public BranchId Base { get; }

        public static BranchId Create(BranchId? parent) => new(parent, null);

        public BranchId Sibling() => new(Parent, Base);

        public bool SeparatedFrom(BranchId other)
        {
            for (var self = this; self is not null; self = self.Parent)
            {
                for (var o = other; o is not null; o = o.Parent)
                {
                    if (ReferenceEquals(self.Base, o.Base) && !ReferenceEquals(self, o))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    private sealed class RegExpException(string message) : Exception(message);

    private readonly string source;
    private readonly bool switchU;
    private readonly bool switchV;
    private bool switchN;
    private int pos;
    private int lastIntValue;
    private string lastStringValue = string.Empty;
    private bool lastAssertionIsQuantifiable;
    private int numCapturingParens;
    private int totalCapturingParens;
    private int maxBackReference;
    private Dictionary<string, List<BranchId>> groupNames = new(StringComparer.Ordinal);
    private List<string> backReferenceNames = [];
    private BranchId? branchId;

    private RegExpValidator(string source, bool unicode, bool unicodeSets)
    {
        this.source = source;
        switchU = unicode || unicodeSets;
        switchV = unicodeSets;
        switchN = switchU;
    }

    /// <summary>Null when the pattern is valid, else V8's message (e.g. "Unterminated group").</summary>
    public static string? Validate(string pattern, bool unicode, bool unicodeSets)
    {
        var validator = new RegExpValidator(pattern, unicode, unicodeSets);
        try
        {
            validator.Pattern();
            if (!validator.switchN && validator.groupNames.Count > 0)
            {
                validator = new RegExpValidator(pattern, unicode, unicodeSets) { switchN = true };
                validator.Pattern();
            }

            return null;
        }
        catch (RegExpException exception)
        {
            return exception.Message;
        }
    }

    private static RegExpException Error(string message) => new(message);

    private int Current() => At(pos);

    private int At(int i)
    {
        if (i >= source.Length)
        {
            return -1;
        }

        var c = source[i];
        if (switchU && char.IsHighSurrogate(c) && i + 1 < source.Length && char.IsLowSurrogate(source[i + 1]))
        {
            return char.ConvertToUtf32(c, source[i + 1]);
        }

        return c;
    }

    private int NextIndex(int i)
    {
        var c = At(i);
        return c > 0xFFFF ? i + 2 : i + 1;
    }

    private int Lookahead() => At(NextIndex(pos));

    private void Advance() => pos = pos < source.Length ? NextIndex(pos) : pos;

    private bool Eat(int ch)
    {
        if (Current() == ch)
        {
            Advance();
            return true;
        }

        return false;
    }

    private bool EatChars(int a, int b)
    {
        if (Current() == a && Lookahead() == b)
        {
            Advance();
            Advance();
            return true;
        }

        return false;
    }

    private void CountGroups()
    {
        var inClass = false;
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            if (c == '\\')
            {
                i++;
            }
            else if (c == '[')
            {
                inClass = true;
            }
            else if (c == ']')
            {
                inClass = false;
            }
            else if (c == '(' && !inClass)
            {
                if (i + 1 < source.Length && source[i + 1] == '?')
                {
                    if (i + 2 < source.Length && source[i + 2] == '<' && i + 3 < source.Length && source[i + 3] is not ('=' or '!'))
                    {
                        totalCapturingParens++;
                    }
                }
                else
                {
                    totalCapturingParens++;
                }
            }
        }
    }

    private void Pattern()
    {
        CountGroups();
        Disjunction();
        if (pos != source.Length)
        {
            if (Eat(')'))
            {
                throw Error("Unmatched ')'");
            }

            if (Eat(']') || Eat('}'))
            {
                throw Error("Lone quantifier brackets");
            }
        }

        if (maxBackReference > numCapturingParens)
        {
            throw Error("Invalid escape");
        }

        foreach (var name in backReferenceNames)
        {
            if (!groupNames.ContainsKey(name))
            {
                throw Error("Invalid named capture referenced");
            }
        }
    }

    /// <summary>Nesting deeper than the thread's stack allows ends the validation with an error, never a stack overflow.</summary>
    private static void CheckStack()
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw Error("Maximum call stack size exceeded");
        }
    }

    private void Disjunction()
    {
        CheckStack();
        branchId = BranchId.Create(branchId);
        Alternative();
        while (Eat('|'))
        {
            branchId = branchId.Sibling();
            Alternative();
        }

        branchId = branchId.Parent;
        if (EatQuantifier(true))
        {
            throw Error("Nothing to repeat");
        }

        if (Eat('{'))
        {
            throw Error("Lone quantifier brackets");
        }
    }

    private void Alternative()
    {
        while (pos < source.Length && EatTerm())
        {
        }
    }

    private bool EatTerm()
    {
        if (EatAssertion())
        {
            if (lastAssertionIsQuantifiable && EatQuantifier(false) && switchU)
            {
                throw Error("Invalid quantifier");
            }

            return true;
        }

        if (switchU ? EatAtom() : EatExtendedAtom())
        {
            EatQuantifier(false);
            return true;
        }

        return false;
    }

    private bool EatAssertion()
    {
        var start = pos;
        lastAssertionIsQuantifiable = false;
        if (Eat('^') || Eat('$'))
        {
            return true;
        }

        if (Eat('\\'))
        {
            if (Eat('B') || Eat('b'))
            {
                return true;
            }

            pos = start;
        }

        if (Eat('(') && Eat('?'))
        {
            var lookbehind = Eat('<');
            if (Eat('=') || Eat('!'))
            {
                Disjunction();
                if (!Eat(')'))
                {
                    throw Error("Unterminated group");
                }

                lastAssertionIsQuantifiable = !lookbehind;
                return true;
            }
        }

        pos = start;
        return false;
    }

    private bool EatQuantifier(bool noError)
    {
        if (Eat('*') || Eat('+') || Eat('?') || EatBracedQuantifier(noError))
        {
            Eat('?');
            return true;
        }

        return false;
    }

    private bool EatBracedQuantifier(bool noError)
    {
        var start = pos;
        if (Eat('{'))
        {
            if (EatDecimalDigits())
            {
                var min = lastIntValue;
                var max = -1;
                if (Eat(','))
                {
                    max = EatDecimalDigits() ? lastIntValue : int.MaxValue;
                }
                else
                {
                    max = min;
                }

                if (Eat('}'))
                {
                    if (max < min && !noError)
                    {
                        throw Error("numbers out of order in {} quantifier");
                    }

                    return true;
                }
            }

            if (switchU && !noError)
            {
                throw Error("Incomplete quantifier");
            }

            pos = start;
        }

        return false;
    }

    private bool EatDecimalDigits()
    {
        var start = pos;
        long value = 0;
        while (Current() is >= '0' and <= '9')
        {
            value = Math.Min(value * 10 + (Current() - '0'), int.MaxValue);
            Advance();
        }

        lastIntValue = (int)value;
        return pos != start;
    }

    private bool EatAtom() =>
        EatPatternCharacters() || Eat('.') || EatReverseSolidusAtomEscape() || EatCharacterClass() != CharSetNone || EatUncapturingGroup() ||
        EatCapturingGroup();

    private bool EatExtendedAtom() =>
        Eat('.') || EatReverseSolidusAtomEscape() || EatCharacterClass() != CharSetNone || EatUncapturingGroup() || EatCapturingGroup() ||
        EatInvalidBracedQuantifier() || EatExtendedPatternCharacter();

    private bool EatInvalidBracedQuantifier()
    {
        if (EatBracedQuantifier(true))
        {
            throw Error("Nothing to repeat");
        }

        return false;
    }

    private static bool IsSyntaxCharacter(int c) => c is '$' or '(' or ')' or '*' or '+' or '.' or '?' or '[' or '\\' or ']' or '^' or '{' or '|' or '}';

    private bool EatPatternCharacters()
    {
        var start = pos;
        int c;
        while ((c = Current()) != -1 && !IsSyntaxCharacter(c))
        {
            Advance();
        }

        return pos != start;
    }

    private bool EatExtendedPatternCharacter()
    {
        var c = Current();
        if (c != -1 && c is not ('$' or '(' or ')' or '*' or '+' or '.' or '?' or '[' or '^' or '|'))
        {
            Advance();
            return true;
        }

        return false;
    }

    private bool EatReverseSolidusAtomEscape()
    {
        var start = pos;
        if (Eat('\\'))
        {
            if (EatAtomEscape())
            {
                return true;
            }

            pos = start;
        }

        return false;
    }

    private bool EatUncapturingGroup()
    {
        var start = pos;
        if (Eat('('))
        {
            if (Eat('?'))
            {
                var add = EatModifiers();
                var hasHyphen = Eat('-');
                if (add.Length > 0 || hasHyphen)
                {
                    for (var i = 0; i < add.Length; i++)
                    {
                        if (add.IndexOf(add[i], i + 1) > -1)
                        {
                            throw Error("Repeated flag names");
                        }
                    }

                    if (hasHyphen)
                    {
                        var remove = EatModifiers();
                        if (add.Length == 0 && remove.Length == 0 && Current() == ':')
                        {
                            throw Error("Invalid flag group");
                        }

                        for (var i = 0; i < remove.Length; i++)
                        {
                            if (remove.IndexOf(remove[i], i + 1) > -1 || add.Contains(remove[i], StringComparison.Ordinal))
                            {
                                throw Error("Repeated flag names");
                            }
                        }
                    }
                }

                if (Eat(':'))
                {
                    Disjunction();
                    if (Eat(')'))
                    {
                        return true;
                    }

                    throw Error("Unterminated group");
                }
            }

            pos = start;
        }

        return false;
    }

    private string EatModifiers()
    {
        var sb = new StringBuilder();
        while (Current() is 'i' or 'm' or 's')
        {
            sb.Append((char)Current());
            Advance();
        }

        return sb.ToString();
    }

    private bool EatCapturingGroup()
    {
        if (Eat('('))
        {
            GroupSpecifier();
            Disjunction();
            if (Eat(')'))
            {
                numCapturingParens++;
                return true;
            }

            throw Error("Unterminated group");
        }

        return false;
    }

    private void GroupSpecifier()
    {
        if (Eat('?'))
        {
            if (EatGroupName())
            {
                if (groupNames.TryGetValue(lastStringValue, out var known))
                {
                    foreach (var alternative in known)
                    {
                        if (!alternative.SeparatedFrom(branchId!))
                        {
                            throw Error("Duplicate capture group name");
                        }
                    }
                }
                else
                {
                    known = [];
                    groupNames[lastStringValue] = known;
                }

                known.Add(branchId!);
                return;
            }

            throw Error("Invalid group");
        }
    }

    private bool EatGroupName()
    {
        if (Eat('<'))
        {
            if (EatRegExpIdentifierName() && Eat('>'))
            {
                return true;
            }

            throw Error("Invalid capture group name");
        }

        return false;
    }

    private bool EatRegExpIdentifierName()
    {
        var sb = new StringBuilder();
        if (EatRegExpIdentifierChar(true))
        {
            sb.Append(char.ConvertFromUtf32(lastIntValue));
            while (EatRegExpIdentifierChar(false))
            {
                sb.Append(char.ConvertFromUtf32(lastIntValue));
            }

            lastStringValue = sb.ToString();
            return true;
        }

        return false;
    }

    private bool EatRegExpIdentifierChar(bool first)
    {
        var start = pos;
        var c = source.Length > pos && char.IsHighSurrogate(source[pos]) && pos + 1 < source.Length && char.IsLowSurrogate(source[pos + 1])
            ? char.ConvertToUtf32(source[pos], source[pos + 1])
            : Current();
        pos += c > 0xFFFF ? 2 : 1;
        if (c == '\\' && EatRegExpUnicodeEscapeSequence(true))
        {
            c = lastIntValue;
        }

        if (c >= 0 && (first ? Parser.IsIdentifierStart(c) : Parser.IsIdentifierChar(c)))
        {
            lastIntValue = c;
            return true;
        }

        pos = start;
        return false;
    }

    private bool EatAtomEscape()
    {
        if (EatBackReference() || EatCharacterClassEscape() != CharSetNone || EatCharacterEscape() || switchN && EatKGroupName())
        {
            return true;
        }

        if (switchU)
        {
            throw Error(Current() == 'c' ? "Invalid unicode escape" : "Invalid escape");
        }

        return false;
    }

    private bool EatBackReference()
    {
        var start = pos;
        if (Current() is >= '1' and <= '9')
        {
            EatDecimalDigits();
            var n = lastIntValue;
            if (switchU)
            {
                maxBackReference = Math.Max(maxBackReference, n);
                return true;
            }

            if (n <= totalCapturingParens)
            {
                return true;
            }

            pos = start;
        }

        return false;
    }

    private bool EatKGroupName()
    {
        if (Eat('k'))
        {
            if (EatGroupName())
            {
                backReferenceNames.Add(lastStringValue);
                return true;
            }

            throw Error("Invalid named reference");
        }

        return false;
    }

    private bool EatCharacterEscape() =>
        EatControlEscape() || EatCControlLetter() || EatZero() || EatHexEscapeSequence() || EatRegExpUnicodeEscapeSequence(false) ||
        !switchU && EatLegacyOctalEscapeSequence() || EatIdentityEscape();

    private bool EatControlEscape()
    {
        var c = Current();
        var value = c switch { 'f' => 12, 'n' => 10, 'r' => 13, 't' => 9, 'v' => 11, _ => -1 };
        if (value < 0)
        {
            return false;
        }

        lastIntValue = value;
        Advance();
        return true;
    }

    private bool EatCControlLetter()
    {
        var start = pos;
        if (Eat('c'))
        {
            var c = Current();
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            {
                lastIntValue = c % 32;
                Advance();
                return true;
            }

            pos = start;
        }

        return false;
    }

    private bool EatZero()
    {
        if (Current() == '0' && Lookahead() is not (>= '0' and <= '9'))
        {
            lastIntValue = 0;
            Advance();
            return true;
        }

        return false;
    }

    private bool EatHexEscapeSequence()
    {
        var start = pos;
        if (Eat('x'))
        {
            if (EatFixedHexDigits(2))
            {
                return true;
            }

            if (switchU)
            {
                throw Error("Invalid escape");
            }

            pos = start;
        }

        return false;
    }

    private bool EatFixedHexDigits(int length)
    {
        var start = pos;
        var value = 0;
        for (var i = 0; i < length; i++)
        {
            var digit = Parser.HexValue(Current());
            if (digit < 0)
            {
                pos = start;
                return false;
            }

            value = value * 16 + digit;
            Advance();
        }

        lastIntValue = value;
        return true;
    }

    private bool EatRegExpUnicodeEscapeSequence(bool forceU)
    {
        var start = pos;
        var unicode = forceU || switchU;
        if (Eat('u'))
        {
            if (EatFixedHexDigits(4))
            {
                var lead = lastIntValue;
                if (unicode && lead is >= 0xD800 and <= 0xDBFF)
                {
                    var leadEnd = pos;
                    if (Eat('\\') && Eat('u') && EatFixedHexDigits(4))
                    {
                        var trail = lastIntValue;
                        if (trail is >= 0xDC00 and <= 0xDFFF)
                        {
                            lastIntValue = (lead - 0xD800) * 0x400 + (trail - 0xDC00) + 0x10000;
                            return true;
                        }
                    }

                    pos = leadEnd;
                    lastIntValue = lead;
                }

                return true;
            }

            if (unicode && Eat('{'))
            {
                var digitsStart = pos;
                long value = 0;
                while (Parser.HexValue(Current()) >= 0)
                {
                    value = Math.Min(value * 16 + Parser.HexValue(Current()), 0x7FFFFFFF);
                    Advance();
                }

                if (pos != digitsStart && Eat('}') && value <= 0x10FFFF)
                {
                    lastIntValue = (int)value;
                    return true;
                }
            }

            if (unicode)
            {
                throw Error("Invalid Unicode escape");
            }

            pos = start;
        }

        return false;
    }

    private bool EatLegacyOctalEscapeSequence()
    {
        if (Current() is >= '0' and <= '7')
        {
            var n1 = Current() - '0';
            Advance();
            if (Current() is >= '0' and <= '7')
            {
                var n2 = Current() - '0';
                Advance();
                if (n1 <= 3 && Current() is >= '0' and <= '7')
                {
                    lastIntValue = n1 * 64 + n2 * 8 + (Current() - '0');
                    Advance();
                }
                else
                {
                    lastIntValue = n1 * 8 + n2;
                }
            }
            else
            {
                lastIntValue = n1;
            }

            return true;
        }

        return false;
    }

    private bool EatIdentityEscape()
    {
        var c = Current();
        if (switchU)
        {
            if (IsSyntaxCharacter(c) || c == '/')
            {
                lastIntValue = c;
                Advance();
                return true;
            }

            return false;
        }

        if (c != -1 && c != 'c' && (!switchN || c != 'k'))
        {
            lastIntValue = c;
            Advance();
            return true;
        }

        return false;
    }

    private int EatCharacterClassEscape()
    {
        var c = Current();
        if (c is 'd' or 'D' or 's' or 'S' or 'w' or 'W')
        {
            lastIntValue = -1;
            Advance();
            return CharSetOk;
        }

        if (switchU && c is 'p' or 'P')
        {
            var negated = c == 'P';
            lastIntValue = -1;
            Advance();
            if (Eat('{'))
            {
                var result = EatUnicodePropertyValueExpression();
                if (result != CharSetNone && Eat('}'))
                {
                    if (negated && result == CharSetString)
                    {
                        throw Error("Invalid property name");
                    }

                    return result;
                }
            }

            throw Error("Invalid property name");
        }

        return CharSetNone;
    }

    private int EatUnicodePropertyValueExpression()
    {
        var start = pos;
        var name = EatPropertyChars();
        if (name.Length > 0 && Eat('='))
        {
            var value = EatPropertyChars();
            if (value.Length > 0)
            {
                if (name is "General_Category" or "gc" && GeneralCategories.Contains(value))
                {
                    return CharSetOk;
                }

                if (name is "Script" or "sc" or "Script_Extensions" or "scx" && value.All(ch => ch is '_' || char.IsAsciiLetterOrDigit(ch)))
                {
                    return CharSetOk;
                }

                throw Error("Invalid property name");
            }
        }

        pos = start;
        var lone = EatPropertyChars();
        if (lone.Length > 0)
        {
            if (GeneralCategories.Contains(lone) || BinaryProperties.Contains(lone))
            {
                return CharSetOk;
            }

            if (switchV && StringProperties.Contains(lone))
            {
                return CharSetString;
            }

            throw Error("Invalid property name");
        }

        return CharSetNone;
    }

    private string EatPropertyChars()
    {
        var start = pos;
        while (Current() is '_' or >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9')
        {
            Advance();
        }

        return source[start..pos];
    }

    private int EatCharacterClass()
    {
        if (!Eat('['))
        {
            return CharSetNone;
        }

        var negate = Eat('^');
        var result = ClassContents();
        if (!Eat(']'))
        {
            throw Error("Unterminated character class");
        }

        if (negate && result == CharSetString)
        {
            throw Error("Negated character class may contain strings");
        }

        return result;
    }

    private int ClassContents()
    {
        if (Current() == ']')
        {
            return CharSetOk;
        }

        if (switchV)
        {
            return ClassSetExpression();
        }

        while (EatClassAtom())
        {
            var left = lastIntValue;
            if (Eat('-') && EatClassAtom())
            {
                var right = lastIntValue;
                if (switchU && (left == -1 || right == -1))
                {
                    throw Error("Invalid character class");
                }

                if (left != -1 && right != -1 && left > right)
                {
                    throw Error("Range out of order in character class");
                }
            }
        }

        return CharSetOk;
    }

    private bool EatClassAtom()
    {
        var start = pos;
        if (Eat('\\'))
        {
            if (EatClassEscape())
            {
                return true;
            }

            if (switchU)
            {
                throw Error("Invalid class escape");
            }

            pos = start;
        }

        var c = Current();
        if (c != ']' && c != -1)
        {
            lastIntValue = c;
            Advance();
            return true;
        }

        return false;
    }

    private bool EatClassEscape()
    {
        var start = pos;
        if (Eat('b'))
        {
            lastIntValue = 8;
            return true;
        }

        if (switchU && Eat('-'))
        {
            lastIntValue = '-';
            return true;
        }

        if (!switchU && Eat('c'))
        {
            var c = Current();
            if (c is >= '0' and <= '9' or '_' or >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            {
                lastIntValue = c % 32;
                Advance();
                return true;
            }

            pos = start;
        }

        return EatCharacterClassEscape() != CharSetNone || EatCharacterEscape();
    }

    // ----- The v flag's class set expressions -----

    private int ClassSetExpression()
    {
        var result = CharSetOk;
        int sub;
        if (EatClassSetRange())
        {
        }
        else if ((sub = EatClassSetOperand()) != CharSetNone)
        {
            if (sub == CharSetString)
            {
                result = CharSetString;
            }

            var start = pos;
            while (EatChars('&', '&'))
            {
                if (Current() != '&' && (sub = EatClassSetOperand()) != CharSetNone)
                {
                    if (sub != CharSetString)
                    {
                        result = CharSetOk;
                    }

                    continue;
                }

                throw Error("Invalid set operation in character class");
            }

            if (start != pos)
            {
                return result;
            }

            while (EatChars('-', '-'))
            {
                if (EatClassSetOperand() != CharSetNone)
                {
                    continue;
                }

                throw Error("Invalid set operation in character class");
            }

            if (start != pos)
            {
                return result;
            }
        }
        else
        {
            throw Error("Invalid character in character class");
        }

        while (true)
        {
            if (EatClassSetRange())
            {
                continue;
            }

            sub = EatClassSetOperand();
            if (sub == CharSetNone)
            {
                return result;
            }

            if (sub == CharSetString)
            {
                result = CharSetString;
            }
        }
    }

    private bool EatClassSetRange()
    {
        var start = pos;
        if (EatClassSetCharacter())
        {
            var left = lastIntValue;
            if (Eat('-') && EatClassSetCharacter())
            {
                var right = lastIntValue;
                if (left != -1 && right != -1 && left > right)
                {
                    throw Error("Range out of order in character class");
                }

                return true;
            }

            pos = start;
        }

        return false;
    }

    private int EatClassSetOperand()
    {
        if (EatClassSetCharacter())
        {
            return CharSetOk;
        }

        var result = EatClassStringDisjunction();
        return result != CharSetNone ? result : EatNestedClass();
    }

    private int EatNestedClass()
    {
        CheckStack();
        var start = pos;
        if (Eat('['))
        {
            var negate = Eat('^');
            var result = ClassContents();
            if (Eat(']'))
            {
                if (negate && result == CharSetString)
                {
                    throw Error("Negated character class may contain strings");
                }

                return result;
            }

            pos = start;
        }

        if (Eat('\\'))
        {
            var result = EatCharacterClassEscape();
            if (result != CharSetNone)
            {
                return result;
            }

            pos = start;
        }

        return CharSetNone;
    }

    private int EatClassStringDisjunction()
    {
        var start = pos;
        if (EatChars('\\', 'q'))
        {
            if (Eat('{'))
            {
                var result = ClassString();
                while (Eat('|'))
                {
                    if (ClassString() == CharSetString)
                    {
                        result = CharSetString;
                    }
                }

                if (Eat('}'))
                {
                    return result;
                }
            }
            else
            {
                throw Error("Invalid escape");
            }

            pos = start;
        }

        return CharSetNone;
    }

    private int ClassString()
    {
        var count = 0;
        while (EatClassSetCharacter())
        {
            count++;
        }

        return count == 1 ? CharSetOk : CharSetString;
    }

    private bool EatClassSetCharacter()
    {
        var start = pos;
        if (Eat('\\'))
        {
            if (EatCharacterEscape() || EatClassSetReservedPunctuator())
            {
                return true;
            }

            if (Eat('b'))
            {
                lastIntValue = 8;
                return true;
            }

            pos = start;
            return false;
        }

        var c = Current();
        if (c < 0 || c == Lookahead() && c is '!' or '#' or '$' or '%' or '*' or '+' or ',' or '.' or ':' or ';' or '<' or '=' or '>' or '?' or '@' or '^' or '`' or '~' or '&')
        {
            return false;
        }

        if (c is '(' or ')' or '[' or ']' or '{' or '}' or '/' or '-' or '\\' or '|')
        {
            return false;
        }

        Advance();
        lastIntValue = c;
        return true;
    }

    private bool EatClassSetReservedPunctuator()
    {
        var c = Current();
        if (c is '!' or '#' or '%' or '&' or ',' or '-' or ':' or ';' or '<' or '=' or '>' or '@' or '`' or '~')
        {
            lastIntValue = c;
            Advance();
            return true;
        }

        return false;
    }
}
