using System.Text;

namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>
/// The shader source restrictions WebGL 1.0 puts on GLSL ES 1.00 before the driver sees a shader (WebGL 1.0, section 6
/// and GLSL ES 1.00, sections 3.1, 3.7 and 3.8): only the GLSL ES character set outside comments, identifiers of at most
/// 256 characters, no identifier starting with "webgl_" or "_webgl_" or containing "__", no reserved word as an identifier,
/// and only the extensions the context enabled. The log is worded like ANGLE's, which Chrome shows.
/// </summary>
internal static class GlslValidator
{
    public const int MaxIdentifierLength = 256;

    private static readonly HashSet<string> Reserved =
    [
        "asm", "class", "union", "enum", "typedef", "template", "this", "packed", "goto", "switch", "default", "inline",
        "noinline", "volatile", "public", "static", "extern", "external", "interface", "flat", "long", "short", "double",
        "half", "fixed", "unsigned", "superp", "input", "output", "hvec2", "hvec3", "hvec4", "dvec2", "dvec3", "dvec4", "fvec2",
        "fvec3", "fvec4", "sampler1D", "sampler3D", "sampler1DShadow", "sampler2DShadow", "sampler2DRect", "sampler3DRect",
        "sampler2DRectShadow", "sizeof", "cast", "namespace", "using",
    ];

    // The extensions a shader may name, by the WebGL extension that enables them.
    private static readonly Dictionary<string, string> ShaderExtensions = new(StringComparer.Ordinal)
    {
        ["GL_OES_standard_derivatives"] = "OES_standard_derivatives",
    };

    // GLSL ES 3.00's reserved words (section 3.8): the 1.00 list without its new keywords, with the words 3.00 reserves.
    private static readonly HashSet<string> Reserved300 =
    [
        "attribute", "varying", "coherent", "volatile", "restrict", "readonly", "writeonly", "resource", "atomic_uint", "noperspective",
        "patch", "sample", "subroutine", "common", "partition", "active", "asm", "class", "union", "enum", "typedef", "template", "this",
        "goto", "inline", "noinline", "public", "static", "extern", "external", "interface", "long", "short", "double", "half", "fixed",
        "unsigned", "superp", "input", "output", "hvec2", "hvec3", "hvec4", "dvec2", "dvec3", "dvec4", "fvec2", "fvec3", "fvec4",
        "sampler3DRect", "filter", "image1D", "image2D", "image3D", "imageCube", "iimage1D", "iimage2D", "iimage3D", "iimageCube",
        "uimage1D", "uimage2D", "uimage3D", "uimageCube", "image1DArray", "image2DArray", "iimage1DArray", "iimage2DArray",
        "uimage1DArray", "uimage2DArray", "imageBuffer", "iimageBuffer", "uimageBuffer", "sampler1D", "sampler1DShadow",
        "sampler1DArray", "sampler1DArrayShadow", "isampler1D", "isampler1DArray", "usampler1D", "usampler1DArray", "sampler2DRect",
        "sampler2DRectShadow", "isampler2DRect", "usampler2DRect", "samplerBuffer", "isamplerBuffer", "usamplerBuffer", "sampler2DMS",
        "isampler2DMS", "usampler2DMS", "sampler2DMSArray", "isampler2DMSArray", "usampler2DMSArray", "sizeof", "cast", "namespace", "using",
    ];

    /// <summary>
    /// Null if the source is valid; otherwise the compile log. A source starting with <c>#version 300 es</c> is GLSL ES 3.00,
    /// which only a WebGL 2 context takes (WebGL 2.0, section 4.3); it has its own reserved words and no WebGL 1 extensions.
    /// </summary>
    public static string? Validate(string source, IReadOnlySet<string> enabledExtensions, bool webgl2 = false)
    {
        var log = new StringBuilder();
        var code = StripComments(source, log);
        if (log.Length > 0)
        {
            return log.ToString();
        }

        var es300 = IsVersion300(code);
        if (es300 && !webgl2)
        {
            return "ERROR: 0:1: '300' : client/version number not supported\n";
        }

        var reserved = es300 ? Reserved300 : Reserved;
        if (es300)
        {
            enabledExtensions = new HashSet<string>();
        }

        var line = 1;
        for (var i = 0; i < code.Length;)
        {
            var c = code[i];
            if (c == '\n')
            {
                line++;
                i++;
                continue;
            }

            if (c == '#')
            {
                var end = code.IndexOf('\n', i);
                var directive = code[i..(end < 0 ? code.Length : end)];
                CheckDirective(directive, line, enabledExtensions, log, reserved);
                i += directive.Length;
                continue;
            }

            if (char.IsAsciiLetter(c) || c == '_')
            {
                var start = i;
                while (i < code.Length && (char.IsAsciiLetterOrDigit(code[i]) || code[i] == '_'))
                {
                    i++;
                }

                CheckIdentifier(code[start..i], line, log, reserved);
                continue;
            }

            if (char.IsAsciiDigit(c))
            {
                while (i < code.Length && (char.IsAsciiLetterOrDigit(code[i]) || code[i] == '.'))
                {
                    i++;
                }

                continue;
            }

            i++;
        }

        return log.Length == 0 ? null : log.ToString();
    }

