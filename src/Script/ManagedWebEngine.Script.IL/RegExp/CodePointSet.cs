namespace ManagedWebEngine.Script.IL;

/// <summary>A set of code points as sorted, disjoint, non-adjacent inclusive ranges: the classes of the translator.</summary>
internal sealed class CodePointSet
{
    public const int MaxCodePoint = 0x10FFFF;

    public CodePointSet()
    {
    }

    public CodePointSet(IEnumerable<(int Low, int High)> ranges)
    {
        foreach (var (low, high) in ranges)
        {
            Ranges.Add((low, high));
        }

        Normalize();
    }

    public List<(int Low, int High)> Ranges { get; } = [];

    public bool IsEmpty => Ranges.Count == 0;

    public static CodePointSet Of(params (int Low, int High)[] ranges) => new(ranges);

    public static readonly CodePointSet Digits = Of(('0', '9'));

    public static readonly CodePointSet WordChars = Of(('0', '9'), ('A', 'Z'), ('_', '_'), ('a', 'z'));

    /// <summary>WhiteSpace and LineTerminator of ECMAScript 2025 (12.2, 12.3): what \s matches.</summary>
    public static readonly CodePointSet Spaces = Of((0x09, 0x0D), (0x20, 0x20), (0xA0, 0xA0), (0x1680, 0x1680), (0x2000, 0x200A),
        (0x2028, 0x2029), (0x202F, 0x202F), (0x205F, 0x205F), (0x3000, 0x3000), (0xFEFF, 0xFEFF));

    public static readonly CodePointSet LineTerminators = Of((0x0A, 0x0A), (0x0D, 0x0D), (0x2028, 0x2029));

    public void Add(int low, int high)
    {
        Ranges.Add((low, high));
        Normalize();
    }

    public void AddSet(CodePointSet other)
    {
        Ranges.AddRange(other.Ranges);
        Normalize();
    }

    public CodePointSet Complement(int max = MaxCodePoint)
    {
        var result = new CodePointSet();
        var next = 0;
        foreach (var (low, high) in Ranges)
        {
            if (low > max)
            {
                break;
            }

            if (low > next)
            {
                result.Ranges.Add((next, low - 1));
            }

            next = high + 1;
        }

        if (next <= max)
        {
            result.Ranges.Add((next, max));
        }

        return result;
    }

    public CodePointSet Intersect(CodePointSet other) => Complement().Union(other.Complement()).Complement();

    public CodePointSet Subtract(CodePointSet other) => Intersect(other.Complement());

    public CodePointSet Union(CodePointSet other)
    {
        var result = new CodePointSet(Ranges);
        result.AddSet(other);
        return result;
    }

    public CodePointSet Clip(int low, int high) => Intersect(Of((low, high)));

    public bool Contains(int codePoint) => Ranges.Any(r => r.Low <= codePoint && codePoint <= r.High);

    private void Normalize()
    {
        Ranges.Sort((a, b) => a.Low.CompareTo(b.Low));
        var merged = new List<(int Low, int High)>();
        foreach (var range in Ranges)
        {
            if (merged.Count > 0 && range.Low <= merged[^1].High + 1)
            {
                merged[^1] = (merged[^1].Low, Math.Max(merged[^1].High, range.High));
            }
            else
            {
                merged.Add(range);
            }
        }

        Ranges.Clear();
        Ranges.AddRange(merged);
    }
}
