using System.Globalization;
using static ManagedWebEngine.Script.IL.IntlLocales;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// Intl.Segmenter (ECMA-402, 18): graphemes are .NET's text elements (StringInfo, extended grapheme clusters); words and
/// sentences follow the UAX #29 rules over those clusters, with the Word_Break and Sentence_Break classes taken from the
/// Unicode categories and a few code point lists, as .NET exposes no ICU break iterator. Without a dictionary, runs of Han,
/// Hiragana and Katakana each count as one word (ICU splits them by its dictionary) (#1418).
/// </summary>
internal sealed partial class Realm
{
    private void SetUpSegmenter()
    {
        var intl = (JsObject)Get(GlobalObject, "Intl");
        var segmentsPrototype = new JsObject(ObjectPrototype);
        var segmentIteratorPrototype = new JsObject(IteratorPrototype);
        var p = IntlConstructor(intl, "Segmenter", 0, false, (a, proto) =>
        {
            var requested = CanonicalizeList(A(a, 0));
            var options = OptionsObject(A(a, 1));
            GetString(options, "localeMatcher", ["lookup", "best fit"], "best fit");
            var (locale, _, _) = Resolve(requested, DefaultLocale, new Dictionary<string, string?>(), (_, _) => false);
            var granularity = GetString(options, "granularity", ["grapheme", "word", "sentence"], "grapheme")!;
            return new IntlObject(proto, "Segmenter", new SegmenterState(locale, granularity));
        });
        Method(p, "resolvedOptions", 0, (t, _) =>
        {
            var s = (SegmenterState)This(t, "Segmenter", "resolvedOptions").State;
            return ResolvedObject(("locale", s.Locale), ("granularity", s.Granularity));
        });
        Method(p, "segment", 1, (t, a) =>
        {
            var s = (SegmenterState)This(t, "Segmenter", "segment").State;
            return new SegmentsObject(segmentsPrototype, s.Granularity, Operations.ToString(A(a, 0)));
        });
        p.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Intl.Segmenter", PropertyFlags.Configurable));

        Method(segmentsPrototype, "containing", 1, (t, a) =>
        {
            var segments = t as SegmentsObject ?? throw TypeError("containing called on an incompatible receiver " + ToDisplay(t));
            var n = ToIntegerOrInfinity(A(a, 0));
            if (n < 0 || n >= segments.Text.Length)
            {
                return Undefined.Value;
            }

            var breaks = segments.Breaks;
            var end = breaks.FindIndex(b => b > n);
            return SegmentData(segments, breaks[end - 1], breaks[end]);
        });
        SymbolMethod(segmentsPrototype, JsSymbol.Iterator, "[Symbol.iterator]", 0, (t, _) =>
            new SegmentIterator(segmentIteratorPrototype, t as SegmentsObject ?? throw TypeError("[Symbol.iterator] called on an incompatible receiver " + ToDisplay(t))));

        Method(segmentIteratorPrototype, "next", 0, (t, _) =>
        {
            var iterator = t as SegmentIterator ?? throw TypeError("next method called on an incompatible receiver " + ToDisplay(t));
            var segments = iterator.Segments;
            if (iterator.Position >= segments.Text.Length)
            {
                return IterResult(Undefined.Value, true);
            }

            var breaks = segments.Breaks;
            var end = breaks[breaks.BinarySearch(iterator.Position) + 1];
            var data = SegmentData(segments, iterator.Position, end);
            iterator.Position = end;
            return IterResult(data, false);
        });
        segmentIteratorPrototype.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Segmenter String Iterator", PropertyFlags.Configurable));
    }

    /// <summary>CreateSegmentDataObject: segment, index, input and, for words, isWordLike.</summary>
    private JsObject SegmentData(SegmentsObject segments, int start, int end)
    {
        var o = new JsObject(ObjectPrototype);
        var segment = segments.Text[start..end];
        o.DefineOwn("segment", new PropertySlot(segment, PropertyFlags.All));
        o.DefineOwn("index", new PropertySlot((double)start, PropertyFlags.All));
        o.DefineOwn("input", new PropertySlot(segments.Text, PropertyFlags.All));
        if (segments.Granularity == "word")
        {
            o.DefineOwn("isWordLike", new PropertySlot(Segmentation.IsWordLike(segment), PropertyFlags.All));
        }

        return o;
    }

    private sealed record SegmenterState(string Locale, string Granularity);

    /// <summary>A Segments object: the string and its boundaries (computed on first use, 0 and the length included).</summary>
    private sealed class SegmentsObject(JsObject prototype, string granularity, string text) : JsObject(prototype)
    {
        private List<int>? _breaks;

