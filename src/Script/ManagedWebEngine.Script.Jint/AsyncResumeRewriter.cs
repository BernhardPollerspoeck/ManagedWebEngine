using System.Text;
using Acornima;
using Acornima.Ast;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// A temporary workaround for a bug of Jint 4.6.2 (#1258): an async function resumes after an <c>await</c> by running its body
/// again and skipping what already ran, but Jint keeps no state for the test of an <c>if</c>, <c>while</c> or <c>switch</c>
/// statement and the first operand of <c>?:</c>, <c>&amp;&amp;</c>, <c>||</c> and <c>??</c>. It evaluates that test again,
/// and when the function changed it before the <c>await</c>, it goes on in the wrong branch (the .NET loader of a Blazor app
/// hangs on it). Inside async functions this rewrites each of them whose later part contains an <c>await</c>, so its test is
/// evaluated once into a variable of the function: <c>if (T) A else B</c> becomes <c>{v=!!(T);if(v) A else B}</c>,
/// <c>while (T) B</c> becomes <c>for(;;){if(!(T))break; B}</c>, <c>switch (D)</c> becomes <c>{v=(D);switch(v){…}}</c> and
/// <c>L op R</c> (and <c>T ? A : B</c>) becomes <c>(v=(L),v op R)</c>. Sequences, blocks and <c>for</c> loops keep their state
/// in Jint and stay. The text keeps its lines, so reported line numbers stay right. Remove this once Jint resumes these
/// statements itself.
/// <para>
/// The same family of bugs hits generators: a generator that delegates to itself with <c>yield*</c> (recursion) starts its
/// loop again after it resumes and never ends (Blazor's walk over its logical children). Only that proven case is rewritten,
/// as the owner decided: a statement <c>yield* g(…);</c> inside <c>function* g</c> becomes
/// <c>for(const v of g(…))yield v;</c>. Values a caller passes with next() or throw() then no longer reach the inner
/// generator. Remove this together with the async part once Jint delegates correctly.
/// </para>
/// </summary>
internal static class AsyncResumeRewriter
{
    private const string VariablePrefix = "__mweResume";

    /// <summary>The text Jint runs instead of <paramref name="text"/>; the same string when nothing needs rewriting or it does not parse.</summary>
    public static string Rewrite(string text, bool module)
    {
        var awaits = text.Contains("async", StringComparison.Ordinal) && text.Contains("await", StringComparison.Ordinal);
        if (!awaits && !text.Contains("yield", StringComparison.Ordinal))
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

        var rewriter = new Walker(text);
        rewriter.ComputeAwaits(program);
        rewriter.Walk(program, null);
        rewriter.WalkGenerators(program, null);
        return rewriter.Apply();
    }

    private sealed class Edit(int start, int end, string text)
    {
        public int Start { get; } = start;

        public int End { get; } = end;

        public string Text { get; set; } = text;
    }

    /// <summary>The variables of one async function: declared at the start of its body.</summary>
    private sealed class Function(Edit declaration)
    {
        public Edit Declaration { get; } = declaration;

        public List<string> Variables { get; } = [];

        public string NewVariable()
        {
            var name = VariablePrefix + (Variables.Count + 1);
            Variables.Add(name);
            return name;
        }
    }

    private sealed class Walker(string text)
    {
        private readonly Dictionary<Node, bool> _awaits = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<int> _statementStarts = [];
        private readonly List<Edit> _edits = [];
        private int _yieldVariables;

        /// <summary>Whether a node holds an await (or for await) outside nested functions, for every node.</summary>
        public bool ComputeAwaits(Node node)
        {
            if (node is ExpressionStatement statement)
            {
                _statementStarts.Add(statement.Start);
            }

            var any = node is AwaitExpression or ForOfStatement { Await: true };
            foreach (var child in node.ChildNodes)
            {
                any |= ComputeAwaits(child);
            }

            if (node is IFunction)
            {
                any = false;
            }

            _awaits[node] = any;
            return any;
        }

        private bool HasAwait(Node? node) => node is not null && _awaits[node];

