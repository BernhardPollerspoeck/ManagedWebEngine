using System.Text;
using System.Text.RegularExpressions;
using Acornima;
using Acornima.Ast;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// A temporary workaround for a bug of Jint 4.6.2 (#1447): the compound assignments <c>|=</c>, <c>^=</c>, <c>&amp;=</c>,
/// <c>&lt;&lt;=</c> and <c>&gt;&gt;=</c> convert their operands to numbers and throw "Cannot convert a BigInt value to a number"
/// on BigInts, while the plain operators (<c>x | y</c>, <c>x &gt;&gt; y</c>) compute BigInts. Cloudflare's challenge script
/// stops on <c>R1&gt;&gt;=wH</c>. In a script that mentions BigInt (the name or a literal like <c>1n</c>), this rewrites each of
/// them whose target is evaluated without side effects: <c>x op= y</c> becomes <c>x=x op(y)</c> for an identifier, or a member
/// of an identifier or <c>this</c> by a name or a key of literals and identifiers with arithmetic and bitwise operators. The result is the same for numbers; other targets
/// stay. The text keeps its lines, so reported line numbers stay right. Remove this once Jint computes them on BigInts itself.
/// </summary>
internal static partial class BigIntAssignmentRewriter
{
    /// <summary>The text Jint runs instead of <paramref name="text"/>; the same string when nothing needs rewriting or it does not parse.</summary>
    public static string Rewrite(string text, bool module)
    {
        if (!(text.Contains("BigInt", StringComparison.Ordinal) || BigIntLiteral().IsMatch(text))
            || !(text.Contains("|=", StringComparison.Ordinal) || text.Contains("^=", StringComparison.Ordinal)
                || text.Contains("&=", StringComparison.Ordinal) || text.Contains("<<=", StringComparison.Ordinal)
                || text.Contains(">>=", StringComparison.Ordinal)))
        {
            return text;
        }

        Node program;
        try
        {
            program = module ? new Parser().ParseModule(text) : new Parser().ParseScript(text);
        }
        catch (ParseErrorException)
        {
            // A syntax error: Jint reports it when it parses the text itself.
            return text;
        }

        var edits = new List<(int Start, int End, string Text)>();
        Collect(program, text, edits);
        if (edits.Count == 0)
        {
            return text;
        }

        // From the end, so the positions of the edits before stay valid; an inner assignment lies within the right side.
        var builder = new StringBuilder(text);
        foreach (var (start, end, replacement) in edits.OrderByDescending(edit => edit.Start))
        {
            builder.Remove(start, end - start).Insert(start, replacement);
        }

        return builder.ToString();
    }

    private static void Collect(Node node, string text, List<(int Start, int End, string Text)> edits)
    {
        if (node is AssignmentExpression assignment && OperatorText(assignment.Operator) is { } op && IsPlainTarget(assignment.Left))
        {
            // Only when nothing but the operator and white space stands between the target and the value (no parentheses
            // around the target, no comment): its text is replaced by "=target op(" and the value is closed with ")".
            var between = text[assignment.Left.End..assignment.Right.Start];
            if (string.Concat(between.Where(c => !char.IsWhiteSpace(c))) == op + "=")
            {
                var target = text[assignment.Left.Start..assignment.Left.End];
                var lines = new string('\n', between.Count(c => c == '\n'));
                edits.Add((assignment.Left.End, assignment.Right.Start, $"={target}{op}({lines}"));
                edits.Add((assignment.Right.End, assignment.Right.End, ")"));
            }
        }

        foreach (var child in node.ChildNodes)
        {
            Collect(child, text, edits);
        }
    }

    private static string? OperatorText(Operator op) => op switch
    {
        Operator.BitwiseOrAssignment => "|",
        Operator.BitwiseXorAssignment => "^",
        Operator.BitwiseAndAssignment => "&",
        Operator.LeftShiftAssignment => "<<",
        Operator.RightShiftAssignment => ">>",
        _ => null,
    };

    // A target that reads and writes the same reference when it is written twice, without side effects of its own.
    private static bool IsPlainTarget(Node target) => target switch
    {
        Identifier => true,
        MemberExpression { Optional: false, Object: Identifier or ThisExpression } member => !member.Computed || IsPlainKey(member.Property),
        _ => false,
    };

    // A computed key from literals and identifiers with arithmetic and bitwise operators (obfuscated code writes
    // HU[346656225^_0x9cc057] >>= eL): evaluating it twice gives the same key.
    private static bool IsPlainKey(Node key) => key switch
    {
        Literal or Identifier => true,
        BinaryExpression binary => binary.Operator is not (Operator.In or Operator.InstanceOf)
            && IsPlainKey(binary.Left) && IsPlainKey(binary.Right),
        UnaryExpression unary => unary.Operator is Operator.UnaryNegation or Operator.UnaryPlus or Operator.BitwiseNot
            && IsPlainKey(unary.Argument),
        _ => false,
    };

    // A BigInt literal: 1n, 0x1fn, 1_000n.
    [GeneratedRegex(@"(?<![\w$.])(?:0[xXoObB][0-9a-fA-F_]+|[0-9][0-9_]*)n\b")]
    private static partial Regex BigIntLiteral();
}
