using System.Numerics;
using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Script.Parser.Tests;

public class ParserTests
{
    private static Program Script(string source, bool strict = false)
    {
        var result = JavaScriptParser.ParseScript(source, new ParserOptions { Strict = strict });
        Assert.True(result.Success, result.Error?.ToString());
        return result.Program!;
    }

    private static Program Module(string source)
    {
        var result = JavaScriptParser.ParseModule(source);
        Assert.True(result.Success, result.Error?.ToString());
        return result.Program!;
    }

    private static SyntaxError ScriptError(string source, bool strict = false)
    {
        var result = JavaScriptParser.ParseScript(source, new ParserOptions { Strict = strict });
        Assert.False(result.Success, $"expected a SyntaxError for: {source}");
        return result.Error!;
    }

    // ----- Positions -----

    [Fact]
    public void NodesCarryOffsetLineAndColumn()
    {
        var program = Script("let a = 1;\n  foo(a, 'x');");
        var call = (CallExpression)((ExpressionStatement)program.Body[1]).Expression;
        Assert.Equal(new SourcePosition(13, 2, 2), call.Start);
        Assert.Equal(new SourcePosition(24, 2, 13), call.End);
        Assert.Equal(new SourcePosition(20, 2, 9), call.Arguments[1].Start);
        Assert.Equal(new SourcePosition(0, 1, 0), program.Start);
        Assert.Equal(25, program.End.Offset);
    }

    [Fact]
    public void PositionsStayExactAfterMultiLineTemplatesAndCrlf()
    {
        var program = Script("var t = `a\r\nb${x}\r\nc`;\r\nbar;");
        var template = (TemplateLiteral)((VariableDeclaration)program.Body[0]).Declarations[0].Init!;
        Assert.Equal("a\nb", template.Quasis[0].Cooked);
        Assert.Equal("a\nb", template.Quasis[0].Raw);
        Assert.Equal(new SourcePosition(15, 2, 3), template.Expressions[0].Start);
        Assert.Equal(new SourcePosition(21, 3, 2), template.End);
        var bar = ((ExpressionStatement)program.Body[1]).Expression;
        Assert.Equal(new SourcePosition(24, 4, 0), bar.Start);
    }

    [Fact]
    public void ErrorsCarryMessageLineAndColumn()
    {
        var error = ScriptError("var a = 1;\r\nvar b = (2;");
        Assert.Equal("Unexpected token ';'", error.Message);
        Assert.Equal(new SourcePosition(22, 2, 10), error.Position);

        error = ScriptError("x = `\n${ 1 }\n` + )");
        Assert.Equal("Unexpected token ')'", error.Message);
        Assert.Equal(3, error.Position.Line);
        Assert.Equal(4, error.Position.Column);

        Assert.Equal("Unexpected end of input", ScriptError("function f() {").Message);
        Assert.Equal("Unexpected identifier 'b'", ScriptError("a b").Message);
        Assert.Equal("Identifier 'x' has already been declared", ScriptError("let x; let x;").Message);
    }

    // ----- Syntax areas -----