        public void Walk(Node node, Function? function)
        {
            if (node is IFunction functionNode)
            {
                WalkFunction(node, functionNode);
                return;
            }

            if (function is null)
            {
                WalkChildren(node, null);
                return;
            }

            switch (node)
            {
                case IfStatement s when HasAwait(s.Consequent) || HasAwait(s.Alternate):
                {
                    var variable = function.NewVariable();
                    var (opens, _) = Parens(s.Start, s.Test.Start);
                    Replace(s.Start, s.Test.Start, $"{{{variable}=!!{opens}");
                    Walk(s.Test, function);
                    var (_, closes) = Parens(s.Test.End, s.Consequent.Start);
                    Replace(s.Test.End, s.Consequent.Start, $"{closes};if({variable})" + Lines(s.Test.End, s.Consequent.Start));
                    Walk(s.Consequent, function);
                    if (s.Alternate is { } alternate)
                    {
                        Walk(alternate, function);
                    }

                    Insert(s.End, "}");
                    return;
                }
                case WhileStatement s when HasAwait(s.Body):
                {
                    var (opens, _) = Parens(s.Start, s.Test.Start);
                    Replace(s.Start, s.Test.Start, $"for(;;){{if(!{opens}");
                    Walk(s.Test, function);
                    var (_, closes) = Parens(s.Test.End, s.Body.Start);
                    Replace(s.Test.End, s.Body.Start, $"{closes})break;" + Lines(s.Test.End, s.Body.Start));
                    Walk(s.Body, function);
                    Insert(s.End, "}");
                    return;
                }
                case SwitchStatement s when s.Cases.Any(HasAwait):
                {
                    var variable = function.NewVariable();
                    var brace = text.IndexOf('{', s.Discriminant.End);
                    var (opens, _) = Parens(s.Start, s.Discriminant.Start);
                    Replace(s.Start, s.Discriminant.Start, $"{{{variable}={opens}");
                    Walk(s.Discriminant, function);
                    var (_, closes) = Parens(s.Discriminant.End, brace);
                    Replace(s.Discriminant.End, brace, $"{closes};switch({variable})" + Lines(s.Discriminant.End, brace));
                    foreach (var switchCase in s.Cases)
                    {
                        Walk(switchCase, function);
                    }

                    Insert(s.End, "}");
                    return;
                }
                case LogicalExpression e when HasAwait(e.Right):
                    Sequence(function, e, e.Left, e.Right);
                    return;
                case ConditionalExpression e when HasAwait(e.Consequent) || HasAwait(e.Alternate):
                    Sequence(function, e, e.Test, e.Consequent);
                    return;
                default:
                    WalkChildren(node, function);
                    return;
            }
        }

        /// <summary><c>L op R</c> to <c>(v=(L),v op R)</c>; a statement starting with it gets <c>void 0,</c> before the parenthesis.</summary>
        private void Sequence(Function function, Node expression, Node first, Node second)
        {
            var variable = function.NewVariable();
            var prefix = _statementStarts.Contains(expression.Start) ? "void 0," : string.Empty;
            Insert(first.Start, $"{prefix}({variable}=(");
            Walk(first, function);
            var (opens, closes) = Parens(first.End, second.Start);
            Replace(first.End, second.Start, $"{closes}),{variable}{Operator(first.End, second.Start)}{opens}" + Lines(first.End, second.Start));
            foreach (var child in expression.ChildNodes.Skip(1))
            {
                Walk(child, function);
            }

            Insert(expression.End, ")");
        }

        private void WalkFunction(Node node, IFunction function)
        {
            if (!function.Async)
            {
                WalkChildren(node, null);
                return;
            }

            Edit declaration;
            var conciseEnd = -1;
            if (function.Body is FunctionBody body)
            {
                var at = body.Start + 1;
                foreach (var statement in body.Body)
                {
                    if (statement is not Directive)
                    {
                        break;
                    }

                    at = statement.End;
                }

                declaration = Insert(at, string.Empty);
            }
            else
            {
                // A concise arrow body: the declaration and a return go in front of it, right after "=>" (on the body's line,
                // so no line break follows the return), and its block closes at the arrow's end.
                var at = function.Body.Start;
                while (at > node.Start && (char.IsWhiteSpace(text[at - 1]) || text[at - 1] == '('))
                {
                    at--;
                }

                while (char.IsWhiteSpace(text[at]))
                {
                    at++;
                }

                declaration = Insert(at, string.Empty);
                conciseEnd = function.Body.End;
                for (var parens = text.AsSpan(at, function.Body.Start - at).Count('('); parens > 0; conciseEnd++)
                {
                    parens -= text[conciseEnd] == ')' ? 1 : 0;
                }
            }

            var scope = new Function(declaration);
            WalkChildren(node, scope);
            if (scope.Variables.Count > 0)
            {
                var variables = $"var {string.Join(',', scope.Variables)};";
                declaration.Text = conciseEnd >= 0 ? $"{{{variables}return " : variables;
                if (conciseEnd >= 0)
                {
                    Insert(conciseEnd, "}");
                }
            }
        }

