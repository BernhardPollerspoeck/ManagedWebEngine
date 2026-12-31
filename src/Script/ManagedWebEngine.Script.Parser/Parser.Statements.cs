namespace ManagedWebEngine.Script.Parser;

internal sealed partial class Parser
{
    private const int FuncStatement = 1, FuncHangingStatement = 2, FuncNullableId = 4;

    /// <summary>The start of an identifier that begins an expression statement: it may be a label (<c>arguments:</c>).</summary>
    private int labelCandidateStart = -1;

    private bool IsLet(string? context = null)
    {
        if (!IsContextual("let"))
        {
            return false;
        }

        var next = SkipWhiteSpaceFrom(pos, out _);
        var nextCh = FullCharCodeAt(next);
        if (nextCh is '[' or '\\')
        {
            return true;
        }

        if (context is not null)
        {
            return false;
        }

        if (nextCh == '{' || nextCh > 0xFFFF && IsIdentifierStart(nextCh))
        {
            return true;
        }

        if (nextCh >= 0 && IsIdentifierStart(nextCh))
        {
            var p = next + 1;
            while (p < input.Length && IsIdentifierChar(nextCh = FullCharCodeAt(p)))
            {
                p += nextCh > 0xFFFF ? 2 : 1;
            }

            if (CharAt(p) == '\\')
            {
                return true;
            }

            var ident = input[next..p];
            return ident is not ("in" or "instanceof");
        }

        return false;
    }

    /// <summary>The next statement list item is a <c>using</c> declaration: <c>using</c>, no line break, a binding identifier.</summary>
    private bool IsUsingDeclaration(bool isForHead)
    {
        if (!IsContextual("using"))
        {
            return false;
        }

        var next = SkipWhiteSpaceFrom(pos, out var newline);
        return !newline && IsUsingBindingAt(next, isForHead);
    }

    /// <summary>The next statement list item is an <c>await using</c> declaration (only where <c>await</c> is an operator).</summary>
    private bool IsAwaitUsingDeclaration()
    {
        if (!CanAwait || !IsContextual("await"))
        {
            return false;
        }

        var next = SkipWhiteSpaceFrom(pos, out var newline);
        if (newline || string.CompareOrdinal(input, next, "using", 0, 5) != 0 ||
            next + 5 < input.Length && IsIdentifierChar(FullCharCodeAt(next + 5)))
        {
            return false;
        }

        var after = SkipWhiteSpaceFrom(next + 5, out newline);
        return !newline && IsUsingBindingAt(after, isForHead: false);
    }

    /// <summary>
    /// A binding identifier of a using declaration starts at <paramref name="p"/>: not <c>in</c> or <c>instanceof</c>
    /// (then <c>using</c> is an operand), and in a for head not <c>of</c> unless an initializer follows
    /// (<c>for (using of of [])</c> is a for-of over <c>of[...]</c> with the target <c>using</c>).
    /// </summary>
    private bool IsUsingBindingAt(int p, bool isForHead)
    {
        var ch = FullCharCodeAt(p);
        if (ch == '\\')
        {
            return true;
        }

        if (ch < 0 || !IsIdentifierStart(ch))
        {
            return false;
        }

        var end = p;
        while (end < input.Length && IsIdentifierChar(ch = FullCharCodeAt(end)))
        {
            end += ch > 0xFFFF ? 2 : 1;
        }

        if (CharAt(end) == '\\')
        {
            return true;
        }

        var ident = input[p..end];
        if (ident is "in" or "instanceof")
        {
            return false;
        }

        return !isForHead || ident != "of" || CharAt(SkipWhiteSpaceFrom(end, out _)) == '=';
    }

    /// <summary><c>using</c> or <c>await using</c> as a statement list item.</summary>
    private Statement ParseUsingDeclaration(SourcePosition s, string? context, bool topLevel, bool switchCaseItem)
    {
        var isAwait = IsContextual("await");
        if (context is not null)
        {
            throw Unexpected();
        }

        if (switchCaseItem)
        {
            throw Raise(start, "Using declarations are not allowed directly in a switch case clause");
        }

        if (topLevel && !inModule)
        {
            throw Raise(start, "Using declarations are not allowed at the top level of a script");
        }

        Next();
        if (isAwait)
        {
            CurrentVarScope.Info.ContainsAwait = true;
            Next();
        }

        var declaration = ParseVar(s, isFor: false, isAwait ? VariableKind.AwaitUsing : VariableKind.Using);
        Semicolon();
        return Done(declaration, s);
    }

    /// <summary>The decorators before a class or class element: <c>@a.b</c>, <c>@a.b(args)</c>, <c>@(expression)</c>.</summary>
    private IReadOnlyList<Expression> ParseDecorators()
    {
        var decorators = new List<Expression>();
        while (type == TokenType.At)
        {
            var s = startLoc;
            Next();
            Expression expression;
            if (type == TokenType.ParenL)
            {
                Next();
                var inner = ParseExpression();
                Expect(TokenType.ParenR);
                expression = Done(new ParenthesizedExpression(inner), s);
            }
            else
            {
                expression = ParseIdent(false);
                while (Eat(TokenType.Dot))
                {
                    Expression property = type == TokenType.PrivateId ? ParsePrivateIdent(declaring: false) : ParseIdent(true);
                    expression = Done(new MemberExpression(expression, property, false, false), s);
                }

                if (Eat(TokenType.ParenL))
                {
                    var arguments = NonNull(ParseExprList(TokenType.ParenR, allowTrailingComma: true, allowEmpty: false, null));
                    expression = Done(new CallExpression(expression, arguments, false), s);
                }
            }

            decorators.Add(expression);
        }

        return decorators.ToArray();
    }

    /// <summary>The decorators parsed before <c>class</c> (or <c>export</c>), for the class <see cref="ParseClass"/> parses next.</summary>
    private IReadOnlyList<Expression>? pendingDecorators;

    /// <summary>The statement <see cref="ParseStatement"/> parses next is directly in a case or default clause.</summary>
    private bool switchCaseItem;

    private bool IsAsyncFunction()
    {
        if (!IsContextual("async"))
        {
            return false;
        }

        var next = SkipWhiteSpaceFrom(pos, out var newline);
        return !newline && string.CompareOrdinal(input, next, "function", 0, 8) == 0 &&
            (next + 8 == input.Length || !IsIdentifierChar(FullCharCodeAt(next + 8)));
    }