    [Theory]
    [InlineData("#!/usr/bin/env node\nx")]
    [InlineData("a\nb\n++c")]
    [InlineData("return_ = 1; do x; while (0) y")]
    [InlineData("1_000_000; 0xF_F === 255; .5e-3; 0b1010n; 0o777; 12345678901234567890n")]
    [InlineData("`a${b}c${`d${e}`}`; tag`\\unicode and \\u{` ; String.raw`\\xg`")]
    [InlineData("/[/]+\\//gimsuyd; /(?<year>\\d{4})-(?<m>\\d\\d)\\k<year>/u; /(?<=a)b(?<!c)/; /[\\p{L}--[a-z]]/v; /(?i:a)(?-m:b)/")]
    [InlineData("/(?<a>x)|(?<a>y)/; /\\p{Script=Greek}\\P{Lu}/u; /[\\q{abc|d}]/v")]
    [InlineData("var {a, b: [c, ...d], ...e} = o; [x, , y = 1, ...z] = arr; ({a: b.c, d = 1} = o);")]
    [InlineData("function f(a, b = 1, {c}, [d], ...e) {} f(...args, 1);")]
    [InlineData("(a, b) => a + b; async x => await x; async (a, {b}) => { await b; }; () => ({})")]
    [InlineData("function* g() { yield; yield* other(); const x = yield 1; } async function* h() { for await (const x of y) yield x; }")]
    [InlineData("class A extends B { #x = 1; static #y; static { this.z = 1; } get v() { return #x in this && this.#x; } set v(n) {} static async *m() {} constructor() { super(); new.target; } [k]() { super.m(); } }")]
    [InlineData("a?.b?.[c]?.(d); a ?? b; a ||= b; a &&= b; a ??= b; a ** b ** c; (-a) ** b;")]
    [InlineData("outer: for (;;) { inner: while (true) { continue outer; break inner; } }")]
    [InlineData("with (o) { x; }")]
    [InlineData("<!-- html comment\nx = 1; /* c\n*/ --> also a comment\n")]
    [InlineData("var x = 010 + 08; '\\07'; if (a) function f() {} { function g() {} function g() {} }")]
    [InlineData("let\nx = 1; var yield, let_, async = 1; async\nfunction f() {} let [a] = b;")]
    [InlineData("for (let i = 0, j; i < 1; i++); for (const k in o); for (x of y); for (var v = 1 in o);")]
    [InlineData("switch (x) { case 1: let y; break; default: }  try {} catch {} try {} catch ({ e }) {} finally {}")]
    [InlineData("import('./a.js'); import('./b.json', { with: { type: 'json' } });")]
    public void ParsesScripts(string source) => Script(source);

    [Theory]
    [InlineData("import a, { b as c, 'd e' as f } from './x.js'; import * as ns from 'y'; import 'z'; export { a, c as 'g h' };")]
    [InlineData("export default function () {} export const k = 1; export * from 'm'; export * as n from 'n'; export { x as y } from 'o';")]
    [InlineData("import data from './data.json' with { type: 'json' }; export { default } from './x.js' with { type: 'json' };")]
    [InlineData("const x = await fetch(u); for await (const y of z); import.meta.url;")]
    [InlineData("export default class {} export async function af() {}")]
    public void ParsesModules(string source) => Module(source);

    [Theory]
    [InlineData("a = 1 +", "Unexpected end of input")]
    [InlineData("1 = 2", "Invalid left-hand side in assignment")]
    [InlineData("({a: 1} = b)", "Invalid destructuring assignment target")]
    [InlineData("({a = 1})", "Invalid shorthand property initializer")]
    [InlineData("({__proto__: 1, __proto__: 2})", "Duplicate __proto__ fields are not allowed in object literals")]
    [InlineData("let a; var a;", "Identifier 'a' has already been declared")]
    [InlineData("function* g() { var yield; }", "Unexpected identifier 'yield'")]
    [InlineData("async function f() { var await; }", "Unexpected reserved word")]
    [InlineData("class A { constructor() {} constructor() {} }", "A class may only have one constructor")]
    [InlineData("class A { m() { this.#x; } }", "Private field '#x' must be declared in an enclosing class")]
    [InlineData("/(?<a>x)(?<a>y)/", "Invalid regular expression: /(?<a>x)(?<a>y)/: Duplicate capture group name")]
    [InlineData("/a{2,1}/", "Invalid regular expression: /a{2,1}/: numbers out of order in {} quantifier")]
    [InlineData("/x/gg", "Invalid regular expression flags")]
    [InlineData("`\\unicode`", "Invalid Unicode escape sequence")]
    [InlineData("break;", "Illegal break statement")]
    [InlineData("return 1", "Illegal return statement")]
    [InlineData("a ?? b || c", "Unexpected token '||'")]
    [InlineData("-a ** 2", "Unary operator used immediately before exponentiation expression. Parenthesis must be used to disambiguate operator precedence")]
    [InlineData("new.target", "new.target expression is not allowed here")]
    [InlineData("super.x", "'super' keyword unexpected here")]
    [InlineData("1_", "Numeric separators are not allowed at the end of numeric literals")]
    [InlineData("3in x", "Invalid or unexpected token")]
    [InlineData("function f(a, a) { 'use strict'; }", "Duplicate parameter name not allowed in this context")]
    [InlineData("function f(a = 1) { 'use strict'; }", "Illegal 'use strict' directive in function with non-simple parameter list")]
    [InlineData("import x from 'y';", "Cannot use import statement outside a module")]
    public void RejectsWithChromeLikeMessages(string source, string message) => Assert.Equal(message, ScriptError(source).Message);

