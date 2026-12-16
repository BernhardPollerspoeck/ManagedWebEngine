using System.Runtime.CompilerServices;

namespace ManagedWebEngine.Script.Parser;

/// <summary>
/// The recursive-descent parser: one instance per parse. Its structure follows acorn (MIT), ported to C#: the cover
/// grammar of parenthesized expressions and destructuring is checked with <see cref="DestructuringErrors"/>, scopes are
/// tracked for early errors (redeclarations, await/yield, super, new.target) and filled into <see cref="ScopeInfo"/>.
/// </summary>
internal sealed partial class Parser
{
    private const int ScopeTop = 1, ScopeFunction = 2, ScopeAsync = 4, ScopeGenerator = 8, ScopeArrow = 16, ScopeSimpleCatch = 32,
        ScopeSuper = 64, ScopeDirectSuper = 128, ScopeClassStaticBlock = 256, ScopeClassFieldInit = 512;

    private const int ScopeVar = ScopeTop | ScopeFunction | ScopeClassStaticBlock | ScopeClassFieldInit;

    private const int BindNone = 0, BindVar = 1, BindLexical = 2, BindFunction = 3, BindSimpleCatch = 4, BindOutside = 5;

    private sealed class Scope(int flags, ScopeInfo info)
    {
        public int Flags { get; } = flags;

        public ScopeInfo Info { get; } = info;

        // The name sets are created on the first declaration: most block scopes declare nothing.
        private HashSet<string>? var, lexical, functions;

        public bool InVar(string name) => var is not null && var.Contains(name);

        public bool InLexical(string name) => lexical is not null && lexical.Contains(name);

        public bool InFunctions(string name) => functions is not null && functions.Contains(name);

        public void AddVar(string name) => (var ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);

        public void AddLexical(string name) => (lexical ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);

        public void AddFunction(string name) => (functions ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);

        public string? SimpleCatchName { get; set; }
    }

    private sealed class Label(string name, int kind, int statementStart)
    {
        public string Name { get; } = name;

        /// <summary>0: none, 1: loop, 2: switch.</summary>
        public int Kind { get; set; } = kind;

        public int StatementStart { get; set; } = statementStart;
    }

    private sealed class PrivateNameScope
    {
        public Dictionary<string, string> Declared { get; } = new(StringComparer.Ordinal);

        public List<PrivateIdentifier> Used { get; } = [];
    }

    private sealed class DestructuringErrors
    {
        public int ShorthandAssign = -1;
        public int TrailingComma = -1;
        public int ParenthesizedAssign = -1;
        public int ParenthesizedBind = -1;
        public int DoubleProto = -1;
    }

    private readonly bool inModule;
    private bool strict;
    private readonly List<Scope> scopeStack = [];
    private List<Label> labels = [];
    private readonly List<PrivateNameScope> privateNameStack = [];
    private readonly Dictionary<string, int> undefinedExports = new(StringComparer.Ordinal);
    private readonly HashSet<string> exportedNames = new(StringComparer.Ordinal);
    private int yieldPos, awaitPos, awaitIdentPos;
    private int potentialArrowAt = -1;
    private bool potentialArrowInForAwait;

    public Parser(string input, bool module, bool strict, bool htmlComments)
    {
        this.input = input;
        inModule = module;
        this.htmlComments = htmlComments;
        SkipHashbang();
        this.strict = strict || StrictDirective(pos);
    }

    // ----- Token helpers -----

    private void Next(bool ignoreEscapeInKeyword = false)
    {
        if (!ignoreEscapeInKeyword && IsKeyword(type) && containsEsc)
        {
            throw Raise(start, "Keyword must not contain escaped characters");
        }

        lastTokEnd = end;
        lastTokStart = start;
        lastTokEndLoc = endLoc;
        lastTokStartLoc = startLoc;
        NextToken();
    }

    private static bool IsKeyword(TokenType t) => t >= TokenType.Break;

    private bool Eat(TokenType t)
    {
        if (type == t)
        {
            Next();
            return true;
        }

        return false;
    }

    private bool IsContextual(string name) => type == TokenType.Name && value == name && !containsEsc;

    private bool EatContextual(string name)
    {
        if (!IsContextual(name))
        {
            return false;
        }

        Next();
        return true;
    }