    private Statement ParseStatement(string? context, bool topLevel = false)
    {
        CheckStack();
        var startType = type;
        var s = startLoc;
        var kind = VariableKind.Var;
        var inSwitchCase = switchCaseItem;
        switchCaseItem = false;
        if (IsUsingDeclaration(isForHead: false) || IsAwaitUsingDeclaration())
        {
            return ParseUsingDeclaration(s, context, topLevel, inSwitchCase);
        }

        if (IsLet(context))
        {
            startType = TokenType.Var;
            kind = VariableKind.Let;
        }
        else if (type == TokenType.Const)
        {
            kind = VariableKind.Const;
        }

        switch (startType)
        {
            case TokenType.Break:
            case TokenType.Continue:
                return ParseBreakContinue(s, startType == TokenType.Break);
            case TokenType.Debugger:
                Next();
                Semicolon();
                return Done(new DebuggerStatement(), s);
            case TokenType.Do:
            {
                Next();
                labels.Add(new Label(string.Empty, 1, -1));
                var body = ParseStatement("do");
                labels.RemoveAt(labels.Count - 1);
                Expect(TokenType.While);
                var test = ParseParenExpression();
                Eat(TokenType.Semi);
                return Done(new DoWhileStatement(body, test), s);
            }

            case TokenType.For:
                return ParseForStatement(s);
            case TokenType.Function:
                if (context is not null && (strict || context is not ("if" or "label")))
                {
                    throw Unexpected();
                }

                Next();
                return (Statement)ParseFunction(s, FuncStatement | (context is null ? 0 : FuncHangingStatement), false, false);
            case TokenType.Class:
                if (context is not null)
                {
                    throw Unexpected();
                }

                return (Statement)ParseClass(s, isStatement: true, nullableId: false);
            case TokenType.At:
            {
                if (context is not null || pendingDecorators is not null)
                {
                    throw Unexpected();
                }

                var decorators = ParseDecorators();
                if (type == TokenType.Export && inModule && topLevel)
                {
                    return ParseExport(s, decorators);
                }

                if (type != TokenType.Class)
                {
                    throw Unexpected();
                }

                pendingDecorators = decorators;
                return (Statement)ParseClass(s, isStatement: true, nullableId: false);
            }
            case TokenType.If:
            {
                Next();
                var test = ParseParenExpression();
                var consequent = ParseStatement("if");
                var alternate = Eat(TokenType.Else) ? ParseStatement("if") : null;
                return Done(new IfStatement(test, consequent, alternate), s);
            }

            case TokenType.Return:
            {
                if (!InFunction)
                {
                    throw Raise(start, "Illegal return statement");
                }

                Next();
                Expression? argument = null;
                if (!Eat(TokenType.Semi) && !InsertSemicolon())
                {
                    argument = ParseExpression();
                    Semicolon();
                }

                return Done(new ReturnStatement(argument), s);
            }

            case TokenType.Switch:
                return ParseSwitch(s);
            case TokenType.Throw:
            {
                Next();
                if (newlineBefore)
                {
                    throw Raise(lastTokEnd, "Illegal newline after throw");
                }

                var argument = ParseExpression();
                Semicolon();
                return Done(new ThrowStatement(argument), s);
            }

            case TokenType.Try:
                return ParseTry(s);
            case TokenType.Const:
            case TokenType.Var:
            {
                if (context is not null && kind != VariableKind.Var)
                {
                    throw Unexpected();
                }

                Next();
                var declaration = ParseVar(s, isFor: false, kind);
                Semicolon();
                return Done(declaration, s);
            }

            case TokenType.While:
            {
                Next();
                var test = ParseParenExpression();
                labels.Add(new Label(string.Empty, 1, -1));
                var body = ParseStatement("while");
                labels.RemoveAt(labels.Count - 1);
                return Done(new WhileStatement(test, body), s);
            }

            case TokenType.With:
            {
                if (strict)
                {
                    throw Raise(start, "Strict mode code may not include a with statement");
                }

                Next();
                var obj = ParseParenExpression();
                var body = ParseStatement("with");
                return Done(new WithStatement(obj, body), s);
            }

            case TokenType.BraceL:
                return ParseBlock(createScope: true);
            case TokenType.Semi:
                Next();
                return Done(new EmptyStatement(), s);
            case TokenType.Export:
            case TokenType.Import:
                if (startType == TokenType.Import)
                {
                    var next = SkipWhiteSpaceFrom(pos, out _);
                    if (CharAt(next) is '(' or '.')
                    {
                        var expression = ParseExpression();
                        Semicolon();
                        return Done(new ExpressionStatement(expression, null), s);
                    }
                }

                if (!inModule)
                {
                    throw Raise(start, startType == TokenType.Import ? "Cannot use import statement outside a module" : "Unexpected token 'export'");
                }

                if (!topLevel)
                {
                    throw Unexpected();
                }

                return startType == TokenType.Import ? ParseImport(s) : ParseExport(s);
            default:
            {
                if (IsAsyncFunction())
                {
                    if (context is not null)
                    {
                        throw Unexpected();
                    }

                    Next();
                    Next();
                    return (Statement)ParseFunction(s, FuncStatement, false, true);
                }

                var maybeName = value;
                labelCandidateStart = startType == TokenType.Name ? start : -1;
                var expr = ParseExpression();
                if (startType == TokenType.Name && expr is Identifier && type == TokenType.Colon)
                {
                    Next();
                    return ParseLabeledStatement(s, maybeName, (Identifier)expr, context);
                }

                Semicolon();
                return Done(new ExpressionStatement(expr, null), s);
            }
        }
    }

    private Statement ParseBreakContinue(SourcePosition s, bool isBreak)
    {
        Next();
        Identifier? label = null;
        if (!Eat(TokenType.Semi) && !InsertSemicolon())
        {
            if (type != TokenType.Name)
            {
                throw Unexpected();
            }

            label = ParseIdent(false);
            Semicolon();
        }

        var found = false;
        foreach (var lab in labels)
        {
            if (label is null || lab.Name == label.Name)
            {
                if (lab.Kind != 0 && (isBreak || lab.Kind == 1))
                {
                    found = true;
                    break;
                }

                if (label is not null && isBreak)
                {
                    found = true;
                    break;
                }
            }
        }

        if (!found)
        {
            throw Raise(s.Offset, label is not null && !labels.Any(l => l.Name == label.Name) ? $"Undefined label '{label.Name}'"
                : isBreak ? "Illegal break statement" : "Illegal continue statement: no surrounding iteration statement");
        }

        return isBreak ? Done(new BreakStatement(label), s) : Done(new ContinueStatement(label), s);
    }