    [Theory]
    [InlineData("with (o) {}", "Strict mode code may not include a with statement")]
    [InlineData("var x = 010;", "Octal literals are not allowed in strict mode.")]
    [InlineData("'\\07'", "Octal escape sequences are not allowed in strict mode.")]
    [InlineData("var let = 1;", "Unexpected strict mode reserved word")]
    [InlineData("eval = 1", "Unexpected eval or arguments in strict mode")]
    [InlineData("delete x;", "Delete of an unqualified identifier in strict mode.")]
    [InlineData("if (a) function f() {}", "Unexpected token 'function'")]
    public void AppliesStrictModeRules(string source, string message)
    {
        Script(source, strict: false);
        Assert.Equal(message, ScriptError(source, strict: true).Message);
    }

    [Fact]
    public void UseStrictDirectiveMakesTheFunctionStrict()
    {
        var program = Script("function f() { 'use strict'; return 1; } function g() { return 010; }");
        var f = (FunctionDeclaration)program.Body[0];
        Assert.True(f.Strict);
        Assert.Equal("use strict", ((ExpressionStatement)((FunctionBody)f.Body).Body[0]).Directive);
        Assert.False(((FunctionDeclaration)program.Body[1]).Strict);
        Assert.Equal("Octal literals are not allowed in strict mode.", ScriptError("function f() { 'use strict'; return 010; }").Message);
        Assert.Equal("Octal escape sequences are not allowed in strict mode.", ScriptError("function f() { '\\07'; 'use strict'; }").Message);
    }

    [Fact]
    public void ModulesAreStrictAndRejectHtmlComments()
    {
        Assert.True(Module("x").Strict);
        Assert.False(JavaScriptParser.ParseModule("<!-- x").Success);
        Assert.False(JavaScriptParser.ParseScript("<!-- x", new ParserOptions { HtmlComments = false }).Success);
        Assert.False(JavaScriptParser.ParseModule("export { a };").Success);
        Assert.False(JavaScriptParser.ParseModule("var await;").Success);
    }

    [Fact]
    public void LiteralsCarryTheirValues()
    {
        var program = Script("1_0.5e1; 0x10n; 'a\\u{1F600}\\x41'; /a+/gi; null; true;");
        var values = program.Body.Select(s => (Literal)((ExpressionStatement)s).Expression).ToArray();
        Assert.Equal(105.0, values[0].Value);
        Assert.Equal(new BigInteger(16), values[1].Value);
        Assert.Equal("a\U0001F600A", values[2].Value);
        Assert.Equal(new RegExpValue("a+", "gi"), values[3].Regex);
        Assert.Equal(LiteralKind.Null, values[4].Kind);
        Assert.Equal(true, values[5].Value);
    }

    // ----- Declared names -----

