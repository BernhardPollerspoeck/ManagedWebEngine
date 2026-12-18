using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ManagedWebEngine.Script.IL;

/// <summary>A pattern the translator cannot express in .NET (contracts.md 9.102): a SyntaxError of the RegExp.</summary>
internal sealed class RegExpTranslationException(string message) : Exception(message);

/// <summary>The .NET pattern of a JavaScript pattern: the pattern, its options and the JavaScript groups.</summary>
/// <param name="Pattern">The .NET pattern; capture group i of JavaScript is the .NET group named <c>g{i}</c>.</param>
/// <param name="Options">CultureInvariant, and IgnoreCase for the i flag.</param>
/// <param name="GroupCount">The number of capturing groups of the JavaScript pattern.</param>
/// <param name="GroupNames">The JavaScript name of each group (index 0 unused), null for unnamed groups.</param>
internal sealed record TranslatedPattern(string Pattern, RegexOptions Options, int GroupCount, string?[] GroupNames);

/// <summary>
/// Translates a JavaScript pattern the own parser validated (ECMAScript 2025, 22.2) into a .NET pattern with the same
/// meaning, without <see cref="RegexOptions.ECMAScript"/>: \d, \w, \s, \b and . as JavaScript defines them, ^ and $ by the
/// m flag over JavaScript's line terminators, the u and v flags' code points over UTF-16 (surrogate pairs in classes and .),
/// backreferences to groups that did not take part matching empty, the v flag's set operations and string disjunctions,
/// modifiers, Annex B's legacy escapes without u, and sticky through \G. Every capturing group becomes a .NET group named
/// <c>g{index}</c>, so numbering and duplicate names stay JavaScript's.
/// </summary>
internal sealed class RegExpTranslator
{
    private const string AnyCodeUnit = @"[\s\S]";
    private const string SurrogatePair = @"[\uD800-\uDBFF][\uDC00-\uDFFF]";

    private readonly string _source;
    private readonly bool _unicode;
    private readonly bool _sets;
    private readonly int _groupCount;
    private readonly string?[] _groupNames;
    private readonly bool _hasNamedGroups;
    private int _pos;
    private int _nextGroup = 1;
    private bool _multiline;
    private bool _dotAll;
    private bool _ignoreCase;

    private RegExpTranslator(string source, string flags)
    {
        _source = source;
        _sets = flags.Contains('v', StringComparison.Ordinal);
        _unicode = _sets || flags.Contains('u', StringComparison.Ordinal);
        _multiline = flags.Contains('m', StringComparison.Ordinal);
        _dotAll = flags.Contains('s', StringComparison.Ordinal);
        _ignoreCase = flags.Contains('i', StringComparison.Ordinal);
        _groupNames = ScanGroups(source);
        _groupCount = _groupNames.Length - 1;
        _hasNamedGroups = _groupNames.Any(name => name is not null);
    }

    public static TranslatedPattern Translate(string pattern, string flags)
    {
        var translator = new RegExpTranslator(pattern, flags);
        var body = translator.Disjunction();
        if (flags.Contains('y', StringComparison.Ordinal))
        {
            body = @"\G(?:" + body + ")";
        }

        var options = RegexOptions.CultureInvariant;
        if (flags.Contains('i', StringComparison.Ordinal))
        {
            options |= RegexOptions.IgnoreCase;
        }

        return new TranslatedPattern(body, options, translator._groupCount, translator._groupNames);
    }

    private static string GroupName(int index) => "g" + index.ToString(CultureInfo.InvariantCulture);

    // ----- The groups, counted before the translation (backreferences may point forward) -----

    private string?[] ScanGroups(string source)
    {
        var names = new List<string?> { null };
        var inClass = 0;
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            if (c == '\\')
            {
                i++;
            }
            else if (c == '[')
            {
                inClass = _sets ? inClass + 1 : 1;
            }
            else if (c == ']' && inClass > 0)
            {
                inClass--;
            }
            else if (c == '(' && inClass == 0)
            {
                if (i + 1 < source.Length && source[i + 1] == '?')
                {
                    if (i + 2 < source.Length && source[i + 2] == '<' && i + 3 < source.Length && source[i + 3] is not ('=' or '!'))
                    {
                        var end = source.IndexOf('>', i + 3);
                        names.Add(DecodeGroupName(source[(i + 3)..end]));
                    }
                }
                else
                {
                    names.Add(null);
                }
            }
        }

