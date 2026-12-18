using System.Globalization;
using System.Text;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>The JSON object (ECMAScript 2025, 25.5): parse with a reviver, stringify with replacer, indent and toJSON.</summary>
internal sealed partial class Realm
{
    private void SetUpJson()
    {
        var json = new JsObject(ObjectPrototype);
        GlobalObject.DefineOwn("JSON", new PropertySlot(json, PropertyFlags.Writable | PropertyFlags.Configurable));
        Method(json, "parse", 2, (_, a) =>
        {
            var text = Operations.ToString(A(a, 0));
            var value = new JsonReader(this, text).ReadDocument();
            if (A(a, 1) is JsFunction reviver)
            {
                var root = new JsObject(ObjectPrototype);
                CreateData(root, string.Empty, value);
                return Revive(root, string.Empty, reviver);
            }

            return value;
        });
        Method(json, "stringify", 3, (_, a) => new JsonWriter(this).Write(A(a, 0), A(a, 1), A(a, 2)));
    }

    /// <summary>InternalizeJSONProperty.</summary>
    private object Revive(JsObject holder, string name, JsFunction reviver)
    {
        Tick();
        EnsureStack();
        var value = Get(holder, name);
        if (value is JsArray or JsObject && value is not JsFunction)
        {
            var o = (JsObject)value;
            var keys = o is JsArray ? Enumerable.Range(0, (int)LengthOf(o)).Select(i => Index(i)).ToList()
                : o.OwnKeys().Where(k => o.GetOwn(k) is { } s && (s.Flags & PropertyFlags.Enumerable) != 0).ToList();
            foreach (var key in keys)
            {
                var element = Revive(o, key, reviver);
                if (element is Undefined)
                {
                    o.DeleteOwn(key);
                }
                else if (o.GetOwn(key) is not { } slot || (slot.Flags & PropertyFlags.Configurable) != 0)
                {
                    if (o.GetOwn(key) is not null || o.Extensible)
                    {
                        o.DefineOwn(key, new PropertySlot(element, PropertyFlags.All));
                    }
                }
            }
        }

        return reviver.Call(holder, [name, value]);
    }

    private sealed class JsonReader(Realm realm, string text)
    {
        private int _position;

        private JsThrow Error(string message) => new(realm.MakeError("SyntaxError", message));

        private JsThrow Unexpected() => _position >= text.Length
            ? Error("Unexpected end of JSON input")
            : Error($"Unexpected token '{text[_position]}', \"{(text.Length > 30 ? text[..30] + "\"... " : text + "\" ")}is not valid JSON");

        public object ReadDocument()
        {
            var value = ReadValue();
            SkipWhiteSpace();
            return _position < text.Length ? throw Unexpected() : value;
        }

        private void SkipWhiteSpace()
        {
            while (_position < text.Length && text[_position] is ' ' or '\t' or '\n' or '\r')
            {
                _position++;
            }
        }

        private object ReadValue()
        {
            realm.Tick();
            realm.EnsureStack();
            SkipWhiteSpace();
            if (_position >= text.Length)
            {
                throw Unexpected();
            }

            switch (text[_position])
            {
                case '{':
                    return ReadObject();
                case '[':
                    return ReadArray();
                case '"':
                    return ReadString();
                case 't':
                    return ReadWord("true", true);
                case 'f':
                    return ReadWord("false", false);
                case 'n':
                    return ReadWord("null", null!);
                default:
                    return ReadNumber();
            }
        }

        private object ReadWord(string word, object value)
        {
            if (string.CompareOrdinal(text, _position, word, 0, word.Length) != 0)
            {
                throw Unexpected();
            }

            _position += word.Length;
            return value;
        }

        private object ReadNumber()
        {
            var start = _position;
            if (Peek('-'))
            {
                _position++;
            }

            if (Peek('0'))
            {
                _position++;
            }
            else if (_position < text.Length && text[_position] is >= '1' and <= '9')
            {
                Digits();
            }
            else
            {
                throw Unexpected();
            }

            if (Peek('.'))
            {
                _position++;
                if (!Digits())
                {
                    throw Unexpected();
                }
            }

            if (Peek('e') || Peek('E'))
            {
                _position++;
                if (Peek('+') || Peek('-'))
                {
                    _position++;
                }

                if (!Digits())
                {
                    throw Unexpected();
                }
            }