    [Fact]
    public void ScopesListTheDeclaredNamesAndFacts()
    {
        var program = Script("var a; let b; const c = 1; class D {} function e(p, {q}, ...r) { var v; let l; arguments; { let inner; } return () => this; } eval('x');");
        var top = program.Scope;
        Assert.Equal(ScopeKind.Script, top.Kind);
        Assert.Equal(["a", "e"], top.VarNames.Order(StringComparer.Ordinal));
        Assert.Equal(["D", "b", "c"], top.LexicalNames.Order(StringComparer.Ordinal));
        Assert.True(top.HasDirectEval);

        var e = (FunctionDeclaration)program.Body[4];
        Assert.Equal(["p", "q", "r"], e.Scope.ParameterNames);
        Assert.Equal(["v"], e.Scope.VarNames);
        Assert.Equal(["l"], e.Scope.LexicalNames);
        Assert.True(e.Scope.UsesArguments);
        Assert.True(e.Scope.UsesThis);
        Assert.False(e.Scope.HasSimpleParameters);
        Assert.False(e.Scope.HasDirectEval);

        var block = (BlockStatement)((FunctionBody)e.Body).Body[3];
        Assert.Equal(ScopeKind.Block, block.Scope!.Kind);
        Assert.Equal(["inner"], block.Scope.LexicalNames);

        var arrow = (ArrowFunctionExpression)((ReturnStatement)((FunctionBody)e.Body).Body[4]).Argument!;
        Assert.Equal(ScopeKind.Arrow, arrow.Scope.Kind);
        Assert.True(arrow.Scope.UsesThis);
    }

    [Fact]
    public void ScopesReportAwaitAndYield()
    {
        var program = Module("import { x } from 'y'; await x; function* g() { yield 1; } async function f() { await 1; }");
        Assert.Equal(ScopeKind.Module, program.Scope.Kind);
        Assert.Equal([new DeclaredName("x", DeclarationKind.Import, true)], program.Scope.Declarations.Where(d => d.Kind == DeclarationKind.Import));
        Assert.True(program.Scope.ContainsAwait);
        var g = (FunctionDeclaration)program.Body[2];
        Assert.True(g.Scope.ContainsYield);
        Assert.False(g.Scope.ContainsAwait);
        Assert.True(((FunctionDeclaration)program.Body[3]).Scope.ContainsAwait);
    }

    [Fact]
    public void ParsesImportPhases()
    {
        var program = Module("""
            import defer * as ns from './a.js';
            import source x from './b.wasm';
            import source from from './c.wasm';
            import source from './d.js';
            import defer from './e.js';
            import { defer as d } from './f.js';
            import.defer('./g.js'); import.source('./h.wasm'); import('./i.js');
            """);
        var imports = program.Body.OfType<ImportDeclaration>().ToArray();
        Assert.Equal([ImportPhase.Defer, ImportPhase.Source, ImportPhase.Source, ImportPhase.Evaluation, ImportPhase.Evaluation, ImportPhase.Evaluation],
            imports.Select(i => i.Phase));
        Assert.Equal("ns", Assert.IsType<ImportNamespaceSpecifier>(Assert.Single(imports[0].Specifiers)).Local.Name);
        Assert.Equal("x", Assert.IsType<ImportDefaultSpecifier>(Assert.Single(imports[1].Specifiers)).Local.Name);
        Assert.Equal("from", Assert.IsType<ImportDefaultSpecifier>(Assert.Single(imports[2].Specifiers)).Local.Name);
        Assert.Equal("source", Assert.IsType<ImportDefaultSpecifier>(Assert.Single(imports[3].Specifiers)).Local.Name);
        Assert.Equal("defer", Assert.IsType<ImportDefaultSpecifier>(Assert.Single(imports[4].Specifiers)).Local.Name);
        Assert.Equal("d", Assert.IsType<ImportSpecifier>(Assert.Single(imports[5].Specifiers)).Local.Name);
        var calls = program.Body.OfType<ExpressionStatement>().Select(e => (ImportExpression)e.Expression).ToArray();
        Assert.Equal([ImportPhase.Defer, ImportPhase.Source, ImportPhase.Evaluation], calls.Select(c => c.Phase));
        Assert.Equal(ImportPhase.Defer, ((ImportExpression)((ExpressionStatement)Script("import.defer('./a.js');").Body[0]).Expression).Phase);
    }