        return [.. names];
    }

    /// <summary>A group name with its \u escapes decoded (RegExpIdentifierName).</summary>
    private static string DecodeGroupName(string raw)
    {
        if (!raw.Contains('\\', StringComparison.Ordinal))
        {
            return raw;
        }

        var builder = new StringBuilder();
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length && raw[i + 1] == 'u')
            {
                int codePoint;
                if (raw[i + 2] == '{')
                {
                    var close = raw.IndexOf('}', i + 3);
                    codePoint = int.Parse(raw[(i + 3)..close], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    i = close;
                }
                else
                {
                    codePoint = int.Parse(raw.AsSpan(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    i += 5;
                    if (char.IsHighSurrogate((char)codePoint) && i + 6 < raw.Length && raw[i + 1] == '\\' && raw[i + 2] == 'u'
                        && int.TryParse(raw.AsSpan(i + 3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var low) && char.IsLowSurrogate((char)low))
                    {
                        codePoint = char.ConvertToUtf32((char)codePoint, (char)low);
                        i += 6;
                    }
                }

                builder.Append(char.ConvertFromUtf32(codePoint));
            }
            else
            {
                builder.Append(raw[i]);
            }
        }

        return builder.ToString();
    }

    // ----- Reading -----

    private bool AtEnd => _pos >= _source.Length;

    private char Peek(int offset = 0) => _pos + offset < _source.Length ? _source[_pos + offset] : '\0';

    private bool Eat(char c)
    {
        if (Peek() == c && !AtEnd)
        {
            _pos++;
            return true;
        }

        return false;
    }

    private bool Eat(string s)
    {
        if (string.CompareOrdinal(_source, _pos, s, 0, s.Length) == 0)
        {
            _pos += s.Length;
            return true;
        }

        return false;
    }

    /// <summary>The next source character as a code point: a surrogate pair is one with the u or v flag.</summary>
    private int NextCodePoint()
    {
        var c = _source[_pos++];
        if (_unicode && char.IsHighSurrogate(c) && _pos < _source.Length && char.IsLowSurrogate(_source[_pos]))
        {
            return char.ConvertToUtf32(c, _source[_pos++]);
        }

        return c;
    }

    // ----- Disjunctions, alternatives, terms -----

    private string Disjunction()
    {
        var builder = new StringBuilder(Alternative());
        while (Eat('|'))
        {
            builder.Append('|').Append(Alternative());
        }

        return builder.ToString();
    }

    private string Alternative()
    {
        var builder = new StringBuilder();
        while (!AtEnd && Peek() != '|' && Peek() != ')')
        {
            builder.Append(Term());
        }

        return builder.ToString();
    }

    private string Term()
    {
        var c = Peek();
        switch (c)
        {
            case '^':
                _pos++;
                return _multiline ? @"(?<![^\n\r\u2028\u2029])" : @"(?<![\s\S])";
            case '$':
                _pos++;
                return _multiline ? @"(?![^\n\r\u2028\u2029])" : @"(?![\s\S])";
            case '\\' when Peek(1) == 'b':
                _pos += 2;
                return WordBoundary(true);
            case '\\' when Peek(1) == 'B':
                _pos += 2;
                return WordBoundary(false);
        }

        var atom = Atom();
        return Quantified(atom);
    }

    /// <summary>
    /// \b and \B over JavaScript's word characters (with u or v and i also ſ and the Kelvin sign), with .NET's case
    /// folding off, so it adds no characters of its own.
    /// </summary>
    private string WordBoundary(bool boundary)
    {
        var w = _unicode && _ignoreCase ? @"[0-9A-Z_a-z\u017F\u212A]" : "[0-9A-Z_a-z]";
        return boundary
            ? $"(?-i:(?<={w})(?!{w})|(?<!{w})(?={w}))"
            : $"(?-i:(?<={w})(?={w})|(?<!{w})(?!{w}))";
    }

    private string Quantified(string atom)
    {
        string? quantifier = null;
        switch (Peek())
        {
            case '*':
            case '+':
            case '?':
                quantifier = Peek().ToString();
                _pos++;
                break;
            case '{':
                var start = _pos;
                _pos++;
                if (ReadBound(out var min) && (Eat('}') ? (quantifier = $"{{{min}}}") is not null
                    : Eat(',') && (Eat('}') ? (quantifier = $"{{{min},}}") is not null
                        : ReadBound(out var max) && Eat('}') && (quantifier = $"{{{min},{max}}}") is not null)))
                {
                    break;
                }

                _pos = start;
                return atom;
        }

        if (quantifier is null)
        {
            return atom;
        }

        if (Eat('?'))
        {
            quantifier += "?";
        }

        return "(?:" + atom + ")" + quantifier;
    }

    /// <summary>A quantifier bound, capped at what .NET takes (larger bounds behave the same on any real input).</summary>
    private bool ReadBound(out long value)
    {
        value = 0;
        var start = _pos;
        while (char.IsAsciiDigit(Peek()) && !AtEnd)
        {
            value = Math.Min(value * 10 + (Peek() - '0'), int.MaxValue - 1);
            _pos++;
        }

        return _pos > start;
    }

    private string Atom()
    {
        var c = Peek();
        switch (c)
        {
            case '.':
                _pos++;
                return Dot();
            case '(':
                return Group();
            case '[':
                _pos++;
                return _sets ? EmitClass(ClassSetExpression()) : ClassRanges();
            case '\\':
                _pos++;
                return AtomEscape();
            default:
                return Literal(NextCodePoint());
        }
    }

    private string Dot()
    {
        if (_unicode)
        {
            return _dotAll ? $"(?:{SurrogatePair}|{AnyCodeUnit})" : $@"(?:{SurrogatePair}|[^\n\r\u2028\u2029])";
        }

        return _dotAll ? AnyCodeUnit : @"[^\n\r\u2028\u2029]";
    }

    private string Group()
    {
        // Deep nesting ends as a SyntaxError of the RegExp (the realm catches it), never as a stack overflow.
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        _pos++;
        if (!Eat('?'))
        {
            var index = _nextGroup++;
            var body = Disjunction();
            Eat(')');
            return $"(?<{GroupName(index)}>{body})";
        }

        if (Eat(':'))
        {
            return Close("(?:");
        }

        if (Eat('='))
        {
            return Close("(?=");
        }

        if (Eat('!'))
        {
            return Close("(?!");
        }

        if (Eat("<="))
        {
            return Close("(?<=");
        }

        if (Eat("<!"))
        {
            return Close("(?<!");
        }

        if (Eat('<'))
        {
            _pos = _source.IndexOf('>', _pos) + 1;
            var index = _nextGroup++;
            var body = Disjunction();
            Eat(')');
            return $"(?<{GroupName(index)}>{body})";
        }

        // Modifiers (?ims-ims:...): i goes to .NET, m and s change this translation inside the group.
        var (multiline, dotAll, ignoring) = (_multiline, _dotAll, _ignoreCase);
        var on = true;
        string? ignoreCase = null;
        while (!AtEnd && Peek() != ':')
        {
            switch (_source[_pos++])
            {
                case '-':
                    on = false;
                    break;
                case 'i':
                    ignoreCase = on ? "i" : "-i";
                    _ignoreCase = on;
                    break;
                case 'm':
                    _multiline = on;
                    break;
                case 's':
                    _dotAll = on;
                    break;
            }
        }

        _pos++;
        var result = Close(ignoreCase is null ? "(?:" : $"(?{ignoreCase}:");
        (_multiline, _dotAll, _ignoreCase) = (multiline, dotAll, ignoring);
        return result;
    }

    private string Close(string open)
    {
        var body = Disjunction();
        Eat(')');
        return open + body + ")";
    }

    // ----- Escapes -----

    private string AtomEscape()
    {
        var c = Peek();
        if (c is >= '1' and <= '9')
        {
            var start = _pos;
            var value = 0L;
            while (char.IsAsciiDigit(Peek()) && !AtEnd)
            {
                value = Math.Min(value * 10 + (Peek() - '0'), int.MaxValue);
                _pos++;
            }

            if (value <= _groupCount)
            {
                return BackReference([(int)value]);
            }

            // Annex B: a legacy octal escape, or 8 and 9 as themselves.
            _pos = start;
            return Literal(LegacyOctalOrDigit());
        }

        if (c == 'k' && (_unicode || _hasNamedGroups))
        {
            _pos++;
            var end = _source.IndexOf('>', _pos);
            var name = DecodeGroupName(_source[(_pos + 1)..end]);
            _pos = end + 1;
            var indices = new List<int>();
            for (var i = 1; i < _groupNames.Length; i++)
            {
                if (_groupNames[i] == name)
                {
                    indices.Add(i);
                }
            }

            return BackReference(indices);
        }

        if (_sets)
        {
            _pos--;
            if (PropertyOfStrings() is { } strings)
            {
                return EmitClass((strings.CodePoints, strings.Strings, false));
            }

            _pos++;
        }

        if (ClassEscape() is { } set)
        {
            return EmitSet(set, negated: false, inClass: false);
        }

        return Literal(CharacterEscape(inClass: false));
    }

    /// <summary>
    /// A backreference: the text of the group that took part last, or empty when none did (.NET fails a reference to a
    /// group that did not take part, JavaScript matches empty).
    /// </summary>
    private static string BackReference(IReadOnlyList<int> indices)
    {
        var result = string.Empty;
        for (var i = indices.Count - 1; i >= 0; i--)
        {
            var name = GroupName(indices[i]);
            result = $"(?({name})\\k<{name}>|{result})";
        }

        return "(?:" + result + ")";
    }

    private int LegacyOctalOrDigit()
    {
        var first = _source[_pos++];
        if (first is '8' or '9')
        {
            return first;
        }

        var value = first - '0';
        if (Peek() is >= '0' and <= '7' && !AtEnd)
        {
            value = value * 8 + (_source[_pos++] - '0');
            if (first <= '3' && Peek() is >= '0' and <= '7' && !AtEnd)
            {
                value = value * 8 + (_source[_pos++] - '0');
            }
        }

        return value;
    }

    /// <summary>\d \D \w \W \s \S and, with u or v, \p{..} \P{..}; null (and nothing read) for any other escape.</summary>
    private CodePointSet? ClassEscape()
    {
        var max = _unicode ? CodePointSet.MaxCodePoint : 0xFFFF;
        switch (Peek())
        {
            case 'd':
                _pos++;
                return CodePointSet.Digits;
            case 'D':
                _pos++;
                return CodePointSet.Digits.Complement(max);
            case 'w':
                _pos++;
                return WordSet();
            case 'W':
                _pos++;
                return WordSet().Complement(max);
            case 's':
                _pos++;
                return CodePointSet.Spaces;
            case 'S':
                _pos++;
                return CodePointSet.Spaces.Complement(max);
            case 'p' or 'P' when _unicode:
                var negated = Peek() == 'P';
                _pos += 2;
                var close = _source.IndexOf('}', _pos);
                var text = _source[_pos..close];
                _pos = close + 1;
                var equals = text.IndexOf('=', StringComparison.Ordinal);
                var set = equals < 0 ? UnicodeProperties.Lookup(text, null) : UnicodeProperties.Lookup(text[..equals], text[(equals + 1)..]);
                if (set is null)
                {
                    throw new RegExpTranslationException("Invalid property name");
                }

                return negated ? set.Complement() : set;
            default:
                return null;
        }
    }

    /// <summary>\w; with u or v and i also ſ (U+017F) and the Kelvin sign (U+212A), which fold to s and k.</summary>
    private CodePointSet WordSet() => _unicode && _ignoreCase ? CodePointSet.WordChars.Union(CodePointSet.Of((0x17F, 0x17F), (0x212A, 0x212A))) : CodePointSet.WordChars;

    /// <summary>A CharacterEscape (and Annex B's identity escapes) as its code point; the backslash is read.</summary>
    private int CharacterEscape(bool inClass)
    {
        var c = _source[_pos++];
        switch (c)
        {
            case 't':
                return '\t';
            case 'n':
                return '\n';
            case 'v':
                return '\v';
            case 'f':
                return '\f';
            case 'r':
                return '\r';
            case 'b' when inClass:
                return '\b';
            case '-' when inClass:
                return '-';
            case 'c':
                if (char.IsAsciiLetter(Peek()) && !AtEnd)
                {
                    return _source[_pos++] % 32;
                }

                if (inClass && !_unicode && (char.IsAsciiDigit(Peek()) || Peek() == '_') && !AtEnd)
                {
                    return _source[_pos++] % 32;
                }

                // Annex B: "\c" without a control letter is a backslash, and the c is read again.
                _pos--;
                return '\\';
            case '0' when !char.IsAsciiDigit(Peek()) || AtEnd:
                return 0;
            case >= '0' and <= '7' when !_unicode:
                _pos--;
                return LegacyOctalOrDigit();
            case 'x':
                if (IsHex(Peek()) && IsHex(Peek(1)) && _pos + 1 < _source.Length)
                {
                    var value = int.Parse(_source.AsSpan(_pos, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    _pos += 2;
                    return value;
                }

                return 'x';
            case 'u':
                return UnicodeEscape();
            default:
                return c;
        }
    }

    private static bool IsHex(char c) => char.IsAsciiHexDigit(c);

    private int UnicodeEscape()
    {
        if (_unicode && Peek() == '{')
        {
            var close = _source.IndexOf('}', _pos);
            var value = int.Parse(_source.AsSpan(_pos + 1, close - _pos - 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            _pos = close + 1;
            return value;
        }

        if (_pos + 4 <= _source.Length && _source.AsSpan(_pos, 4).ToString().All(IsHex))
        {
            var value = int.Parse(_source.AsSpan(_pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            _pos += 4;
            if (_unicode && char.IsHighSurrogate((char)value) && Peek() == '\\' && Peek(1) == 'u' && _pos + 6 <= _source.Length
                && int.TryParse(_source.AsSpan(_pos + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var low)
                && char.IsLowSurrogate((char)low))
            {
                _pos += 6;
                return char.ConvertToUtf32((char)value, (char)low);
            }

            return value;
        }

        return 'u';
    }

    // ----- Classes without the v flag -----

    private string ClassRanges()
    {
        var negated = Eat('^');
        var set = new CodePointSet();
        while (!AtEnd && Peek() != ']')
        {
            var (low, lowSet) = ClassAtom();
            if (Peek() == '-' && Peek(1) != ']' && _pos + 1 < _source.Length)
            {
                var save = _pos;
                _pos++;
                var (high, highSet) = ClassAtom();
                if (lowSet is null && highSet is null)
                {
                    set.Add(low, high);
                    continue;
                }

                // Annex B: a class escape at either end makes the dash a literal.
                _pos = save + 1;
                AddAtom(set, low, lowSet);
                set.Add('-', '-');
                continue;
            }

            AddAtom(set, low, lowSet);
        }

        _pos++;
        return EmitSet(set, negated, inClass: true);
    }

    private static void AddAtom(CodePointSet set, int codePoint, CodePointSet? atomSet)
    {
        if (atomSet is not null)
        {
            set.AddSet(atomSet);
        }
        else
        {
            set.Add(codePoint, codePoint);
        }
    }

    private (int CodePoint, CodePointSet? Set) ClassAtom()
    {
        if (Eat('\\'))
        {
            if (ClassEscape() is { } set)
            {
                return (0, set);
            }

            if (!_unicode && char.IsAsciiDigit(Peek()) && Peek() != '0')
            {
                return (LegacyOctalOrDigit(), null);
            }

            if (!_unicode && Peek() == 'k')
            {
                _pos++;
                return ('k', null);
            }

            return (CharacterEscape(inClass: true), null);
        }

        return (NextCodePoint(), null);
    }

    // ----- Classes with the v flag -----

    /// <summary>A ClassSetExpression after its "[": the code points and the strings (from \q{..}) of the class.</summary>
    private (CodePointSet Set, HashSet<string> Strings, bool Negated) ClassSetExpression()
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var negated = Eat('^');
        var (set, strings) = ClassSetOperand();
        if (Peek() == '&' && Peek(1) == '&')
        {
            while (Eat("&&"))
            {
                var (other, otherStrings) = ClassSetOperand();
                set = set.Intersect(other);
                strings.IntersectWith(otherStrings);
            }
        }
        else if (Peek() == '-' && Peek(1) == '-')
        {
            while (Eat("--"))
            {
                var (other, otherStrings) = ClassSetOperand();
                set = set.Subtract(other);
                strings.ExceptWith(otherStrings);
            }
        }
        else
        {
            while (!AtEnd && Peek() != ']')
            {
                var (other, otherStrings) = ClassSetOperand();
                set = set.Union(other);
                strings.UnionWith(otherStrings);
            }
        }

        _pos++;
        return (set, strings, negated);
    }

    private (CodePointSet Set, HashSet<string> Strings) ClassSetOperand()
    {
        var strings = new HashSet<string>(StringComparer.Ordinal);
        if (Eat('['))
        {
            var (inner, innerStrings, negated) = ClassSetExpression();
            return (negated ? inner.Complement() : inner, innerStrings);
        }

        if (Peek() == '\\' && Peek(1) == 'q' && Peek(2) == '{')
        {
            _pos += 3;
            var set = new CodePointSet();
            var current = new StringBuilder();
            var length = 0;
            void Flush()
            {
                if (length == 1)
                {
                    set.Add(char.ConvertToUtf32(current.ToString(), 0), char.ConvertToUtf32(current.ToString(), 0));
                }
                else
                {
                    strings.Add(current.ToString());
                }

                current.Clear();
                length = 0;
            }

            while (!Eat('}'))
            {
                if (Eat('|'))
                {
                    Flush();
                    continue;
                }

                var codePoint = Eat('\\') ? CharacterEscape(inClass: true) : NextCodePoint();
                current.Append(char.ConvertFromUtf32(codePoint));
                length++;
            }

            Flush();
            return (set, strings);
        }

        if (PropertyOfStrings() is { } propertyStrings)
        {
            return propertyStrings;
        }

        if (Peek() == '\\' && _pos + 1 < _source.Length)
        {
            _pos++;
            if (ClassEscape() is { } escaped)
            {
                return (escaped, strings);
            }

            _pos--;
        }

        var low = ClassSetCharacter();
        if (Peek() == '-' && Peek(1) != '-')
        {
            _pos++;
            var high = ClassSetCharacter();
            return (CodePointSet.Of((low, high)), strings);
        }

        return (CodePointSet.Of((low, low)), strings);
    }

    private int ClassSetCharacter()
    {
        if (Eat('\\'))
        {
            if ("&-!#%,:;<=>@`~".Contains(Peek(), StringComparison.Ordinal) && !AtEnd)
            {
                return _source[_pos++];
            }

            return CharacterEscape(inClass: true);
        }

        return NextCodePoint();
    }

    private string EmitClass((CodePointSet Set, HashSet<string> Strings, bool Negated) cls)
    {
        if (cls.Strings.Count == 0)
        {
            return EmitSet(cls.Set, cls.Negated, inClass: true);
        }

        var builder = new StringBuilder("(?:");
        foreach (var text in cls.Strings.OrderByDescending(s => s.Length))
        {
            var i = 0;
            while (i < text.Length)
            {
                var codePoint = char.ConvertToUtf32(text, i);
                builder.Append(Literal(codePoint));
                i += char.IsSurrogatePair(text, i) ? 2 : 1;
            }

            builder.Append('|');
        }

        builder.Append(cls.Set.IsEmpty ? "(?!)" : EmitSet(cls.Set, false, inClass: true)).Append(')');
        return builder.ToString();
    }

    /// <summary>\p{..} of a property of strings (v flag only) at the current backslash: a copy of its code points and strings; null otherwise.</summary>
    private (CodePointSet CodePoints, HashSet<string> Strings)? PropertyOfStrings()
    {
        if (!_sets || Peek() != '\\' || Peek(1) != 'p' || Peek(2) != '{')
        {
            return null;
        }

        var close = _source.IndexOf('}', _pos);
        if (UnicodeProperties.LookupStrings(_source[(_pos + 3)..close]) is not { } property)
        {
            return null;
        }

        _pos = close + 1;
        return (new CodePointSet(property.CodePoints.Ranges), new HashSet<string>(property.Strings, StringComparer.Ordinal));
    }

    // ----- Output -----

    /// <summary>
    /// A class as .NET pattern. Without u or v the set is over code units. With them a negated class is a lookahead in front
    /// of any code point (so case-insensitive matching negates after case folding, as in JavaScript), and a positive one is
    /// the BMP part as a .NET class, lone surrogates that are not half of a pair and the astral ranges as surrogate pairs.
    /// </summary>
    private string EmitSet(CodePointSet set, bool negated, bool inClass)
    {
        _ = inClass;
        if (!_unicode)
        {
            var bmp = set.Clip(0, 0xFFFF);
            if (_ignoreCase)
            {
                // Canonicalize without u (22.2.2.7.3) through own case classes; .NET's own case folding would join more.
                bmp = CaseClosure(bmp);
            }

            if (bmp.IsEmpty)
            {
                return negated ? AnyCodeUnit : "(?!)";
            }

            var text = (negated ? "[^" : "[") + RangesText(bmp.Ranges) + "]";
            return _ignoreCase ? "(?-i:" + text + ")" : text;
        }

        if (negated)
        {
            return "(?:(?!" + EmitSet(set, false, inClass) + $")(?:{SurrogatePair}|{AnyCodeUnit}))";
        }

        var parts = new List<string>();
        var plain = set.Subtract(CodePointSet.Of((0xD800, 0xDFFF))).Clip(0, 0xFFFF);
        if (!plain.IsEmpty)
        {
            parts.Add("[" + RangesText(plain.Ranges) + "]");
        }

        var high = set.Clip(0xD800, 0xDBFF);
        if (!high.IsEmpty)
        {
            parts.Add("[" + RangesText(high.Ranges) + @"](?![\uDC00-\uDFFF])");
        }

        var low = set.Clip(0xDC00, 0xDFFF);
        if (!low.IsEmpty)
        {
            parts.Add(@"(?<![\uD800-\uDBFF])[" + RangesText(low.Ranges) + "]");
        }

        AstralParts(parts, set.Clip(0x10000, CodePointSet.MaxCodePoint));

        return parts.Count switch
        {
            0 => "(?!)",
            1 when parts[0][0] == '[' && parts[0][^1] == ']' => parts[0],
            _ => "(?:" + string.Join('|', parts) + ")",
        };
    }

    private static int[]? s_canonical;
    private static Dictionary<int, List<int>>? s_caseClasses;

    /// <summary>
    /// The set with every code unit that has the same Canonicalize value without u (22.2.2.7.3): the simple uppercase,
    /// unless that leaves a non-ASCII code unit for an ASCII one.
    /// </summary>
    private static CodePointSet CaseClosure(CodePointSet set)
    {
        if (s_caseClasses is null)
        {
            var canonical = new int[0x10000];
            var classes = new Dictionary<int, List<int>>();
            for (var c = 0; c <= 0xFFFF; c++)
            {
                var upper = char.ToUpperInvariant((char)c);
                canonical[c] = c >= 128 && upper < 128 ? c : upper;
                if (!classes.TryGetValue(canonical[c], out var members))
                {
                    classes[canonical[c]] = members = [];
                }

                members.Add(c);
            }

            s_canonical = canonical;
            s_caseClasses = classes;
        }

        var result = new CodePointSet();
        var added = new List<(int Low, int High)>(set.Ranges);
        foreach (var (low, high) in set.Ranges)
        {
            for (var c = low; c <= high; c++)
            {
                foreach (var member in s_caseClasses[s_canonical![c]])
                {
                    if (member < low || member > high)
                    {
                        added.Add((member, member));
                    }
                }
            }
        }

        result.Ranges.AddRange(added);
        return new CodePointSet(result.Ranges);
    }

    /// <summary>
    /// The surrogate pairs of the astral part of a set: one alternative per run of high surrogates that share the same low
    /// surrogates (<c>[\uD800-\uD805][\uDC00-\uDFFF]</c>), so even a property's complement stays a few hundred alternatives.
    /// </summary>
    private static void AstralParts(List<string> parts, CodePointSet astral)
    {
        var lows = new SortedDictionary<int, List<(int Low, int High)>>();
        foreach (var (from, to) in astral.Ranges)
        {
            var (fromHigh, fromLow) = Split(from);
            var (toHigh, toLow) = Split(to);
            for (var high = fromHigh; high <= toHigh; high++)
            {
                if (!lows.TryGetValue(high, out var list))
                {
                    lows[high] = list = [];
                }

                list.Add((high == fromHigh ? fromLow : 0xDC00, high == toHigh ? toLow : 0xDFFF));
            }
        }

        var runStart = -1;
        var runEnd = -1;
        string? runLows = null;
        void Flush()
        {
            if (runLows is not null)
            {
                parts.Add((runStart == runEnd ? Unit(runStart) : $"[{Unit(runStart)}-{Unit(runEnd)}]") + "[" + runLows + "]");
            }
        }

        foreach (var (high, list) in lows)
        {
            var text = RangesText(list);
            if (runLows == text && high == runEnd + 1)
            {
                runEnd = high;
                continue;
            }

            Flush();
            (runStart, runEnd, runLows) = (high, high, text);
        }

        Flush();
    }

    private static (int High, int Low) Split(int codePoint)
    {
        var offset = codePoint - 0x10000;
        return (0xD800 + (offset >> 10), 0xDC00 + (offset & 0x3FF));
    }

    private static string RangesText(IEnumerable<(int Low, int High)> ranges)
    {
        var builder = new StringBuilder();
        foreach (var (low, high) in ranges)
        {
            builder.Append(Unit(low));
            if (high > low)
            {
                builder.Append('-').Append(Unit(high));
            }
        }

        return builder.ToString();
    }

    private static string Unit(int codeUnit) =>
        char.IsAsciiLetterOrDigit((char)codeUnit) && codeUnit < 128 ? ((char)codeUnit).ToString() : "\\u" + codeUnit.ToString("X4", CultureInfo.InvariantCulture);

    /// <summary>A literal code point; with u or v an astral one is its surrogate pair and a lone surrogate never half of a pair.</summary>
    private string Literal(int codePoint)
    {
        if (_ignoreCase && !_unicode)
        {
            return EmitSet(CodePointSet.Of((codePoint, codePoint)), negated: false, inClass: false);
        }

        if (codePoint > 0xFFFF)
        {
            var (high, low) = Split(codePoint);
            return Unit(high) + Unit(low);
        }

        if (_unicode && codePoint is >= 0xD800 and <= 0xDBFF)
        {
            return Unit(codePoint) + @"(?![\uDC00-\uDFFF])";
        }

        if (_unicode && codePoint is >= 0xDC00 and <= 0xDFFF)
        {
            return @"(?<![\uD800-\uDBFF])" + Unit(codePoint);
        }

        return Unit(codePoint);
    }
}
