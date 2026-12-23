using System.Globalization;
using System.Numerics;
using System.Text;

namespace ManagedWebEngine.Script.Parser;

internal enum TokenType : byte
{
    EOF,
    Name,
    PrivateId,
    Num,
    BigInt,
    String,
    Regexp,
    Template,
    BracketL,
    BracketR,
    BraceL,
    BraceR,
    ParenL,
    ParenR,
    Comma,
    Semi,
    Colon,
    Dot,
    Question,
    QuestionDot,
    Arrow,
    Ellipsis,
    /// <summary>The <c>@</c> of a decorator.</summary>
    At,
    Eq,
    Assign,
    IncDec,
    Bang,
    Tilde,
    LogicalOr,
    LogicalAnd,
    Coalesce,
    BitOr,
    BitXor,
    BitAnd,
    Equality,
    Relational,
    BitShift,
    Plus,
    Minus,
    Modulo,
    Star,
    Slash,
    StarStar,

    // Keywords (reserved words that are never identifiers).
    Break,
    Case,
    Catch,
    Continue,
    Debugger,
    Default,
    Do,
    Else,
    Finally,
    For,
    Function,
    If,
    Return,
    Switch,
    Throw,
    Try,
    Var,
    Const,
    While,
    With,
    New,
    This,
    Super,
    Class,
    Extends,
    Export,
    Import,
    Null,
    True,
    False,
    In,
    Instanceof,
    Typeof,
    Void,
    Delete,
    Enum,
}

internal sealed partial class Parser
{
    private static readonly Dictionary<string, TokenType> Keywords = new(StringComparer.Ordinal)
    {
        ["break"] = TokenType.Break, ["case"] = TokenType.Case, ["catch"] = TokenType.Catch,
        ["continue"] = TokenType.Continue, ["debugger"] = TokenType.Debugger, ["default"] = TokenType.Default,
        ["do"] = TokenType.Do, ["else"] = TokenType.Else, ["finally"] = TokenType.Finally, ["for"] = TokenType.For,
        ["function"] = TokenType.Function, ["if"] = TokenType.If, ["return"] = TokenType.Return,
        ["switch"] = TokenType.Switch, ["throw"] = TokenType.Throw, ["try"] = TokenType.Try, ["var"] = TokenType.Var,
        ["const"] = TokenType.Const, ["while"] = TokenType.While, ["with"] = TokenType.With, ["new"] = TokenType.New,
        ["this"] = TokenType.This, ["super"] = TokenType.Super, ["class"] = TokenType.Class,
        ["extends"] = TokenType.Extends, ["export"] = TokenType.Export, ["import"] = TokenType.Import,
        ["null"] = TokenType.Null, ["true"] = TokenType.True, ["false"] = TokenType.False, ["in"] = TokenType.In,
        ["instanceof"] = TokenType.Instanceof, ["typeof"] = TokenType.Typeof, ["void"] = TokenType.Void,
        ["delete"] = TokenType.Delete, ["enum"] = TokenType.Enum,
    };

    private readonly string input;
    private int pos;
    private int curLine = 1;
    private int lineStart;

    // The current token.
    private TokenType type;
    private string value = string.Empty;
    private object? literalValue;
    private int start;
    private int end;
    private SourcePosition startLoc;
    private SourcePosition endLoc;
    private bool containsEsc;
    private bool newlineBefore;
    private int templateInvalidEscape = -1;
    private string? templateInvalidMessage;
    private bool templateTail;
    private int legacyOctalPos = -1;

    // The previous token.
    private int lastTokStart;
    private int lastTokEnd;
    private SourcePosition lastTokStartLoc;
    private SourcePosition lastTokEndLoc;

    private readonly bool htmlComments;

    // Identifier names are shared per parse (a bundle repeats the same few thousand names), with their token type: one
    // lookup tells the keyword and gives the shared string.
    private readonly Dictionary<string, TokenType> names = new(Keywords, StringComparer.Ordinal);
    private TokenType wordType;

    private string Intern(ReadOnlySpan<char> span)
    {
        var lookup = names.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.TryGetValue(span, out var name, out wordType))
        {
            return name;
        }