    [Theory]
    [InlineData("import defer x from './a.js';")]
    [InlineData("import defer { x } from './a.js';")]
    [InlineData("import x, defer * as ns from './a.js';")]
    [InlineData("import defer x, * as ns from './a.js';")]
    [InlineData("export defer * as ns from './a.js';")]
    [InlineData("import source x, { y } from './a.js';")]
    [InlineData("import source * as ns from './a.js';")]
    [InlineData("import source { x } from './a.js';")]
    [InlineData("new import.defer('./a.js');")]
    [InlineData("import.source();")]
    [InlineData("import.defer(...['./a.js']);")]
    [InlineData("import.defer;")]
    [InlineData("import.source('./a.js') = 1;")]
    public void RejectsInvalidImportPhases(string source) => Assert.False(JavaScriptParser.ParseModule(source).Success, source);

    // ----- Limits -----

    private const int Deep = 100_000;

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    public static TheoryData<string, string> DeeplyNestedSources => new()
    {
        { "array literal", new string('[', Deep) + new string(']', Deep) },
        { "parentheses", new string('(', Deep) + "1" + new string(')', Deep) },
        { "object literal", "x = " + Repeat("{a:", Deep) + "1" + new string('}', Deep) },
        { "var array pattern", "var " + new string('[', Deep) + "x" + new string(']', Deep) + " = y;" },
        { "let object pattern", "let " + Repeat("{a:", Deep) + "x" + new string('}', Deep) + " = y;" },
        { "parameter pattern", "function f(" + new string('[', Deep) + "x" + new string(']', Deep) + ") {}" },
        { "assignment pattern", new string('[', Deep) + "x" + new string(']', Deep) + " = y;" },
        { "regex groups", "/" + new string('(', Deep) + new string(')', Deep) + "/" },
        { "regex lookaheads", "/" + Repeat("(?=", Deep) + new string(')', Deep) + "/u" },
        { "regex v-flag classes", "/" + new string('[', Deep) + "a" + new string(']', Deep) + "/v" },
        { "blocks", new string('{', Deep) + new string('}', Deep) },
        { "templates", Repeat("`${", Deep) + "1" + Repeat("}`", Deep) },
        { "arrows", Repeat("a => ", Deep) + "1" },
        { "unary operators", new string('!', Deep) + "1" },
        { "new expressions", Repeat("new ", Deep) + "a" },
        { "class heritage", Repeat("(class extends ", Deep) + "a" + Repeat("{})", Deep) },
        { "exponent chain", Repeat("a ** ", Deep) + "a" },
    };

