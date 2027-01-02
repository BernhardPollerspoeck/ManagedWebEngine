using System.Text;

namespace ManagedWebEngine.Wasm.Text;

/// <summary>A text that is not well-formed WebAssembly text (the spec's "malformed").</summary>
public sealed class WatException(string message, int line) : Exception(line > 0 ? $"line {line}: {message}" : message)
{
    public int Line { get; } = line;
}

internal enum AtomKind { Keyword, Id, String, Reserved }

/// <summary>A node of the S-expression tree: an atom (token) or a parenthesised list.</summary>
internal abstract class SNode(int line)
{
    public int Line { get; } = line;
}

internal sealed class SAtom(AtomKind kind, string text, int line) : SNode(line)
{
    public AtomKind Kind { get; } = kind;

    /// <summary>The token's text; for an id the name without '$' (decoded for $"..."), for a string its source.</summary>
    public string Text { get; } = text;

    /// <summary>The bytes of a string token.</summary>
    public byte[] Bytes { get; init; } = [];

    public override string ToString() => Kind == AtomKind.Id ? "$" + Text : Text;
}

internal sealed class SList(List<SNode> items, int line) : SNode(line)
{
    public List<SNode> Items { get; } = items;

    public string? Head => Items.Count > 0 && Items[0] is SAtom { Kind: AtomKind.Keyword } a ? a.Text : null;
}

/// <summary>Tokenizes WebAssembly text (comments, annotations, strings) into an S-expression tree.</summary>
internal static class SExpressionReader
{
    public static List<SNode> Read(string text)
    {
        var position = 0;
        var line = 1;
        var top = new List<SNode>();
        var stack = new Stack<(List<SNode> Items, int Line, bool Annotation)>();
        var current = top;
        var inAnnotation = false;
        while (true)
        {
            SkipSpace(text, ref position, ref line);
            if (position >= text.Length)
            {
                break;
            }

            var c = text[position];
            if (c == '(')
            {
                position++;
                var startLine = line;
                var annotation = inAnnotation;
                if (position < text.Length && text[position] == '@' && inAnnotation)
                {
                    // Nested in an annotation: any list, even (@), is part of it.
                    position++;
                    annotation = true;
                }
                else if (position < text.Length && text[position] == '@')
                {
                    // An annotation: (@id ...) with any tokens inside; it is read and dropped.
                    var idStart = position + 1;
                    var idEnd = idStart;
                    if (idEnd < text.Length && text[idEnd] == '"')
                    {
                        ReadToken(text, ref idEnd, ref line);
                        var name = Classify(text.Substring(idStart, idEnd - idStart), line);
                        if (name.Kind != AtomKind.String || name.Bytes.Length == 0)
                        {
                            throw new WatException("empty annotation id", line);
                        }

                        DecodeUtf8(name.Bytes, line);
                    }
                    else
                    {
                        while (idEnd < text.Length && IsIdChar(text[idEnd]))
                        {
                            idEnd++;
                        }

                        if (idEnd == idStart)
                        {
                            throw new WatException("empty annotation id", line);
                        }
                    }

                    position = idEnd;
                    annotation = true;
                }

                stack.Push((current, startLine, inAnnotation));
                current = new List<SNode>();
                inAnnotation = annotation;
                if (annotation && !stack.Peek().Annotation)
                {
                    // Mark the outermost annotation list so it is dropped when it closes.
                    current.Add(new SAtom(AtomKind.Reserved, "(@", startLine));
                }
                continue;
            }

            if (c == ')')
            {
                position++;
                if (stack.Count == 0)
                {
                    throw new WatException("unexpected ')'", line);
                }

                var items = current;
                var (parent, startLine, parentAnnotation) = stack.Pop();
                current = parent;
                var dropped = inAnnotation && !parentAnnotation;
                inAnnotation = parentAnnotation;
                if (!dropped && !inAnnotation)
                {
                    current.Add(new SList(items, startLine));
                }
                else if (inAnnotation && !dropped)
                {
                    current.Add(new SList(items, startLine));
                }
                continue;
            }

            var tokenLine = line;
            var start = position;
            ReadToken(text, ref position, ref line);
            var token = text.Substring(start, position - start);
            if (inAnnotation)
            {
                // Inside an annotation any token sequence is allowed; it is dropped anyway.
                continue;
            }

            current.Add(Classify(token, tokenLine));
        }

        if (stack.Count > 0)
        {
            throw new WatException("unclosed '('", line);
        }

        return top;
    }

    private static void SkipSpace(string text, ref int position, ref int line)
    {
        while (position < text.Length)
        {
            var c = text[position];
            if (c == ' ' || c == '\t' || c == '\r')
            {
                position++;
            }
            else if (c == '\n')
            {
                line++;
                position++;
            }
            else if (c == ';' && position + 1 < text.Length && text[position + 1] == ';')
            {
                // A line comment ends at a newline: LF, CR or CR LF.
                while (position < text.Length && text[position] is not ('\n' or '\r'))
                {
                    position++;
                }
            }
            else if (c == '(' && position + 1 < text.Length && text[position + 1] == ';')
            {
                var depth = 1;
                position += 2;
                while (depth > 0)
                {
                    if (position >= text.Length)
                    {
                        throw new WatException("unclosed block comment", line);
                    }

                    if (text[position] == '(' && position + 1 < text.Length && text[position + 1] == ';')
                    {
                        depth++;
                        position += 2;
                    }
                    else if (text[position] == ';' && position + 1 < text.Length && text[position + 1] == ')')
                    {
                        depth--;
                        position += 2;
                    }
                    else
                    {
                        if (text[position] == '\n')
                        {
                            line++;
                        }
                        position++;
                    }
                }
            }
            else
            {
                return;
            }
        }
    }