        public string Granularity { get; } = granularity;

        public string Text { get; } = text;

        public List<int> Breaks => _breaks ??= Segmentation.Breaks(Text, Granularity);
    }

    private sealed class SegmentIterator(JsObject prototype, SegmentsObject segments) : JsObject(prototype)
    {
        public SegmentsObject Segments { get; } = segments;

        public int Position;
    }
}

/// <summary>The boundaries of graphemes, words and sentences (UAX #29 over .NET's extended grapheme clusters).</summary>
internal static class Segmentation
{
    private enum Word
    {
        Other, Newline, ALetter, HebrewLetter, Numeric, Katakana, Hiragana, Ideographic, ExtendNumLet, MidLetter, MidNum, MidNumLet,
        SingleQuote, DoubleQuote, WSegSpace, RegionalIndicator, Ignored,
    }

    private enum Sentence
    {
        Other, Sep, Sp, Lower, Upper, OLetter, Numeric, ATerm, STerm, Close, SContinue, Ignored,
    }

    /// <summary>The boundaries of <paramref name="text"/>: 0, every break in between and the length (0 alone for "").</summary>
    public static List<int> Breaks(string text, string granularity)
    {
        var clusters = new List<int> { 0 };
        for (var i = 0; i < text.Length;)
        {
            i += StringInfo.GetNextTextElementLength(text, i);
            clusters.Add(i);
        }

        if (granularity == "grapheme" || text.Length == 0)
        {
            return clusters;
        }

        // WB4 and SB5: a cluster that starts with Extend, Format or ZWJ (after a control, e.g. a soft hyphen) belongs to the
        // cluster before it, except after a newline (WB3a, SB4); the rules then run over the remaining clusters.
        var breaks = new List<int> { 0 };
        var starts = new List<int>();
        if (granularity == "word")
        {
            var types = new List<Word>();
            for (var c = 0; c < clusters.Count - 1; c++)
            {
                var type = WordClass(text, clusters[c]);
                if (type == Word.Ignored && types.Count > 0 && types[^1] != Word.Newline)
                {
                    continue;
                }

                starts.Add(clusters[c]);
                types.Add(type);
            }

            var array = types.ToArray();
            for (var c = 1; c < array.Length; c++)
            {
                if (WordBreakBetween(array, c))
                {
                    breaks.Add(starts[c]);
                }
            }
        }
        else
        {
            var types = new List<Sentence>();
            for (var c = 0; c < clusters.Count - 1; c++)
            {
                var type = SentenceClass(text, clusters[c]);
                if (type == Sentence.Ignored && types.Count > 0 && types[^1] != Sentence.Sep)
                {
                    continue;
                }

                starts.Add(clusters[c]);
                types.Add(type);
            }

            var array = types.ToArray();
            for (var c = 1; c < array.Length; c++)
            {
                if (SentenceBreakBetween(array, c))
                {
                    breaks.Add(starts[c]);
                }
            }
        }

        breaks.Add(text.Length);
        return breaks;
    }

    /// <summary>ICU's rule status of a word segment: letters, numbers, kana and ideographs are word-like; spaces, punctuation and emoji are not.</summary>
    public static bool IsWordLike(string segment)
    {
        for (var i = 0; i < segment.Length; i += StringInfo.GetNextTextElementLength(segment, i))
        {
            if (WordClass(segment, i) is Word.ALetter or Word.HebrewLetter or Word.Numeric or Word.Katakana or Word.Hiragana or Word.Ideographic)
            {
                return true;
            }
        }

        return false;
    }

    // ----- Words (UAX #29, 4.1.1; WB4 holds through the grapheme clusters, whose first code point gives the class) -----

    private static bool IsAHLetter(Word w) => w is Word.ALetter or Word.HebrewLetter;

    private static bool IsMidLetterQ(Word w) => w is Word.MidLetter or Word.MidNumLet or Word.SingleQuote;

    private static bool IsMidNumQ(Word w) => w is Word.MidNum or Word.MidNumLet or Word.SingleQuote;

