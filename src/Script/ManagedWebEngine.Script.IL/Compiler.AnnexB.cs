using ManagedWebEngine.Script.Parser;
using E = System.Linq.Expressions.Expression;
using JsExpression = ManagedWebEngine.Script.Parser.Expression;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The Annex B rules of sloppy code the compiler applies: a function declared in a block is also a var of the enclosing
/// function (or a global), assigned when its declaration is reached (B.3.2.1, B.3.2.2); the mapped arguments object.
/// </summary>
internal sealed partial class Compiler
{
    /// <summary>The block-level function names that also get a var binding; null in strict code and eval code.</summary>
    private HashSet<string>? _annexB;

    /// <summary>The scope of those var bindings; the global object when <see cref="_annexBGlobal"/>.</summary>
    private CompileScope? _varScope;

    private bool _annexBGlobal;

    /// <summary>The slot of each parameter for the mapped arguments object; a duplicated name maps only its last position.</summary>
    private static int[] ParameterSlots(CompileScope scope, List<(string Name, JsExpression? Default)> parameters)
    {
        var slots = new int[parameters.Count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = parameters.Count - 1; i >= 0; i--)
        {
            slots[i] = seen.Add(parameters[i].Name) ? scope.Names[parameters[i].Name].Index : -1;
        }

        return slots;
    }

    /// <summary>A sloppy function: the var bindings of its block-level functions, unless a parameter or a let of its body has the name.</summary>
    private void DeclareAnnexBFunctions(CompileScope scope, IReadOnlyList<Statement> body, IEnumerable<string> parameterNames)
    {
        var parameters = parameterNames.ToHashSet(StringComparer.Ordinal);
        _annexB = [];
        _varScope = scope;
        foreach (var name in BlockFunctionNames(body, nested: false))
        {
            if (parameters.Contains(name) || scope.Names.TryGetValue(name, out var existing) && existing.Lexical)
            {
                continue;
            }

            scope.Add(name, false, false);
            _annexB.Add(name);
        }
    }

    /// <summary>A sloppy script: its block-level functions become globals (when no global let has the name).</summary>
    private E DeclareAnnexBGlobals(CompileScope scope, Parser.Program program)
    {
        var lexical = program.Scope.LexicalNames.ToHashSet(StringComparer.Ordinal);
        _annexB = BlockFunctionNames(program.Body, nested: false).Where(name => !lexical.Contains(name)).ToHashSet(StringComparer.Ordinal);
        _varScope = scope;
        _annexBGlobal = true;
        return E.Call(Rt(nameof(Runtime.DeclareAnnexBGlobals)), E.Constant(_annexB.ToArray()));
    }

    /// <summary>Reaching a block-level function declaration: its var binding gets the block's function.</summary>
    private E? AnnexBAssignment(Statement statement)
    {
        if (statement is not FunctionDeclaration { Id: { } id } || _annexB is null || !_annexB.Contains(id.Name) || _scope == _varScope)
        {
            return null;
        }

        var value = ReadName(id.Name);
        return _annexBGlobal
            ? E.Block(typeof(void), E.Call(Rt(nameof(Runtime.AnnexBSetGlobal)), E.Constant(id.Name), value))
            : E.Block(typeof(void), Assign(_varScope!, id.Name, value));
    }

    private static IEnumerable<string> BlockFunctionNames(IEnumerable<Statement?> statements, bool nested)
    {
        foreach (var statement in statements)
        {
            var inner = statement switch
            {
                FunctionDeclaration { Id: { } id, Generator: false, Async: false } when nested => [id.Name],
                BlockStatement block => BlockFunctionNames(block.Body, true),
                IfStatement branch => BlockFunctionNames([branch.Consequent, branch.Alternate], true),
                LabeledStatement labeled => BlockFunctionNames([labeled.Body], nested),
                WhileStatement loop => BlockFunctionNames([loop.Body], true),
                DoWhileStatement loop => BlockFunctionNames([loop.Body], true),
                ForStatement loop => BlockFunctionNames([loop.Body], true),
                ForInStatement loop => BlockFunctionNames([loop.Body], true),
                ForOfStatement loop => BlockFunctionNames([loop.Body], true),
                WithStatement with => BlockFunctionNames([with.Body], true),
                TryStatement attempt => BlockFunctionNames([attempt.Block, attempt.Handler?.Body, attempt.Finalizer], true),
                SwitchStatement choice => BlockFunctionNames(choice.Cases.SelectMany(c => c.Consequent), true),
                _ => [],
            };
            foreach (var name in inner)
            {
                yield return name;
            }
        }
    }
}
