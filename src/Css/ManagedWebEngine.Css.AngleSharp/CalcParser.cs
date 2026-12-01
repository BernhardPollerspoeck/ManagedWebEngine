using System.Globalization;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Reads calc(), min(), max() and clamp() (CSS Values 4, 10) from AngleSharp's serialization: sums and differences of
/// lengths and percentages, products and quotients with numbers, parentheses and nesting. A sum of lengths only becomes
/// a <see cref="CssCalc"/>, anything with percentages or comparison functions a <see cref="CssMath"/>. Type errors
/// (a length times a length, a length plus a number, a pure number) return null, which drops the declaration.
/// </summary>
internal static class CalcParser
{
    private static readonly string[] Functions = ["calc(", "min(", "max(", "clamp("];

    /// <summary>True if the text holds one of the math functions.</summary>
    public static bool IsMath(string text) => Functions.Any(f => text.Contains(f, StringComparison.OrdinalIgnoreCase));

    public static CssValue? Parse(string text, Func<string, CssLength?> length)
    {
        var reader = new Reader(text.Trim(), length);
        if (!reader.TryFunction(out var result) || !reader.AtEnd || result.Node is not { } node)
        {
            return null;
        }

        var terms = new SortedDictionary<LengthUnit, float>();
        return SumOfLengths(node, 1, terms)
            ? new CssCalc(terms.Select(pair => new CssLength(pair.Value, pair.Key)).ToArray())
            : new CssMath(node);
    }

    // Collects a tree of lengths, sums and products into one term per unit; false if it has percentages or min/max.
    private static bool SumOfLengths(CalcNode node, float factor, SortedDictionary<LengthUnit, float> terms)
    {
        switch (node)
        {
            case CalcLength length:
                terms[length.Unit] = terms.GetValueOrDefault(length.Unit) + (factor * length.Value);
                return true;
            case CalcSum sum:
                return SumOfLengths(sum.Left, factor, terms) && SumOfLengths(sum.Right, factor, terms);
            case CalcProduct product:
                return SumOfLengths(product.Value, factor * product.Factor, terms);
            default:
                return false;
        }
    }

    // Either a pure number or a length-percentage expression.
    private readonly record struct Value(float? Number, CalcNode? Node)
    {
        public Value Scale(float factor) => Number is { } n ? new(n * factor, null) : new(null, new CalcProduct(Node!, factor));
    }

    private ref struct Reader(string text, Func<string, CssLength?> length)
    {
        private readonly string _text = text;
        private int _position;

        public readonly bool AtEnd => _position >= _text.Length;

        public bool TryFunction(out Value value)
        {
            value = default;
            SkipSpace();
            var rest = _text[_position..];
            var name = Functions.FirstOrDefault(f => rest.StartsWith(f, StringComparison.OrdinalIgnoreCase));
            if (name is null)
            {
                return false;
            }

            _position += name.Length;
            if (name == "calc(")
            {
                return TrySum(out value) && Expect(')');
            }

            var arguments = new List<Value>();
            do
            {
                if (!TrySum(out var argument) || (arguments.Count > 0 && (arguments[0].Number is null) != (argument.Number is null)))
                {
                    return false;
                }

                arguments.Add(argument);
            }
            while (Accept(','));

            if (!Expect(')') || (name == "clamp(" ? arguments.Count != 3 : arguments.Count == 0))
            {
                return false;
            }

            value = name switch
            {
                "min(" => arguments.Aggregate(Min),
                "max(" => arguments.Aggregate(Max),
                _ => Max(arguments[0], Min(arguments[1], arguments[2])),
            };
            return true;
        }

        private static Value Min(Value a, Value b) => a.Number is { } x
            ? new(Math.Min(x, b.Number!.Value), null)
            : new(null, new CalcMin(a.Node!, b.Node!));

        private static Value Max(Value a, Value b) => a.Number is { } x
            ? new(Math.Max(x, b.Number!.Value), null)
            : new(null, new CalcMax(a.Node!, b.Node!));

        private bool TrySum(out Value value)
        {
            if (!TryProduct(out value))
            {
                return false;
            }

            while (true)
            {
                SkipSpace();
                if (AtEnd || (_text[_position] != '+' && _text[_position] != '-'))
                {
                    return true;
                }

                var sign = _text[_position++] == '-' ? -1f : 1f;
                if (!TryProduct(out var right) || (value.Number is null) != (right.Number is null))
                {
                    return false;
                }

                value = value.Number is { } a
                    ? new(a + (sign * right.Number!.Value), null)
                    : new(null, new CalcSum(value.Node!, sign < 0 ? right.Scale(-1).Node! : right.Node!));
            }
        }

        private bool TryProduct(out Value value)
        {
            if (!TryTerm(out value))
            {
                return false;
            }

            while (true)
            {
                SkipSpace();
                if (AtEnd || (_text[_position] != '*' && _text[_position] != '/'))
                {
                    return true;
                }

                var divide = _text[_position++] == '/';
                if (!TryTerm(out var right))
                {
                    return false;
                }

                if (divide)
                {
                    if (right.Number is not { } divisor || divisor == 0)
                    {
                        return false;
                    }

                    value = value.Scale(1 / divisor);
                }
                else if (right.Number is { } factor)
                {
                    value = value.Scale(factor);
                }
                else if (value.Number is { } left)
                {
                    value = right.Scale(left);
                }
                else
                {
                    return false;
                }
            }
        }

        private bool TryTerm(out Value value)
        {
            value = default;
            SkipSpace();
            if (AtEnd)
            {
                return false;
            }

            if (_text[_position] == '(')
            {
                _position++;
                return TrySum(out value) && Expect(')');
            }

            if (char.IsAsciiLetter(_text[_position]))
            {
                return TryFunction(out value);
            }

            var start = _position;
            if (_text[_position] is '+' or '-')
            {
                _position++;
            }

            while (!AtEnd && (char.IsAsciiLetterOrDigit(_text[_position]) || _text[_position] is '.' or '%'))
            {
                _position++;
            }

            var token = _text[start.._position];
            if (float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                value = new(number, null);
                return true;
            }

            if (token.EndsWith('%')
                && float.TryParse(token[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var percentage))
            {
                value = new(null, new CalcPercentage(percentage));
                return true;
            }

            if (length(token) is { } parsed)
            {
                value = new(null, new CalcLength(parsed.Value, parsed.Unit));
                return true;
            }

            return false;
        }

        private bool Accept(char c)
        {
            SkipSpace();
            if (AtEnd || _text[_position] != c)
            {
                return false;
            }

            _position++;
            return true;
        }

        private bool Expect(char c) => Accept(c);

        private void SkipSpace()
        {
            while (!AtEnd && char.IsWhiteSpace(_text[_position]))
            {
                _position++;
            }
        }
    }
}
