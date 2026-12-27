using Jint;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// DOM traversal (#1432, DOM standard section 6): <c>NodeFilter</c>, <c>TreeWalker</c> and <c>NodeIterator</c>, the JavaScript of
/// <see cref="TraversalScript"/> (shared with the own engine since #1496) on top of the node bindings.
/// </summary>
internal sealed class TraversalBindings
{
    /// <summary>The script URL of the traversal interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = TraversalScript.SourceUrl;

    private const string Source = TraversalScript.Source;

    // Parsed once per process: every realm with a document evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    public TraversalBindings(Engine engine)
    {
        var install = engine.Evaluate(Prepared);
        engine.Call(install);
    }
}
