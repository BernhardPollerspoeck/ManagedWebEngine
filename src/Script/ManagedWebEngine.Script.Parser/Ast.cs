using System.Numerics;

namespace ManagedWebEngine.Script.Parser;

/// <summary>A place in the source: the UTF-16 offset, the line (1-based) and the column (0-based, in UTF-16 code units).</summary>
public readonly record struct SourcePosition(int Offset, int Line, int Column);

/// <summary>
/// A node of the AST (ESTree's shape). Nodes are immutable: the parser sets the span once. <see cref="Start"/> is the
/// first character of the node, <see cref="End"/> the position just after its last character.
/// </summary>
public abstract record Node
{
    public SourcePosition Start { get; internal set; }

    public SourcePosition End { get; internal set; }

    // Nodes compare by reference: an AST can be deep, and two nodes at different places are never the same node.
    public virtual bool Equals(Node? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);

    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Start = ").Append(Start.Offset).Append(", End = ").Append(End.Offset);
        return true;
    }
}

public abstract record Statement : Node;

public abstract record Expression : Node;

/// <summary>A binding or assignment target that is not an expression: array and object patterns, defaults, rest.</summary>
public abstract record Pattern : Expression;

public enum SourceType
{
    Script,
    Module,
}

public sealed record Program(IReadOnlyList<Statement> Body, SourceType SourceType, bool Strict, ScopeInfo Scope) : Node;

// ----- Statements -----

/// <summary>An expression statement; <paramref name="Directive"/> is the raw text of a directive (without quotes), else null.</summary>
public sealed record ExpressionStatement(Expression Expression, string? Directive) : Statement;

public sealed record BlockStatement(IReadOnlyList<Statement> Body, ScopeInfo? Scope) : Statement;

/// <summary>The body of a function: its statements; the function's scope is on the function.</summary>
public sealed record FunctionBody(IReadOnlyList<Statement> Body) : Node;

public sealed record EmptyStatement : Statement;

public sealed record DebuggerStatement : Statement;

public sealed record WithStatement(Expression Object, Statement Body) : Statement;

public sealed record ReturnStatement(Expression? Argument) : Statement;

public sealed record LabeledStatement(Identifier Label, Statement Body) : Statement;

public sealed record BreakStatement(Identifier? Label) : Statement;

public sealed record ContinueStatement(Identifier? Label) : Statement;

public sealed record IfStatement(Expression Test, Statement Consequent, Statement? Alternate) : Statement;

public sealed record SwitchStatement(Expression Discriminant, IReadOnlyList<SwitchCase> Cases, ScopeInfo Scope) : Statement;

public sealed record SwitchCase(Expression? Test, IReadOnlyList<Statement> Consequent) : Node;

public sealed record ThrowStatement(Expression Argument) : Statement;

public sealed record TryStatement(BlockStatement Block, CatchClause? Handler, BlockStatement? Finalizer) : Statement;

public sealed record CatchClause(Node? Param, BlockStatement Body, ScopeInfo Scope) : Node;

public sealed record WhileStatement(Expression Test, Statement Body) : Statement;

public sealed record DoWhileStatement(Statement Body, Expression Test) : Statement;

/// <summary>A for loop; <paramref name="Init"/> is a <see cref="VariableDeclaration"/> or an expression.</summary>
public sealed record ForStatement(Node? Init, Expression? Test, Expression? Update, Statement Body, ScopeInfo Scope) : Statement;

/// <summary>for-in; <paramref name="Left"/> is a <see cref="VariableDeclaration"/> or an assignment target.</summary>
public sealed record ForInStatement(Node Left, Expression Right, Statement Body, ScopeInfo Scope) : Statement;

public sealed record ForOfStatement(Node Left, Expression Right, Statement Body, bool Await, ScopeInfo Scope) : Statement;

public enum VariableKind
{
    Var,
    Let,
    Const,

    /// <summary>A <c>using</c> declaration (explicit resource management).</summary>
    Using,

    /// <summary>An <c>await using</c> declaration (explicit resource management).</summary>
    AwaitUsing,
}

public sealed record VariableDeclaration(VariableKind Kind, IReadOnlyList<VariableDeclarator> Declarations) : Statement;

/// <summary>A declarator; <paramref name="Id"/> is an <see cref="Identifier"/> or a pattern.</summary>
public sealed record VariableDeclarator(Expression Id, Expression? Init) : Node;

// ----- Functions and classes -----

/// <summary>
/// What every function has: declarations, expressions, arrows and the values of methods and accessors. The body is a
/// <see cref="FunctionBody"/>, or for an arrow with an expression body (<see cref="IsExpressionBody"/>) an expression.
/// </summary>
public interface IFunction
{
    Identifier? Id { get; }

    IReadOnlyList<Expression> Params { get; }

    Node Body { get; }