    private Statement ParseForStatement(SourcePosition s)
    {
        Next();
        var awaitAt = CanAwait && EatContextual("await") ? lastTokStart : -1;
        labels.Add(new Label(string.Empty, 1, -1));
        var scope = EnterScope(0);
        Expect(TokenType.ParenL);
        if (type == TokenType.Semi)
        {
            if (awaitAt > -1)
            {
                throw Unexpected(awaitAt);
            }

            return ParseFor(s, null, scope);
        }

        var usingKind = IsUsingDeclaration(isForHead: true) ? VariableKind.Using
            : IsAwaitUsingDeclaration() ? VariableKind.AwaitUsing : (VariableKind?)null;
        if (usingKind is { } declaredUsing)
        {
            var initStart = startLoc;
            Next();
            if (declaredUsing == VariableKind.AwaitUsing)
            {
                CurrentVarScope.Info.ContainsAwait = true;
                Next();
            }

            var init = Done(ParseVar(initStart, isFor: true, declaredUsing), initStart);
            if (type == TokenType.In)
            {
                throw Raise(init.Start.Offset, "The left-hand side of a for-in loop may not be a using declaration.");
            }

            if (IsContextual("of") && init.Declarations.Count == 1)
            {
                return ParseForIn(s, init, awaitAt > -1, scope);
            }

            if (awaitAt > -1)
            {
                throw Unexpected(awaitAt);
            }

            return ParseFor(s, init, scope);
        }

        var isLet = IsLet();
        if (type is TokenType.Var or TokenType.Const || isLet)
        {
            var initStart = startLoc;
            var kind = isLet ? VariableKind.Let : type == TokenType.Const ? VariableKind.Const : VariableKind.Var;
            Next();
            var init = Done(ParseVar(initStart, isFor: true, kind), initStart);
            if ((type == TokenType.In || IsContextual("of")) && init.Declarations.Count == 1)
            {
                var isAwait = false;
                if (type == TokenType.In)
                {
                    if (awaitAt > -1)
                    {
                        throw Unexpected(awaitAt);
                    }
                }
                else
                {
                    isAwait = awaitAt > -1;
                }

                return ParseForIn(s, init, isAwait, scope);
            }

            if (awaitAt > -1)
            {
                throw Unexpected(awaitAt);
            }

            return ParseFor(s, init, scope);
        }

        var startsWithLet = IsContextual("let");
        var isForOf = false;
        var hadEsc = containsEsc;
        var errors = new DestructuringErrors();
        var initPos = start;
        forAwaitInit = awaitAt > -1;
        var initExpr = awaitAt > -1 ? ParseExprSubscripts(errors, forInit: true) : ParseExpression(forInit: true, errors);
        forAwaitInit = false;
        if (type == TokenType.In || (isForOf = IsContextual("of")))
        {
            var isAwait = false;
            if (awaitAt > -1)
            {
                if (type == TokenType.In)
                {
                    throw Unexpected(awaitAt);
                }

                isAwait = true;
            }
            else if (isForOf && initExpr.Start.Offset == initPos && !hadEsc && initExpr is Identifier { Name: "async" })
            {
                throw Unexpected();
            }

            if (startsWithLet && isForOf)
            {
                throw Raise(initExpr.Start.Offset, "The left-hand side of a for-of loop may not be 'let'.");
            }

            var target = ToAssignable(initExpr, false, errors);
            CheckLValPattern(target, BindNone, null, DeclarationKind.Var);
            return ParseForIn(s, target, isAwait, scope);
        }

        CheckExpressionErrors(errors, true);
        if (awaitAt > -1)
        {
            throw Unexpected(awaitAt);
        }

        return ParseFor(s, initExpr, scope);
    }

    private Statement ParseFor(SourcePosition s, Node? init, ScopeInfo scope)
    {
        Expect(TokenType.Semi);
        var test = type == TokenType.Semi ? null : ParseExpression();
        Expect(TokenType.Semi);
        var update = type == TokenType.ParenR ? null : ParseExpression();
        Expect(TokenType.ParenR);
        var body = ParseStatement("for");
        ExitScope();
        labels.RemoveAt(labels.Count - 1);
        return Done(new ForStatement(init, test, update, body, scope), s);
    }

    private Statement ParseForIn(SourcePosition s, Node init, bool isAwait, ScopeInfo scope)
    {
        var isForIn = type == TokenType.In;
        Next();
        if (init is VariableDeclaration declaration && declaration.Declarations[0].Init is not null &&
            (!isForIn || strict || declaration.Kind != VariableKind.Var || declaration.Declarations[0].Id is not Identifier))
        {
            throw Raise(init.Start.Offset, $"{(isForIn ? "for-in" : "for-of")} loop variable declaration may not have an initializer.");
        }

        var right = isForIn ? ParseExpression() : ParseMaybeAssign();
        Expect(TokenType.ParenR);
        var body = ParseStatement("for");
        ExitScope();
        labels.RemoveAt(labels.Count - 1);
        return isForIn ? Done(new ForInStatement(init, right, body, scope), s) : Done(new ForOfStatement(init, right, body, isAwait, scope), s);
    }