    private void ExpectContextual(string name)
    {
        if (!EatContextual(name))
        {
            throw Unexpected();
        }
    }

    private bool CanInsertSemicolon() => type is TokenType.EOF or TokenType.BraceR || newlineBefore;

    private bool InsertSemicolon() => CanInsertSemicolon();

    private void Semicolon()
    {
        if (!Eat(TokenType.Semi) && !InsertSemicolon())
        {
            throw Unexpected();
        }
    }

    private bool AfterTrailingComma(TokenType close, bool notNext = false)
    {
        if (type == close)
        {
            if (!notNext)
            {
                Next();
            }

            return true;
        }

        return false;
    }

    private void Expect(TokenType t)
    {
        if (!Eat(t))
        {
            throw Unexpected();
        }
    }

    /// <summary>Chrome's "Unexpected ..." message for the current token (or the one at <paramref name="at"/>).</summary>
    private ParseException Unexpected(int at = -1)
    {
        if (at >= 0 && at != start)
        {
            return Raise(at, "Unexpected token");
        }

        var message = type switch
        {
            TokenType.EOF => "Unexpected end of input",
            TokenType.Num or TokenType.BigInt => "Unexpected number",
            TokenType.String => "Unexpected string",
            TokenType.Template => "Unexpected template string",
            TokenType.Name when IsStrictReservedWord(value) && strict => "Unexpected strict mode reserved word",
            TokenType.Name => $"Unexpected identifier '{value}'",
            TokenType.PrivateId => $"Unexpected identifier '#{value}'",
            TokenType.Regexp => "Unexpected regular expression",
            _ when IsKeyword(type) && type is not (TokenType.Null or TokenType.True or TokenType.False or TokenType.This or TokenType.Super) =>
                $"Unexpected token '{value}'",
            _ => $"Unexpected token '{value}'",
        };
        return Raise(start, message);
    }

    private static bool IsStrictReservedWord(string word) =>
        word is "implements" or "interface" or "let" or "package" or "private" or "protected" or "public" or "static" or "yield";

    private static bool IsStrictBindReservedWord(string word) => word is "eval" or "arguments";

    private T Done<T>(T node, SourcePosition s)
        where T : Node
    {
        node.Start = s;
        node.End = lastTokEndLoc;
        return node;
    }

    private static T Copy<T>(T node, Node from)
        where T : Node
    {
        node.Start = from.Start;
        node.End = from.End;
        return node;
    }

