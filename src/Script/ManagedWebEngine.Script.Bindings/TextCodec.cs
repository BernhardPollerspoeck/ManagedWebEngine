using System.Text;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The text encodings of TextEncoder, TextDecoder and their streams (Encoding standard), shared by both script engines
/// (contracts.md 9.102, #1492): the encodings by their labels, the USVString conversion, UTF-8 encoding and decoding with or
/// without the byte order mark, at once and across chunks.
/// </summary>
public static class TextCodec
{
    /// <summary>The encodings TextDecoder knows, by their labels (Encoding standard); null for any other label.</summary>
    public static string? EncodingName(string label) => label.Trim().ToLowerInvariant() switch
    {
        "utf-8" or "utf8" or "unicode-1-1-utf-8" or "unicode11utf8" or "unicode20utf8" or "x-unicode20utf8" => "utf-8",
        "utf-16le" or "utf-16" or "ucs-2" or "unicode" or "csunicode" or "iso-10646-ucs-2" or "unicodefeff" => "utf-16le",
        "utf-16be" or "unicodefffe" => "utf-16be",
        "windows-1252" or "latin1" or "iso-8859-1" or "ascii" or "us-ascii" or "cp1252" or "l1" or "iso8859-1" or "x-cp1252" => "windows-1252",
        _ => null,
    };

    /// <summary>A string with lone surrogates replaced by U+FFFD (USVString conversion).</summary>
    public static string ToUsvString(string text)
    {
        StringBuilder? builder = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var valid = !char.IsSurrogate(c) || (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]));
            if (!valid)
            {
                builder ??= new StringBuilder(text, 0, i, text.Length);
                builder.Append('�');
                continue;
            }

            builder?.Append(c);
            if (char.IsHighSurrogate(c))
            {
                i++;
                builder?.Append(text[i]);
            }
        }

        return builder?.ToString() ?? text;
    }

    /// <summary>TextEncoder's encode: the UTF-8 bytes of the text, lone surrogates as U+FFFD.</summary>
    public static byte[] Utf8Encode(string text) => Encoding.UTF8.GetBytes(ToUsvString(text));

    /// <summary>
    /// TextDecoder's decode of one buffer in an encoding of <see cref="EncodingName"/>: the text, the byte order mark taken off
    /// unless <paramref name="ignoreBom"/>; null for invalid data when <paramref name="fatal"/> (the binding's TypeError).
    /// </summary>
    public static string? Decode(byte[] bytes, string encodingName, bool fatal, bool ignoreBom)
    {
        var preamble = Preamble(encodingName);
        var start = !ignoreBom && preamble.Length > 0 && bytes.AsSpan().StartsWith(preamble) ? preamble.Length : 0;
        try
        {
            return EncodingOf(encodingName, fatal).GetString(bytes, start, bytes.Length - start);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static Encoding EncodingOf(string name, bool fatal) => name switch
    {
        "utf-16le" => new UnicodeEncoding(false, false, fatal),
        "utf-16be" => new UnicodeEncoding(true, false, fatal),
        "windows-1252" => Encoding.Latin1,
        _ => new UTF8Encoding(false, fatal),
    };

    private static byte[] Preamble(string name) => name switch
    {
        "utf-16le" => [0xFF, 0xFE],
        "utf-16be" => [0xFE, 0xFF],
        "windows-1252" => [],
        _ => [0xEF, 0xBB, 0xBF],
    };

    /// <summary>
    /// The streaming decoder of TextDecoderStream: keeps the bytes of a character split between chunks and takes the byte
    /// order mark off once, when the first bytes show whether they start with it.
    /// </summary>
    public sealed class StreamDecoder(string encodingName, bool fatal, bool ignoreBom)
    {
        private readonly byte[] _preamble = Preamble(encodingName);
        private readonly Decoder _decoder = EncodingOf(encodingName, fatal).GetDecoder();
        private readonly List<byte> _head = [];
        private bool _bomChecked = ignoreBom || Preamble(encodingName).Length == 0;

        /// <summary>The text of the chunk (and the bytes kept from before); null for invalid data when fatal.</summary>
        public string? Decode(byte[] bytes, bool flush)
        {
            if (!_bomChecked)
            {
                _head.AddRange(bytes);
                if (_head.Count < _preamble.Length && !flush && _preamble.AsSpan(0, _head.Count).SequenceEqual(_head.ToArray()))
                {
                    return string.Empty;
                }

                bytes = [.. _head];
                if (bytes.AsSpan().StartsWith(_preamble))
                {
                    bytes = bytes[_preamble.Length..];
                }

                _bomChecked = true;
            }

            try
            {
                var chars = new char[_decoder.GetCharCount(bytes, 0, bytes.Length, flush)];
                var count = _decoder.GetChars(bytes, 0, bytes.Length, chars, 0, flush);
                return new string(chars, 0, count);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }
    }
}
