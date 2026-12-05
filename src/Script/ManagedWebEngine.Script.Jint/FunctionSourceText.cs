using System.Runtime.CompilerServices;
using Acornima.Ast;
using Jint;
using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using ResolvedSpecifier = Jint.Runtime.Modules.ResolvedSpecifier;
using ModuleFactory = Jint.Runtime.Modules.ModuleFactory;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// Function.prototype.toString with the function's source text (ECMA-262, 20.2.3.5): Jint 4.6.2 answers
/// "function f() { [native code] }" for script functions too. Pages read the source text; the .NET WebAssembly runtime
/// (dotnet.runtime.js) finds its JavaScript imports by the text of emscripten's placeholder functions, so without it no
/// JSImport or JSExport of .NET reaches JavaScript (#1258). The scripts and modules of a realm are prepared here, which
/// records the source range of every function of the parsed tree; functions of other code keep Jint's answer.
/// Functions the async rewrite changed (<see cref="AsyncResumeRewriter"/>) show the rewritten text.
/// </summary>
internal static class FunctionSourceText
{
    private sealed record Source(string Text, int Start, int End)
    {
        public override string ToString() => Text.Substring(Start, End - Start);
    }

    private static readonly ConditionalWeakTable<Node, Source> Sources = new();

    /// <summary>Prepares a classic script and records the source text of its functions.</summary>
    public static Prepared<Acornima.Ast.Script> PrepareScript(string text, string? url)
    {
        var prepared = Engine.PrepareScript(text, url);
        Record(prepared.Program!, text);
        return prepared;
    }

    /// <summary>Builds a module from its source text (named by its key, as Jint's own factory does) and records its functions.</summary>
    public static global::Jint.Runtime.Modules.Module BuildModule(Engine engine, ResolvedSpecifier resolved, string text)
    {
        Prepared<Acornima.Ast.Module> prepared;
        try
        {
            prepared = Engine.PrepareModule(text, resolved.Key);
        }
        catch (Exception)
        {
            // A syntax error: Jint's own factory reports it, with the module's source, as before.
            return ModuleFactory.BuildSourceTextModule(engine, resolved, text);
        }

        Record(prepared.Program!, text);
        return ModuleFactory.BuildSourceTextModule(engine, prepared);
    }

    /// <summary>Replaces the realm's Function.prototype.toString; functions without recorded text fall back to Jint's.</summary>
    public static void Install(Engine engine)
    {
        var prototype = engine.Intrinsics.Function.Get("prototype").AsObject();
        var original = prototype.Get("toString");
        var toString = new ClrFunction(engine, "toString", (thisValue, arguments) =>
            thisValue is Function { FunctionDeclaration: Node node } && Sources.TryGetValue(node, out var source)
                ? source.ToString()
                : engine.Call(original, thisValue, arguments));
        prototype.FastSetProperty("toString", new PropertyDescriptor(toString, writable: true, enumerable: false, configurable: true));
    }

    private static void Record(Node program, string text)
    {
        // An explicit stack: minified code nests expressions deeper than the thread's stack would allow recursion.
        var pending = new Stack<Node>();
        pending.Push(program);
        while (pending.TryPop(out var node))
        {
            if (node is IFunction && node.End <= text.Length && !Sources.TryGetValue(node, out _))
            {
                Sources.AddOrUpdate(node, new Source(text, node.Start, node.End));
            }

            // A method's, getter's or setter's text starts at its name, not at its parameters.
            if (node is MethodDefinition { Value: { } method })
            {
                Sources.AddOrUpdate(method, new Source(text, node.Start, method.End));
            }
            else if (node is Property { Value: FunctionExpression accessor } property
                     && (property.Method || property.Kind is PropertyKind.Get or PropertyKind.Set))
            {
                Sources.AddOrUpdate(accessor, new Source(text, node.Start, accessor.End));
            }

            foreach (var child in node.ChildNodes)
            {
                if (child is not null)
                {
                    pending.Push(child);
                }
            }
        }
    }
}
