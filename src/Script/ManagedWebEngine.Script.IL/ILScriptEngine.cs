using System.Collections.Concurrent;
using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The own JavaScript engine (walking skeleton): compiles the own parser's AST to IL and runs it in realms without a
/// document. Compiled scripts are shared by the realms of one engine (keyed by their text), so a harness that every
/// realm runs is compiled once.
/// </summary>
public sealed class ILScriptEngine : IScriptEngine
{
    private const int CacheLimit = 256;
    private readonly ConcurrentDictionary<string, Parser.Program> _parsed = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Parser.Program, Lazy<FunctionCode>> _compiled = new();

    public IScriptRealm CreateRealm(ScriptRealmOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Realm(this, options);
    }

    internal ParseResult Parse(string text)
    {
        if (_parsed.TryGetValue(text, out var cached))
        {
            return new ParseResult(cached, null);
        }

        var result = JavaScriptParser.ParseScript(text);
        if (result.Program is { } program && _parsed.Count < CacheLimit)
        {
            _parsed.TryAdd(text, program);
        }

        return result;
    }

    internal FunctionCode Compile(Parser.Program program, string source)
    {
        if (!_parsed.Values.Contains(program))
        {
            return Compiler.CompileProgram(program, source);
        }

        return _compiled.GetOrAdd(program, p => new Lazy<FunctionCode>(() => Compiler.CompileProgram(p, source))).Value;
    }
}
