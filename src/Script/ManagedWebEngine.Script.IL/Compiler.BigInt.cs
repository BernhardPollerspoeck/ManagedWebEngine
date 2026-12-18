using System.Numerics;
using ManagedWebEngine.Script.Parser;
using E = System.Linq.Expressions.Expression;

namespace ManagedWebEngine.Script.IL;

/// <summary>BigInt in the compiler (#1413): its literals, and <c>++</c>/<c>--</c> on a Number or a BigInt.</summary>
internal sealed partial class Compiler
{
    /// <summary>A BigInt literal: the parser's <see cref="BigInteger"/>, boxed once as a constant.</summary>
    private static E BigIntLiteral(Literal literal) =>
        literal.Value is BigInteger value ? E.Constant(value, typeof(object)) : throw new NotSupportedSyntaxException("This literal");

    /// <summary>The new value of an update expression from the old value's ToNumeric: plus or minus 1 or 1n.</summary>
    private static E Step(E numeric, string op) =>
        E.Call(Op(nameof(Operations.Increment)), numeric, E.Constant(op == "+" ? 1.0 : -1.0));
}