    /// <summary>Whether there is a word boundary before cluster <paramref name="c"/>.</summary>
    private static bool WordBreakBetween(Word[] t, int c)
    {
        var before = t[c - 1];
        var after = t[c];
        var beforeBefore = c >= 2 ? t[c - 2] : Word.Other;
        var afterAfter = c + 1 < t.Length ? t[c + 1] : Word.Other;
        if (before == Word.Newline || after == Word.Newline)
        {
            return true; // WB3a, WB3b
        }

        if (before == Word.WSegSpace && after == Word.WSegSpace)
        {
            return false; // WB3d
        }

        if (IsAHLetter(before) && IsAHLetter(after))
        {
            return false; // WB5
        }

        if (IsAHLetter(before) && IsMidLetterQ(after) && IsAHLetter(afterAfter))
        {
            return false; // WB6
        }

        if (IsAHLetter(beforeBefore) && IsMidLetterQ(before) && IsAHLetter(after))
        {
            return false; // WB7
        }

        if (before == Word.HebrewLetter && after == Word.SingleQuote)
        {
            return false; // WB7a
        }

        if ((before == Word.HebrewLetter && after == Word.DoubleQuote && afterAfter == Word.HebrewLetter)
            || (beforeBefore == Word.HebrewLetter && before == Word.DoubleQuote && after == Word.HebrewLetter))
        {
            return false; // WB7b, WB7c
        }

        if ((before == Word.Numeric || IsAHLetter(before)) && (after == Word.Numeric || IsAHLetter(after)))
        {
            return false; // WB8, WB9, WB10
        }

        if ((beforeBefore == Word.Numeric && IsMidNumQ(before) && after == Word.Numeric)
            || (before == Word.Numeric && IsMidNumQ(after) && afterAfter == Word.Numeric))
        {
            return false; // WB11, WB12
        }

        if (before == after && before is Word.Katakana or Word.Hiragana or Word.Ideographic)
        {
            return false; // WB13, and the script runs that stand in for ICU's dictionary
        }

        if (before is Word.ALetter or Word.HebrewLetter or Word.Numeric or Word.Katakana or Word.ExtendNumLet && after == Word.ExtendNumLet)
        {
            return false; // WB13a
        }

        if (before == Word.ExtendNumLet && after is Word.ALetter or Word.HebrewLetter or Word.Numeric or Word.Katakana)
        {
            return false; // WB13b
        }

        // WB15, WB16: two regional indicators are one grapheme cluster already, so two clusters of them break.
        return true;
    }

    private static Word WordClass(string text, int index)
    {
        var cp = CodePointAt(text, index);
        switch (cp)
        {
            case '\r' or '\n' or 0x0B or 0x0C or 0x85 or 0x2028 or 0x2029:
                return Word.Newline;
            case '\'':
                return Word.SingleQuote;
            case '"':
                return Word.DoubleQuote;
            case ':' or 0xB7 or 0x387 or 0x55F or 0x5F4 or 0x2027 or 0xFE13 or 0xFE55 or 0xFF1A:
                return Word.MidLetter;
            case ',' or ';' or 0x37E or 0x589 or 0x60C or 0x60D or 0x66C or 0x7F8 or 0x2044 or 0xFE10 or 0xFE14 or 0xFE50 or 0xFE54 or 0xFF0C or 0xFF1B:
                return Word.MidNum;
            case '.' or 0x2018 or 0x2019 or 0x2024 or 0xFE52 or 0xFF07 or 0xFF0E:
                return Word.MidNumLet;
            case >= 0x1F1E6 and <= 0x1F1FF:
                return Word.RegionalIndicator;
            case >= 0x3031 and <= 0x3035 or 0x309B or 0x309C or 0x30A0 or 0x30FC or 0xFF70:
                return Word.Katakana;
            case >= 0x30A1 and <= 0x30FA or >= 0x30FD and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0x32D0 and <= 0x32FE
                or >= 0x3300 and <= 0x3357 or >= 0xFF66 and <= 0xFF9D:
                return Word.Katakana;
            case >= 0x3041 and <= 0x309F:
                return Word.Hiragana;
            case >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x3FFFF or 0x3005 or 0x3007:
                return Word.Ideographic;
            case >= 0x5D0 and <= 0x5EA or >= 0x5EF and <= 0x5F2 or >= 0xFB1D and <= 0xFB4F:
                return Word.HebrewLetter;
        }

        // Thai, Lao, Khmer and Myanmar letters (SA) are no ALetter; without a dictionary each cluster stays a segment.
        if (cp is >= 0xE00 and <= 0xEFF or >= 0x1000 and <= 0x109F or >= 0x1780 and <= 0x17FF)
        {
            return Word.Other;
        }

        return CharUnicodeInfo.GetUnicodeCategory(cp) switch
        {
            UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
                or UnicodeCategory.OtherLetter or UnicodeCategory.LetterNumber => Word.ALetter,
            UnicodeCategory.DecimalDigitNumber => Word.Numeric,
            UnicodeCategory.ConnectorPunctuation => Word.ExtendNumLet,
            UnicodeCategory.SpaceSeparator when cp is not (0xA0 or 0x2007 or 0x202F) => Word.WSegSpace,
            UnicodeCategory.Format or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
                when cp != 0x200B => Word.Ignored,
            _ => Word.Other,
        };
    }

