using System.Globalization;
using System.Text;

namespace ManagedWebEngine.Text.Unicode;

/// <summary>
/// Line break opportunities after UAX #14 (Unicode Line Breaking Algorithm, Unicode 16) for the common line break classes: spaces,
/// mandatory breaks, hyphens and dashes, opening and closing punctuation, quotes, numbers with their prefixes and
/// suffixes, glue (no-break space, word joiner), combining marks and CJK ideographs. Characters of other classes are
/// treated as alphabetic. Quotation marks are handled without the Pi/Pf refinements of LB15a, LB15b and LB19a.
/// Checked against the lines of the Unicode LineBreakTest.txt that use only these classes.
/// One instance per engine thread (it holds no state, so it may be shared too).
/// </summary>
public sealed class UnicodeLineBreaker : ILineBreaker
{
    public void FindBreakOpportunities(ReadOnlySpan<char> text, string? language, Span<LineBreakKind> result)
    {
        if (result.Length < text.Length)
        {
            throw new ArgumentException("The result span is shorter than the text.", nameof(result));
        }

        if (text.IsEmpty)
        {
            return;
        }

        result[..text.Length].Clear();

        // One entry per code point that LB9 does not attach to the one before it. LB2: never break at the start of text.
        var entries = new List<(int Index, LineBreakClass Class, bool Wide, bool AfterZwj)>();
        LineBreakClass? last = null;
        var lastWasZwj = false;
        for (var index = 0; index < text.Length;)
        {
            Rune.DecodeFromUtf16(text[index..], out var rune, out var consumed);
            var raw = Classify(rune.Value);

            // LB9: a combining mark or ZWJ takes the class of the character before it, unless that is a space or a break.
            if (last is not (null or LineBreakClass.BK or LineBreakClass.CR or LineBreakClass.LF or LineBreakClass.NL
                    or LineBreakClass.SP or LineBreakClass.ZW)
                && raw is LineBreakClass.CM or LineBreakClass.ZWJ)
            {
                lastWasZwj = raw == LineBreakClass.ZWJ;
                index += consumed;
                continue;
            }

            var resolved = Resolve(raw);
            entries.Add((index, resolved, IsEastAsianWide(rune.Value), lastWasZwj));
            last = resolved;
            lastWasZwj = raw == LineBreakClass.ZWJ;
            index += consumed;
        }

        var beforeSpaces = entries[0].Class;
        var inNumber = entries[0].Class == LineBreakClass.NU;
        var afterNumberClose = false;
        for (var i = 1; i < entries.Count; i++)
        {
            var (index, current, wide, afterZwj) = entries[i];
            var context = new Context(
                Previous: entries[i - 1].Class,
                BeforePrevious: i >= 2 ? entries[i - 2].Class : null,
                Next: i + 1 < entries.Count ? entries[i + 1].Class : null,
                BeforeSpaces: beforeSpaces,
                CurrentIsWide: wide,
                AfterZwj: afterZwj,
                InNumber: inNumber,
                AfterNumberClose: afterNumberClose);
            result[index] = Break(current, context);
            afterNumberClose = inNumber && current is LineBreakClass.CL or LineBreakClass.CP;
            inNumber = current == LineBreakClass.NU || (inNumber && current is LineBreakClass.SY or LineBreakClass.IS);
            if (current != LineBreakClass.SP)
            {
                beforeSpaces = current;
            }
        }
    }

    /// <summary>
    /// What a break decision looks at besides the current class: the classes around it (null at the edges of the text),
    /// the class before any spaces, whether the current character is East Asian wide, whether a ZWJ precedes it, whether
    /// the text before it is a number (NU (NU|SY|IS)*) and whether that number was just closed by CL or CP (LB25).
    /// </summary>
    private readonly record struct Context(LineBreakClass Previous, LineBreakClass? BeforePrevious, LineBreakClass? Next,
        LineBreakClass BeforeSpaces, bool CurrentIsWide, bool AfterZwj, bool InNumber, bool AfterNumberClose);

    /// <summary>LB10: a combining mark that does not attach is alphabetic. LB1: unknown classes count as alphabetic.</summary>
    private static LineBreakClass Resolve(LineBreakClass c) => c is LineBreakClass.CM or LineBreakClass.ZWJ ? LineBreakClass.AL : c;