        name = span.ToString();
        names[name] = TokenType.Name;
        wordType = TokenType.Name;
        return name;
    }

    private SourcePosition CurPosition() => new(pos, curLine, pos - lineStart);

    /// <summary>The position of an offset at or before the current one (scans back to its line's start).</summary>
    private SourcePosition PositionAt(int offset)
    {
        if (offset >= lineStart)
        {
            return new SourcePosition(offset, curLine, offset - lineStart);
        }

        int line = 1, ls = 0;
        for (var i = 0; i < offset; i++)
        {
            var c = input[i];
            if (c == '\r' && i + 1 < input.Length && input[i + 1] == '\n')
            {
                i++;
                line++;
                ls = i + 1;
            }
            else if (IsNewLine(c))
            {
                line++;
                ls = i + 1;
            }
        }

        return new SourcePosition(offset, line, offset - ls);
    }

    private ParseException Raise(int offset, string message) => new(message, PositionAt(offset));

    private static bool IsNewLine(int c) => c is '\n' or '\r' or '\u2028' or '\u2029';

    internal static bool IsIdentifierStart(int c)
    {
        if (c < 128)
        {
            return c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '$' or '_';
        }

        if (c is 0x2118 or 0x212E or 0x309B or 0x309C or 0x1885 or 0x1886)
        {
            return true;
        }

        // Pattern_Syntax and Pattern_White_Space are never identifier characters (U+2E2F VERTICAL TILDE is a letter otherwise).
        if (c > 0x10FFFF || c is >= 0xD800 and <= 0xDFFF or 0x2E2F)
        {
            return false;
        }

        return CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
            or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
            or UnicodeCategory.LetterNumber;
    }

    internal static bool IsIdentifierChar(int c)
    {
        if (c < 128)
        {
            return c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '$' or '_';
        }

        if (c is 0x200C or 0x200D or 0x00B7 or 0x0387 or >= 0x1369 and <= 0x1371 or 0x19DA or 0x30FB or 0xFF65)
        {
            return true;
        }

        if (IsIdentifierStart(c))
        {
            return true;
        }

        if (c > 0x10FFFF || c is >= 0xD800 and <= 0xDFFF)
        {
            return false;
        }

        return CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.ConnectorPunctuation;
    }

    private static bool IsWhiteSpace(int c) =>
        c is 9 or 11 or 12 or 32 or 0xA0 or 0xFEFF ||
        c > 127 && c <= 0xFFFF && CharUnicodeInfo.GetUnicodeCategory((char)c) == UnicodeCategory.SpaceSeparator;

    private int FullCharCodeAt(int index)
    {
        if (index >= input.Length)
        {
            return -1;
        }

        var c = input[index];
        if (char.IsHighSurrogate(c) && index + 1 < input.Length && char.IsLowSurrogate(input[index + 1]))
        {
            return char.ConvertToUtf32(c, input[index + 1]);
        }

        return c;
    }

    private int CharAt(int index) => index < input.Length ? input[index] : -1;

    private void SkipHashbang()
    {
        if (input.StartsWith("#!", StringComparison.Ordinal))
        {
            pos = 2;
            while (pos < input.Length && !IsNewLine(input[pos]))
            {
                pos++;
            }
        }
    }

    /// <summary>Reads the next token into the current-token fields.</summary>
    private void NextToken()
    {
        newlineBefore = false;
        SkipSpace();
        start = pos;
        startLoc = CurPosition();
        containsEsc = false;
        literalValue = null;
        if (pos >= input.Length)
        {
            Finish(TokenType.EOF, string.Empty);
            return;
        }

        ReadToken(FullCharCodeAt(pos));
    }

    private void Finish(TokenType t, string v)
    {
        end = pos;
        endLoc = CurPosition();
        type = t;
        value = v;
    }

    private void NewLineAt(int afterTerminator)
    {
        curLine++;
        lineStart = afterTerminator;
    }

    private void SkipSpace()
    {
        while (pos < input.Length)
        {
            var c = input[pos];
            switch (c)
            {
                case ' ':
                case '\t':
                case '\v':
                case '\f':
                case ' ':
                case '﻿':
                    pos++;
                    break;
                case '\r':
                    pos++;
                    if (pos < input.Length && input[pos] == '\n')
                    {
                        pos++;
                    }

                    NewLineAt(pos);
                    newlineBefore = true;
                    break;
                case '\n':
                case '\u2028':
                case '\u2029':
                    pos++;
                    NewLineAt(pos);
                    newlineBefore = true;
                    break;
                case '/':
                    var next = CharAt(pos + 1);
                    if (next == '*')
                    {
                        SkipBlockComment();
                    }
                    else if (next == '/')
                    {
                        SkipLineComment(2);
                    }
                    else
                    {
                        return;
                    }

                    break;
                case '<' when htmlComments && string.CompareOrdinal(input, pos, "<!--", 0, 4) == 0:
                    SkipLineComment(4);
                    break;
                case '-' when htmlComments && (newlineBefore || lastTokEnd == 0) && string.CompareOrdinal(input, pos, "-->", 0, 3) == 0:
                    SkipLineComment(3);
                    break;
                default:
                    if (c > 127 && IsWhiteSpace(c))
                    {
                        pos++;
                        break;
                    }

                    return;
            }
        }
    }

    private void SkipBlockComment()
    {
        var commentStart = pos;
        pos += 2;
        while (true)
        {
            if (pos >= input.Length)
            {
                throw Raise(commentStart, "Invalid or unexpected token");
            }

            var c = input[pos];
            if (c == '*' && CharAt(pos + 1) == '/')
            {
                pos += 2;
                return;
            }

            pos++;
            if (c == '\r' && CharAt(pos) == '\n')
            {
                pos++;
            }

            if (IsNewLine(c))
            {
                NewLineAt(pos);
                newlineBefore = true;
            }
        }
    }

    private void SkipLineComment(int skip)
    {
        pos += skip;
        while (pos < input.Length && !IsNewLine(input[pos]))
        {
            pos++;
        }
    }

    private void ReadToken(int code)
    {
        if (IsIdentifierStart(code) || code == '\\')
        {
            var word = ReadWord1();
            Finish(wordType, word);
            return;
        }

        switch (code)
        {
            case '.':
                var n1 = CharAt(pos + 1);
                if (n1 is >= '0' and <= '9')
                {
                    ReadNumber(startsWithDot: true);
                    return;
                }

                if (n1 == '.' && CharAt(pos + 2) == '.')
                {
                    pos += 3;
                    Finish(TokenType.Ellipsis, "...");
                    return;
                }

                pos++;
                Finish(TokenType.Dot, ".");
                return;
            case '(': Punct(TokenType.ParenL, 1); return;
            case ')': Punct(TokenType.ParenR, 1); return;
            case ';': Punct(TokenType.Semi, 1); return;
            case ',': Punct(TokenType.Comma, 1); return;
            case '[': Punct(TokenType.BracketL, 1); return;
            case ']': Punct(TokenType.BracketR, 1); return;
            case '{': Punct(TokenType.BraceL, 1); return;
            case '}': Punct(TokenType.BraceR, 1); return;
            case ':': Punct(TokenType.Colon, 1); return;
            case '`': ReadTemplateChunk(pos + 1); return;
            case '?':
                var q1 = CharAt(pos + 1);
                if (q1 == '.' && CharAt(pos + 2) is not (>= '0' and <= '9'))
                {
                    Punct(TokenType.QuestionDot, 2);
                }
                else if (q1 == '?')
                {
                    if (CharAt(pos + 2) == '=')
                    {
                        Punct(TokenType.Assign, 3);
                    }
                    else
                    {
                        Punct(TokenType.Coalesce, 2);
                    }
                }
                else
                {
                    Punct(TokenType.Question, 1);
                }

                return;
            case '0':
                var x = CharAt(pos + 1);
                if (x is 'x' or 'X')
                {
                    ReadRadixNumber(16);
                    return;
                }

                if (x is 'o' or 'O')
                {
                    ReadRadixNumber(8);
                    return;
                }

                if (x is 'b' or 'B')
                {
                    ReadRadixNumber(2);
                    return;
                }

                ReadNumber(startsWithDot: false);
                return;
            case >= '1' and <= '9':
                ReadNumber(startsWithDot: false);
                return;
            case '"':
            case '\'':
                ReadString((char)code);
                return;
            case '/':
                Punct(CharAt(pos + 1) == '=' ? TokenType.Assign : TokenType.Slash, CharAt(pos + 1) == '=' ? 2 : 1);
                return;
            case '%':
                Punct(CharAt(pos + 1) == '=' ? TokenType.Assign : TokenType.Modulo, CharAt(pos + 1) == '=' ? 2 : 1);
                return;
            case '*':
                if (CharAt(pos + 1) == '*')
                {
                    Punct(CharAt(pos + 2) == '=' ? TokenType.Assign : TokenType.StarStar, CharAt(pos + 2) == '=' ? 3 : 2);
                }
                else
                {
                    Punct(CharAt(pos + 1) == '=' ? TokenType.Assign : TokenType.Star, CharAt(pos + 1) == '=' ? 2 : 1);
                }

                return;
            case '|':
            case '&':
                var same = CharAt(pos + 1) == code;
                if (same)
                {
                    if (CharAt(pos + 2) == '=')
                    {
                        Punct(TokenType.Assign, 3);
                    }
                    else
                    {
                        Punct(code == '|' ? TokenType.LogicalOr : TokenType.LogicalAnd, 2);
                    }
                }
                else if (CharAt(pos + 1) == '=')
                {
                    Punct(TokenType.Assign, 2);
                }
                else
                {
                    Punct(code == '|' ? TokenType.BitOr : TokenType.BitAnd, 1);
                }

                return;
            case '^':
                Punct(CharAt(pos + 1) == '=' ? TokenType.Assign : TokenType.BitXor, CharAt(pos + 1) == '=' ? 2 : 1);
                return;
            case '+':
            case '-':
                if (CharAt(pos + 1) == code)
                {
                    Punct(TokenType.IncDec, 2);
                }
                else if (CharAt(pos + 1) == '=')
                {
                    Punct(TokenType.Assign, 2);
                }
                else
                {
                    Punct(code == '+' ? TokenType.Plus : TokenType.Minus, 1);
                }

                return;
            case '<':
            case '>':
                var size = 1;
                if (CharAt(pos + 1) == code)
                {
                    size = code == '>' && CharAt(pos + 2) == '>' ? 3 : 2;
                    if (CharAt(pos + size) == '=')
                    {
                        Punct(TokenType.Assign, size + 1);
                    }
                    else
                    {
                        Punct(TokenType.BitShift, size);
                    }

                    return;
                }

                Punct(TokenType.Relational, CharAt(pos + 1) == '=' ? 2 : 1);
                return;
            case '=':
            case '!':
                if (CharAt(pos + 1) == '=')
                {
                    Punct(TokenType.Equality, CharAt(pos + 2) == '=' ? 3 : 2);
                }
                else if (code == '=' && CharAt(pos + 1) == '>')
                {
                    Punct(TokenType.Arrow, 2);
                }
                else
                {
                    Punct(code == '=' ? TokenType.Eq : TokenType.Bang, 1);
                }

                return;
            case '~':
                Punct(TokenType.Tilde, 1);
                return;
            case '@':
                Punct(TokenType.At, 1);
                return;
            case '#':
                pos++;
                var c = FullCharCodeAt(pos);
                if (IsIdentifierStart(c) || c == '\\')
                {
                    var name = ReadWord1();
                    Finish(TokenType.PrivateId, name);
                    return;
                }

                throw Raise(start, "Invalid or unexpected token");
        }

        throw Raise(pos, "Invalid or unexpected token");
    }

    private static readonly string[] SingleCharStrings = Enumerable.Range(0, 128).Select(c => ((char)c).ToString()).ToArray();

    private void Punct(TokenType t, int size)
    {
        // The punctuators' texts are shared strings: no allocation per token.
        var text = size == 1 ? SingleCharStrings[input[pos]] : input.AsSpan(pos, size) switch
        {
            "?." => "?.", "??" => "??", "??=" => "??=", "**" => "**", "**=" => "**=", "*=" => "*=", "||" => "||", "&&" => "&&",
            "||=" => "||=", "&&=" => "&&=", "|=" => "|=", "&=" => "&=", "^=" => "^=", "++" => "++", "--" => "--", "+=" => "+=",
            "-=" => "-=", "<<" => "<<", ">>" => ">>", ">>>" => ">>>", "<<=" => "<<=", ">>=" => ">>=", ">>>=" => ">>>=", "<=" => "<=",
            ">=" => ">=", "==" => "==", "!=" => "!=", "===" => "===", "!==" => "!==", "=>" => "=>", "/=" => "/=", "%=" => "%=",
            _ => input.Substring(pos, size),
        };
        pos += size;
        Finish(t, text);
    }

    private string ReadWord1()
    {
        StringBuilder? word = null;
        var first = true;
        var chunkStart = pos;
        while (pos < input.Length)
        {
            var ch = FullCharCodeAt(pos);
            if (IsIdentifierChar(ch))
            {
                pos += ch <= 0xFFFF ? 1 : 2;
            }
            else if (ch == '\\')
            {
                containsEsc = true;
                word ??= new StringBuilder();
                word.Append(input, chunkStart, pos - chunkStart);
                var escStart = pos;
                if (CharAt(pos + 1) != 'u')
                {
                    throw Raise(pos, "Invalid Unicode escape sequence");
                }

                pos += 2;
                var esc = ReadCodePoint(false);
                if (esc < 0 || !(first ? IsIdentifierStart(esc) : IsIdentifierChar(esc)))
                {
                    throw Raise(escStart, "Invalid Unicode escape sequence");
                }

                word.Append(char.ConvertFromUtf32(esc));
                chunkStart = pos;
            }
            else
            {
                break;
            }

            first = false;
        }

        if (word is null)
        {
            return Intern(input.AsSpan(chunkStart, pos - chunkStart));
        }

        var escaped = word.Append(input, chunkStart, pos - chunkStart).ToString();
        wordType = Keywords.TryGetValue(escaped, out var keyword) ? keyword : TokenType.Name;
        return escaped;
    }

    /// <summary>Reads <c>XXXX</c> or <c>{X...}</c> after <c>\u</c>; -1 when it is malformed.</summary>
    private int ReadCodePoint(bool inTemplate)
    {
        if (CharAt(pos) == '{')
        {
            pos++;
            var codeStart = pos;
            long code = 0;
            while (pos < input.Length && HexValue(input[pos]) >= 0)
            {
                code = Math.Min(code * 16 + HexValue(input[pos]), 0x7FFFFFFF);
                pos++;
            }

            if (pos == codeStart || CharAt(pos) != '}' || code > 0x10FFFF)
            {
                if (!inTemplate)
                {
                    throw Raise(codeStart - 3, code > 0x10FFFF ? "Undefined Unicode code-point" : "Invalid Unicode escape sequence");
                }

                return -1;
            }

            pos++;
            return (int)code;
        }

        return ReadHexChar(4);
    }

    private int ReadHexChar(int length)
    {
        var result = 0;
        for (var i = 0; i < length; i++)
        {
            var digit = pos < input.Length ? HexValue(input[pos]) : -1;
            if (digit < 0)
            {
                return -1;
            }

            result = result * 16 + digit;
            pos++;
        }

        return result;
    }

    internal static int HexValue(int c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };

    private void ReadString(char quote)
    {
        pos++;
        StringBuilder? sb = null;
        var chunkStart = pos;
        legacyOctalPos = -1;
        while (true)
        {
            if (pos >= input.Length)
            {
                throw Raise(start, "Invalid or unexpected token");
            }

            var ch = input[pos];
            if (ch == quote)
            {
                break;
            }

            if (ch == '\\')
            {
                sb ??= new StringBuilder();
                sb.Append(input, chunkStart, pos - chunkStart);
                ReadEscapedChar(sb, inTemplate: false);
                chunkStart = pos;
            }
            else if (ch is '\n' or '\r')
            {
                throw Raise(start, "Invalid or unexpected token");
            }
            else
            {
                if (ch is '\u2028' or '\u2029')
                {
                    pos++;
                    NewLineAt(pos);
                    continue;
                }

                pos++;
            }
        }

        string text;
        if (sb is null)
        {
            text = input.Substring(chunkStart, pos - chunkStart);
        }
        else
        {
            text = sb.Append(input, chunkStart, pos - chunkStart).ToString();
        }

        pos++;
        Finish(TokenType.String, text);
        literalValue = text;
    }

    /// <summary>Reads an escape after the backslash at <see cref="pos"/>. Returns false for an invalid escape in a template.</summary>
    private bool ReadEscapedChar(StringBuilder sb, bool inTemplate)
    {
        var escStart = pos;
        pos++;
        if (pos >= input.Length)
        {
            throw Raise(start, inTemplate ? "Unterminated template literal" : "Invalid or unexpected token");
        }

        var ch = input[pos];
        pos++;
        switch (ch)
        {
            case 'n': sb.Append('\n'); return true;
            case 'r': sb.Append('\r'); return true;
            case 't': sb.Append('\t'); return true;
            case 'b': sb.Append('\b'); return true;
            case 'v': sb.Append('\v'); return true;
            case 'f': sb.Append('\f'); return true;
            case 'x':
                var hex = ReadHexChar(2);
                if (hex < 0)
                {
                    return InvalidEscape(escStart, inTemplate, "Invalid hexadecimal escape sequence");
                }

                sb.Append((char)hex);
                return true;
            case 'u':
                var code = ReadCodePoint(inTemplate);
                if (code < 0)
                {
                    return InvalidEscape(escStart, inTemplate, "Invalid Unicode escape sequence");
                }

                sb.Append(char.ConvertFromUtf32(code is >= 0xD800 and <= 0xDFFF ? 0xFFFD : code));
                if (code is >= 0xD800 and <= 0xDFFF)
                {
                    // A lone surrogate: keep it as the UTF-16 unit (ConvertFromUtf32 refuses it).
                    sb.Length--;
                    sb.Append((char)code);
                }

                return true;
            case '\r':
                if (CharAt(pos) == '\n')
                {
                    pos++;
                }

                NewLineAt(pos);
                return true;
            case '\n':
            case '\u2028':
            case '\u2029':
                NewLineAt(pos);
                return true;
            case '8':
            case '9':
                if (inTemplate)
                {
                    return InvalidEscape(escStart, true, "\\8 and \\9 are not allowed in template strings.");
                }

                if (strict)
                {
                    throw Raise(escStart, "\\8 and \\9 are not allowed in strict mode.");
                }

                legacyOctalPos = legacyOctalPos < 0 ? escStart : legacyOctalPos;
                sb.Append(ch);
                return true;
            case >= '0' and <= '7':
                var octalStart = pos - 1;
                var octalEnd = octalStart + 1;
                while (octalEnd < input.Length && octalEnd - octalStart < 3 && input[octalEnd] is >= '0' and <= '7')
                {
                    octalEnd++;
                }

                var octal = Convert.ToInt32(input[octalStart..octalEnd], 8);
                if (octal > 255)
                {
                    octalEnd--;
                    octal = Convert.ToInt32(input[octalStart..octalEnd], 8);
                }

                pos = octalEnd;
                if (octalEnd - octalStart > 1 || ch != '0' || CharAt(pos) is '8' or '9')
                {
                    if (inTemplate)
                    {
                        return InvalidEscape(escStart, true, "Octal escape sequences are not allowed in template strings.");
                    }

                    if (strict)
                    {
                        throw Raise(escStart, "Octal escape sequences are not allowed in strict mode.");
                    }

                    legacyOctalPos = legacyOctalPos < 0 ? escStart : legacyOctalPos;
                }

                sb.Append((char)octal);
                return true;
            default:
                if (char.IsHighSurrogate(ch) && pos < input.Length && char.IsLowSurrogate(input[pos]))
                {
                    sb.Append(ch).Append(input[pos]);
                    pos++;
                    return true;
                }

                sb.Append(ch);
                return true;
        }
    }

    private bool InvalidEscape(int at, bool inTemplate, string message)
    {
        if (!inTemplate)
        {
            throw Raise(at, message);
        }

        if (templateInvalidEscape < 0)
        {
            templateInvalidEscape = at;
            templateInvalidMessage = message;
        }

        return false;
    }

    /// <summary>
    /// Reads a template chunk from <paramref name="from"/> (just after <c>`</c> or <c>}</c>) up to <c>`</c> or <c>${</c>.
    /// The token's value is the raw text, <see cref="literalValue"/> the cooked one (null with an invalid escape).
    /// </summary>
    private void ReadTemplateChunk(int from)
    {
        pos = from;
        templateInvalidEscape = -1;
        var cooked = new StringBuilder();
        var chunkStart = pos;
        while (true)
        {
            if (pos >= input.Length)
            {
                throw Raise(start, "Unterminated template literal");
            }

            var ch = input[pos];
            if (ch == '`' || ch == '$' && CharAt(pos + 1) == '{')
            {
                var rawEnd = pos;
                cooked.Append(input, chunkStart, pos - chunkStart);
                templateTail = ch == '`';
                pos += templateTail ? 1 : 2;
                var raw = input[from..rawEnd];
                if (raw.Contains('\r', StringComparison.Ordinal))
                {
                    raw = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                }

                Finish(TokenType.Template, raw);
                literalValue = templateInvalidEscape >= 0 ? null : cooked.ToString();
                return;
            }

            if (ch == '\\')
            {
                cooked.Append(input, chunkStart, pos - chunkStart);
                ReadEscapedChar(cooked, inTemplate: true);
                chunkStart = pos;
            }
            else if (ch == '\r')
            {
                cooked.Append(input, chunkStart, pos - chunkStart).Append('\n');
                pos++;
                if (CharAt(pos) == '\n')
                {
                    pos++;
                }

                NewLineAt(pos);
                chunkStart = pos;
            }
            else if (IsNewLine(ch))
            {
                pos++;
                NewLineAt(pos);
            }
            else
            {
                pos++;
            }
        }
    }

    private int? ReadInt(int radix, bool allowSeparators)
    {
        var intStart = pos;
        var total = 0;
        var lastWasSeparator = false;
        for (; pos < input.Length; pos++)
        {
            var c = input[pos];
            if (c == '_')
            {
                if (!allowSeparators)
                {
                    throw Raise(pos, "Numeric separators are not allowed here");
                }

                if (lastWasSeparator)
                {
                    throw Raise(pos, "Only one underscore is allowed as numeric separator");
                }

                if (pos == intStart)
                {
                    throw Raise(pos, "Numeric separators are not allowed here");
                }

                lastWasSeparator = true;
                continue;
            }

            var digit = HexValue(c);
            if (digit < 0 || digit >= radix)
            {
                break;
            }

            lastWasSeparator = false;
            total++;
        }

        if (lastWasSeparator)
        {
            throw Raise(pos - 1, "Numeric separators are not allowed at the end of numeric literals");
        }

        return total == 0 ? null : total;
    }

    private void ReadRadixNumber(int radix)
    {
        pos += 2;
        var digitsStart = pos;
        if (ReadInt(radix, allowSeparators: true) is null)
        {
            throw Raise(start, "Invalid or unexpected token");
        }

        var digits = input[digitsStart..pos].Replace("_", string.Empty, StringComparison.Ordinal);
        if (CharAt(pos) == 'n')
        {
            pos++;
            CheckAfterNumber();
            var big = ParseRadix(digits, radix);
            Finish(TokenType.BigInt, input[start..pos]);
            literalValue = big;
            return;
        }

        CheckAfterNumber();
        Finish(TokenType.Num, input[start..pos]);
        literalValue = (double)ParseRadix(digits, radix);
    }

    private static BigInteger ParseRadix(string digits, int radix)
    {
        BigInteger result = BigInteger.Zero;
        foreach (var c in digits)
        {
            result = result * radix + HexValue(c);
        }

        return result;
    }

    private void CheckAfterNumber()
    {
        var c = FullCharCodeAt(pos);
        if (c >= 0 && (IsIdentifierStart(c) || c is >= '0' and <= '9' || c == '\\'))
        {
            throw Raise(pos, "Invalid or unexpected token");
        }
    }

    private void ReadNumber(bool startsWithDot)
    {
        var numStart = pos;
        var leadingZero = !startsWithDot && input[pos] == '0' && CharAt(pos + 1) is >= '0' and <= '9' or '_';
        if (!startsWithDot && ReadInt(10, allowSeparators: !leadingZero) is null)
        {
            throw Raise(start, "Invalid or unexpected token");
        }

        var octal = leadingZero && pos - numStart >= 2;
        if (octal && strict)
        {
            var isDecimal = input.AsSpan(numStart, pos - numStart).ContainsAny('8', '9');
            throw Raise(start, isDecimal ? "Decimals with leading zeros are not allowed in strict mode." : "Octal literals are not allowed in strict mode.");
        }

        if (octal)
        {
            legacyOctalPos = start;
        }

        var next = CharAt(pos);
        if (!octal && !startsWithDot && next == 'n')
        {
            var digits = input[numStart..pos].Replace("_", string.Empty, StringComparison.Ordinal);
            pos++;
            CheckAfterNumber();
            Finish(TokenType.BigInt, input[start..pos]);
            literalValue = BigInteger.Parse(digits, CultureInfo.InvariantCulture);
            return;
        }

        if (octal && input.AsSpan(numStart, pos - numStart).ContainsAny('8', '9'))
        {
            octal = false;
        }

        if (next == '.' && !octal)
        {
            pos++;
            ReadInt(10, allowSeparators: true);
            next = CharAt(pos);
        }

        if (next is 'e' or 'E' && !octal)
        {
            pos++;
            if (CharAt(pos) is '+' or '-')
            {
                pos++;
            }

            if (ReadInt(10, allowSeparators: true) is null)
            {
                throw Raise(start, "Invalid or unexpected token");
            }
        }

        CheckAfterNumber();
        var text = input[numStart..pos];
        double number;
        if (octal)
        {
            number = (double)ParseRadix(text, 8);
        }
        else
        {
            number = double.Parse(text.Replace("_", string.Empty, StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        Finish(TokenType.Num, input[start..pos]);
        literalValue = number;
    }

    /// <summary>Re-reads the current <c>/</c> or <c>/=</c> token as a regular expression literal.</summary>
    private void ReadRegexp()
    {
        pos = start + 1;
        var escaped = false;
        var inClass = false;
        while (true)
        {
            if (pos >= input.Length || IsNewLine(input[pos]))
            {
                throw Raise(start, "Invalid regular expression: missing /");
            }

            var ch = input[pos];
            if (escaped)
            {
                escaped = false;
            }
            else
            {
                if (ch == '[')
                {
                    inClass = true;
                }
                else if (ch == ']' && inClass)
                {
                    inClass = false;
                }
                else if (ch == '/' && !inClass)
                {
                    break;
                }

                escaped = ch == '\\';
            }

            pos++;
        }

        var pattern = input[(start + 1)..pos];
        pos++;
        var flagsStart = pos;
        while (pos < input.Length && IsIdentifierChar(FullCharCodeAt(pos)))
        {
            pos++;
        }

        if (CharAt(pos) == '\\')
        {
            throw Raise(pos, "Invalid regular expression flags");
        }

        var flags = input[flagsStart..pos];
        foreach (var (f, i) in flags.Select((f, i) => (f, i)))
        {
            if ("dgimsuyv".IndexOf(f, StringComparison.Ordinal) < 0 || flags.IndexOf(f, i + 1) >= 0)
            {
                throw Raise(start, "Invalid regular expression flags");
            }
        }

        if (flags.Contains('u', StringComparison.Ordinal) && flags.Contains('v', StringComparison.Ordinal))
        {
            throw Raise(start, "Invalid regular expression flags");
        }

        var error = RegExpValidator.Validate(pattern, flags.Contains('u', StringComparison.Ordinal), flags.Contains('v', StringComparison.Ordinal));
        if (error is not null)
        {
            throw Raise(start, $"Invalid regular expression: /{pattern}/{flags}: {error}");
        }

        Finish(TokenType.Regexp, input[start..pos]);
        literalValue = new RegExpValue(pattern, flags);
    }
}