    // ----- Sentences (UAX #29, 5.1) -----

    private static bool IsSATerm(Sentence s) => s is Sentence.ATerm or Sentence.STerm;

    /// <summary>Whether there is a sentence boundary before cluster <paramref name="c"/>.</summary>
    private static bool SentenceBreakBetween(Sentence[] t, int c)
    {
        var before = t[c - 1];
        var after = t[c];
        if (before == Sentence.Sep)
        {
            return true; // SB4
        }

        if (before == Sentence.ATerm && after == Sentence.Numeric)
        {
            return false; // SB6
        }

        if (before == Sentence.ATerm && after == Sentence.Upper && c >= 2 && t[c - 2] is Sentence.Upper or Sentence.Lower)
        {
            return false; // SB7
        }

        // SATerm Close* Sp* before the position (and whether Sp* is empty, for SB9).
        var k = c - 1;
        var spaces = 0;
        while (k >= 0 && t[k] == Sentence.Sp)
        {
            k--;
            spaces++;
        }

        while (k >= 0 && t[k] == Sentence.Close)
        {
            k--;
        }

        if (k < 0 || !IsSATerm(t[k]))
        {
            return false; // SB998
        }

        if (t[k] == Sentence.ATerm)
        {
            // SB8: ATerm Close* Sp* × ( ¬(OLetter | Upper | Lower | ParaSep | SATerm) )* Lower
            var j = c;
            while (j < t.Length && t[j] is not (Sentence.OLetter or Sentence.Upper or Sentence.Lower or Sentence.Sep or Sentence.ATerm or Sentence.STerm))
            {
                j++;
            }

            if (j < t.Length && t[j] == Sentence.Lower)
            {
                return false;
            }
        }

        if (after is Sentence.SContinue or Sentence.ATerm or Sentence.STerm)
        {
            return false; // SB8a
        }

        if (spaces == 0 && after == Sentence.Close)
        {
            return false; // SB9
        }

        if (after is Sentence.Sp or Sentence.Sep)
        {
            return false; // SB9, SB10
        }

        return true; // SB11
    }

    private static Sentence SentenceClass(string text, int index)
    {
        var cp = CodePointAt(text, index);
        switch (cp)
        {
            case '\r' or '\n' or 0x85 or 0x2028 or 0x2029:
                return Sentence.Sep;
            case '\t' or 0x0B or 0x0C:
                return Sentence.Sp;
            case '.' or 0x2024 or 0xFE52 or 0xFF0E:
                return Sentence.ATerm;
            case '!' or '?' or 0x589 or 0x61F or 0x6D4 or 0x700 or 0x701 or 0x702 or 0x964 or 0x965 or 0x203C or 0x203D or 0x2047 or 0x2048
                or 0x2049 or 0x3002 or 0xFE56 or 0xFE57 or 0xFF01 or 0xFF1F or 0xFF61:
                return Sentence.STerm;
            case '"' or '\'':
                return Sentence.Close;
            case ',' or '-' or ':' or ';' or 0x55D or 0x60C or 0x60D or 0x7F8 or 0x1802 or 0x1808 or 0x2013 or 0x2014 or 0x3001 or 0xFE10
                or 0xFE11 or 0xFE13 or 0xFE31 or 0xFE32 or 0xFE50 or 0xFE51 or 0xFE55 or 0xFE58 or 0xFE63 or 0xFF0C or 0xFF0D or 0xFF1A
                or 0xFF1B or 0xFF64:
                return Sentence.SContinue;
        }

        return CharUnicodeInfo.GetUnicodeCategory(cp) switch
        {
            UnicodeCategory.SpaceSeparator => Sentence.Sp,
            UnicodeCategory.LowercaseLetter => Sentence.Lower,
            UnicodeCategory.UppercaseLetter or UnicodeCategory.TitlecaseLetter => Sentence.Upper,
            UnicodeCategory.OtherLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.LetterNumber => Sentence.OLetter,
            UnicodeCategory.DecimalDigitNumber => Sentence.Numeric,
            UnicodeCategory.Format or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
                when cp != 0x200B => Sentence.Ignored,
            UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
                or UnicodeCategory.FinalQuotePunctuation => Sentence.Close,
            _ => Sentence.Other,
        };
    }

    private static int CodePointAt(string text, int index) =>
        char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1])
            ? char.ConvertToUtf32(text[index], text[index + 1])
            : text[index];
}