    // The first line that is not blank is "#version 300 es".
    private static bool IsVersion300(string code)
    {
        var first = code.TrimStart().Split('\n', 2)[0].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return first is ["#version", "300", "es", ..] or ["#", "version", "300", "es", ..];
    }

    private static void CheckIdentifier(string identifier, int line, StringBuilder log, HashSet<string> reserved)
    {
        if (identifier.Length > MaxIdentifierLength)
        {
            log.Append($"ERROR: 0:{line}: '{identifier}' : Identifier name is too long\n");
        }
        else if (identifier.StartsWith("webgl_", StringComparison.Ordinal) || identifier.StartsWith("_webgl_", StringComparison.Ordinal))
        {
            log.Append($"ERROR: 0:{line}: '{identifier}' : identifiers starting with \"webgl_\" or \"_webgl_\" are reserved\n");
        }
        else if (identifier.Contains("__", StringComparison.Ordinal))
        {
            log.Append($"ERROR: 0:{line}: '{identifier}' : identifiers containing two consecutive underscores (__) are reserved as possible future keywords\n");
        }
        else if (reserved.Contains(identifier))
        {
            log.Append($"ERROR: 0:{line}: '{identifier}' : Illegal use of reserved word\n");
        }
    }

    private static void CheckDirective(string directive, int line, IReadOnlySet<string> enabled, StringBuilder log, HashSet<string> reserved)
    {
        var parts = directive.TrimStart('#').Split([' ', '\t', ':'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 && parts[0] == "extension" && parts[1] != "all")
        {
            var behaviour = parts[2];
            var known = ShaderExtensions.TryGetValue(parts[1], out var webGlName) && enabled.Contains(webGlName);
            if (!known && behaviour is "require" or "enable")
            {
                log.Append($"ERROR: 0:{line}: '{parts[1]}' : extension is not supported\n");
            }
        }
        else if (parts.Length >= 2 && parts[0] == "define")
        {
            var name = new string([.. parts[1].TakeWhile(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_')]);
            if (name.Length > 0)
            {
                CheckIdentifier(name, line, log, reserved);
            }
        }
    }

    // Comments become spaces (newlines stay, so line numbers hold); characters outside the GLSL ES character set are an
    // error outside comments (GLSL ES 1.00, section 3.1; WebGL 1.0, section 6.20).
    private static string StripComments(string source, StringBuilder log)
    {
        var result = new StringBuilder(source.Length);
        var line = 1;
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n')
                {
                    i++;
                }

                i--;
                result.Append(' ');
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                var stop = end < 0 ? source.Length : end + 2;
                for (var j = i; j < stop; j++)
                {
                    if (source[j] == '\n')
                    {
                        result.Append('\n');
                        line++;
                    }
                }

                result.Append(' ');
                i = stop - 1;
                continue;
            }

            if (c == '\n')
            {
                line++;
            }
            else if (!IsSourceCharacter(c))
            {
                log.Append($"ERROR: 0:{line}: '{(c < 32 ? "\\u" + ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture) : c.ToString())}' : invalid character\n");
                return "";
            }

            result.Append(c);
        }

        return result.ToString();
    }

    private static bool IsSourceCharacter(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is ' ' or '\t' or '\r' or '\v' or '\f' or '\n' or '_' or '.' or '+' or '-' or '/' or '*'
            or '%' or '<' or '>' or '[' or ']' or '(' or ')' or '{' or '}' or '^' or '|' or '&' or '~' or '=' or '!' or ':' or ';'
            or ',' or '?' or '#' or '\\';
}