        /// <summary>
        /// Rewrites each statement <c>yield* g(…);</c> inside <c>function* g</c> (<paramref name="self"/>, the name of the
        /// generator the statement belongs to) into <c>for(const v of g(…))yield v;</c>.
        /// </summary>
        public void WalkGenerators(Node node, string? self)
        {
            if (node is IFunction function)
            {
                self = function.Generator && function.Id is { } id ? id.Name : null;
            }
            else if (self is not null && node is ExpressionStatement
                     {
                         Expression: YieldExpression { Delegate: true, Argument: CallExpression { Callee: Identifier callee } call } yield,
                     } && callee.Name == self)
            {
                var variable = "__mweYield" + ++_yieldVariables;
                Replace(yield.Start, call.Start, $"for(const {variable} of " + Lines(yield.Start, call.Start));
                Insert(call.End, $")yield {variable}");
            }

            foreach (var child in node.ChildNodes)
            {
                WalkGenerators(child, self);
            }
        }

        private void WalkChildren(Node node, Function? function)
        {
            foreach (var child in node.ChildNodes)
            {
                Walk(child, function);
            }
        }

        private Edit Insert(int at, string value) => Replace(at, at, value);

        private Edit Replace(int start, int end, string value)
        {
            var edit = new Edit(start, end, value);
            _edits.Add(edit);
            return edit;
        }

        /// <summary>The opening and the closing parentheses between two nodes, outside comments.</summary>
        private (string Opens, string Closes) Parens(int start, int end)
        {
            var gap = Code(start, end);
            return (new string('(', gap.Count(c => c == '(')), new string(')', gap.Count(c => c == ')')));
        }

        /// <summary>The operator between two operands (<c>&amp;&amp;</c>, <c>||</c>, <c>??</c> or <c>?</c>).</summary>
        private string Operator(int start, int end) =>
            new(Code(start, end).Where(c => c is not ('(' or ')') && !char.IsWhiteSpace(c)).ToArray());

        /// <summary>The line breaks of a replaced range, so the text keeps its lines.</summary>
        private string Lines(int start, int end) => new('\n', text.AsSpan(start, end - start).Count('\n'));

        /// <summary>The text of a range without its comments.</summary>
        private string Code(int start, int end)
        {
            var code = new StringBuilder();
            for (var i = start; i < end; i++)
            {
                if (text[i] == '/' && i + 1 < end && text[i + 1] == '*')
                {
                    var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = close < 0 ? end : close + 1;
                }
                else if (text[i] == '/' && i + 1 < end && text[i + 1] == '/')
                {
                    while (i < end && text[i] != '\n')
                    {
                        i++;
                    }
                }
                else
                {
                    code.Append(text[i]);
                }
            }

            return code.ToString();
        }

        public string Apply()
        {
            var edits = _edits.Where(e => e.Text.Length > 0 || e.End > e.Start).ToList();
            if (edits.Count == 0)
            {
                return text;
            }

            // Stable by position: at one position the edits stay in the order they were made, outer starts before inner
            // ones and inner ends before outer ones.
            var result = new StringBuilder(text.Length + edits.Count * 16);
            var at = 0;
            foreach (var edit in edits.OrderBy(e => e.Start))
            {
                if (edit.Start < at)
                {
                    // Overlapping edits would break the script: it runs as written instead.
                    return text;
                }

                result.Append(text, at, edit.Start - at);
                result.Append(edit.Text);
                at = edit.End;
            }

            result.Append(text, at, text.Length - at);
            return result.ToString();
        }
    }
}
