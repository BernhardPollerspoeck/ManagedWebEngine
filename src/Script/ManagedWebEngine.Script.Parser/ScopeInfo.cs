namespace ManagedWebEngine.Script.Parser;

public enum ScopeKind
{
    /// <summary>The top level of a classic script.</summary>
    Script,

    /// <summary>The top level of a module.</summary>
    Module,

    /// <summary>A function (declaration, expression, method, accessor, constructor); also a class field's initializer.</summary>
    Function,

    /// <summary>An arrow function: no own <c>this</c> or <c>arguments</c>.</summary>
    Arrow,

    /// <summary>A block, a switch's case block, a for loop's head, a class static block's body lives in its own kind.</summary>
    Block,

    Catch,

    ClassStaticBlock,
}

public enum DeclarationKind
{
    Var,
    Let,
    Const,

    /// <summary>A function declaration (at the top of a function or script it is var-scoped, in a block lexical).</summary>
    Function,
    Class,
    Parameter,
    CatchParameter,
    Import,
}

/// <summary>A name declared in a scope, with how it was declared and whether it is lexical (let, const, class, ...).</summary>
public readonly record struct DeclaredName(string Name, DeclarationKind Kind, bool Lexical);

/// <summary>
/// What the compiler's scope analysis needs of a function, block, module or script: the names declared in it (var-scoped
/// names only on function, script and module scopes) and the facts of its code. <see cref="UsesThis"/>,
/// <see cref="UsesArguments"/> and <see cref="ContainsAwait"/>/<see cref="ContainsYield"/> belong to function, script and
/// module scopes; an arrow reports <c>this</c> and <c>arguments</c> on itself and on the function it takes them from.
/// <see cref="HasDirectEval"/> is set on the scope of a direct <c>eval(...)</c> and on every scope around it.
/// </summary>
public sealed class ScopeInfo
{
    // Created on the first declaration: most block scopes declare nothing.
    private List<DeclaredName>? declarations;

    internal ScopeInfo(ScopeKind kind, ScopeInfo? parent)
    {
        Kind = kind;
        Parent = parent;
    }

    public ScopeKind Kind { get; }

    /// <summary>The enclosing scope (null for the top level).</summary>
    public ScopeInfo? Parent { get; }

    /// <summary>All declared names in source order, parameters first.</summary>
    public IReadOnlyList<DeclaredName> Declarations => (IReadOnlyList<DeclaredName>?)declarations ?? [];

    public IEnumerable<string> VarNames => Declarations.Where(d => !d.Lexical && d.Kind != DeclarationKind.Parameter).Select(d => d.Name).Distinct();

    public IEnumerable<string> LexicalNames => Declarations.Where(d => d.Lexical).Select(d => d.Name);

    public IEnumerable<string> ParameterNames => Declarations.Where(d => d.Kind == DeclarationKind.Parameter).Select(d => d.Name);

    public bool UsesThis { get; internal set; }

    public bool UsesArguments { get; internal set; }

    public bool HasDirectEval { get; internal set; }

    public bool ContainsAwait { get; internal set; }

    public bool ContainsYield { get; internal set; }

    /// <summary>The parameters are only plain identifiers (no defaults, patterns or rest).</summary>
    public bool HasSimpleParameters { get; internal set; } = true;

    internal void Add(string name, DeclarationKind kind, bool lexical) => (declarations ??= []).Add(new DeclaredName(name, kind, lexical));
}