    private static void ReadToken(string text, ref int position, ref int line)
    {
        var start = position;
        while (position < text.Length)
        {
            var c = text[position];
            if (c == '"')
            {
                position++;
                while (true)
                {
                    if (position >= text.Length || text[position] == '\n')
                    {
                        throw new WatException("unclosed string", line);
                    }

                    if (text[position] == '\\')
                    {
                        position += 2;
                        continue;
                    }

                    if (text[position++] == '"')
                    {
                        break;
                    }
                }
            }
            else if (c == ';' && position + 1 < text.Length && text[position + 1] == ';')
            {
                break;
            }
            else if (IsIdChar(c) || c == ',' || c == ';' || c == '[' || c == ']' || c == '{' || c == '}')
            {
                position++;
            }
            else if (c == '(' || c == ')' || c == ' ' || c == '\t' || c == '\n' || c == '\r')
            {
                break;
            }
            else
            {
                throw new WatException($"malformed character U+{(int)c:X4}", line);
            }
        }

        if (position == start)
        {
            throw new WatException("empty token", line);
        }
    }

    internal static bool IsIdChar(char c) =>
        c is >= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z'
        || "!#$%&'*+-./:<=>?@\\^_`|~".Contains(c);

    private static SAtom Classify(string token, int line)
    {
        if (token[0] == '"')
        {
            var bytes = ParseString(token, out var end, line);
            if (end != token.Length)
            {
                throw new WatException($"unknown token {token}", line);
            }

            return new SAtom(AtomKind.String, token, line) { Bytes = bytes };
        }

        if (token[0] == '$' && token.Length > 1 && token[1] == '"')
        {
            var bytes = ParseString(token[1..], out var end, line);
            if (end != token.Length - 1 || bytes.Length == 0)
            {
                throw new WatException($"unknown token {token}", line);
            }

            return new SAtom(AtomKind.Id, DecodeUtf8(bytes, line), line);
        }

        foreach (var c in token)
        {
            if (!IsIdChar(c))
            {
                throw new WatException($"unknown token {token}", line);
            }
        }

        if (token[0] == '$')
        {
            if (token.Length == 1)
            {
                throw new WatException("empty identifier", line);
            }

            return new SAtom(AtomKind.Id, token[1..], line);
        }

        return token[0] is >= 'a' and <= 'z'
            ? new SAtom(AtomKind.Keyword, token, line)
            : new SAtom(AtomKind.Reserved, token, line);
    }

    internal static string DecodeUtf8(byte[] bytes, int line)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new WatException("malformed UTF-8 encoding", line);
        }
    }

    private static byte[] ParseString(string token, out int end, int line)
    {
        var bytes = new List<byte>();
        var i = 1;
        Span<byte> utf8 = stackalloc byte[4];
        while (true)
        {
            var c = token[i];
            if (c == '"')
            {
                end = i + 1;
                return [.. bytes];
            }

            if (c == '\\')
            {
                var e = token[i + 1];
                i += 2;
                switch (e)
                {
                    case 't': bytes.Add(9); break;
                    case 'n': bytes.Add(10); break;
                    case 'r': bytes.Add(13); break;
                    case '"': bytes.Add(0x22); break;
                    case '\'': bytes.Add(0x27); break;
                    case '\\': bytes.Add(0x5C); break;
                    case 'u':
                        {
                            if (token[i] != '{')
                            {
                                throw new WatException("malformed escape", line);
                            }

                            var close = token.IndexOf('}', i);
                            if (close < 0)
                            {
                                throw new WatException("malformed escape", line);
                            }

                            var hex = token[(i + 1)..close];
                            if (!WatNumbers.TryParseHexNat(hex, out var cp) || cp >= 0x110000 || cp is >= 0xD800 and < 0xE000)
                            {
                                throw new WatException("malformed escape", line);
                            }

                            var n = new Rune((int)cp).EncodeToUtf8(utf8);
                            for (var k = 0; k < n; k++)
                            {
                                bytes.Add(utf8[k]);
                            }

                            i = close + 1;
                            break;
                        }
                    default:
                        {
                            if (Uri.IsHexDigit(e) && i < token.Length && Uri.IsHexDigit(token[i]))
                            {
                                bytes.Add((byte)Convert.ToInt32(token.Substring(i - 1, 2), 16));
                                i++;
                                break;
                            }

                            throw new WatException("malformed escape", line);
                        }
                }
                continue;
            }

            if (c < 0x20 || c == 0x7F)
            {
                throw new WatException("malformed string character", line);
            }

            if (char.IsHighSurrogate(c))
            {
                var r = new Rune(c, token[i + 1]);
                var n = r.EncodeToUtf8(utf8);
                for (var k = 0; k < n; k++)
                {
                    bytes.Add(utf8[k]);
                }

                i += 2;
                continue;
            }

            var count = new Rune(c).EncodeToUtf8(utf8);
            for (var k = 0; k < count; k++)
            {
                bytes.Add(utf8[k]);
            }

            i++;
        }
    }
}
