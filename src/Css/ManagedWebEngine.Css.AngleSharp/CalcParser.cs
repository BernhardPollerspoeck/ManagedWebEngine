using System.Globalization;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Reads calc() on lengths (CSS Values 4, 10.1) from AngleSharp's serialization into a <see cref="CssCalc"/>:
/// sums and differences of lengths, products and quotients with numbers, parentheses and nested calc().
/// Percentages and anything else return null, which drops the declaration.
/// </summary>
internal static class CalcParser
{
    public static CssCalc? Parse(string text, Func<string, CssLength?> length)
    {
        var reader = new Reader(text.Trim(), length);
        if (!reader.TryFunction(out var result) || !reader.AtEnd || result.Number is not null)
        {
            return null;
        }

        return new CssCalc(result.Lengths.Select(pair => new CssLength(pair.Value, pair.Key)).ToArray());
    }

    // A value is either a pure number or a sum of lengths by unit.
    private readonly record struct Value(float? Number, SortedDictionary<LengthUnit, float> Lengths)
    {
        public static Value Of(float number) => new(number, []);

        public static Value Of(CssLength length) => new(null, new() { [length.Unit] = length.Value });

        public Value Scale(float factor) => Number is { } n
            ? Of(n * factor)
            : new(null, new(Lengths.ToDictionary(p => p.Key, p => p.Value * factor)));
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
            if (!_text.AsSpan(_position).StartsWith("calc(", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            _position += 5;
            return TrySum(out value) && Expect(')');
        }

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

                if (value.Number is { } a)
                {
                    value = Value.Of(a + (sign * right.Number!.Value));
                    continue;
                }

                var sum = new SortedDictionary<LengthUnit, float>(value.Lengths);
                foreach (var (unit, amount) in right.Lengths)
                {
                    sum[unit] = sum.GetValueOrDefault(unit) + (sign * amount);
                }

                value = new Value(null, sum);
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

            if (_text.AsSpan(_position).StartsWith("calc(", StringComparison.OrdinalIgnoreCase))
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
                value = Value.Of(number);
                return true;
            }

            if (length(token) is { } parsed)
            {
                value = Value.Of(parsed);
                return true;
            }

            return false;
        }

        private bool Expect(char c)
        {
            SkipSpace();
            if (AtEnd || _text[_position] != c)
            {
                return false;
            }

            _position++;
            return true;
        }

        private void SkipSpace()
        {
            while (!AtEnd && char.IsWhiteSpace(_text[_position]))
            {
                _position++;
            }
        }
    }
}
