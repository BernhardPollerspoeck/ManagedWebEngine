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
    private const int EvalCacheLimit = 64;
    private readonly Dictionary<(bool Strict, string Text), LinkedListNode<((bool Strict, string Text) Key, EvalCode Code, bool DeclaresArguments)>> _evalCache = [];
    private readonly LinkedList<((bool Strict, string Text) Key, EvalCode Code, bool DeclaresArguments)> _evalOrder = new();
    private readonly ConcurrentDictionary<string, Parser.Program> _parsed = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Parser.Program, Lazy<FunctionCode>> _compiled = new();

    /// <summary>
    /// The global names, with their attributes, that each binding group installed on first access adds (#1623), learned from
    /// the first realm of this engine that installed the group: by group and kind of realm.
    /// </summary>
    internal ConcurrentDictionary<string, (string Name, PropertyFlags Flags)[]> LazyGroups { get; } = new(StringComparer.Ordinal);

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

        var result = CompileTime.Measure(() => JavaScriptParser.ParseScript(text));
        if (result.Program is { } program && _parsed.Count < CacheLimit)
        {
            _parsed.TryAdd(text, program);
        }

        return result;
    }

    /// <summary>
    /// Compiles eval code, or returns null with the SyntaxError's message. Eval texts do not go into the script cache: a
    /// small LRU of compiled eval code (keyed by text and strictness; eval code resolves its free names at run time, so
    /// the code does not depend on the caller) keeps the texts a page evaluates again and again.
    /// </summary>
    internal EvalCode? CompileEval(string text, bool strict, out bool declaresArguments, out string? syntaxError)
    {
        syntaxError = null;
        declaresArguments = false;
        var key = (strict, text);
        lock (_evalOrder)
        {
            if (_evalCache.TryGetValue(key, out var node))
            {
                _evalOrder.Remove(node);
                _evalOrder.AddFirst(node);
                declaresArguments = node.Value.DeclaresArguments;
                return node.Value.Code;
            }
        }

        var parsed = CompileTime.Measure(() => JavaScriptParser.ParseScript(text, new ParserOptions { Strict = strict }));
        if (parsed.Error is { } error)
        {
            syntaxError = error.Message;
            return null;
        }

        var code = CompileTime.Measure(() => Compiler.CompileEval(parsed.Program!, text));
        declaresArguments = !parsed.Program!.Strict && parsed.Program.Scope.VarNames.Contains("arguments");
        lock (_evalOrder)
        {
            if (!_evalCache.ContainsKey(key))
            {
                _evalCache[key] = _evalOrder.AddFirst((key, code, declaresArguments));
                if (_evalOrder.Count > EvalCacheLimit)
                {
                    _evalCache.Remove(_evalOrder.Last!.Value.Key);
                    _evalOrder.RemoveLast();
                }
            }
        }

        return code;
    }

    internal FunctionCode Compile(Parser.Program program, string text)
    {
        if (!_parsed.Values.Contains(program))
        {
            return CompileTime.Measure(() => Compiler.CompileProgram(program, text));
        }

        return _compiled.GetOrAdd(program, p => new Lazy<FunctionCode>(() => CompileTime.Measure(() => Compiler.CompileProgram(p, text)))).Value;
    }
}
