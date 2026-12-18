using System.Globalization;

namespace ManagedWebEngine.Security;

/// <summary>
/// A parser of RFC 8941 structured field dictionaries, as the <c>Permissions-Policy</c> header needs it: member values are
/// a bare item or an inner list (<see cref="List{T}"/> of bare items); bare items are <see cref="Token"/>, string, long,
/// decimal, bool and byte sequences (byte[]). Parameters are checked but dropped.
/// </summary>
internal static class StructuredFields
{
    /// <summary>A token item (<c>*</c>, <c>self</c>, ...).</summary>
    public sealed record Token(string Value);

    /// <summary>The members of the dictionary in order (a repeated key keeps its last value); null if the text is no valid dictionary.</summary>
    public static List<(string Key, object Value)>? ParseDictionary(string text)
    {
        var parser = new Parser(text.Trim(' ', '\t'));
        var members = new List<(string Key, object Value)>();
        if (parser.AtEnd)
        {
            return members;
        }

        while (true)
        {
            if (parser.Key() is not { } key)
            {
                return null;
            }

            object value;
            if (parser.Peek == '=')
            {
                parser.Advance();
                if (parser.ItemOrInnerList() is not { } parsed)
                {
                    return null;
                }

                value = parsed;
            }
            else
            {
                value = true;
                if (!parser.Parameters())
                {
                    return null;
                }
            }

            members.RemoveAll(m => m.Key == key);
            members.Add((key, value));
            parser.SkipOws();
            if (parser.AtEnd)
            {
                return members;
            }

            if (parser.Peek != ',')
            {
                return null;
            }

            parser.Advance();
            parser.SkipOws();
            if (parser.AtEnd)
            {
                return null;
            }
        }
    }

    private sealed class Parser(string text)
    {
        private int _at;

        public bool AtEnd => _at >= text.Length;

        public char Peek => AtEnd ? '\0' : text[_at];

        public void Advance() => _at++;

        public void SkipOws()
        {
            while (!AtEnd && Peek is ' ' or '\t')
            {
                _at++;
            }
        }

        private void SkipSp()
        {
            while (!AtEnd && Peek == ' ')
            {
                _at++;
            }
        }

        public string? Key()
        {
            if (AtEnd || !(Peek is >= 'a' and <= 'z' || Peek == '*'))
            {
                return null;
            }

            var start = _at;
            while (!AtEnd && (Peek is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-' or '.' or '*'))
            {
                _at++;
            }

            return text[start.._at];
        }

        public object? ItemOrInnerList()
        {
            if (Peek != '(')
            {
                var item = BareItem();
                return item is not null && Parameters() ? item : null;
            }

            _at++;
            var list = new List<object>();
            while (true)
            {
                SkipSp();
                if (AtEnd)
                {
                    return null;
                }

                if (Peek == ')')
                {
                    _at++;
                    return Parameters() ? list : null;
                }

                if (BareItem() is not { } member || !Parameters())
                {
                    return null;
                }

                list.Add(member);
                if (!AtEnd && Peek is not (' ' or ')'))
                {
                    return null;
                }
            }
        }

        public bool Parameters()
        {
            while (Peek == ';')
            {
                _at++;
                SkipSp();
                if (Key() is null)
                {
                    return false;
                }

                if (Peek == '=')
                {
                    _at++;
                    if (BareItem() is null)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private object? BareItem()
        {
            if (AtEnd)
            {
                return null;
            }

            var c = Peek;
            if (c is '-' or >= '0' and <= '9')
            {
                return Number();
            }

            if (c == '"')
            {
                return String();
            }

            if (c is '*' or >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            {
                var start = _at;
                _at++;
                while (!AtEnd && (char.IsAsciiLetterOrDigit(Peek) || "!#$%&'*+-.^_`|~:/".Contains(Peek)))
                {
                    _at++;
                }

                return new Token(text[start.._at]);
            }

            if (c == ':')
            {
                var end = text.IndexOf(':', _at + 1);
                if (end < 0)
                {
                    return null;
                }

                try
                {
                    var bytes = Convert.FromBase64String(text[(_at + 1)..end]);
                    _at = end + 1;
                    return bytes;
                }
                catch (FormatException)
                {
                    return null;
                }
            }

            if (c == '?' && _at + 1 < text.Length && text[_at + 1] is '0' or '1')
            {
                var value = text[_at + 1] == '1';
                _at += 2;
                return value;
            }

            return null;
        }

        private object? Number()
        {
            var start = _at;
            if (Peek == '-')
            {
                _at++;
            }

            var digitsStart = _at;
            while (!AtEnd && (char.IsAsciiDigit(Peek) || Peek == '.'))
            {
                _at++;
            }

            var number = text[start.._at];
            if (_at == digitsStart || !char.IsAsciiDigit(text[digitsStart]))
            {
                return null;
            }

            if (number.Contains('.'))
            {
                var parts = number.TrimStart('-').Split('.');
                return parts.Length == 2 && parts[0].Length <= 12 && parts[1].Length is > 0 and <= 3
                    ? decimal.Parse(number, CultureInfo.InvariantCulture) : null;
            }

            return number.TrimStart('-').Length <= 15 ? long.Parse(number, CultureInfo.InvariantCulture) : null;
        }

        private string? String()
        {
            _at++;
            var value = new System.Text.StringBuilder();
            while (!AtEnd)
            {
                var c = text[_at++];
                if (c == '\\')
                {
                    if (AtEnd || Peek is not ('"' or '\\'))
                    {
                        return null;
                    }

                    value.Append(text[_at++]);
                }
                else if (c == '"')
                {
                    return value.ToString();
                }
                else if (c is < ' ' or > '~')
                {
                    return null;
                }
                else
                {
                    value.Append(c);
                }
            }

            return null;
        }
    }
}