    private void CheckStack()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw Raise(start, "Maximum call stack size exceeded");
        }
    }

    /// <summary>Looks past whitespace and comments from <paramref name="from"/> (no tokens are read).</summary>
    private int SkipWhiteSpaceFrom(int from, out bool sawNewLine)
    {
        sawNewLine = false;
        var p = from;
        while (p < input.Length)
        {
            var c = input[p];
            if (c == '/' && p + 1 < input.Length && input[p + 1] == '/')
            {
                while (p < input.Length && !IsNewLine(input[p]))
                {
                    p++;
                }
            }
            else if (c == '/' && p + 1 < input.Length && input[p + 1] == '*')
            {
                var close = input.IndexOf("*/", p + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    return input.Length;
                }

                for (var i = p + 2; i < close; i++)
                {
                    if (IsNewLine(input[i]))
                    {
                        sawNewLine = true;
                    }
                }

                p = close + 2;
            }
            else if (IsNewLine(c))
            {
                sawNewLine = true;
                p++;
            }
            else if (IsWhiteSpace(c))
            {
                p++;
            }
            else
            {
                break;
            }
        }

        return p;
    }

    private bool StrictDirective(int from)
    {
        while (true)
        {
            var p = SkipWhiteSpaceFrom(from, out _);
            if (p >= input.Length || input[p] is not ('\'' or '"'))
            {
                return false;
            }

            var quote = input[p];
            var q = p + 1;
            while (q < input.Length && input[q] != quote)
            {
                if (input[q] == '\\')
                {
                    q++;
                }
                else if (IsNewLine(input[q]))
                {
                    return false;
                }

                q++;
            }

            if (q >= input.Length)
            {
                return false;
            }

            var content = input.AsSpan(p + 1, q - p - 1);
            var after = SkipWhiteSpaceFrom(q + 1, out var newline);
            var next = after < input.Length ? input[after] : '\0';
            if (content.SequenceEqual("use strict"))
            {
                if (after >= input.Length || next is ';' or '}')
                {
                    return true;
                }

                return newline && !("(`.[+-/*%<>=,?^&".Contains(next) || next == '!' && after + 1 < input.Length && input[after + 1] == '=' ||
                    next == 'i' && (string.CompareOrdinal(input, after, "in", 0, 2) == 0 || string.CompareOrdinal(input, after, "instanceof", 0, 10) == 0) && !IsIdentifierChar(CharAt(after + 2)));
            }

            // Another directive: it must end here as a statement for the prologue to go on.
            if (next == ';')
            {
                from = after + 1;
            }
            else if (next == '}' || after >= input.Length || newline && !"(`.[+-/*%<>=,?^&".Contains(next))
            {
                if (next == '}')
                {
                    return false;
                }

                from = after;
            }
            else
            {
                return false;
            }
        }
    }

    // ----- Scopes -----

    private Scope CurrentScope => scopeStack[^1];

    private Scope CurrentVarScope
    {
        get
        {
            for (var i = scopeStack.Count - 1; ; i--)
            {
                if ((scopeStack[i].Flags & ScopeVar) != 0)
                {
                    return scopeStack[i];
                }
            }
        }
    }

    private Scope CurrentThisScope
    {
        get
        {
            for (var i = scopeStack.Count - 1; ; i--)
            {
                var flags = scopeStack[i].Flags;
                if ((flags & ScopeVar) != 0 && (flags & ScopeArrow) == 0)
                {
                    return scopeStack[i];
                }
            }
        }
    }

    private bool InFunction => (CurrentVarScope.Flags & ScopeFunction) != 0;

    private bool InGenerator => (CurrentVarScope.Flags & ScopeGenerator) != 0;

    private bool InAsync => (CurrentVarScope.Flags & ScopeAsync) != 0;

    private bool CanAwait
    {
        get
        {
            for (var i = scopeStack.Count - 1; i >= 0; i--)
            {
                var flags = scopeStack[i].Flags;
                if ((flags & (ScopeClassStaticBlock | ScopeClassFieldInit)) != 0)
                {
                    return false;
                }

                if ((flags & ScopeFunction) != 0)
                {
                    return (flags & ScopeAsync) != 0;
                }
            }

            return inModule;
        }
    }

    private bool AllowSuper => (CurrentThisScope.Flags & ScopeSuper) != 0;

    private bool AllowDirectSuper => (CurrentThisScope.Flags & ScopeDirectSuper) != 0;

    private bool AllowNewDotTarget
    {
        get
        {
            for (var i = scopeStack.Count - 1; i >= 0; i--)
            {
                var flags = scopeStack[i].Flags;
                if ((flags & (ScopeClassStaticBlock | ScopeClassFieldInit)) != 0 || (flags & ScopeFunction) != 0 && (flags & ScopeArrow) == 0)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private bool InClassStaticBlock => (CurrentVarScope.Flags & ScopeClassStaticBlock) != 0;

    private bool TreatFunctionsAsVarInScope(Scope scope) => (scope.Flags & ScopeFunction) != 0 || !inModule && (scope.Flags & ScopeTop) != 0;

    private bool TreatFunctionsAsVar => TreatFunctionsAsVarInScope(CurrentScope);

    private ScopeInfo EnterScope(int flags, ScopeKind? kind = null)
    {
        var scopeKind = kind ?? ((flags & ScopeTop) != 0 ? (inModule ? ScopeKind.Module : ScopeKind.Script)
            : (flags & ScopeArrow) != 0 ? ScopeKind.Arrow
            : (flags & (ScopeFunction | ScopeClassFieldInit)) != 0 ? ScopeKind.Function
            : (flags & ScopeClassStaticBlock) != 0 ? ScopeKind.ClassStaticBlock
            : ScopeKind.Block);
        var info = new ScopeInfo(scopeKind, scopeStack.Count == 0 ? null : CurrentScope.Info);
        scopeStack.Add(new Scope(flags, info));
        return info;
    }

    private void ExitScope() => scopeStack.RemoveAt(scopeStack.Count - 1);

    private static int FunctionFlags(bool async, bool generator) =>
        ScopeFunction | (async ? ScopeAsync : 0) | (generator ? ScopeGenerator : 0);

    private void DeclareName(string name, int bindingType, int at, DeclarationKind kind)
    {
        var redeclared = false;
        var scope = CurrentScope;
        if (bindingType == BindLexical)
        {
            redeclared = scope.InLexical(name) || scope.InFunctions(name) || scope.InVar(name);
            scope.AddLexical(name);
            scope.Info.Add(name, kind, lexical: true);
            if (inModule && (scope.Flags & ScopeTop) != 0)
            {
                undefinedExports.Remove(name);
            }
        }
        else if (bindingType == BindSimpleCatch)
        {
            scope.AddLexical(name);
            scope.SimpleCatchName = name;
            scope.Info.Add(name, kind, lexical: true);
        }
        else if (bindingType == BindFunction)
        {
            redeclared = TreatFunctionsAsVar
                ? scope.InLexical(name)
                : scope.InLexical(name) || scope.InVar(name);
            scope.AddFunction(name);
            scope.Info.Add(name, kind, lexical: !TreatFunctionsAsVar);
        }
        else
        {
            for (var i = scopeStack.Count - 1; i >= 0; i--)
            {
                var s = scopeStack[i];
                if (s.InLexical(name) && !((s.Flags & ScopeSimpleCatch) != 0 && s.SimpleCatchName == name) ||
                    !TreatFunctionsAsVarInScope(s) && s.InFunctions(name))
                {
                    redeclared = true;
                    break;
                }

                s.AddVar(name);
                if (inModule && (s.Flags & ScopeTop) != 0)
                {
                    undefinedExports.Remove(name);
                }

                if ((s.Flags & ScopeVar) != 0)
                {
                    s.Info.Add(name, kind, lexical: false);
                    break;
                }
            }
        }

        if (redeclared)
        {
            throw Raise(at, $"Identifier '{name}' has already been declared");
        }
    }

    private void CheckLocalExport(Identifier id)
    {
        var top = scopeStack[0];
        if (!top.InLexical(id.Name) && !top.InVar(id.Name))
        {
            undefinedExports.TryAdd(id.Name, id.Start.Offset);
        }
    }

    // ----- Private names -----

    private void EnterClassBody() => privateNameStack.Add(new PrivateNameScope());

    private void ExitClassBody()
    {
        var scope = privateNameStack[^1];
        privateNameStack.RemoveAt(privateNameStack.Count - 1);
        var parent = privateNameStack.Count == 0 ? null : privateNameStack[^1];
        foreach (var id in scope.Used)
        {
            if (!scope.Declared.ContainsKey(id.Name))
            {
                if (parent is not null)
                {
                    parent.Used.Add(id);
                }
                else
                {
                    throw Raise(id.Start.Offset, $"Private field '#{id.Name}' must be declared in an enclosing class");
                }
            }
        }
    }

    // ----- Top level -----

    public Program ParseTopLevel()
    {
        var info = EnterScope(ScopeTop);
        NextToken();
        var s = new SourcePosition(0, 1, 0);
        var body = new List<Statement>();
        var directives = true;
        while (type != TokenType.EOF)
        {
            var statement = ParseStatement(null, topLevel: true);
            if (directives)
            {
                directives = AdaptDirective(ref statement);
            }

            body.Add(statement);
        }

        foreach (var (name, at) in undefinedExports)
        {
            throw Raise(at, $"Export '{name}' is not defined in module");
        }

        ExitScope();
        var program = new Program(body.ToArray(), inModule ? SourceType.Module : SourceType.Script, strict, info);
        program.Start = s;
        program.End = CurPosition();
        return program;
    }

    /// <summary>Marks a directive of a prologue; false once the prologue is over.</summary>
    private bool AdaptDirective(ref Statement statement)
    {
        if (statement is ExpressionStatement { Expression: Literal { Kind: LiteralKind.String } literal } expression &&
            input[expression.Start.Offset] is '"' or '\'')
        {
            statement = Copy(new ExpressionStatement(literal, literal.Raw[1..^1]), statement);
            return true;
        }

        return false;
    }
}