    private VariableDeclaration ParseVar(SourcePosition s, bool isFor, VariableKind kind)
    {
        var declarations = new List<VariableDeclarator>();
        while (true)
        {
            var ds = startLoc;
            var isUsing = kind is VariableKind.Using or VariableKind.AwaitUsing;
            if (isUsing && type != TokenType.Name)
            {
                throw Unexpected();
            }

            var id = ParseBindingAtom();
            CheckLValPattern(id, kind == VariableKind.Var ? BindVar : BindLexical, null,
                kind switch { VariableKind.Var => DeclarationKind.Var, VariableKind.Let => DeclarationKind.Let, _ => DeclarationKind.Const });
            Expression? init = null;
            if (Eat(TokenType.Eq))
            {
                init = ParseMaybeAssign(isFor);
            }
            else if (kind == VariableKind.Const && !(type == TokenType.In || IsContextual("of")))
            {
                throw Raise(lastTokEnd, "Missing initializer in const declaration");
            }
            else if (isUsing && !(isFor && IsContextual("of")))
            {
                throw Raise(lastTokEnd, "Missing initializer in using declaration");
            }
            else if (id is not Identifier && !(isFor && (type == TokenType.In || IsContextual("of"))))
            {
                throw Raise(lastTokEnd, "Missing initializer in destructuring declaration");
            }

            declarations.Add(Done(new VariableDeclarator(id, init), ds));
            if (!Eat(TokenType.Comma))
            {
                break;
            }
        }

        return new VariableDeclaration(kind, declarations.ToArray()) { Start = s };
    }

    private Statement ParseSwitch(SourcePosition s)
    {
        Next();
        var discriminant = ParseParenExpression();
        var cases = new List<SwitchCase>();
        Expect(TokenType.BraceL);
        labels.Add(new Label(string.Empty, 2, -1));
        var scope = EnterScope(0);
        var sawDefault = false;
        while (type != TokenType.BraceR)
        {
            if (type is not (TokenType.Case or TokenType.Default))
            {
                throw Unexpected();
            }

            var cs = startLoc;
            var isCase = type == TokenType.Case;
            Next();
            Expression? test = null;
            if (isCase)
            {
                test = ParseExpression();
            }
            else
            {
                if (sawDefault)
                {
                    throw Raise(lastTokStart, "More than one default clause in switch statement");
                }

                sawDefault = true;
            }

            Expect(TokenType.Colon);
            var consequent = new List<Statement>();
            while (type is not (TokenType.Case or TokenType.Default or TokenType.BraceR))
            {
                switchCaseItem = true;
                consequent.Add(ParseStatement(null));
            }

            cases.Add(Done(new SwitchCase(test, consequent.ToArray()), cs));
        }

        ExitScope();
        Next();
        labels.RemoveAt(labels.Count - 1);
        return Done(new SwitchStatement(discriminant, cases.ToArray(), scope), s);
    }

    private Statement ParseTry(SourcePosition s)
    {
        Next();
        var block = ParseBlock(createScope: true);
        CatchClause? handler = null;
        if (type == TokenType.Catch)
        {
            var cs = startLoc;
            Next();
            Expression? param = null;
            ScopeInfo scope;
            if (Eat(TokenType.ParenL))
            {
                param = ParseBindingAtom();
                var simple = param is Identifier;
                scope = EnterScope(simple ? ScopeSimpleCatch : 0, ScopeKind.Catch);
                CheckLValPattern(param, simple ? BindSimpleCatch : BindLexical, null, DeclarationKind.CatchParameter);
                Expect(TokenType.ParenR);
            }
            else
            {
                scope = EnterScope(0, ScopeKind.Catch);
            }

            var body = ParseBlock(createScope: false);
            ExitScope();
            handler = Done(new CatchClause(param, body, scope), cs);
        }

        var finalizer = Eat(TokenType.Finally) ? ParseBlock(createScope: true) : null;
        if (handler is null && finalizer is null)
        {
            throw Raise(start, "Missing catch or finally after try");
        }

        return Done(new TryStatement(block, handler, finalizer), s);
    }

    private Statement ParseLabeledStatement(SourcePosition s, string name, Identifier expr, string? context)
    {
        foreach (var label in labels)
        {
            if (label.Name == name)
            {
                throw Raise(expr.Start.Offset, $"Label '{name}' has already been declared");
            }
        }

        var kind = type is TokenType.For or TokenType.While or TokenType.Do ? 1 : type == TokenType.Switch ? 2 : 0;
        for (var i = labels.Count - 1; i >= 0; i--)
        {
            var label = labels[i];
            if (label.StatementStart == s.Offset)
            {
                label.StatementStart = start;
                label.Kind = kind;
            }
            else
            {
                break;
            }
        }

        labels.Add(new Label(name, kind, start));
        var body = ParseStatement(context is not null ? (context.Contains("label", StringComparison.Ordinal) ? context : context + "label") : "label");
        labels.RemoveAt(labels.Count - 1);
        return Done(new LabeledStatement(expr, body), s);
    }

    private BlockStatement ParseBlock(bool createScope, bool exitStrict = false)
    {
        var s = startLoc;
        Expect(TokenType.BraceL);
        var scope = createScope ? EnterScope(0) : null;
        var body = new List<Statement>();
        while (type != TokenType.BraceR)
        {
            body.Add(ParseStatement(null));
        }

        if (exitStrict)
        {
            strict = false;
        }

        Next();
        if (createScope)
        {
            ExitScope();
        }

        return Done(new BlockStatement(body.ToArray(), scope), s);
    }

    // ----- Functions -----

    /// <summary>Parses a function after <c>function</c> (and <c>async</c>); the current token is <c>*</c>, the name or <c>(</c>.</summary>
    private Node ParseFunction(SourcePosition s, int statement, bool allowExpressionBody, bool isAsync, bool forInit = false)
    {
        if (type == TokenType.Star && (statement & FuncHangingStatement) != 0)
        {
            throw Unexpected();
        }

        var generator = Eat(TokenType.Star);
        Identifier? id = null;
        if ((statement & FuncStatement) != 0)
        {
            id = (statement & FuncNullableId) != 0 && type != TokenType.Name ? null : ParseIdent(false);
            if (id is not null && (statement & FuncHangingStatement) == 0)
            {
                CheckLValSimple(id, strict || generator || isAsync ? (TreatFunctionsAsVar ? BindVar : BindLexical) : BindFunction, null,
                    DeclarationKind.Function);
            }
        }

        int oldYieldPos = yieldPos, oldAwaitPos = awaitPos, oldAwaitIdentPos = awaitIdentPos;
        yieldPos = awaitPos = awaitIdentPos = 0;
        var scope = EnterScope(FunctionFlags(isAsync, generator));
        if ((statement & FuncStatement) == 0)
        {
            id = type == TokenType.Name ? ParseIdent(false) : null;
        }

        Expect(TokenType.ParenL);
        var parameters = NonNull(ParseBindingList(TokenType.ParenR, allowEmpty: false, allowTrailingComma: true));
        CheckYieldAwaitInDefaultParams();
        var (body, functionStrict) = ParseFunctionBody(id, parameters, scope, isArrow: false, isMethod: false, forInit);
        yieldPos = oldYieldPos;
        awaitPos = oldAwaitPos;
        awaitIdentPos = oldAwaitIdentPos;
        return (statement & FuncStatement) != 0
            ? Done(new FunctionDeclaration(id, parameters, body, generator, isAsync, functionStrict, scope), s)
            : Done(new FunctionExpression(id, parameters, body, generator, isAsync, functionStrict, scope), s);
    }