            return double.Parse(text.AsSpan(start, _position - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private bool Digits()
        {
            var start = _position;
            while (_position < text.Length && char.IsAsciiDigit(text[_position]))
            {
                _position++;
            }

            return _position > start;
        }

        private bool Peek(char c) => _position < text.Length && text[_position] == c;

        private string ReadString()
        {
            _position++;
            var builder = new StringBuilder();
            while (true)
            {
                if (_position >= text.Length)
                {
                    throw Error("Unterminated string in JSON at position " + _position);
                }

                var c = text[_position++];
                if (c == '"')
                {
                    return builder.ToString();
                }

                if (c < 0x20)
                {
                    _position--;
                    throw Error("Bad control character in string literal in JSON at position " + _position);
                }

                if (c != '\\')
                {
                    builder.Append(c);
                    continue;
                }

                if (_position >= text.Length)
                {
                    throw Unexpected();
                }

                var escape = text[_position++];
                switch (escape)
                {
                    case '"' or '\\' or '/':
                        builder.Append(escape);
                        break;
                    case 'b':
                        builder.Append('\b');
                        break;
                    case 'f':
                        builder.Append('\f');
                        break;
                    case 'n':
                        builder.Append('\n');
                        break;
                    case 'r':
                        builder.Append('\r');
                        break;
                    case 't':
                        builder.Append('\t');
                        break;
                    case 'u':
                        if (_position + 4 > text.Length || !int.TryParse(text.AsSpan(_position, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
                        {
                            throw Error("Bad Unicode escape in JSON at position " + _position);
                        }

                        builder.Append((char)code);
                        _position += 4;
                        break;
                    default:
                        _position--;
                        throw Error("Bad escaped character in JSON at position " + _position);
                }
            }
        }

        private JsArray ReadArray()
        {
            _position++;
            var array = new JsArray(realm.ArrayPrototype);
            SkipWhiteSpace();
            if (Peek(']'))
            {
                _position++;
                return array;
            }

            while (true)
            {
                array.Items.Add(ReadValue());
                SkipWhiteSpace();
                if (Peek(','))
                {
                    _position++;
                    continue;
                }

                if (Peek(']'))
                {
                    _position++;
                    return array;
                }

                throw Unexpected();
            }
        }

        private JsObject ReadObject()
        {
            _position++;
            var o = new JsObject(realm.ObjectPrototype);
            SkipWhiteSpace();
            if (Peek('}'))
            {
                _position++;
                return o;
            }

            while (true)
            {
                SkipWhiteSpace();
                if (!Peek('"'))
                {
                    throw Unexpected();
                }

                var key = ReadString();
                SkipWhiteSpace();
                if (!Peek(':'))
                {
                    throw Unexpected();
                }

                _position++;
                var value = ReadValue();
                // A repeated key keeps its first place with the last value (CreateDataProperty).
                o.DefineOwn(key, new PropertySlot(value, PropertyFlags.All));
                SkipWhiteSpace();
                if (Peek(','))
                {
                    _position++;
                    continue;
                }

                if (Peek('}'))
                {
                    _position++;
                    return o;
                }

                throw Unexpected();
            }
        }
    }

    /// <summary>JSON.stringify's SerializeJSONProperty, SerializeJSONObject and SerializeJSONArray.</summary>
    private sealed class JsonWriter(Realm realm)
    {
        private readonly List<JsObject> _stack = [];
        private JsFunction? _replacer;
        private List<string>? _propertyList;
        private string _gap = string.Empty;

        public object Write(object value, object replacer, object space)
        {
            if (replacer is JsFunction function)
            {
                _replacer = function;
            }
            else if (replacer is JsArray list)
            {
                _propertyList = [];
                var length = realm.LengthOf(list);
                for (var i = 0.0; i < length; i++)
                {
                    var item = Get(list, Index(i));
                    string? key = item switch
                    {
                        string s => s,
                        double d => NumberToString(d),
                        JsStringObject or JsObject { Internal: double } => Operations.ToString(item),
                        _ => null,
                    };
                    if (key is not null && !_propertyList.Contains(key))
                    {
                        _propertyList.Add(key);
                    }
                }
            }

            if (space is JsObject { Internal: double } numberObject)
            {
                space = ToNumber(numberObject);
            }
            else if (space is JsStringObject stringObject)
            {
                space = Operations.ToString(stringObject);
            }

            _gap = space switch
            {
                double d => new string(' ', (int)Math.Clamp(ToIntegerOrInfinity(d), 0, 10)),
                string s => s.Length > 10 ? s[..10] : s,
                _ => string.Empty,
            };
            var wrapper = new JsObject(realm.ObjectPrototype);
            CreateData(wrapper, string.Empty, value);
            return Property(wrapper, string.Empty, value, string.Empty) is { } text ? text : Undefined.Value;
        }

        private string? Property(JsObject holder, string key, object value, string indent)
        {
            realm.Tick();
            realm.EnsureStack();
            if (value is JsObject or System.Numerics.BigInteger && Get(value, "toJSON") is JsFunction toJson)
            {
                value = toJson.Call(value, [key]);
            }

            if (_replacer is not null)
            {
                value = _replacer.Call(holder, [key, value]);
            }

            if (value is JsObject boxed and not JsFunction and not JsArray)
            {
                switch (boxed.Internal)
                {
                    case double:
                        value = ToNumber(boxed);
                        break;
                    case bool b:
                        value = b;
                        break;
                    case System.Numerics.BigInteger n:
                        value = n;
                        break;
                    case string when boxed is JsStringObject:
                        value = Operations.ToString(boxed);
                        break;
                }
            }

            return value switch
            {
                null => "null",
                bool b => b ? "true" : "false",
                string s => Quote(s),
                double d => double.IsFinite(d) ? NumberToString(d) : "null",
                JsFunction => null,
                System.Numerics.BigInteger => throw TypeError("Do not know how to serialize a BigInt"),
                JsArray array => SerializeArray(array, indent),
                JsObject obj => SerializeObject(obj, indent),
                _ => null,
            };
        }

        private void Enter(JsObject o)
        {
            if (_stack.Any(e => ReferenceEquals(e, o)))
            {
                throw TypeError("Converting circular structure to JSON");
            }

            _stack.Add(o);
        }

        private string SerializeObject(JsObject o, string indent)
        {
            Enter(o);
            var stepback = indent;
            indent += _gap;
            var keys = _propertyList ?? o.OwnKeys().Where(k => o.GetOwn(k) is { } s && (s.Flags & PropertyFlags.Enumerable) != 0).ToList();
            var parts = new List<string>();
            foreach (var key in keys)
            {
                if (Property(o, key, Get(o, key), indent) is { } text)
                {
                    parts.Add(Quote(key) + (_gap.Length > 0 ? ": " : ":") + text);
                }
            }

            _stack.RemoveAt(_stack.Count - 1);
            return Join(parts, '{', '}', indent, stepback);
        }

        private string SerializeArray(JsArray array, string indent)
        {
            Enter(array);
            var stepback = indent;
            indent += _gap;
            var parts = new List<string>();
            var length = realm.LengthOf(array);
            for (var i = 0.0; i < length; i++)
            {
                var key = Index(i);
                parts.Add(Property(array, key, Get(array, key), indent) ?? "null");
            }

            _stack.RemoveAt(_stack.Count - 1);
            return Join(parts, '[', ']', indent, stepback);
        }

        private string Join(List<string> parts, char open, char close, string indent, string stepback)
        {
            if (parts.Count == 0)
            {
                return $"{open}{close}";
            }

            return _gap.Length == 0
                ? open + string.Join(',', parts) + close
                : open + "\n" + indent + string.Join(",\n" + indent, parts) + "\n" + stepback + close;
        }

        /// <summary>QuoteJSONString: lone surrogates are escaped (well-formed JSON.stringify).</summary>
        public static string Quote(string s)
        {
            var builder = new StringBuilder(s.Length + 2).Append('"');
            for (var i = 0; i < s.Length; i++)
            {
                var c = s[i];
                switch (c)
                {
                    case '\b':
                        builder.Append("\\b");
                        break;
                    case '\t':
                        builder.Append("\\t");
                        break;
                    case '\n':
                        builder.Append("\\n");
                        break;
                    case '\f':
                        builder.Append("\\f");
                        break;
                    case '\r':
                        builder.Append("\\r");
                        break;
                    case '"':
                        builder.Append("\\\"");
                        break;
                    case '\\':
                        builder.Append("\\\\");
                        break;
                    default:
                        if (c < 0x20)
                        {
                            builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                        {
                            builder.Append(c).Append(s[++i]);
                        }
                        else if (char.IsSurrogate(c))
                        {
                            builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            builder.Append(c);
                        }

                        break;
                }
            }

            return builder.Append('"').ToString();
        }
    }
}
