using System.Text;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>String and String.prototype (ECMAScript 2025, 22.1), with the RegExp-based members dispatching through the Symbol protocol (#1412).</summary>
internal sealed partial class Realm
{
    private string ThisString(object thisValue, string method) => thisValue switch
    {
        string s => s,
        null or Undefined => throw TypeError($"String.prototype.{method} called on null or undefined"),
        _ => Operations.ToString(thisValue),
    };

    /// <summary>The code points of a string; a lone surrogate is a code point of its own.</summary>
    private static IEnumerable<string> CodePoints(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                yield return s.Substring(i++, 2);
            }
            else
            {
                yield return s[i].ToString();
            }
        }
    }

    private static bool IsWellFormed(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(s[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string ToWellFormed(string s)
    {
        var chars = s.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (char.IsHighSurrogate(chars[i]) && i + 1 < chars.Length && char.IsLowSurrogate(chars[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(chars[i]))
            {
                chars[i] = '\uFFFD';
            }
        }

        return new string(chars);
    }

    private static readonly char[] TrimCharacters = "\t\n\v\f\r \u00A0\uFEFF\u2028\u2029\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u202F\u205F\u3000".ToCharArray();

    /// <summary>GetSubstitution for a string pattern: $$, $&amp;, $` and $'; no captures.</summary>
    private static string Substitute(string matched, string str, int position, string replacement)
    {
        if (!replacement.Contains('$'))
        {
            return replacement;
        }

        var builder = new StringBuilder();
        for (var i = 0; i < replacement.Length; i++)
        {
            var c = replacement[i];
            if (c == '$' && i + 1 < replacement.Length)
            {
                switch (replacement[i + 1])
                {
                    case '$':
                        builder.Append('$');
                        i++;
                        continue;
                    case '&':
                        builder.Append(matched);
                        i++;
                        continue;
                    case '`':
                        builder.Append(str, 0, position);
                        i++;
                        continue;
                    case '\'':
                        var tail = Math.Min(position + matched.Length, str.Length);
                        builder.Append(str, tail, str.Length - tail);
                        i++;
                        continue;
                }
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private void SetUpString()
    {
        var p = StringPrototype;
        var ctor = Constructor("String", 1, p,
            (_, a) => a.Length == 0 ? string.Empty : a[0] is JsSymbol symbol ? symbol.ToString() : Operations.ToString(a[0]),
            (a, nt) => NewStringObject(PrototypeFrom(nt, StringPrototype), a.Length == 0 ? string.Empty : Operations.ToString(a[0])));
        Method(ctor, "fromCharCode", 1, (_, a) => new string(a.Select(c => (char)(ToUint32(ToNumber(c)) & 0xFFFF)).ToArray()));
        Method(ctor, "fromCodePoint", 1, (_, a) =>
        {
            var builder = new StringBuilder();
            foreach (var value in a)
            {
                var number = ToNumber(value);
                if (number != Math.Truncate(number) || number < 0 || number > 0x10FFFF || double.IsNaN(number))
                {
                    throw new JsThrow(MakeError("RangeError", "Invalid code point " + Operations.ToString(value)));
                }

                var codePoint = (int)number;
                if (codePoint < 0x10000)
                {
                    builder.Append((char)codePoint);
                }
                else
                {
                    builder.Append(char.ConvertFromUtf32(codePoint));
                }
            }

            return builder.ToString();
        });
        Method(ctor, "raw", 1, (_, a) =>
        {
            var cooked = ToObject(A(a, 0));
            var raw = ToObject(Get(cooked, "raw"));
            var length = LengthOf(raw);
            var builder = new StringBuilder();
            for (var i = 0.0; i < length; i++)
            {
                // A huge raw length stops at the realm's limits, as every native loop does (#1408).
                Tick();
                builder.Append(Operations.ToString(Get(raw, Index(i))));
                if (i + 1 < length && i + 1 < a.Length)
                {
                    builder.Append(Operations.ToString(a[(int)i + 1]));
                }
            }

            return builder.ToString();
        });
        object ThisStringValue(object t, string method) => t switch
        {
            string s => s,
            JsStringObject o => o.Value,
            _ => throw TypeError($"String.prototype.{method} requires that 'this' be a String"),
        };
        Method(p, "toString", 0, (t, _) => ThisStringValue(t, "toString"));
        Method(p, "valueOf", 0, (t, _) => ThisStringValue(t, "valueOf"));
        Method(p, "at", 1, (t, a) =>
        {
            var s = ThisString(t, "at");
            var relative = ToIntegerOrInfinity(A(a, 0));
            var k = relative >= 0 ? relative : s.Length + relative;
            return k < 0 || k >= s.Length ? Undefined.Value : s[(int)k].ToString();
        });
        Method(p, "charAt", 1, (t, a) =>
        {
            var s = ThisString(t, "charAt");
            var i = ToIntegerOrInfinity(A(a, 0));
            return i >= 0 && i < s.Length ? s[(int)i].ToString() : string.Empty;
        });
        Method(p, "charCodeAt", 1, (t, a) =>
        {
            var s = ThisString(t, "charCodeAt");
            var i = ToIntegerOrInfinity(A(a, 0));
            return i >= 0 && i < s.Length ? (double)s[(int)i] : double.NaN;
        });
        Method(p, "codePointAt", 1, (t, a) =>
        {
            var s = ThisString(t, "codePointAt");
            var i = ToIntegerOrInfinity(A(a, 0));
            if (i < 0 || i >= s.Length)
            {
                return Undefined.Value;
            }

            var index = (int)i;
            return char.IsHighSurrogate(s[index]) && index + 1 < s.Length && char.IsLowSurrogate(s[index + 1])
                ? (double)char.ConvertToUtf32(s[index], s[index + 1])
                : (double)s[index];
        });
        Method(p, "concat", 1, (t, a) => ThisString(t, "concat") + string.Concat(a.Select(v => Operations.ToString(v))));
        Method(p, "indexOf", 1, (t, a) =>
        {
            var s = ThisString(t, "indexOf");
            var search = Operations.ToString(A(a, 0));
            var start = (int)Math.Min(Math.Max(ToIntegerOrInfinity(A(a, 1)), 0), s.Length);
            return (double)s.IndexOf(search, start, StringComparison.Ordinal);
        });
        Method(p, "lastIndexOf", 1, (t, a) =>
        {
            var s = ThisString(t, "lastIndexOf");
            var search = Operations.ToString(A(a, 0));
            var number = ToNumber(A(a, 1));
            var position = double.IsNaN(number) ? double.PositiveInfinity : Math.Truncate(number);
            var start = (int)Math.Min(Math.Max(position, 0), s.Length);
            for (var i = Math.Min(start, s.Length - search.Length); i >= 0; i--)
            {
                if (string.CompareOrdinal(s, i, search, 0, search.Length) == 0)
                {
                    return (double)i;
                }
            }

            return -1.0;
        });
        Method(p, "includes", 1, (t, a) =>
        {
            var s = ThisString(t, "includes");
            if (IsRegExp(A(a, 0)))
            {
                throw TypeError("First argument to String.prototype.includes must not be a regular expression");
            }

            var search = Operations.ToString(A(a, 0));
            var start = (int)Math.Min(Math.Max(ToIntegerOrInfinity(A(a, 1)), 0), s.Length);
            return s.IndexOf(search, start, StringComparison.Ordinal) >= 0;
        });
        Method(p, "startsWith", 1, (t, a) =>
        {
            var s = ThisString(t, "startsWith");
            if (IsRegExp(A(a, 0)))
            {
                throw TypeError("First argument to String.prototype.startsWith must not be a regular expression");
            }

            var search = Operations.ToString(A(a, 0));
            var start = (int)Math.Min(Math.Max(ToIntegerOrInfinity(A(a, 1)), 0), s.Length);
            return start + search.Length <= s.Length && string.CompareOrdinal(s, start, search, 0, search.Length) == 0;
        });
        Method(p, "endsWith", 1, (t, a) =>
        {
            var s = ThisString(t, "endsWith");
            if (IsRegExp(A(a, 0)))
            {
                throw TypeError("First argument to String.prototype.endsWith must not be a regular expression");
            }

            var search = Operations.ToString(A(a, 0));
            var end = A(a, 1) is Undefined ? s.Length : (int)Math.Min(Math.Max(ToIntegerOrInfinity(A(a, 1)), 0), s.Length);
            var start = end - search.Length;
            return start >= 0 && string.CompareOrdinal(s, start, search, 0, search.Length) == 0;
        });
        Method(p, "slice", 2, (t, a) =>
        {
            var s = ThisString(t, "slice");
            var start = (int)Clamp(A(a, 0), s.Length, 0);
            var end = (int)Clamp(A(a, 1), s.Length, s.Length);
            return start < end ? s[start..end] : string.Empty;
        });
        Method(p, "substring", 2, (t, a) =>
        {
            var s = ThisString(t, "substring");
            var start = (int)Math.Min(Math.Max(ToIntegerOrInfinity(A(a, 0)), 0), s.Length);
            var end = A(a, 1) is Undefined ? s.Length : (int)Math.Min(Math.Max(ToIntegerOrInfinity(A(a, 1)), 0), s.Length);
            return s[Math.Min(start, end)..Math.Max(start, end)];
        });
        Method(p, "substr", 2, (t, a) =>
        {
            var s = ThisString(t, "substr");
            var start = (int)Clamp(A(a, 0), s.Length, 0);
            var length = A(a, 1) is Undefined ? s.Length : Math.Min(Math.Max(ToIntegerOrInfinity(A(a, 1)), 0), s.Length);
            var end = (int)Math.Min(start + length, s.Length);
            return start < end ? s[start..end] : string.Empty;
        });
        Method(p, "toUpperCase", 0, (t, _) => ThisString(t, "toUpperCase").ToUpperInvariant());
        Method(p, "toLowerCase", 0, (t, _) => ThisString(t, "toLowerCase").ToLowerInvariant());
        Method(p, "toLocaleUpperCase", 0, (t, _) => ThisString(t, "toLocaleUpperCase").ToUpperInvariant());
        Method(p, "toLocaleLowerCase", 0, (t, _) => ThisString(t, "toLocaleLowerCase").ToLowerInvariant());
        Method(p, "localeCompare", 1, (t, a) =>
        {
            var s = ThisString(t, "localeCompare");
            return (double)Math.Sign(string.CompareOrdinal(s.Normalize(), Operations.ToString(A(a, 0)).Normalize()));
        });
        Method(p, "trim", 0, (t, _) => ThisString(t, "trim").Trim(TrimCharacters));
        var trimStart = Method(p, "trimStart", 0, (t, _) => ThisString(t, "trimStart").TrimStart(TrimCharacters));
        var trimEnd = Method(p, "trimEnd", 0, (t, _) => ThisString(t, "trimEnd").TrimEnd(TrimCharacters));
        p.DefineOwn("trimLeft", new PropertySlot(trimStart, PropertyFlags.Writable | PropertyFlags.Configurable));
        p.DefineOwn("trimRight", new PropertySlot(trimEnd, PropertyFlags.Writable | PropertyFlags.Configurable));
        Method(p, "padStart", 1, (t, a) => Pad(ThisString(t, "padStart"), a, atStart: true));
        Method(p, "padEnd", 1, (t, a) => Pad(ThisString(t, "padEnd"), a, atStart: false));
        Method(p, "repeat", 1, (t, a) =>
        {
            var s = ThisString(t, "repeat");
            var count = ToIntegerOrInfinity(A(a, 0));
            if (count < 0 || double.IsPositiveInfinity(count))
            {
                throw new JsThrow(MakeError("RangeError", "Invalid count value: " + NumberToString(count)));
            }

            if (s.Length == 0 || count == 0)
            {
                return string.Empty;
            }

            if (s.Length * count > (1 << 29) - 24)
            {
                throw new JsThrow(MakeError("RangeError", "Invalid string length"));
            }

            // The builder and the string: two copies of the characters.
            ChargeAllocation(4L * s.Length * (long)count);
            return new StringBuilder(s.Length * (int)count).Insert(0, s, (int)count).ToString();
        });
        Method(p, "normalize", 0, (t, a) =>
        {
            var s = ThisString(t, "normalize");
            var form = A(a, 0) is Undefined ? "NFC" : Operations.ToString(A(a, 0));
            var normalization = form switch
            {
                "NFC" => NormalizationForm.FormC,
                "NFD" => NormalizationForm.FormD,
                "NFKC" => NormalizationForm.FormKC,
                "NFKD" => NormalizationForm.FormKD,
                _ => throw new JsThrow(MakeError("RangeError", "The normalization form should be one of NFC, NFD, NFKC, NFKD.")),
            };
            return IsWellFormed(s) ? s.Normalize(normalization) : s;
        });
        Method(p, "isWellFormed", 0, (t, _) => IsWellFormed(ThisString(t, "isWellFormed")));
        Method(p, "toWellFormed", 0, (t, _) => ToWellFormed(ThisString(t, "toWellFormed")));
        Method(p, "split", 2, (t, a) =>
        {
            var o = RequireThis(t, "split");
            if (A(a, 0) is JsObject && GetMethod(A(a, 0), JsSymbol.Split) is { } splitter)
            {
                return splitter.Call(A(a, 0), [o, A(a, 1)]);
            }

            var s = Operations.ToString(o);
            var limit = A(a, 1) is Undefined ? uint.MaxValue : ToUint32(ToNumber(A(a, 1)));
            var separator = Operations.ToString(A(a, 0));
            if (limit == 0)
            {
                return MakeArray([]);
            }

            if (A(a, 0) is Undefined)
            {
                return MakeArray([s]);
            }

            IEnumerable<object> parts = separator.Length == 0 ? s.Select(c => (object)c.ToString()) : s.Split(separator);
            return MakeArray(parts.Take((int)Math.Min(limit, int.MaxValue)));
        });
        Method(p, "replace", 2, (t, a) =>
        {
            var o = RequireThis(t, "replace");
            if (A(a, 0) is JsObject && GetMethod(A(a, 0), JsSymbol.Replace) is { } replacer)
            {
                return replacer.Call(A(a, 0), [o, A(a, 1)]);
            }

            return Replace(Operations.ToString(o), A(a, 0), A(a, 1), all: false);
        });
        Method(p, "replaceAll", 2, (t, a) =>
        {
            var o = RequireThis(t, "replaceAll");
            if (A(a, 0) is JsObject search)
            {
                if (IsRegExp(search))
                {
                    var flags = Get(search, "flags");
                    if (flags is null or Undefined || !Operations.ToString(flags).Contains('g', StringComparison.Ordinal))
                    {
                        throw TypeError("replaceAll must be called with a global RegExp");
                    }
                }

                if (GetMethod(search, JsSymbol.Replace) is { } replacer)
                {
                    return replacer.Call(search, [o, A(a, 1)]);
                }
            }

            return Replace(Operations.ToString(o), A(a, 0), A(a, 1), all: true);
        });
        Method(p, "match", 1, (t, a) =>
        {
            var o = RequireThis(t, "match");
            if (A(a, 0) is JsObject && GetMethod(A(a, 0), JsSymbol.Match) is { } matcher)
            {
                return matcher.Call(A(a, 0), [o]);
            }

            var s = Operations.ToString(o);
            var rx = RegExpInitialize(new JsRegExp(RegExpPrototype), A(a, 0), Undefined.Value);
            return CallMember(rx, JsSymbol.Match, [s], "RegExp.prototype[Symbol.match]");
        });
        Method(p, "matchAll", 1, (t, a) =>
        {
            var o = RequireThis(t, "matchAll");
            if (A(a, 0) is JsObject regexp)
            {
                if (IsRegExp(regexp))
                {
                    var flags = Get(regexp, "flags");
                    if (flags is null or Undefined || !Operations.ToString(flags).Contains('g', StringComparison.Ordinal))
                    {
                        throw TypeError("String.prototype.matchAll called with a non-global RegExp argument");
                    }
                }

                if (GetMethod(regexp, JsSymbol.MatchAll) is { } matcher)
                {
                    return matcher.Call(regexp, [o]);
                }
            }

            var s = Operations.ToString(o);
            var rx = RegExpInitialize(new JsRegExp(RegExpPrototype), A(a, 0), "g");
            return CallMember(rx, JsSymbol.MatchAll, [s], "RegExp.prototype[Symbol.matchAll]");
        });
        Method(p, "search", 1, (t, a) =>
        {
            var o = RequireThis(t, "search");
            if (A(a, 0) is JsObject && GetMethod(A(a, 0), JsSymbol.Search) is { } searcher)
            {
                return searcher.Call(A(a, 0), [o]);
            }

            var s = Operations.ToString(o);
            var rx = RegExpInitialize(new JsRegExp(RegExpPrototype), A(a, 0), Undefined.Value);
            return CallMember(rx, JsSymbol.Search, [s], "RegExp.prototype[Symbol.search]");
        });
    }

    private static object RequireThis(object thisValue, string method) =>
        thisValue is null or Undefined ? throw TypeError($"String.prototype.{method} called on null or undefined") : thisValue;

    private static JsStringObject NewStringObject(JsObject prototype, string value) => new(prototype, value);

    private string Pad(string s, object[] args, bool atStart)
    {
        var maxLength = ToLength(A(args, 0));
        if (maxLength <= s.Length)
        {
            return s;
        }

        var filler = A(args, 1) is Undefined ? " " : Operations.ToString(A(args, 1));
        if (filler.Length == 0)
        {
            return s;
        }

        if (maxLength > (1 << 29) - 24)
        {
            throw new JsThrow(MakeError("RangeError", "Invalid string length"));
        }

        ChargeAllocation(4L * (long)maxLength);
        var fillLength = (int)maxLength - s.Length;
        var builder = new StringBuilder(fillLength + filler.Length);
        while (builder.Length < fillLength)
        {
            builder.Append(filler);
        }

        var fill = builder.ToString(0, fillLength);
        return atStart ? fill + s : s + fill;
    }

    private static double ToLength(object value)
    {
        var length = ToIntegerOrInfinity(value);
        return length <= 0 ? 0 : Math.Min(length, MaxSafeInteger);
    }

    private object Replace(string s, object searchValue, object replaceValue, bool all)
    {
        var search = Operations.ToString(searchValue);
        var function = replaceValue as JsFunction;
        var replacement = function is null ? Operations.ToString(replaceValue) : string.Empty;
        var positions = new List<int>();
        var position = s.IndexOf(search, 0, StringComparison.Ordinal);
        while (position >= 0)
        {
            positions.Add(position);
            if (!all)
            {
                break;
            }

            var next = position + Math.Max(search.Length, 1);
            position = next > s.Length ? -1 : s.IndexOf(search, next, StringComparison.Ordinal);
        }

        var builder = new StringBuilder();
        var end = 0;
        foreach (var p in positions)
        {
            builder.Append(s, end, p - end);
            builder.Append(function is not null
                ? Operations.ToString(function.Call(Undefined.Value, [search, (double)p, s]))
                : Substitute(search, s, p, replacement));
            end = p + search.Length;
        }

        builder.Append(s, end, s.Length - end);
        return builder.ToString();
    }
}
