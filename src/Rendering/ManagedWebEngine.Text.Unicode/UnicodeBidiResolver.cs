using System.Text;

namespace ManagedWebEngine.Text.Unicode;

/// <summary>
/// The Unicode Bidirectional Algorithm (UAX #9, Unicode 16): paragraph level (P2, P3), explicit levels and directions
/// (X1 to X10, with isolates), weak types (W1 to W7), paired brackets (N0), neutrals (N1, N2), implicit levels (I1, I2)
/// and the reset of separators and trailing white space (L1). The whole text is one paragraph: a paragraph separator
/// inside it ends all embeddings and isolates (X8) and gets the paragraph level. Checked against the Unicode
/// BidiTest.txt and BidiCharacterTest.txt. One instance per engine thread (it holds no state, so it may be shared too).
/// </summary>
public sealed class UnicodeBidiResolver : IBidiResolver
{
    private const int MaxDepth = 125;

    public byte ResolveLevels(ReadOnlySpan<char> text, TextDirection? baseDirection, Span<byte> levels)
    {
        if (levels.Length < text.Length)
        {
            throw new ArgumentException("The levels span is shorter than the text.", nameof(levels));
        }

        // One entry per code point; starts maps it back to its first UTF-16 unit.
        var classes = new List<BidiClass>(text.Length);
        var codePoints = new List<int>(text.Length);
        var starts = new List<int>(text.Length);
        for (var index = 0; index < text.Length;)
        {
            Rune.DecodeFromUtf16(text[index..], out var rune, out var consumed);
            classes.Add(BidiData.ClassOf(rune.Value));
            codePoints.Add(rune.Value);
            starts.Add(index);
            index += consumed;
        }

        // P1: the text splits into paragraphs after each paragraph separator (a line feed, for example), each resolved on its
        // own; the level returned is the first paragraph's.
        byte? firstLevel = null;
        for (var from = 0; from < classes.Count;)
        {
            var to = from;
            while (to < classes.Count && classes[to] != BidiClass.B)
            {
                to++;
            }

            to = Math.Min(to + 1, classes.Count);
            var resolved = Resolve([.. classes[from..to]], [.. codePoints[from..to]], baseDirection, out var paragraphLevel);
            firstLevel ??= paragraphLevel;
            for (var i = from; i < to; i++)
            {
                var end = i + 1 < starts.Count ? starts[i + 1] : text.Length;
                levels[starts[i]..end].Fill(resolved[i - from]);
            }

            from = to;
        }

        return firstLevel ?? baseDirection switch { TextDirection.Rtl => 1, _ => 0 };
    }

    /// <summary>Resolves the levels of code points given by their bidi classes (the code points are needed for N0 only).</summary>
    internal static byte[] Resolve(BidiClass[] initial, int[] codePoints, TextDirection? baseDirection, out byte paragraphLevel)
    {
        var n = initial.Length;
        var matchingPdi = MatchingPdis(initial);
        paragraphLevel = baseDirection switch
        {
            TextDirection.Ltr => 0,
            TextDirection.Rtl => 1,
            _ => FirstStrongLevel(initial, matchingPdi, 0, n) ?? 0,
        };

        var types = (BidiClass[])initial.Clone();
        var levels = new byte[n];
        Explicit(initial, types, levels, matchingPdi, paragraphLevel);

        var removed = new bool[n];
        for (var i = 0; i < n; i++)
        {
            removed[i] = initial[i] is BidiClass.RLE or BidiClass.LRE or BidiClass.RLO or BidiClass.LRO or BidiClass.PDF
                or BidiClass.BN;
        }

        foreach (var sequence in IsolatingRunSequences(initial, levels, removed, matchingPdi, paragraphLevel, out var sos, out var eos))
        {
            ResolveSequence(sequence.Indices, sequence.Level, sos[sequence.Index], eos[sequence.Index], initial, types, codePoints);
        }

        // I1, I2.
        for (var i = 0; i < n; i++)
        {
            if (removed[i])
            {
                continue;
            }

            var even = (levels[i] & 1) == 0;
            levels[i] += (even, types[i]) switch
            {
                (true, BidiClass.R) => 1,
                (true, BidiClass.AN or BidiClass.EN) => 2,
                (false, BidiClass.L or BidiClass.AN or BidiClass.EN) => 1,
                _ => 0,
            };
        }

        // Removed characters take the level of the character before them.
        for (var i = 0; i < n; i++)
        {
            if (removed[i])
            {
                levels[i] = i == 0 ? paragraphLevel : levels[i - 1];
            }
        }

        // L1: separators, and the white space and isolate formatting characters before them and at the end, go back to the
        // paragraph level. Removed characters inside such a sequence go with it.
        var trailing = true;
        for (var i = n - 1; i >= 0; i--)
        {
            var type = initial[i];
            if (type is BidiClass.S or BidiClass.B)
            {
                levels[i] = paragraphLevel;
                trailing = true;
            }
            else if (type is BidiClass.WS or BidiClass.FSI or BidiClass.LRI or BidiClass.RLI or BidiClass.PDI || removed[i])
            {
                if (trailing)
                {
                    levels[i] = paragraphLevel;
                }
            }
            else
            {
                trailing = false;
            }
        }

        return levels;
    }

