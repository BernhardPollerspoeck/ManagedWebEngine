namespace ManagedWebEngine.Script.Parser;

/// <summary>How a source is parsed.</summary>
public sealed record ParserOptions
{
    /// <summary>The code is strict from the start (e.g. a strict direct eval); modules are always strict.</summary>
    public bool Strict { get; init; }

    /// <summary>Annex B HTML-like comments (<c>&lt;!--</c>, <c>--&gt;</c>); only ever for classic scripts.</summary>
    public bool HtmlComments { get; init; } = true;
}

/// <summary>A syntax error: the message (Chrome's wording) and where it is.</summary>
public sealed record SyntaxError(string Message, SourcePosition Position)
{
    public override string ToString() => $"SyntaxError: {Message} ({Position.Line}:{Position.Column})";
}

/// <summary>The result of a parse: the program, or the first syntax error.</summary>
public sealed record ParseResult(Program? Program, SyntaxError? Error)
{
    public bool Success => Program is not null;
}

/// <summary>
/// The own JavaScript parser (ECMAScript 2025): source text in, an AST with positions out. Thread-safe: every call has
/// its own state. A source nested deeper than the thread's stack allows ends with the SyntaxError
/// "Maximum call stack size exceeded", never with a stack overflow.
/// </summary>
public static class JavaScriptParser
{
    public static ParseResult ParseScript(string source, ParserOptions? options = null) =>
        Parse(source, module: false, options ?? new ParserOptions());

    public static ParseResult ParseModule(string source, ParserOptions? options = null) =>
        Parse(source, module: true, options ?? new ParserOptions());

    /// <summary>
    /// The early errors of a regular expression pattern (22.2.1), as for a literal: null when the pattern is valid, else
    /// V8's message. For <c>new RegExp(pattern, flags)</c> in the own engine.
    /// </summary>
    public static string? ValidateRegExp(string pattern, bool unicode, bool unicodeSets)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var backslashes = pattern.Length - pattern.TrimEnd('\\').Length;
        return backslashes % 2 == 1 ? "\\ at end of pattern" : RegExpValidator.Validate(pattern, unicode, unicodeSets);
    }

    private static ParseResult Parse(string source, bool module, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        var parser = new Parser(source, module, options.Strict || module, options.HtmlComments && !module);
        try
        {
            return new ParseResult(parser.ParseTopLevel(), null);
        }
        catch (ParseException exception)
        {
            return new ParseResult(null, new SyntaxError(exception.Message, exception.Position));
        }
    }
}

internal sealed class ParseException(string message, SourcePosition position) : Exception(message)
{
    public SourcePosition Position { get; } = position;
}
