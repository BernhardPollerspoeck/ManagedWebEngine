using System.Linq.Expressions;
using ManagedWebEngine.Script.Parser;
using E = System.Linq.Expressions.Expression;
using JsExpression = ManagedWebEngine.Script.Parser.Expression;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The compiled code of a module (#1416): called with <c>[env]</c> it runs the module's statements, with <c>[env, true]</c>
/// it only instantiates the hoisted function declarations (InitializeEnvironment), so a cycle can call them before the
/// module ran. A module with top-level await has its statements as a resumable state machine instead.
/// </summary>
internal sealed record ModuleCode(FunctionCode? Sync, ResumableCode? Async);

internal sealed partial class Compiler
{
    /// <summary>The local name of an anonymous <c>export default</c> value.</summary>
    public const string DefaultBinding = "*default*";

    /// <summary>
    /// Compiles a module: its scope holds its vars, functions, lexical declarations and its imports (lexical constants
    /// whose slot holds an <see cref="ImportBinding"/> or the namespace object), and <c>*default*</c>.
    /// </summary>
    public static ModuleCode CompileModule(Parser.Program program, string source, ModuleRecord module, out CompileScope scope,
        DebugScript? debug = null)
    {
        var fn = new FunctionContext(true);
        var global = new CompileScope(null, null);
        scope = new CompileScope(global, fn) { VarScope = true, Module = module };
        scope.Add("%this", false, false);
        foreach (var name in program.Scope.VarNames)
        {
            scope.Add(name, false, false);
        }

        foreach (var declaration in program.Scope.Declarations.Where(d => d.Lexical))
        {
            scope.Add(declaration.Name, true, declaration.Kind is DeclarationKind.Const or DeclarationKind.Import);
        }

        if (program.Body.OfType<ExportDefaultDeclaration>().FirstOrDefault() is { } exportDefault
            && exportDefault.Declaration is not (FunctionDeclaration { Id: not null } or ClassDeclaration { Id: not null }))
        {
            scope.Add(DefaultBinding, exportDefault.Declaration is not FunctionDeclaration, false);
        }

        var compiler = new Compiler(fn, scope, source) { _debug = debug };
        var env = E.Variable(typeof(Env), "moduleEnv");
        scope.EnvVar = env;
        var init = new List<E>();
        foreach (var statement in program.Body)
        {
            var function = statement switch
            {
                FunctionDeclaration f => f,
                ExportNamedDeclaration { Declaration: FunctionDeclaration f } => f,
                ExportDefaultDeclaration { Declaration: FunctionDeclaration f } => f,
                _ => null,
            };
            if (function is not null)
            {
                var name = function.Id?.Name ?? DefaultBinding;
                init.Add(compiler.Assign(scope, name, compiler.MakeFunction(function, function.Id?.Name ?? "default")));
            }
        }

        init.Add(E.Return(fn.Return, UndefinedConstant));
        var body = new List<E>
        {
            E.Assign(env, E.Convert(E.ArrayIndex(fn.Arguments, E.Constant(0)), typeof(Env))),
            E.IfThen(E.Equal(E.ArrayLength(fn.Arguments), E.Constant(2)), E.Block(init)),
        };
        E CompileStatements()
        {
            var statements = new List<E>();
            foreach (var statement in program.Body)
            {
                switch (statement)
                {
                    case ImportDeclaration or ExportAllDeclaration or ExportNamedDeclaration { Declaration: null }:
                        break;
                    case ExportNamedDeclaration { Declaration: { } declaration }:
                        statements.Add(compiler.Statement(declaration));
                        break;
                    case ExportDefaultDeclaration { Declaration: FunctionDeclaration }:
                        break;
                    case ExportDefaultDeclaration { Declaration: ClassDeclaration { Id: not null } declaration }:
                        statements.Add(compiler.Statement(declaration));
                        break;
                    case ExportDefaultDeclaration { Declaration: ClassDeclaration declaration }:
                        statements.Add(E.Block(typeof(void), compiler.WriteName(DefaultBinding,
                            compiler.Class(null, declaration.SuperClass, declaration.Body, "default", declaration), initialize: true)));
                        break;
                    case ExportDefaultDeclaration { Declaration: JsExpression value }:
                        statements.Add(E.Block(typeof(void), compiler.WriteName(DefaultBinding, compiler.NamedValue(value, "default"), initialize: true)));
                        break;
                    default:
                        statements.Add(compiler.Statement(statement));
                        break;
                }
            }

            statements.Add(E.Empty());
            return E.Block(typeof(void), statements);
        }

        // A using declaration at the module's top level: disposed when the module body ends (#1470).
        body.Add(DeclaresUsing(program.Body, out var disposesAsync) ? compiler.DisposalScope(disposesAsync, CompileStatements) : CompileStatements());
        body.Add(E.Label(fn.Return, UndefinedConstant));
        var block = E.Block(typeof(object), [env, .. fn.Locals], body);
        var parameters = new[] { fn.Callee, fn.This, fn.Arguments, fn.NewTarget };
        if (!HasAwait(block))
        {
            return new ModuleCode(E.Lambda<FunctionCode>(block, "module", parameters).Compile(), null);
        }

        var coroutine = E.Parameter(typeof(Coroutine), "coroutine");
        var machine = ResumableLowering.Lower(block, coroutine, fn.Return, parameters);
        return new ModuleCode(null, E.Lambda<ResumableCode>(machine, "module", [.. parameters, coroutine]).Compile());
    }

    /// <summary>The module whose code is being compiled (import.meta, import()), or null in a script.</summary>
    private ModuleRecord? CurrentModule()
    {
        for (var s = _scope; s is not null; s = s.Parent)
        {
            if (s.Module is { } module)
            {
                return module;
            }
        }

        return null;
    }

    private E ImportMeta() => CurrentModule() is { } module
        ? E.Call(E.Constant(module), typeof(ModuleRecord).GetMethod(nameof(ModuleRecord.GetMeta))!)
        : throw new NotSupportedSyntaxException("import.meta outside a module");

    private E DynamicImport(ImportExpression import) =>
        E.Call(Rt(nameof(Runtime.DynamicImport)), Expr(import.Source), import.Options is null ? UndefinedConstant : Expr(import.Options),
            E.Constant(CurrentModule(), typeof(ModuleRecord)), CalleeOrNull());

    /// <summary>The function whose code is compiled; null in eval code, which has no callee parameter (#1571).</summary>
    private E CalleeOrNull() => _completion is null ? _fn.Callee : E.Constant(null, typeof(ScriptFunctionObject));

    private static bool HasAwait(E body)
    {
        var finder = new AwaitSearch();
        finder.Visit(body);
        return finder.Found;
    }

    private sealed class AwaitSearch : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override E VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method == typeof(Coroutine).GetMethod(nameof(Coroutine.AwaitMarker)))
            {
                Found = true;
                return node;
            }

            return base.VisitMethodCall(node);
        }
    }
}