    // BD9: the matching PDI of every isolate initiator, -1 where there is none.
    private static int[] MatchingPdis(BidiClass[] types)
    {
        var result = new int[types.Length];
        Array.Fill(result, -1);
        var open = new Stack<int>();
        for (var i = 0; i < types.Length; i++)
        {
            switch (types[i])
            {
                case BidiClass.LRI or BidiClass.RLI or BidiClass.FSI:
                    open.Push(i);
                    break;
                case BidiClass.PDI when open.Count > 0:
                    result[open.Pop()] = i;
                    break;
                case BidiClass.B:
                    open.Clear();
                    break;
            }
        }

        return result;
    }

    // P2, P3: the level of the first strong character, skipping isolates; null when there is none.
    private static byte? FirstStrongLevel(BidiClass[] types, int[] matchingPdi, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            switch (types[i])
            {
                case BidiClass.L:
                    return 0;
                case BidiClass.R or BidiClass.AL:
                    return 1;
                case BidiClass.LRI or BidiClass.RLI or BidiClass.FSI:
                    if (matchingPdi[i] < 0)
                    {
                        return null;
                    }

                    i = matchingPdi[i];
                    break;
                case BidiClass.B:
                    return null;
            }
        }

        return null;
    }

    // X1 to X8.
    private static void Explicit(BidiClass[] initial, BidiClass[] types, byte[] levels, int[] matchingPdi, byte paragraphLevel)
    {
        var stack = new List<(byte Level, BidiClass Override, bool Isolate)>(MaxDepth + 2) { (paragraphLevel, BidiClass.ON, false) };
        var overflowIsolates = 0;
        var overflowEmbeddings = 0;
        var validIsolates = 0;
        for (var i = 0; i < initial.Length; i++)
        {
            var top = stack[^1];
            var type = initial[i];
            switch (type)
            {
                case BidiClass.RLE or BidiClass.LRE or BidiClass.RLO or BidiClass.LRO:
                {
                    var rtl = type is BidiClass.RLE or BidiClass.RLO;
                    var level = (byte)(rtl ? (top.Level + 1) | 1 : (top.Level + 2) & ~1);
                    levels[i] = top.Level;
                    if (level <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                    {
                        var over = type switch { BidiClass.RLO => BidiClass.R, BidiClass.LRO => BidiClass.L, _ => BidiClass.ON };
                        stack.Add((level, over, false));
                    }
                    else if (overflowIsolates == 0)
                    {
                        overflowEmbeddings++;
                    }

                    break;
                }

                case BidiClass.RLI or BidiClass.LRI or BidiClass.FSI:
                {
                    levels[i] = top.Level;
                    if (top.Override != BidiClass.ON)
                    {
                        types[i] = top.Override;
                    }

                    var rtl = type == BidiClass.RLI
                        || (type == BidiClass.FSI
                            && FirstStrongLevel(initial, matchingPdi, i + 1, matchingPdi[i] < 0 ? initial.Length : matchingPdi[i]) == 1);
                    var level = (byte)(rtl ? (top.Level + 1) | 1 : (top.Level + 2) & ~1);
                    if (level <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                    {
                        validIsolates++;
                        stack.Add((level, BidiClass.ON, true));
                    }
                    else
                    {
                        overflowIsolates++;
                    }

                    break;
                }

                case BidiClass.PDI:
                    if (overflowIsolates > 0)
                    {
                        overflowIsolates--;
                    }
                    else if (validIsolates > 0)
                    {
                        overflowEmbeddings = 0;
                        while (!stack[^1].Isolate)
                        {
                            stack.RemoveAt(stack.Count - 1);
                        }

                        stack.RemoveAt(stack.Count - 1);
                        validIsolates--;
                    }

                    top = stack[^1];
                    levels[i] = top.Level;
                    if (top.Override != BidiClass.ON)
                    {
                        types[i] = top.Override;
                    }

                    break;
                case BidiClass.PDF:
                    levels[i] = top.Level;
                    if (overflowIsolates > 0)
                    {
                    }
                    else if (overflowEmbeddings > 0)
                    {
                        overflowEmbeddings--;
                    }
                    else if (!top.Isolate && stack.Count >= 2)
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }

                    break;
                case BidiClass.B:
                    // X8: the end of a paragraph ends every embedding, override and isolate.
                    levels[i] = paragraphLevel;
                    stack.RemoveRange(1, stack.Count - 1);
                    overflowIsolates = 0;
                    overflowEmbeddings = 0;
                    validIsolates = 0;
                    break;
                case BidiClass.BN:
                    levels[i] = top.Level;
                    break;
                default:
                    levels[i] = top.Level;
                    if (top.Override != BidiClass.ON)
                    {
                        types[i] = top.Override;
                    }

                    break;
            }
        }
    }

    private sealed record Sequence(int Index, int[] Indices, byte Level);

    // X10: level runs (without removed characters), chained across isolate initiators and their matching PDIs.
    private static List<Sequence> IsolatingRunSequences(BidiClass[] initial, byte[] levels, bool[] removed, int[] matchingPdi,
        byte paragraphLevel, out List<BidiClass> sos, out List<BidiClass> eos)
    {
        var runs = new List<List<int>>();
        List<int>? current = null;
        var currentLevel = -1;
        for (var i = 0; i < initial.Length; i++)
        {
            if (removed[i])
            {
                continue;
            }

            if (current is null || levels[i] != currentLevel)
            {
                current = [];
                runs.Add(current);
                currentLevel = levels[i];
            }

            current.Add(i);
        }

        var runOfStart = new Dictionary<int, List<int>>();
        foreach (var run in runs)
        {
            runOfStart[run[0]] = run;
        }

        var sequences = new List<Sequence>();
        sos = [];
        eos = [];
        foreach (var run in runs)
        {
            // A run that starts with a PDI matching an initiator belongs to the initiator's sequence.
            if (initial[run[0]] == BidiClass.PDI && Array.IndexOf(matchingPdi, run[0]) >= 0)
            {
                continue;
            }

            var indices = new List<int>(run);
            while (true)
            {
                var last = indices[^1];
                if (initial[last] is not (BidiClass.LRI or BidiClass.RLI or BidiClass.FSI) || matchingPdi[last] < 0
                    || !runOfStart.TryGetValue(matchingPdi[last], out var next))
                {
                    break;
                }

                indices.AddRange(next);
            }

            var first = indices[0];
            var lastIndex = indices[^1];
            var level = levels[first];
            var before = first - 1;
            while (before >= 0 && removed[before])
            {
                before--;
            }

            var after = lastIndex + 1;
            while (after < initial.Length && removed[after])
            {
                after++;
            }

            var beforeLevel = before >= 0 ? levels[before] : paragraphLevel;
            var afterLevel = after < initial.Length
                && !(initial[lastIndex] is BidiClass.LRI or BidiClass.RLI or BidiClass.FSI)
                ? levels[after]
                : paragraphLevel;
            sos.Add((Math.Max(level, beforeLevel) & 1) == 1 ? BidiClass.R : BidiClass.L);
            eos.Add((Math.Max(level, afterLevel) & 1) == 1 ? BidiClass.R : BidiClass.L);
            sequences.Add(new Sequence(sequences.Count, [.. indices], level));
        }

        return sequences;
    }

    private static bool IsIsolateControl(BidiClass type) =>
        type is BidiClass.LRI or BidiClass.RLI or BidiClass.FSI or BidiClass.PDI;

    private static bool IsNeutralOrIsolate(BidiClass type) =>
        type is BidiClass.B or BidiClass.S or BidiClass.WS or BidiClass.ON or BidiClass.LRI or BidiClass.RLI or BidiClass.FSI
            or BidiClass.PDI;

    // W1 to W7, N0 to N2 on one isolating run sequence.
    private static void ResolveSequence(int[] seq, byte level, BidiClass sos, BidiClass eos, BidiClass[] initial,
        BidiClass[] types, int[] codePoints)
    {
        var count = seq.Length;
        var t = new BidiClass[count];
        for (var k = 0; k < count; k++)
        {
            t[k] = types[seq[k]];
        }

        // W1.
        for (var k = 0; k < count; k++)
        {
            if (t[k] == BidiClass.NSM)
            {
                t[k] = k == 0 ? sos : IsIsolateControl(t[k - 1]) ? BidiClass.ON : t[k - 1];
            }
        }

        // W2, W3.
        var lastStrong = sos;
        for (var k = 0; k < count; k++)
        {
            switch (t[k])
            {
                case BidiClass.L or BidiClass.R or BidiClass.AL:
                    lastStrong = t[k];
                    break;
                case BidiClass.EN when lastStrong == BidiClass.AL:
                    t[k] = BidiClass.AN;
                    break;
            }
        }

        for (var k = 0; k < count; k++)
        {
            if (t[k] == BidiClass.AL)
            {
                t[k] = BidiClass.R;
            }
        }

        // W4.
        for (var k = 1; k < count - 1; k++)
        {
            if (t[k] == BidiClass.ES && t[k - 1] == BidiClass.EN && t[k + 1] == BidiClass.EN)
            {
                t[k] = BidiClass.EN;
            }
            else if (t[k] == BidiClass.CS && t[k - 1] == t[k + 1] && t[k - 1] is BidiClass.EN or BidiClass.AN)
            {
                t[k] = t[k - 1];
            }
        }

        // W5.
        for (var k = 0; k < count; k++)
        {
            if (t[k] != BidiClass.ET)
            {
                continue;
            }

            var end = k;
            while (end < count && t[end] == BidiClass.ET)
            {
                end++;
            }

            if ((k > 0 && t[k - 1] == BidiClass.EN) || (end < count && t[end] == BidiClass.EN))
            {
                Array.Fill(t, BidiClass.EN, k, end - k);
            }

            k = end - 1;
        }

        // W6.
        for (var k = 0; k < count; k++)
        {
            if (t[k] is BidiClass.ES or BidiClass.ET or BidiClass.CS)
            {
                t[k] = BidiClass.ON;
            }
        }

        // W7.
        lastStrong = sos;
        for (var k = 0; k < count; k++)
        {
            if (t[k] is BidiClass.L or BidiClass.R)
            {
                lastStrong = t[k];
            }
            else if (t[k] == BidiClass.EN && lastStrong == BidiClass.L)
            {
                t[k] = BidiClass.L;
            }
        }

        var embedding = (level & 1) == 1 ? BidiClass.R : BidiClass.L;
        PairedBrackets(seq, t, sos, embedding, initial, codePoints);

        // N1, N2.
        for (var k = 0; k < count; k++)
        {
            if (!IsNeutralOrIsolate(t[k]))
            {
                continue;
            }

            var end = k;
            while (end < count && IsNeutralOrIsolate(t[end]))
            {
                end++;
            }

            var before = k == 0 ? sos : StrongForNeutrals(t[k - 1]);
            var after = end == count ? eos : StrongForNeutrals(t[end]);
            Array.Fill(t, before == after ? before : embedding, k, end - k);
            k = end - 1;
        }

        for (var k = 0; k < count; k++)
        {
            types[seq[k]] = t[k];
        }
    }

    private static BidiClass StrongForNeutrals(BidiClass type) =>
        type is BidiClass.EN or BidiClass.AN or BidiClass.R ? BidiClass.R : type;

    // BD16 and N0.
    private static void PairedBrackets(int[] seq, BidiClass[] t, BidiClass sos, BidiClass embedding, BidiClass[] initial, int[] codePoints)
    {
        var pairs = new List<(int Open, int Close)>();
        var stack = new List<(int Bracket, int Position)>();
        for (var k = 0; k < seq.Length; k++)
        {
            if (t[k] != BidiClass.ON)
            {
                continue;
            }

            var cp = Canonical(codePoints[seq[k]]);
            if (BidiData.ClosingBracketOf(cp) is { } closing)
            {
                if (stack.Count == 63)
                {
                    break;
                }

                stack.Add((Canonical(closing), k));
            }
            else if (BidiData.IsClosingBracket(cp))
            {
                for (var s = stack.Count - 1; s >= 0; s--)
                {
                    if (stack[s].Bracket == cp)
                    {
                        pairs.Add((stack[s].Position, k));
                        stack.RemoveRange(s, stack.Count - s);
                        break;
                    }
                }
            }
        }

        pairs.Sort((a, b) => a.Open.CompareTo(b.Open));
        var opposite = embedding == BidiClass.L ? BidiClass.R : BidiClass.L;
        foreach (var (open, close) in pairs)
        {
            var foundEmbedding = false;
            var foundOpposite = false;
            for (var k = open + 1; k < close; k++)
            {
                var strong = StrongForBrackets(t[k]);
                if (strong == embedding)
                {
                    foundEmbedding = true;
                    break;
                }

                if (strong == opposite)
                {
                    foundOpposite = true;
                }
            }

            BidiClass? direction = null;
            if (foundEmbedding)
            {
                direction = embedding;
            }
            else if (foundOpposite)
            {
                var context = sos;
                for (var k = open - 1; k >= 0; k--)
                {
                    if (StrongForBrackets(t[k]) is { } strong)
                    {
                        context = strong;
                        break;
                    }
                }

                direction = context == opposite ? opposite : embedding;
            }

            if (direction is not { } d)
            {
                continue;
            }

            t[open] = d;
            t[close] = d;
            // NSMs after a bracket (W1 made them ON) take its new type.
            foreach (var bracket in new[] { open, close })
            {
                for (var k = bracket + 1; k < seq.Length && initial[seq[k]] == BidiClass.NSM; k++)
                {
                    t[k] = d;
                }
            }
        }
    }

    private static BidiClass? StrongForBrackets(BidiClass type) => type switch
    {
        BidiClass.L => BidiClass.L,
        BidiClass.R or BidiClass.EN or BidiClass.AN => BidiClass.R,
        _ => null,
    };

    // The canonical equivalents among the paired brackets: U+2329 and U+232A decompose to U+3008 and U+3009.
    private static int Canonical(int codePoint) => codePoint switch
    {
        0x2329 => 0x3008,
        0x232A => 0x3009,
        _ => codePoint,
    };
}