    private void CheckYieldAwaitInDefaultParams()
    {
        if (yieldPos != 0 && (awaitPos == 0 || yieldPos < awaitPos))
        {
            throw Raise(yieldPos, "Yield expression not allowed in formal parameter");
        }

        if (awaitPos != 0)
        {
            throw Raise(awaitPos, "Illegal await-expression in formal parameters of async function");
        }
    }

    private static bool IsSimpleParamList(IReadOnlyList<Expression> parameters)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            if (parameters[i] is not Identifier)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The body of a function or arrow; ends the function's scope. Returns the body and whether the code is strict.</summary>
    private (Node Body, bool Strict) ParseFunctionBody(
        Identifier? id, IReadOnlyList<Expression> parameters, ScopeInfo scope, bool isArrow, bool isMethod, bool forInit)
    {
        var simple = IsSimpleParamList(parameters);
        scope.HasSimpleParameters = simple;
        Node body;
        var functionStrict = strict;
        if (isArrow && type != TokenType.BraceL)
        {
            CheckParams(parameters, allowDuplicates: false);
            body = ParseMaybeAssign(forInit);
        }
        else
        {
            var oldStrict = strict;
            var useStrict = false;
            if (!oldStrict || !simple)
            {
                useStrict = StrictDirective(end);
                if (useStrict && !simple)
                {
                    throw Raise(start, "Illegal 'use strict' directive in function with non-simple parameter list");
                }
            }

            var oldLabels = labels;
            labels = [];
            if (useStrict)
            {
                strict = true;
            }

            functionStrict = strict;
            CheckParams(parameters, !oldStrict && !useStrict && !isArrow && !isMethod && simple);
            if (strict && id is not null)
            {
                CheckLValSimple(id, BindOutside, null, DeclarationKind.Function);
            }

            var s = startLoc;
            Expect(TokenType.BraceL);
            var statements = new List<Statement>();
            var directives = true;
            while (type != TokenType.BraceR)
            {
                var statement = ParseStatement(null);
                if (directives)
                {
                    directives = AdaptDirective(ref statement);
                }

                statements.Add(statement);
            }

            if (useStrict && !oldStrict)
            {
                strict = false;
            }

            Next();
            body = Done(new FunctionBody(statements.ToArray()), s);
            labels = oldLabels;
        }

        ExitScope();
        return (body, functionStrict);
    }

