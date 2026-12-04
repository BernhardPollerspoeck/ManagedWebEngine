namespace ManagedWebEngine.Dom;

// Name checks and namespace handling of the DOM standard ("validate and extract").
internal static class NameValidation
{
    internal static readonly char[] AsciiWhitespace = ['\t', '\n', '\f', '\r', ' '];

    internal static void EnsureValidElementName(string name)
    {
        if (!IsValidElementLocalName(name))
        {
            throw new DomException("InvalidCharacterError", $"\"{name}\" is not a valid element name.");
        }
    }

    internal static void EnsureValidAttributeLocalName(string name)
    {
        if (!IsValidAttributeLocalName(name))
        {
            throw new DomException("InvalidCharacterError", $"\"{name}\" is not a valid name.");
        }
    }

    // "valid element local name": an ASCII alpha start followed by no whitespace, NUL, '/' or '>';
    // or a start of ':', '_' or a non-ASCII character followed by name characters.
    private static readonly string[] ReservedCustomElementNames =
    [
        "annotation-xml", "color-profile", "font-face", "font-face-src", "font-face-uri", "font-face-format",
        "font-face-name", "missing-glyph",
    ];

    // "valid custom element name" (HTML 4.13.2): a lower-case ASCII letter, then PCENChars with at least one '-', no ASCII
    // upper alpha, and not one of the reserved names of SVG and MathML.
    internal static bool IsValidCustomElementName(string name)
    {
        if (name.Length == 0 || name[0] is < 'a' or > 'z' || !name.Contains('-') || Array.IndexOf(ReservedCustomElementNames, name) >= 0)
        {
            return false;
        }

        for (var i = 0; i < name.Length; i++)
        {
            int c = name[i];
            if (char.IsHighSurrogate(name[i]) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]))
            {
                c = char.ConvertToUtf32(name[i], name[i + 1]);
                i++;
            }

            var pcen = c is '-' or '.' or '_' or 0xB7 || (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z')
                || (c >= 0xC0 && c <= 0xD6) || (c >= 0xD8 && c <= 0xF6) || (c >= 0xF8 && c <= 0x37D)
                || (c >= 0x37F && c <= 0x1FFF) || (c >= 0x200C && c <= 0x200D) || (c >= 0x203F && c <= 0x2040)
                || (c >= 0x2070 && c <= 0x218F) || (c >= 0x2C00 && c <= 0x2FEF) || (c >= 0x3001 && c <= 0xD7FF)
                || (c >= 0xF900 && c <= 0xFDCF) || (c >= 0xFDF0 && c <= 0xFFFD) || (c >= 0x10000 && c <= 0xEFFFF);
            if (!pcen)
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsValidElementLocalName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        var first = name[0];
        if (char.IsAsciiLetter(first))
        {
            foreach (var c in name)
            {
                if (IsAsciiWhitespace(c) || c is '\0' or '/' or '>')
                {
                    return false;
                }
            }

            return true;
        }

        if (first is not (':' or '_') && first < 0x80)
        {
            return false;
        }

        foreach (var c in name)
        {
            if (c < 0x80 && !(char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or ':' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    // "valid attribute local name": non-empty, no ASCII whitespace, NUL, '/', '>' or '='.
    internal static bool IsValidAttributeLocalName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        foreach (var c in name)
        {
            if (IsAsciiWhitespace(c) || c is '\0' or '/' or '>' or '=')
            {
                return false;
            }
        }

        return true;
    }

    // "validate and extract".
    internal static (string? NamespaceUri, string? Prefix, string LocalName) ValidateAndExtract(
        string? namespaceUri, string qualifiedName, bool isElement)
    {
        var ns = string.IsNullOrEmpty(namespaceUri) ? null : namespaceUri;
        string? prefix = null;
        var localName = qualifiedName;
        var colon = qualifiedName.IndexOf(':');
        if (colon >= 0)
        {
            prefix = qualifiedName[..colon];
            localName = qualifiedName[(colon + 1)..];
            if (prefix.Length == 0 || !IsValidAttributeLocalName(prefix) || prefix.Contains(':'))
            {
                throw new DomException("InvalidCharacterError", $"\"{qualifiedName}\" has an invalid prefix.");
            }
        }

        var validLocal = isElement ? IsValidElementLocalName(localName) : IsValidAttributeLocalName(localName);
        if (!validLocal)
        {
            throw new DomException("InvalidCharacterError", $"\"{qualifiedName}\" is not a valid name.");
        }

        if (prefix is not null && ns is null)
        {
            throw new DomException("NamespaceError", "A prefixed name needs a namespace.");
        }

        if (prefix == "xml" && ns != Namespaces.Xml)
        {
            throw new DomException("NamespaceError", "The prefix xml needs the XML namespace.");
        }

        if ((qualifiedName == "xmlns" || prefix == "xmlns") != (ns == Namespaces.Xmlns))
        {
            throw new DomException("NamespaceError", "xmlns and the XMLNS namespace belong together.");
        }

        return (ns, prefix, DomNames.Intern(localName));
    }

    internal static bool IsAsciiWhitespace(char c) => c is '\t' or '\n' or '\f' or '\r' or ' ';

    internal static string ToAsciiLowerCase(string value)
    {
        foreach (var c in value)
        {
            if (char.IsAsciiLetterUpper(c))
            {
                return string.Create(value.Length, value, static (span, source) =>
                {
                    for (var i = 0; i < source.Length; i++)
                    {
                        span[i] = char.IsAsciiLetterUpper(source[i]) ? (char)(source[i] | 0x20) : source[i];
                    }
                });
            }
        }

        return value;
    }

    internal static string ToAsciiUpperCase(string value)
    {
        foreach (var c in value)
        {
            if (char.IsAsciiLetterLower(c))
            {
                return string.Create(value.Length, value, static (span, source) =>
                {
                    for (var i = 0; i < source.Length; i++)
                    {
                        span[i] = char.IsAsciiLetterLower(source[i]) ? (char)(source[i] & ~0x20) : source[i];
                    }
                });
            }
        }

        return value;
    }
}