    bool Generator { get; }

    bool Async { get; }

    bool IsExpressionBody { get; }

    /// <summary>The function's code is strict (inherited or by its own directive).</summary>
    bool Strict { get; }

    ScopeInfo Scope { get; }
}

public sealed record FunctionDeclaration(
    Identifier? Id, IReadOnlyList<Expression> Params, Node Body, bool Generator, bool Async, bool Strict, ScopeInfo Scope)
    : Statement, IFunction
{
    public bool IsExpressionBody => false;
}

public sealed record FunctionExpression(
    Identifier? Id, IReadOnlyList<Expression> Params, Node Body, bool Generator, bool Async, bool Strict, ScopeInfo Scope)
    : Expression, IFunction
{
    public bool IsExpressionBody => false;
}

public sealed record ArrowFunctionExpression(
    IReadOnlyList<Expression> Params, Node Body, bool Async, bool IsExpressionBody, bool Strict, ScopeInfo Scope)
    : Expression, IFunction
{
    public Identifier? Id => null;

    public bool Generator => false;
}

public sealed record ClassDeclaration(Identifier? Id, Expression? SuperClass, ClassBody Body) : Statement
{
    /// <summary>The class's decorators (<c>@dec class C {}</c>), in source order.</summary>
    public IReadOnlyList<Expression> Decorators { get; init; } = [];
}

public sealed record ClassExpression(Identifier? Id, Expression? SuperClass, ClassBody Body) : Expression
{
    /// <summary>The class's decorators (<c>@dec class {}</c>), in source order.</summary>
    public IReadOnlyList<Expression> Decorators { get; init; } = [];
}

/// <summary>The members: <see cref="MethodDefinition"/>, <see cref="PropertyDefinition"/> and <see cref="StaticBlock"/>.</summary>
public sealed record ClassBody(IReadOnlyList<Node> Body) : Node;

public enum MethodKind
{
    Constructor,
    Method,
    Get,
    Set,
}

/// <summary>A class method; <paramref name="Key"/> is an expression or a <see cref="PrivateIdentifier"/>.</summary>
public sealed record MethodDefinition(Expression Key, FunctionExpression Value, MethodKind Kind, bool Computed, bool Static)
    : Node
{
    /// <summary>The element's decorators, in source order.</summary>
    public IReadOnlyList<Expression> Decorators { get; init; } = [];
}

/// <summary>A class field; <paramref name="Value"/> is its initializer (its own scope: a method-like function scope).</summary>
public sealed record PropertyDefinition(Expression Key, Expression? Value, bool Computed, bool Static, ScopeInfo? ValueScope)
    : Node
{
    /// <summary>The element's decorators, in source order.</summary>
    public IReadOnlyList<Expression> Decorators { get; init; } = [];

    /// <summary>An auto-accessor (<c>accessor x = 1;</c>): a getter and setter pair over a private storage field.</summary>
    public bool Accessor { get; init; }
}

public sealed record StaticBlock(IReadOnlyList<Statement> Body, ScopeInfo Scope) : Node;

// ----- Modules -----

/// <summary>
/// The phase of an import (import defer and source phase imports, ES2026 proposals): evaluation for the plain forms,
/// defer for <c>import defer * as ns</c> and <c>import.defer()</c>, source for <c>import source x</c> and <c>import.source()</c>.
/// </summary>
public enum ImportPhase
{
    Evaluation,
    Defer,
    Source,
}

public sealed record ImportDeclaration(
    IReadOnlyList<Node> Specifiers, Literal Source, IReadOnlyList<ImportAttribute> Attributes,
    ImportPhase Phase = ImportPhase.Evaluation) : Statement;

/// <summary><c>import { imported as local }</c>; <paramref name="Imported"/> is an Identifier or a string Literal.</summary>
public sealed record ImportSpecifier(Expression Imported, Identifier Local) : Node;

public sealed record ImportDefaultSpecifier(Identifier Local) : Node;

public sealed record ImportNamespaceSpecifier(Identifier Local) : Node;

/// <summary><c>with { type: 'json' }</c>: <paramref name="Key"/> is an Identifier or a string Literal.</summary>
public sealed record ImportAttribute(Expression Key, Literal Value) : Node;

public sealed record ExportNamedDeclaration(
    Statement? Declaration, IReadOnlyList<ExportSpecifier> Specifiers, Literal? Source, IReadOnlyList<ImportAttribute> Attributes)
    : Statement;

/// <summary><c>export { local as exported }</c>: both are Identifiers or string Literals.</summary>
public sealed record ExportSpecifier(Expression Local, Expression Exported) : Node;

/// <summary><c>export default</c>: a declaration (function or class) or an expression.</summary>
public sealed record ExportDefaultDeclaration(Node Declaration) : Statement;