    /// <summary>The break before a character of class <paramref name="current"/>.</summary>
    private static LineBreakKind Break(LineBreakClass current, in Context context)
    {
        var previous = context.Previous;
        var beforeSpaces = context.BeforeSpaces;
        const LineBreakKind no = LineBreakKind.None, allowed = LineBreakKind.Allowed;

        // LB4, LB5: hard line breaks; CR × LF.
        if (previous is LineBreakClass.BK or LineBreakClass.LF or LineBreakClass.NL)
        {
            return LineBreakKind.Mandatory;
        }

        if (previous == LineBreakClass.CR)
        {
            return current == LineBreakClass.LF ? no : LineBreakKind.Mandatory;
        }

        // LB6: no break before hard line breaks. LB7: no break before spaces or zero width space.
        if (current is LineBreakClass.BK or LineBreakClass.CR or LineBreakClass.LF or LineBreakClass.NL
            or LineBreakClass.SP or LineBreakClass.ZW)
        {
            return no;
        }

        // LB8: break after zero width space, also after spaces that follow it.
        if (beforeSpaces == LineBreakClass.ZW && previous is LineBreakClass.ZW or LineBreakClass.SP)
        {
            return allowed;
        }

        // LB8a: no break after a zero width joiner.
        if (context.AfterZwj)
        {
            return no;
        }

        // LB11: word joiner. LB12, LB12a: glue.
        if (previous is LineBreakClass.WJ or LineBreakClass.GL || current == LineBreakClass.WJ)
        {
            return no;
        }

        if (current == LineBreakClass.GL && previous is not (LineBreakClass.SP or LineBreakClass.BA or LineBreakClass.HY))
        {
            return no;
        }

        // LB15c: break after a space before a decimal point that starts a number.
        if (previous == LineBreakClass.SP && current == LineBreakClass.IS && context.Next == LineBreakClass.NU)
        {
            return allowed;
        }

        // LB13: no break before closing punctuation, exclamation, infix separators and solidus, even after spaces.
        if (current is LineBreakClass.CL or LineBreakClass.CP or LineBreakClass.EX or LineBreakClass.IS or LineBreakClass.SY)
        {
            return no;
        }

        // LB14, LB16, LB17: no break after opening punctuation, and in some pairs across spaces.
        if (beforeSpaces == LineBreakClass.OP
            || (beforeSpaces is LineBreakClass.CL or LineBreakClass.CP && current == LineBreakClass.NS)
            || (beforeSpaces == LineBreakClass.B2 && current == LineBreakClass.B2))
        {
            return no;
        }

        // LB18: break after spaces.
        if (previous == LineBreakClass.SP)
        {
            return allowed;
        }

        // LB19: quotes. LB21: no break before hyphens and dashes or small kana, none after BB.
        if (previous == LineBreakClass.QU || current == LineBreakClass.QU
            || current is LineBreakClass.BA or LineBreakClass.HY or LineBreakClass.NS
            || previous == LineBreakClass.BB)
        {
            return no;
        }

        // LB20a: no break after a word-initial hyphen before letters.
        if (previous == LineBreakClass.HY && current == LineBreakClass.AL
            && context.BeforePrevious is null or LineBreakClass.BK or LineBreakClass.CR or LineBreakClass.LF or LineBreakClass.NL
                or LineBreakClass.SP or LineBreakClass.ZW or LineBreakClass.GL)
        {
            return no;
        }

        return (previous, current) switch
        {
            // LB22: inseparable characters (ellipsis).
            (_, LineBreakClass.IN) => no,
            // LB23, LB23a, LB24: letters, numbers, prefixes and postfixes.
            (LineBreakClass.AL, LineBreakClass.NU) or (LineBreakClass.NU, LineBreakClass.AL) => no,
            (LineBreakClass.PR, LineBreakClass.ID) or (LineBreakClass.ID, LineBreakClass.PO) => no,
            (LineBreakClass.PR or LineBreakClass.PO, LineBreakClass.AL) or (LineBreakClass.AL, LineBreakClass.PR or LineBreakClass.PO) => no,
            // LB25: numbers, with one character of look-ahead after a prefix.
            (_, LineBreakClass.NU) when context.InNumber => no,
            (_, LineBreakClass.PO or LineBreakClass.PR) when context.InNumber || context.AfterNumberClose => no,
            (LineBreakClass.PR or LineBreakClass.PO or LineBreakClass.OP or LineBreakClass.HY, LineBreakClass.NU) => no,
            (LineBreakClass.IS, LineBreakClass.NU) => no,
            (LineBreakClass.PR or LineBreakClass.PO, LineBreakClass.OP or LineBreakClass.HY) when context.Next == LineBreakClass.NU => no,
            // LB28, LB29: letters, and an infix separator before letters.
            (LineBreakClass.AL, LineBreakClass.AL) or (LineBreakClass.IS, LineBreakClass.AL) => no,
            // LB30: letters or numbers and parentheses.
            (LineBreakClass.AL or LineBreakClass.NU, LineBreakClass.OP) when !context.CurrentIsWide => no,
            (LineBreakClass.CP, LineBreakClass.AL or LineBreakClass.NU) => no,
            // LB31: break everywhere else (between ideographs, after hyphens before letters, ...).
            _ => allowed,
        };
    }