    private void CheckParams(IReadOnlyList<Expression> parameters, bool allowDuplicates)
    {
        // A single plain parameter cannot clash: no name set for it (most functions and arrows).
        var names = allowDuplicates || parameters.Count == 0 || parameters.Count == 1 && parameters[0] is Identifier
            ? null
            : new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            CheckLValInnerPattern(parameter, BindVar, names, DeclarationKind.Parameter);
        }
    }

    // ----- Classes -----

    private Node ParseClass(SourcePosition s, bool isStatement, bool nullableId)
    {
        CheckStack();
        var classDecorators = pendingDecorators ?? [];
        pendingDecorators = null;
        Next();
        var oldStrict = strict;
        strict = true;
        Identifier? id = null;
        if (type == TokenType.Name)
        {
            id = ParseIdent(false);
            if (isStatement)
            {
                CheckLValSimple(id, BindLexical, null, DeclarationKind.Class);
            }
        }
        else if (isStatement && !nullableId)
        {
            throw Unexpected();
        }

        var superClass = Eat(TokenType.Extends) ? ParseExprSubscripts(null, false) : null;
        EnterClassBody();
        var privateNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var bs = startLoc;
        var members = new List<Node>();
        var hadConstructor = false;
        Expect(TokenType.BraceL);
        while (type != TokenType.BraceR)
        {
            var element = ParseClassElement(superClass is not null);
            if (element is null)
            {
                continue;
            }

            members.Add(element);
            if (element is MethodDefinition { Kind: MethodKind.Constructor })
            {
                if (hadConstructor)
                {
                    throw Raise(element.Start.Offset, "A class may only have one constructor");
                }

                hadConstructor = true;
            }
            else if (element is MethodDefinition { Key: PrivateIdentifier pm } method)
            {
                CheckPrivateConflict(privateNames, pm, method.Kind is MethodKind.Get or MethodKind.Set ? (method.Static ? "s" : "i") + (method.Kind == MethodKind.Get ? "get" : "set") : "true");
            }
            else if (element is PropertyDefinition { Key: PrivateIdentifier pf })
            {
                CheckPrivateConflict(privateNames, pf, "true");
            }
        }

        strict = oldStrict;
        Next();
        var classBody = Done(new ClassBody(members.ToArray()), bs);
        foreach (var name in privateNames.Keys)
        {
            privateNameStack[^1].Declared[name] = "true";
        }

        ExitClassBody();
        return isStatement
            ? Done(new ClassDeclaration(id, superClass, classBody) { Decorators = classDecorators }, s)
            : Done(new ClassExpression(id, superClass, classBody) { Decorators = classDecorators }, s);
    }

    private void CheckPrivateConflict(Dictionary<string, string> map, PrivateIdentifier key, string next)
    {
        map.TryGetValue(key.Name, out var current);
        if (current is "iget" && next is "iset" || current is "iset" && next is "iget" || current is "sget" && next is "sset" || current is "sset" && next is "sget")
        {
            map[key.Name] = "true";
        }
        else if (current is null)
        {
            map[key.Name] = next;
        }
        else
        {
            throw Raise(key.Start.Offset, $"Identifier '#{key.Name}' has already been declared");
        }
    }

    private bool IsClassElementNameStart() =>
        type is TokenType.Name or TokenType.PrivateId or TokenType.Num or TokenType.BigInt or TokenType.String or TokenType.BracketL || IsKeyword(type);

    private Node? ParseClassElement(bool constructorAllowsSuper)
    {
        if (Eat(TokenType.Semi))
        {
            return null;
        }

        var s = startLoc;
        var decorators = type == TokenType.At ? ParseDecorators() : [];
        string? keyName = null;
        var isGenerator = false;
        var isAsync = false;
        var kind = MethodKind.Method;
        var isStatic = false;
        if (EatContextual("static"))
        {
            if (type == TokenType.BraceL && decorators.Count > 0)
            {
                throw Raise(start, "Decorators are not valid here");
            }

            if (Eat(TokenType.BraceL))
            {
                return ParseClassStaticBlock(s);
            }

            if (IsClassElementNameStart() || type == TokenType.Star)
            {
                isStatic = true;
            }
            else
            {
                keyName = "static";
            }
        }

        var isAccessor = false;
        if (keyName is null && EatContextual("accessor"))
        {
            if (IsClassElementNameStart() && !CanInsertSemicolon())
            {
                isAccessor = true;
            }
            else
            {
                keyName = "accessor";
            }
        }

        if (keyName is null && !isAccessor && EatContextual("async"))
        {
            if ((IsClassElementNameStart() || type == TokenType.Star) && !CanInsertSemicolon())
            {
                isAsync = true;
            }
            else
            {
                keyName = "async";
            }
        }

        if (keyName is null && !isAccessor && Eat(TokenType.Star))
        {
            isGenerator = true;
        }

        if (keyName is null && !isAsync && !isGenerator && !isAccessor)
        {
            var lastValue = value;
            if (EatContextual("get") || EatContextual("set"))
            {
                if (IsClassElementNameStart())
                {
                    kind = lastValue == "get" ? MethodKind.Get : MethodKind.Set;
                }
                else
                {
                    keyName = lastValue;
                }
            }
        }

        Expression key;
        bool computed;
        if (keyName is not null)
        {
            computed = false;
            key = new Identifier(keyName) { Start = lastTokStartLoc, End = lastTokEndLoc };
        }
        else if (type == TokenType.PrivateId)
        {
            if (value == "constructor")
            {
                throw Raise(start, "Classes may not have a private field named '#constructor'");
            }

            computed = false;
            key = ParsePrivateIdent(declaring: true);
        }
        else
        {
            (key, computed) = ParsePropertyName();
        }

        if (isAccessor && type == TokenType.ParenL)
        {
            throw Unexpected();
        }

        if (type == TokenType.ParenL || kind != MethodKind.Method || isGenerator || isAsync)
        {
            var isConstructor = !isStatic && CheckKeyName(key, computed, "constructor");
            if (isConstructor && decorators.Count > 0)
            {
                throw Raise(s.Offset, "Decorators are not valid here");
            }

            var allowsDirectSuper = isConstructor && constructorAllowsSuper;
            if (isConstructor && kind != MethodKind.Method)
            {
                throw Raise(key.Start.Offset, "Class constructor may not be an accessor");
            }

            if (isConstructor)
            {
                if (isGenerator)
                {
                    throw Raise(key.Start.Offset, "Class constructor may not be a generator");
                }

                if (isAsync)
                {
                    throw Raise(key.Start.Offset, "Class constructor may not be an async method");
                }

                kind = MethodKind.Constructor;
            }
            else if (isStatic && CheckKeyName(key, computed, "prototype"))
            {
                throw Raise(key.Start.Offset, "Classes may not have a static property named 'prototype'");
            }

            var methodValue = ParseMethod(isGenerator, isAsync, allowsDirectSuper);
            CheckAccessorParams(kind == MethodKind.Get ? PropertyKind.Get : kind == MethodKind.Set ? PropertyKind.Set : PropertyKind.Init, methodValue);
            return Done(new MethodDefinition(key, methodValue, kind, computed, isStatic) { Decorators = decorators }, s);
        }

        if (CheckKeyName(key, computed, "constructor"))
        {
            throw Raise(key.Start.Offset, "Classes may not have a field named 'constructor'");
        }

        if (isStatic && CheckKeyName(key, computed, "prototype"))
        {
            throw Raise(key.Start.Offset, "Classes may not have a static property named 'prototype'");
        }

        Expression? fieldValue = null;
        ScopeInfo? valueScope = null;
        if (Eat(TokenType.Eq))
        {
            valueScope = EnterScope(ScopeClassFieldInit | ScopeSuper);
            fieldValue = ParseMaybeAssign();
            ExitScope();
        }

        Semicolon();
        return Done(new PropertyDefinition(key, fieldValue, computed, isStatic, valueScope) { Decorators = decorators, Accessor = isAccessor }, s);
    }

    private void CheckAccessorParams(PropertyKind kind, FunctionExpression function)
    {
        if (kind == PropertyKind.Get && function.Params.Count != 0)
        {
            throw Raise(function.Start.Offset, "Getter must not have any formal parameters.");
        }

        if (kind == PropertyKind.Set && function.Params.Count != 1)
        {
            throw Raise(function.Start.Offset, "Setter must have exactly one formal parameter.");
        }

        if (kind == PropertyKind.Set && function.Params[0] is RestElement)
        {
            throw Raise(function.Params[0].Start.Offset, "Setter function argument must not be a rest parameter");
        }
    }

    private static bool CheckKeyName(Expression key, bool computed, string name) =>
        !computed && (key is Identifier identifier && identifier.Name == name || key is Literal { Kind: LiteralKind.String } literal && (string)literal.Value! == name);

    private StaticBlock ParseClassStaticBlock(SourcePosition s)
    {
        var oldLabels = labels;
        labels = [];
        var scope = EnterScope(ScopeClassStaticBlock | ScopeSuper);
        var body = new List<Statement>();
        while (type != TokenType.BraceR)
        {
            body.Add(ParseStatement(null));
        }

        Next();
        ExitScope();
        labels = oldLabels;
        return Done(new StaticBlock(body.ToArray(), scope), s);
    }

    // ----- Modules -----

    /// <summary><paramref name="decorators"/>: those before <c>export</c>, valid only when <c>class</c> or <c>default class</c> follows.</summary>
    private Statement ParseExport(SourcePosition s, IReadOnlyList<Expression>? decorators = null)
    {
        Next();
        if (decorators is not null && type is not (TokenType.Class or TokenType.Default))
        {
            throw Raise(s.Offset, "Decorators are not valid here");
        }

        if (Eat(TokenType.Star))
        {
            Expression? exported = null;
            if (EatContextual("as"))
            {
                exported = ParseModuleExportName();
                CheckExport(exported, lastTokStart);
            }

            ExpectContextual("from");
            if (type != TokenType.String)
            {
                throw Unexpected();
            }

            var source = (Literal)ParseExprAtom(null, false);
            var attributes = ParseWithClause();
            Semicolon();
            return Done(new ExportAllDeclaration(exported, source, attributes), s);
        }

        if (Eat(TokenType.Default))
        {
            CheckExportName("default", lastTokStart);
            if (decorators is not null && type != TokenType.Class)
            {
                throw Raise(s.Offset, "Decorators are not valid here");
            }

            Node declaration;
            var isAsync = false;
            if (type == TokenType.Function || (isAsync = IsAsyncFunction()))
            {
                var fs = startLoc;
                Next();
                if (isAsync)
                {
                    Next();
                }

                declaration = ParseFunction(fs, FuncStatement | FuncNullableId, false, isAsync);
            }
            else if (type == TokenType.Class || type == TokenType.At && decorators is null)
            {
                var cs = startLoc;
                pendingDecorators = decorators;
                if (type == TokenType.At)
                {
                    pendingDecorators = ParseDecorators();
                    if (type != TokenType.Class)
                    {
                        throw Unexpected();
                    }
                }

                declaration = ParseClass(cs, isStatement: true, nullableId: true);
            }
            else
            {
                declaration = ParseMaybeAssign();
                Semicolon();
            }

            return Done(new ExportDefaultDeclaration(declaration), s);
        }

        if (type is TokenType.Var or TokenType.Const or TokenType.Class or TokenType.Function || IsLet() || IsAsyncFunction() ||
            type == TokenType.At && decorators is null)
        {
            // Decorators before export: type is class here (checked above), so the class takes them at once.
            pendingDecorators = decorators;
            var declaration = ParseStatement(null);
            if (declaration is VariableDeclaration variables)
            {
                foreach (var declarator in variables.Declarations)
                {
                    CheckPatternExport(declarator.Id);
                }
            }
            else if (declaration is FunctionDeclaration { Id: { } fid })
            {
                CheckExport(fid, fid.Start.Offset);
            }
            else if (declaration is ClassDeclaration { Id: { } cid })
            {
                CheckExport(cid, cid.Start.Offset);
            }

            return Done(new ExportNamedDeclaration(declaration, [], null, []), s);
        }

        var specifiers = new List<ExportSpecifier>();
        Expect(TokenType.BraceL);
        var first = true;
        while (!Eat(TokenType.BraceR))
        {
            if (!first)
            {
                Expect(TokenType.Comma);
                if (AfterTrailingComma(TokenType.BraceR))
                {
                    break;
                }
            }
            else
            {
                first = false;
            }

            var ss = startLoc;
            var local = ParseModuleExportName();
            var exportedName = EatContextual("as") ? ParseModuleExportName() : local;
            CheckExport(exportedName, exportedName.Start.Offset);
            specifiers.Add(Done(new ExportSpecifier(local, exportedName), ss));
        }

        Literal? from = null;
        IReadOnlyList<ImportAttribute> withClause = [];
        if (EatContextual("from"))
        {
            if (type != TokenType.String)
            {
                throw Unexpected();
            }

            from = (Literal)ParseExprAtom(null, false);
            withClause = ParseWithClause();
        }
        else
        {
            foreach (var specifier in specifiers)
            {
                if (specifier.Local is Literal literal)
                {
                    throw Raise(literal.Start.Offset, "A string literal cannot be used as an exported binding without 'from'.");
                }

                var local = (Identifier)specifier.Local;
                CheckUnreserved(local.Name, local.Start.Offset, local.End.Offset, isReference: true);
                if (Keywords.ContainsKey(local.Name))
                {
                    throw Raise(local.Start.Offset, $"Unexpected token '{local.Name}'");
                }

                CheckLocalExport(local);
            }
        }

        Semicolon();
        return Done(new ExportNamedDeclaration(null, specifiers.ToArray(), from, withClause), s);
    }

    private void CheckExport(Expression name, int at) =>
        CheckExportName(name is Identifier identifier ? identifier.Name : (string)((Literal)name).Value!, at);

    private void CheckExportName(string name, int at)
    {
        if (!exportedNames.Add(name))
        {
            throw Raise(at, $"Duplicate export of '{name}'");
        }
    }

    private void CheckPatternExport(Expression? pattern)
    {
        CheckStack();
        switch (pattern)
        {
            case Identifier identifier:
                CheckExport(identifier, identifier.Start.Offset);
                break;
            case ObjectPattern objectPattern:
                foreach (var property in objectPattern.Properties)
                {
                    CheckPatternExport(property is Property p ? p.Value : ((RestElement)property).Argument);
                }

                break;
            case ArrayPattern arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    CheckPatternExport(element);
                }

                break;
            case AssignmentPattern assignment:
                CheckPatternExport(assignment.Left);
                break;
            case RestElement rest:
                CheckPatternExport(rest.Argument);
                break;
        }
    }

    private Expression ParseModuleExportName()
    {
        if (type == TokenType.String)
        {
            var literal = (Literal)ParseExprAtom(null, false);
            var text = (string)literal.Value!;
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    i++;
                }
                else if (char.IsSurrogate(text[i]))
                {
                    throw Raise(literal.Start.Offset, "Invalid module export name: contains unpaired surrogate");
                }
            }

            return literal;
        }

        return ParseIdent(liberal: true);
    }

    private Statement ParseImport(SourcePosition s)
    {
        Next();
        var specifiers = new List<Node>();
        Literal source;
        if (type == TokenType.String)
        {
            source = (Literal)ParseExprAtom(null, false);
        }
        else
        {
            var first = true;
            var done = false;
            var phase = ImportPhasePrefix();
            if (phase != ImportPhase.Evaluation)
            {
                Next();
            }

            if (phase == ImportPhase.Source)
            {
                var ds = startLoc;
                var local = ParseIdent(false);
                CheckLValSimple(local, BindLexical, null, DeclarationKind.Import);
                specifiers.Add(Done(new ImportDefaultSpecifier(local), ds));
                ExpectContextual("from");
                if (type != TokenType.String)
                {
                    throw Unexpected();
                }

                var sourcePhaseFrom = (Literal)ParseExprAtom(null, false);
                var sourcePhaseAttributes = ParseWithClause();
                Semicolon();
                return Done(new ImportDeclaration(specifiers.ToArray(), sourcePhaseFrom, sourcePhaseAttributes, ImportPhase.Source), s);
            }

            if (phase == ImportPhase.Defer)
            {
                var ns = startLoc;
                Expect(TokenType.Star);
                ExpectContextual("as");
                var local = ParseIdent(false);
                CheckLValSimple(local, BindLexical, null, DeclarationKind.Import);
                specifiers.Add(Done(new ImportNamespaceSpecifier(local), ns));
                ExpectContextual("from");
                if (type != TokenType.String)
                {
                    throw Unexpected();
                }

                var deferFrom = (Literal)ParseExprAtom(null, false);
                var deferAttributes = ParseWithClause();
                Semicolon();
                return Done(new ImportDeclaration(specifiers.ToArray(), deferFrom, deferAttributes, ImportPhase.Defer), s);
            }

            if (type == TokenType.Name)
            {
                var ds = startLoc;
                var local = ParseIdent(false);
                CheckLValSimple(local, BindLexical, null, DeclarationKind.Import);
                specifiers.Add(Done(new ImportDefaultSpecifier(local), ds));
                done = !Eat(TokenType.Comma);
            }

            if (!done && type == TokenType.Star)
            {
                var ns = startLoc;
                Next();
                ExpectContextual("as");
                var local = ParseIdent(false);
                CheckLValSimple(local, BindLexical, null, DeclarationKind.Import);
                specifiers.Add(Done(new ImportNamespaceSpecifier(local), ns));
                done = true;
            }

            if (!done)
            {
                Expect(TokenType.BraceL);
                while (!Eat(TokenType.BraceR))
                {
                    if (!first)
                    {
                        Expect(TokenType.Comma);
                        if (AfterTrailingComma(TokenType.BraceR))
                        {
                            break;
                        }
                    }
                    else
                    {
                        first = false;
                    }

                    var ss = startLoc;
                    var imported = ParseModuleExportName();
                    Identifier local;
                    if (EatContextual("as"))
                    {
                        local = ParseIdent(false);
                    }
                    else
                    {
                        if (imported is not Identifier importedName)
                        {
                            throw Unexpected();
                        }

                        if (Keywords.ContainsKey(importedName.Name))
                        {
                            throw Raise(importedName.Start.Offset, $"Unexpected token '{importedName.Name}'");
                        }

                        CheckUnreserved(importedName.Name, importedName.Start.Offset, importedName.End.Offset, isReference: false);
                        local = importedName;
                    }

                    CheckLValSimple(local, BindLexical, null, DeclarationKind.Import);
                    specifiers.Add(Done(new ImportSpecifier(imported, local), ss));
                }
            }

            ExpectContextual("from");
            if (type != TokenType.String)
            {
                throw Unexpected();
            }

            source = (Literal)ParseExprAtom(null, false);
        }

        var attributes = ParseWithClause();
        Semicolon();
        return Done(new ImportDeclaration(specifiers.ToArray(), source, attributes), s);
    }

    /// <summary>
    /// The phase keyword after <c>import</c>: <c>defer</c> before <c>*</c> (<c>import defer * as ns</c>), <c>source</c> before a
    /// binding (<c>import source x from</c>, also <c>import source from from</c>); otherwise the word is a default binding
    /// (<c>import defer from</c>, <c>import source, { a } from</c>) and the import is of the evaluation phase.
    /// </summary>
    private ImportPhase ImportPhasePrefix()
    {
        if (type != TokenType.Name || containsEsc || value is not ("defer" or "source"))
        {
            return ImportPhase.Evaluation;
        }

        var next = SkipWhiteSpaceFrom(pos, out _);
        if ((string)value! == "defer")
        {
            return CharAt(next) == '*' ? ImportPhase.Defer : ImportPhase.Evaluation;
        }

        var word = WordAt(next, out var end);
        if (word is null)
        {
            // A binding written with an escape (import source \u0078 from) is still a binding.
            return CharAt(next) == '\\' ? ImportPhase.Source : ImportPhase.Evaluation;
        }

        // import source from "x" imports the default as source; import source from from "x" is a source phase import of from.
        return word != "from" || WordAt(SkipWhiteSpaceFrom(end, out _), out _) == "from" ? ImportPhase.Source : ImportPhase.Evaluation;
    }

    /// <summary>The identifier without escapes that starts at <paramref name="p"/>, or null.</summary>
    private string? WordAt(int p, out int end)
    {
        end = p;
        var ch = FullCharCodeAt(p);
        if (ch < 0 || !IsIdentifierStart(ch))
        {
            return null;
        }

        while (end < input.Length && IsIdentifierChar(ch = FullCharCodeAt(end)))
        {
            end += ch > 0xFFFF ? 2 : 1;
        }

        return CharAt(end) == '\\' ? null : input[p..end];
    }

    private IReadOnlyList<ImportAttribute> ParseWithClause()
    {
        if (type != TokenType.With)
        {
            return [];
        }

        Next();
        Expect(TokenType.BraceL);
        var attributes = new List<ImportAttribute>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var first = true;
        while (!Eat(TokenType.BraceR))
        {
            if (!first)
            {
                Expect(TokenType.Comma);
                if (AfterTrailingComma(TokenType.BraceR))
                {
                    break;
                }
            }
            else
            {
                first = false;
            }

            var s = startLoc;
            Expression key = type == TokenType.String ? ParseExprAtom(null, false) : ParseIdent(liberal: true);
            Expect(TokenType.Colon);
            if (type != TokenType.String)
            {
                throw Unexpected();
            }

            var attributeValue = (Literal)ParseExprAtom(null, false);
            var keyName = key is Identifier identifier ? identifier.Name : (string)((Literal)key).Value!;
            if (!keys.Add(keyName))
            {
                throw Raise(key.Start.Offset, $"Import attribute has duplicate key '{keyName}'");
            }

            attributes.Add(Done(new ImportAttribute(key, attributeValue), s));
        }

        return attributes.ToArray();
    }
}