    [Theory]
    [MemberData(nameof(DeeplyNestedSources))]
    public void DeepNestingEndsWithASyntaxErrorNotAStackOverflow(string kind, string source)
    {
        var result = JavaScriptParser.ParseScript(source);
        Assert.False(result.Success, kind);
        Assert.EndsWith("Maximum call stack size exceeded", result.Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ModerateNestingParses()
    {
        Script("var " + new string('[', 500) + "x" + new string(']', 500) + " = y; /" + new string('(', 500) + new string(')', 500) + "/;");
        Script(new string('(', 500) + "1" + new string(')', 500));
    }

    // ----- Explicit resource management and decorators (#1470) -----

    [Fact]
    public void UsingAndAwaitUsingAreDeclarationsOnlyWhereTheGrammarAllowsThem()
    {
        var block = (BlockStatement)Script("{ using a = f(), b = g(); }").Body[0];
        var declaration = (VariableDeclaration)block.Body[0];
        Assert.Equal(VariableKind.Using, declaration.Kind);
        Assert.Equal(2, declaration.Declarations.Count);
        var function = (FunctionDeclaration)Script("async function f() { for (await using x of y) {} await using z = w; }").Body[0];
        var body = ((FunctionBody)function.Body).Body;
        Assert.Equal(VariableKind.AwaitUsing, ((VariableDeclaration)((ForOfStatement)body[0]).Left).Kind);
        Assert.Equal(VariableKind.AwaitUsing, ((VariableDeclaration)body[1]).Kind);
        Assert.Equal(VariableKind.Using, ((VariableDeclaration)Module("using m = r;").Body[0]).Kind);

        // using as an identifier stays an identifier.
        Assert.IsType<ExpressionStatement>(((BlockStatement)Script("{ using[0] = 1; }").Body[0]).Body[0]);
        Assert.IsType<ForOfStatement>(Script("var using, of = [[1]]; for (using of of [0]) {}").Body[1]);
        Assert.IsType<ExpressionStatement>(((BlockStatement)Script("{ using\nlet = 1; }").Body[0]).Body[0]);

        ScriptError("using x = null;");
        ScriptError("{ using x; }");
        ScriptError("{ using x = null, [y] = z; }");
        ScriptError("for (using x in y) {}");
        ScriptError("switch (1) { case 1: using x = null; }");
        ScriptError("if (true) using x = null;");
    }

    [Fact]
    public void DecoratorsAndAutoAccessorsAreKeptOnTheClassAndItsElements()
    {
        var program = Script("@a.b @(c) @d(1) class C { @e m() {} @f static accessor #x = 1; accessor\ny; }");
        var declaration = (ClassDeclaration)program.Body[0];
        Assert.Equal(3, declaration.Decorators.Count);
        Assert.IsType<MemberExpression>(declaration.Decorators[0]);
        Assert.IsType<ParenthesizedExpression>(declaration.Decorators[1]);
        Assert.IsType<CallExpression>(declaration.Decorators[2]);
        var method = (MethodDefinition)declaration.Body.Body[0];
        Assert.Single(method.Decorators);
        var accessor = (PropertyDefinition)declaration.Body.Body[1];
        Assert.True(accessor.Accessor);
        Assert.True(accessor.Static);
        Assert.IsType<PrivateIdentifier>(accessor.Key);
        Assert.False(((PropertyDefinition)declaration.Body.Body[2]).Accessor);
        Assert.Equal("accessor", ((Identifier)((PropertyDefinition)declaration.Body.Body[2]).Key).Name);
        var expression = ((ExpressionStatement)Script("(@x class {});").Body[0]).Expression;
        Assert.Single((expression as ClassExpression ?? (ClassExpression)((ParenthesizedExpression)expression).Expression).Decorators);
        Assert.Single(((ClassDeclaration)((ExportNamedDeclaration)Module("export @x class D {}").Body[0]).Declaration!).Decorators);
        Assert.Single(((ClassDeclaration)((ExportNamedDeclaration)Module("@x export class D {}").Body[0]).Declaration!).Decorators);

        ScriptError("class C { @x constructor() {} }");
        ScriptError("class C { @x static {} }");
        ScriptError("@x let y = 1;");
        ScriptError("class C { accessor m() {} }");

        // Decorators before export belong to the class right after it, never to a class further on.
        foreach (var source in new[]
        {
            "@dec export const x = class {};", "@dec export function f() { return class {}; }", "@a export const x = @b class {};",
            "@dec export default function () { return class {}; }", "@dec export default (class {});", "@dec export { x }; var x;",
            "@a export @b class D {}",
        })
        {
            Assert.False(JavaScriptParser.ParseModule(source).Success, $"expected a SyntaxError for: {source}");
        }

        Assert.Single(((ClassDeclaration)((ExportDefaultDeclaration)Module("@x export default class {}").Body[0]).Declaration).Decorators);
    }
}