    /// <summary>East Asian Width wide, fullwidth or halfwidth, as far as LB30 needs it: CJK and fullwidth punctuation.</summary>
    private static bool IsEastAsianWide(int c) => c is 0x2329 or 0x232A or (>= 0x2E80 and <= 0xA4CF) or (>= 0xFE10 and <= 0xFE6F) or (>= 0xFF00 and <= 0xFFEF);

    /// <summary>The line break class of a code point, for the common classes; everything else is alphabetic.</summary>
    internal static LineBreakClass Classify(int c) => c switch
    {
        0x0A => LineBreakClass.LF,
        0x201A or 0x201E => LineBreakClass.OP,
        0x0D => LineBreakClass.CR,
        0x0B or 0x0C or 0x2028 or 0x2029 => LineBreakClass.BK,
        0x85 => LineBreakClass.NL,
        0x20 => LineBreakClass.SP,
        0x09 => LineBreakClass.BA,
        0x200B => LineBreakClass.ZW,
        0x200D => LineBreakClass.ZWJ,
        0x2060 or 0xFEFF => LineBreakClass.WJ,
        0xA0 or 0x202F or 0x2007 or 0x2011 or 0x0F0C or 0x16FE4 => LineBreakClass.GL,
        0x2D => LineBreakClass.HY,
        0xAD or 0x2010 or 0x2012 or 0x2013 or 0x058A or 0x1680 or (>= 0x2000 and <= 0x2006) or (>= 0x2008 and <= 0x200A) or 0x205F
            or 0x2027 or 0x007C or 0x05BE or 0x3000 => LineBreakClass.BA,
        0xB4 or 0x2C8 or 0x2CC or 0x2DF or 0x1806 => LineBreakClass.BB,
        0x2014 => LineBreakClass.B2,
        0x2024 or 0x2025 or 0x2026 or 0xFE19 => LineBreakClass.IN,
        0x21 or 0x3F or 0xFE15 or 0xFE16 or 0xFE56 or 0xFE57 or 0xFF01 or 0xFF1F => LineBreakClass.EX,
        0x2C or 0x2E or 0x3A or 0x3B or 0x037E or 0x0589 or 0x060C or 0x2044 or 0xFE10 or 0xFE13 or 0xFE14 => LineBreakClass.IS,
        0x2F => LineBreakClass.SY,
        0x22 or 0x27 or 0xAB or 0xBB or (>= 0x2018 and <= 0x201F) or 0x2039 or 0x203A or 0x275B or 0x275C or 0x275D or 0x275E
            => LineBreakClass.QU,
        0x28 or 0x5B or 0x7B or 0xA1 or 0xBF or 0x2045 or 0x207D or 0x208D or 0x2329 or 0x3008 or 0x300A or 0x300C or 0x300E
            or 0x3010 or 0x3014 or 0x3016 or 0x3018 or 0x301A or 0x301D or 0xFF08 or 0xFF3B or 0xFF5B or 0xFF5F or 0xFF62
            => LineBreakClass.OP,
        0x29 or 0x5D => LineBreakClass.CP,
        0x7D or 0x2046 or 0x207E or 0x208E or 0x232A or 0x3001 or 0x3002 or 0x3009 or 0x300B or 0x300D or 0x300F or 0x3011
            or 0x3015 or 0x3017 or 0x3019 or 0x301B or 0x301E or 0x301F or 0xFF09 or 0xFF0C or 0xFF0E or 0xFF3D or 0xFF5D
            or 0xFF60 or 0xFF61 or 0xFF63 or 0xFF64 => LineBreakClass.CL,
        0x24 or 0x2B or 0x5C or 0xA3 or 0xA4 or 0xA5 or 0xB1 or 0x20AC or (>= 0x20A0 and <= 0x20A6) or (>= 0x20A8 and <= 0x20B5)
            or 0x2116 or 0x2212 or 0x2213 or 0xFE69 => LineBreakClass.PR,
        0x25 or 0xA2 or 0xB0 or 0x2030 or 0x2031 or (>= 0x2032 and <= 0x2037) or 0x2103 or 0x2109 or 0x20A7 or 0xFF05
            or 0xFFE0 or 0xFE6A => LineBreakClass.PO,
        >= 0x30 and <= 0x39 => LineBreakClass.NU,
        // Small kana, iteration marks and the prolonged sound mark: non-starters (CJ resolved to NS, strict breaking).
        0x3005 or 0x303B or 0x309B or 0x309C or 0x309D or 0x309E or 0x30A0 or 0x30FB or 0x30FC or 0x30FD or 0x30FE
            or 0x3041 or 0x3043 or 0x3045 or 0x3047 or 0x3049 or 0x3063 or 0x3083 or 0x3085 or 0x3087 or 0x308E or 0x3095
            or 0x3096 or 0x30A1 or 0x30A3 or 0x30A5 or 0x30A7 or 0x30A9 or 0x30C3 or 0x30E3 or 0x30E5 or 0x30E7 or 0x30EE
            or 0x30F5 or 0x30F6 or (>= 0x31F0 and <= 0x31FF) or 0x301C or 0xFF1A or 0xFF1B or 0x17D6 or 0x203C or 0x203D
            or (>= 0x2047 and <= 0x2049) => LineBreakClass.NS,
        // Ideographs, kana, Hangul syllables, CJK symbols and fullwidth forms, emoji: break before and after each.
        0x231A or 0x231B or 0x1B5C or (>= 0x2E80 and <= 0x2FFF) or (>= 0x3003 and <= 0x3004) or (>= 0x3006 and <= 0x3007) or (>= 0x3012 and <= 0x3013)
            or (>= 0x3020 and <= 0x3029) or (>= 0x3030 and <= 0x303A) or (>= 0x303C and <= 0x303F) or (>= 0x3040 and <= 0x30FF)
            or (>= 0x3100 and <= 0x31EF) or (>= 0x3200 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xA000 and <= 0xA4CF)
            or (>= 0xAC00 and <= 0xD7A3) or (>= 0xF900 and <= 0xFAFF) or (>= 0xFE30 and <= 0xFE4F) or (>= 0xFF00 and <= 0xFF5F)
            or (>= 0xFFE0 and <= 0xFFE6) or (>= 0x1F000 and <= 0x1FAFF) or (>= 0x20000 and <= 0x3FFFD) => LineBreakClass.ID,
        _ => CharUnicodeInfo.GetUnicodeCategory(c) switch
        {
            UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark => LineBreakClass.CM,
            UnicodeCategory.Control or UnicodeCategory.Format => LineBreakClass.CM,
            _ => LineBreakClass.AL,
        },
    };
}

/// <summary>The UAX #14 line break classes this implementation tells apart.</summary>
internal enum LineBreakClass : byte
{
    AL, BK, CR, LF, NL, SP, ZW, ZWJ, WJ, GL, BA, BB, B2, HY, IN, EX, IS, SY, QU, OP, CL, CP, PR, PO, NU, NS, ID, CM,
}