/// <summary><c>export * from</c>, <c>export * as name from</c>.</summary>
public sealed record ExportAllDeclaration(Expression? Exported, Literal Source, IReadOnlyList<ImportAttribute> Attributes)
    : Statement;

// ----- Expressions -----

public sealed record Identifier(string Name) : Expression;

/// <summary>A private name <c>#x</c>; <paramref name="Name"/> is without the <c>#</c>.</summary>
public sealed record PrivateIdentifier(string Name) : Expression;

public enum LiteralKind
{
    String,
    Number,
    BigInt,
    Boolean,
    Null,
    RegExp,
}

/// <summary>
/// A literal: <see cref="Value"/> is a string, a double, a <see cref="BigInteger"/>, a bool, null, or for a regular
/// expression null with <see cref="Regex"/> set. <see cref="Raw"/> is the source text.
/// </summary>
public sealed record Literal(LiteralKind Kind, object? Value, string Raw, RegExpValue? Regex) : Expression;

public sealed record RegExpValue(string Pattern, string Flags);

public sealed record ThisExpression : Expression;

public sealed record Super : Expression;

/// <summary>An array literal; a hole is null.</summary>
public sealed record ArrayExpression(IReadOnlyList<Expression?> Elements) : Expression;

/// <summary>An object literal: <see cref="Property"/> and <see cref="SpreadElement"/>.</summary>
public sealed record ObjectExpression(IReadOnlyList<Node> Properties) : Expression;

public enum PropertyKind
{
    Init,
    Get,
    Set,
}

public sealed record Property(Expression Key, Expression Value, PropertyKind Kind, bool Method, bool Shorthand, bool Computed)
    : Node;

public sealed record TemplateLiteral(IReadOnlyList<TemplateElement> Quasis, IReadOnlyList<Expression> Expressions) : Expression;

/// <summary>A template chunk: <paramref name="Cooked"/> is null for an invalid escape in a tagged template.</summary>
public sealed record TemplateElement(string? Cooked, string Raw, bool Tail) : Node;

public sealed record TaggedTemplateExpression(Expression Tag, TemplateLiteral Quasi) : Expression;

public sealed record UnaryExpression(string Operator, Expression Argument) : Expression;

public sealed record UpdateExpression(string Operator, bool Prefix, Expression Argument) : Expression;

public sealed record BinaryExpression(string Operator, Expression Left, Expression Right) : Expression;

/// <summary><c>&amp;&amp;</c>, <c>||</c> and <c>??</c>.</summary>
public sealed record LogicalExpression(string Operator, Expression Left, Expression Right) : Expression;

public sealed record AssignmentExpression(string Operator, Expression Left, Expression Right) : Expression;

public sealed record ConditionalExpression(Expression Test, Expression Consequent, Expression Alternate) : Expression;

public sealed record CallExpression(Expression Callee, IReadOnlyList<Expression> Arguments, bool Optional) : Expression;

public sealed record NewExpression(Expression Callee, IReadOnlyList<Expression> Arguments) : Expression;

/// <summary>A member access; <paramref name="Property"/> is an Identifier, a PrivateIdentifier or (computed) any expression.</summary>
public sealed record MemberExpression(Expression Object, Expression Property, bool Computed, bool Optional) : Expression;

/// <summary>The outermost node of an optional chain <c>a?.b.c</c>.</summary>
public sealed record ChainExpression(Expression Expression) : Expression;

public sealed record SequenceExpression(IReadOnlyList<Expression> Expressions) : Expression;

/// <summary>A parenthesized expression, kept so positions and the cover grammar stay exact (<c>(a) = 1</c>).</summary>
public sealed record ParenthesizedExpression(Expression Expression) : Expression;

public sealed record YieldExpression(Expression? Argument, bool Delegate) : Expression;

public sealed record AwaitExpression(Expression Argument) : Expression;

public sealed record SpreadElement(Expression Argument) : Expression;

/// <summary><c>new.target</c> and <c>import.meta</c>.</summary>
public sealed record MetaProperty(Identifier Meta, Identifier Property) : Expression;

/// <summary>Dynamic <c>import(source, options)</c>, <c>import.defer(source, options)</c> and <c>import.source(source, options)</c>.</summary>
public sealed record ImportExpression(Expression Source, Expression? Options, ImportPhase Phase = ImportPhase.Evaluation) : Expression;

// ----- Patterns -----

/// <summary>An array pattern; a hole is null.</summary>
public sealed record ArrayPattern(IReadOnlyList<Expression?> Elements) : Pattern;

/// <summary>An object pattern: <see cref="Property"/> (its value a target) and a final <see cref="RestElement"/>.</summary>
public sealed record ObjectPattern(IReadOnlyList<Node> Properties) : Pattern;

public sealed record AssignmentPattern(Expression Left, Expression Right) : Pattern;

public sealed record RestElement(Expression Argument) : Pattern;
