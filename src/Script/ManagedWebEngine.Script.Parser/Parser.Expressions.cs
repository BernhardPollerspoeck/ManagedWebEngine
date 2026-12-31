namespace ManagedWebEngine.Script.Parser;

internal sealed partial class Parser
{
    private static int BinaryPrecedence(TokenType t, string op) => t switch
    {
        TokenType.LogicalOr or TokenType.Coalesce => 1,
        TokenType.LogicalAnd => 2,
        TokenType.BitOr => 3,
        TokenType.BitXor => 4,
        TokenType.BitAnd => 5,
        TokenType.Equality => 6,
        TokenType.Relational or TokenType.In or TokenType.Instanceof => 7,
        TokenType.BitShift => 8,
        TokenType.Plus or TokenType.Minus => 9,
        TokenType.Modulo or TokenType.Star or TokenType.Slash => 10,
        _ => -1,
    };

    private bool StartsExpression() => type is TokenType.Name or TokenType.PrivateId or TokenType.Num or TokenType.BigInt or TokenType.String
        or TokenType.Template or TokenType.BracketL or TokenType.BraceL or TokenType.ParenL or TokenType.IncDec or TokenType.Bang
        or TokenType.Tilde or TokenType.Plus or TokenType.Minus or TokenType.Slash or TokenType.Function or TokenType.Class
        or TokenType.New or TokenType.This or TokenType.Super or TokenType.Null or TokenType.True or TokenType.False or TokenType.Typeof
        or TokenType.Void or TokenType.Delete or TokenType.Import || type == TokenType.Assign && value == "/=";

    private bool forAwaitInit;

    private void CheckPropClash(Node prop, ref bool sawProto, DestructuringErrors? errors)
    {
        if (prop is not Property { Computed: false, Method: false, Shorthand: false, Kind: PropertyKind.Init } property)
        {
            return;
        }

        var name = property.Key switch
        {
            Identifier identifier => identifier.Name,
            Literal { Kind: LiteralKind.String } literal => (string)literal.Value!,
            _ => null,
        };
        if (name != "__proto__")
        {
            return;
        }

        if (sawProto)
        {
            if (errors is not null)
            {
                if (errors.DoubleProto < 0)
                {
                    errors.DoubleProto = property.Key.Start.Offset;
                }
            }
            else
            {
                throw Raise(property.Key.Start.Offset, "Duplicate __proto__ fields are not allowed in object literals");
            }
        }

        sawProto = true;
    }

    private Expression ParseExpression(bool forInit = false, DestructuringErrors? errors = null)
    {
        var s = startLoc;
        var expr = ParseMaybeAssign(forInit, errors);
        if (type == TokenType.Comma)
        {
            var expressions = new List<Expression> { expr };
            while (Eat(TokenType.Comma))
            {
                expressions.Add(ParseMaybeAssign(forInit, errors));
            }

            return Done(new SequenceExpression(expressions.ToArray()), s);
        }

        return expr;
    }

    private Expression ParseMaybeAssign(bool forInit = false, DestructuringErrors? errors = null, bool parenItem = false)
    {
        CheckStack();
        if (IsContextual("yield") && InGenerator)
        {
            return ParseYield(forInit);
        }

        var own = false;
        int oldParenAssign = -1, oldTrailingComma = -1, oldDoubleProto = -1;
        if (errors is not null)
        {
            oldParenAssign = errors.ParenthesizedAssign;
            oldTrailingComma = errors.TrailingComma;
            oldDoubleProto = errors.DoubleProto;
            errors.ParenthesizedAssign = errors.TrailingComma = -1;
        }
        else
        {
            errors = RentErrors();
            own = true;
        }

        var s = startLoc;
        if (type is TokenType.ParenL or TokenType.Name)
        {
            potentialArrowAt = start;
            potentialArrowInForAwait = forAwaitInit;
        }

        var left = ParseMaybeConditional(forInit, errors);
        if (type is TokenType.Eq or TokenType.Assign)
        {
            var op = value;
            var isEq = type == TokenType.Eq;
            if (isEq)
            {
                left = ToAssignable(left, false, errors);
            }

            if (!own)
            {
                errors.ParenthesizedAssign = errors.TrailingComma = errors.DoubleProto = -1;
            }

            if (errors.ShorthandAssign >= left.Start.Offset)
            {
                errors.ShorthandAssign = -1;
            }

            if (isEq)
            {
                CheckLValPattern(left, BindNone, null, DeclarationKind.Var);
            }
            else
            {
                CheckLValSimple(left, BindNone, null, DeclarationKind.Var);
            }

            if (own)
            {
                errorPool.Push(errors);
            }

            Next();
            var right = ParseMaybeAssign(forInit);
            if (oldDoubleProto > -1)
            {
                errors.DoubleProto = oldDoubleProto;
            }

            return Done(new AssignmentExpression(op, left, right), s);
        }

        if (own)
        {
            CheckExpressionErrors(errors, true);
            errorPool.Push(errors);
            return left;
        }

        if (oldParenAssign > -1)
        {
            errors.ParenthesizedAssign = oldParenAssign;
        }

        if (oldTrailingComma > -1)
        {
            errors.TrailingComma = oldTrailingComma;
        }

        return left;
    }

    // The cover grammar's error positions of an assignment expression are reused: one object per nesting level, not per expression.
    private readonly Stack<DestructuringErrors> errorPool = new();

    private DestructuringErrors RentErrors()
    {
        if (!errorPool.TryPop(out var errors))
        {
            return new DestructuringErrors();
        }

        errors.ShorthandAssign = errors.TrailingComma = errors.ParenthesizedAssign = errors.ParenthesizedBind = errors.DoubleProto = -1;
        return errors;
    }

    private bool CheckExpressionErrors(DestructuringErrors? errors, bool andThrow = false)
    {
        if (errors is null)
        {
            return false;
        }

        if (!andThrow)
        {
            return errors.ShorthandAssign >= 0 || errors.DoubleProto >= 0;
        }

        if (errors.ShorthandAssign >= 0)
        {
            throw Raise(errors.ShorthandAssign, "Invalid shorthand property initializer");
        }

        if (errors.DoubleProto >= 0)
        {
            throw Raise(errors.DoubleProto, "Duplicate __proto__ fields are not allowed in object literals");
        }

        return false;
    }

    private void CheckPatternErrors(DestructuringErrors? errors, bool isAssign)
    {
        if (errors is null)
        {
            return;
        }

        if (errors.TrailingComma > -1)
        {
            throw Raise(errors.TrailingComma, "Rest element must be last element");
        }

        var parens = isAssign ? errors.ParenthesizedAssign : errors.ParenthesizedBind;
        if (parens > -1)
        {
            throw Raise(parens, isAssign ? "Invalid destructuring assignment target" : "Invalid destructuring assignment target");
        }
    }

    private Expression ParseMaybeConditional(bool forInit, DestructuringErrors? errors)
    {
        var s = startLoc;
        var expr = ParseExprOps(forInit, errors);
        if (CheckExpressionErrors(errors))
        {
            return expr;
        }

        if (type == TokenType.Question)
        {
            Next();
            var consequent = ParseMaybeAssign();
            Expect(TokenType.Colon);
            var alternate = ParseMaybeAssign(forInit);
            return Done(new ConditionalExpression(expr, consequent, alternate), s);
        }

        return expr;
    }

    private Expression ParseExprOps(bool forInit, DestructuringErrors? errors)
    {
        var s = startLoc;
        var expr = ParseMaybeUnary(errors, false, false, forInit);
        if (CheckExpressionErrors(errors))
        {
            return expr;
        }

        return expr.Start.Offset == s.Offset && expr is ArrowFunctionExpression ? expr : ParseExprOp(expr, s, -1, forInit);
    }

    private Expression ParseExprOp(Expression left, SourcePosition leftStart, int minPrec, bool forInit)
    {
        while (true)
        {
            var prec = BinaryPrecedence(type, value);
            if (prec < 0 || forInit && type == TokenType.In || prec <= minPrec)
            {
                return left;
            }

            var logical = type is TokenType.LogicalOr or TokenType.LogicalAnd;
            var coalesce = type == TokenType.Coalesce;
            if (coalesce)
            {
                prec = 2;
            }

            var op = value;
            Next();
            var rs = startLoc;
            var right = ParseExprOp(ParseMaybeUnary(null, false, false, forInit), rs, prec, forInit);
            Expression node = logical || coalesce ? new LogicalExpression(op, left, right) : new BinaryExpression(op, left, right);
            if (right is PrivateIdentifier || left is PrivateIdentifier && op != "in")
            {
                throw Raise(left is PrivateIdentifier ? left.Start.Offset : right.Start.Offset, "Unexpected identifier");
            }

            node = Done(node, leftStart);
            if (logical && type == TokenType.Coalesce || coalesce && type is TokenType.LogicalOr or TokenType.LogicalAnd)
            {
                throw Raise(start, "Unexpected token '" + value + "'");
            }

            left = node;
        }
    }

    private Expression ParseMaybeUnary(DestructuringErrors? errors, bool sawUnary, bool incDec, bool forInit)
    {
        CheckStack();
        var s = startLoc;
        Expression expr;
        if (IsContextual("await") && CanAwait)
        {
            expr = ParseAwait(forInit);
            sawUnary = true;
        }
        else if (type is TokenType.Bang or TokenType.Tilde or TokenType.Plus or TokenType.Minus or TokenType.IncDec or TokenType.Typeof
                 or TokenType.Void or TokenType.Delete)
        {
            var update = type == TokenType.IncDec;
            var op = value;
            Next();
            var argument = ParseMaybeUnary(null, true, update, forInit);
            CheckExpressionErrors(errors, true);
            if (update)
            {
                CheckLValSimple(argument, BindNone, null, DeclarationKind.Var);
            }
            else if (strict && op == "delete" && IsLocalVariableAccess(argument))
            {
                throw Raise(s.Offset, "Delete of an unqualified identifier in strict mode.");
            }
            else if (op == "delete" && IsPrivateFieldAccess(argument))
            {
                throw Raise(s.Offset, "Private fields can not be deleted");
            }
            else
            {
                sawUnary = true;
            }

            expr = update ? Done(new UpdateExpression(op, true, argument), s) : Done(new UnaryExpression(op, argument), s);
        }
        else if (!sawUnary && type == TokenType.PrivateId)
        {
            if (forInit || privateNameStack.Count == 0)
            {
                throw Unexpected();
            }

            expr = ParsePrivateIdent(declaring: false);
            if (type != TokenType.In)
            {
                throw Unexpected();
            }
        }
        else
        {
            expr = ParseExprSubscripts(errors, forInit);
            if (CheckExpressionErrors(errors))
            {
                return expr;
            }

            while (type == TokenType.IncDec && !CanInsertSemicolon())
            {
                CheckLValSimple(expr, BindNone, null, DeclarationKind.Var);
                var op = value;
                Next();
                expr = Done(new UpdateExpression(op, false, expr), s);
            }
        }

        if (!incDec && type == TokenType.StarStar)
        {
            if (sawUnary)
            {
                throw Raise(start, "Unary operator used immediately before exponentiation expression. Parenthesis must be used to disambiguate operator precedence");
            }

            Next();
            var right = ParseMaybeUnary(null, false, false, forInit);
            return Done(new BinaryExpression("**", expr, right), s);
        }

        return expr;
    }

    private static bool IsLocalVariableAccess(Expression node) =>
        node is Identifier || node is ParenthesizedExpression paren && IsLocalVariableAccess(paren.Expression);

    private static bool IsPrivateFieldAccess(Expression node) =>
        node is MemberExpression { Property: PrivateIdentifier } ||
        node is ChainExpression chain && IsPrivateFieldAccess(chain.Expression) ||
        node is ParenthesizedExpression paren && IsPrivateFieldAccess(paren.Expression);

    private Expression ParseExprSubscripts(DestructuringErrors? errors, bool forInit)
    {
        var s = startLoc;
        var expr = ParseExprAtom(errors, forInit);
        if (expr is ArrowFunctionExpression && input[lastTokStart] != ')')
        {
            return expr;
        }

        var result = ParseSubscripts(expr, s, noCalls: false, forInit);
        if (errors is not null && result is MemberExpression)
        {
            if (errors.ParenthesizedAssign >= result.Start.Offset)
            {
                errors.ParenthesizedAssign = -1;
            }

            if (errors.ParenthesizedBind >= result.Start.Offset)
            {
                errors.ParenthesizedBind = -1;
            }

            if (errors.TrailingComma >= result.Start.Offset)
            {
                errors.TrailingComma = -1;
            }
        }

        return result;
    }

    private Expression ParseSubscripts(Expression baseExpr, SourcePosition s, bool noCalls, bool forInit)
    {
        var maybeAsyncArrow = baseExpr is Identifier { Name: "async" } && lastTokEnd == baseExpr.End.Offset && !CanInsertSemicolon() &&
            baseExpr.End.Offset - baseExpr.Start.Offset == 5 && potentialArrowAt == baseExpr.Start.Offset;
        var optionalChained = false;
        while (true)
        {
            var element = ParseSubscript(baseExpr, s, noCalls, maybeAsyncArrow, optionalChained, forInit, out var optional);
            if (optional)
            {
                optionalChained = true;
            }

            if (ReferenceEquals(element, baseExpr) || element is ArrowFunctionExpression)
            {
                if (optionalChained)
                {
                    element = Done(new ChainExpression(element), s);
                }

                return element;
            }

            baseExpr = element;
        }
    }

    private Expression ParseSubscript(
        Expression baseExpr, SourcePosition s, bool noCalls, bool maybeAsyncArrow, bool optionalChained, bool forInit, out bool optional)
    {
        optional = Eat(TokenType.QuestionDot);
        if (noCalls && optional)
        {
            throw Raise(lastTokStart, "Invalid optional chain from new expression");
        }

        var computed = Eat(TokenType.BracketL);
        if (computed || optional && type is not (TokenType.ParenL or TokenType.Template) || Eat(TokenType.Dot))
        {
            Expression property;
            if (computed)
            {
                property = ParseExpression();
                Expect(TokenType.BracketR);
            }
            else if (type == TokenType.PrivateId && baseExpr is not Super)
            {
                property = ParsePrivateIdent(declaring: false);
            }
            else
            {
                property = ParseIdent(liberal: true);
            }

            return Done(new MemberExpression(baseExpr, property, computed, optional), s);
        }

        if (!noCalls && Eat(TokenType.ParenL))
        {
            var errors = new DestructuringErrors();
            int oldYieldPos = yieldPos, oldAwaitPos = awaitPos, oldAwaitIdentPos = awaitIdentPos;
            yieldPos = awaitPos = awaitIdentPos = 0;
            var arguments = NonNull(ParseExprList(TokenType.ParenR, allowTrailingComma: true, allowEmpty: false, errors));
            if (maybeAsyncArrow && !optional && !CanInsertSemicolon() && type == TokenType.Arrow)
            {
                Next();
                CheckPatternErrors(errors, false);
                CheckYieldAwaitInDefaultParams();
                if (awaitIdentPos > 0)
                {
                    throw Raise(awaitIdentPos, "Cannot use 'await' as identifier inside an async function");
                }

                yieldPos = oldYieldPos;
                awaitPos = oldAwaitPos;
                awaitIdentPos = oldAwaitIdentPos;
                return ParseArrowExpression(s, arguments, isAsync: true, forInit);
            }

            CheckExpressionErrors(errors, true);
            yieldPos = oldYieldPos != 0 ? oldYieldPos : yieldPos;
            awaitPos = oldAwaitPos != 0 ? oldAwaitPos : awaitPos;
            awaitIdentPos = oldAwaitIdentPos != 0 ? oldAwaitIdentPos : awaitIdentPos;
            if (baseExpr is Identifier { Name: "eval" } && !optional && !optionalChained)
            {
                foreach (var scope in scopeStack)
                {
                    scope.Info.HasDirectEval = true;
                }
            }

            return Done(new CallExpression(baseExpr, arguments, optional), s);
        }

        if (type == TokenType.Template)
        {
            if (optional || optionalChained)
            {
                throw Raise(start, "Invalid tagged template on optional chain");
            }

            var quasi = ParseTemplate(tagged: true);
            return Done(new TaggedTemplateExpression(baseExpr, quasi), s);
        }

        return baseExpr;
    }

    private void MarkThis(bool arguments)
    {
        for (var i = scopeStack.Count - 1; i >= 0; i--)
        {
            var scope = scopeStack[i];
            if ((scope.Flags & ScopeVar) == 0)
            {
                continue;
            }

            if (arguments)
            {
                scope.Info.UsesArguments = true;
            }
            else
            {
                scope.Info.UsesThis = true;
            }

            if ((scope.Flags & ScopeArrow) == 0)
            {
                return;
            }
        }
    }

    private Expression ParseExprAtom(DestructuringErrors? errors, bool forInit, bool forNew = false)
    {
        // No stack check here: every recursion through an atom passes ParseMaybeAssign, ParseMaybeUnary, ParseStatement,
        // ParseBindingAtom, ParseNew or ParseClass, which check it.
        if (type == TokenType.Slash || type == TokenType.Assign && value == "/=")
        {
            ReadRegexp();
        }

        var s = startLoc;
        var canBeArrow = potentialArrowAt == start;
        switch (type)
        {
            case TokenType.Super:
            {
                if (!AllowSuper)
                {
                    throw Raise(start, "'super' keyword unexpected here");
                }

                Next();
                if (type == TokenType.ParenL && !AllowDirectSuper)
                {
                    throw Raise(s.Offset, "'super' keyword unexpected here");
                }

                if (type is not (TokenType.Dot or TokenType.BracketL or TokenType.ParenL))
                {
                    throw Unexpected();
                }

                MarkThis(false);
                return Done(new Super(), s);
            }

            case TokenType.This:
                Next();
                MarkThis(false);
                return Done(new ThisExpression(), s);
            case TokenType.Name:
            {
                var hadEsc = containsEsc;
                var id = ParseIdent(false);
                if (!hadEsc && id.Name == "async" && !CanInsertSemicolon() && type == TokenType.Function)
                {
                    Next();
                    return (Expression)ParseFunction(s, 0, false, true, forInit);
                }

                if (canBeArrow && !CanInsertSemicolon())
                {
                    if (Eat(TokenType.Arrow))
                    {
                        return ParseArrowExpression(s, [id], isAsync: false, forInit);
                    }

                    if (id.Name == "async" && type == TokenType.Name && !hadEsc && (!potentialArrowInForAwait || value != "of" || containsEsc))
                    {
                        id = ParseIdent(false);
                        if (CanInsertSemicolon() || !Eat(TokenType.Arrow))
                        {
                            throw Unexpected();
                        }

                        return ParseArrowExpression(s, [id], isAsync: true, forInit);
                    }
                }

                if (id.Name == "arguments" && !(s.Offset == labelCandidateStart && type == TokenType.Colon))
                {
                    CheckArgumentsReference(s.Offset);
                    MarkThis(true);
                }

                return id;
            }

            case TokenType.Regexp:
            {
                var regex = (RegExpValue)literalValue!;
                var raw = input[start..end];
                Next();
                return Done(new Literal(LiteralKind.RegExp, null, raw, regex), s);
            }

            case TokenType.Num:
            case TokenType.String:
            case TokenType.BigInt:
            {
                var kind = type switch { TokenType.Num => LiteralKind.Number, TokenType.String => LiteralKind.String, _ => LiteralKind.BigInt };
                var literal = literalValue;
                var raw = input[start..end];
                Next();
                return Done(new Literal(kind, literal, raw, null), s);
            }

            case TokenType.Null:
            case TokenType.True:
            case TokenType.False:
            {
                var t = type;
                Next();
                return Done(t == TokenType.Null ? new Literal(LiteralKind.Null, null, "null", null)
                    : new Literal(LiteralKind.Boolean, t == TokenType.True, t == TokenType.True ? "true" : "false", null), s);
            }

            case TokenType.ParenL:
            {
                var parenStart = start;
                var expr = ParseParenAndDistinguish(canBeArrow, forInit);
                if (errors is not null)
                {
                    if (errors.ParenthesizedAssign < 0 && !IsSimpleAssignTarget(expr))
                    {
                        errors.ParenthesizedAssign = parenStart;
                    }

                    if (errors.ParenthesizedBind < 0)
                    {
                        errors.ParenthesizedBind = parenStart;
                    }
                }

                return expr;
            }

            case TokenType.BracketL:
            {
                Next();
                var elements = ParseExprList(TokenType.BracketR, allowTrailingComma: true, allowEmpty: true, errors);
                return Done(new ArrayExpression(elements), s);
            }

            case TokenType.BraceL:
                return ParseObjectExpression(errors);
            case TokenType.Function:
                Next();
                return (Expression)ParseFunction(s, 0, false, false);
            case TokenType.Class:
                return (Expression)ParseClass(s, isStatement: false, nullableId: false);
            case TokenType.At:
                pendingDecorators = ParseDecorators();
                if (type != TokenType.Class)
                {
                    throw Unexpected();
                }

                return (Expression)ParseClass(s, isStatement: false, nullableId: false);
            case TokenType.New:
                return ParseNew();
            case TokenType.Template:
                return ParseTemplate(tagged: false);
            case TokenType.Import:
                return ParseExprImport(forNew);
            default:
                throw Unexpected();
        }
    }

    private static Expression[] NonNull(Expression?[] list) => Array.ConvertAll(list, e => e!);

    private Expression ParseParenExpression()
    {
        Expect(TokenType.ParenL);
        var expression = ParseExpression();
        Expect(TokenType.ParenR);
        return expression;
    }

    private static bool IsSimpleAssignTarget(Expression expr) =>
        expr is ParenthesizedExpression paren ? IsSimpleAssignTarget(paren.Expression) : expr is Identifier or MemberExpression;

    private Expression ParseExprImport(bool forNew)
    {
        var s = startLoc;
        Next();
        var phase = ImportPhase.Evaluation;
        if (type == TokenType.Dot && !forNew)
        {
            // import.defer( and import.source( (ES2026 proposals): call forms only, never new or a bare property.
            var next = SkipWhiteSpaceFrom(pos, out _);
            var word = WordAt(next, out var end);
            if (word is "defer" or "source" && CharAt(SkipWhiteSpaceFrom(end, out _)) == '(')
            {
                Next();
                phase = word == "defer" ? ImportPhase.Defer : ImportPhase.Source;
                Next();
            }
        }

        if (type == TokenType.ParenL && !forNew)
        {
            Next();
            var source = ParseMaybeAssign();
            Expression? options = null;
            if (!Eat(TokenType.ParenR))
            {
                Expect(TokenType.Comma);
                if (!AfterTrailingComma(TokenType.ParenR))
                {
                    options = ParseMaybeAssign();
                    if (!Eat(TokenType.ParenR))
                    {
                        Expect(TokenType.Comma);
                        if (!AfterTrailingComma(TokenType.ParenR))
                        {
                            throw Unexpected();
                        }
                    }
                }
            }

            return Done(new ImportExpression(source, options, phase), s);
        }

        if (type == TokenType.Dot)
        {
            var meta = new Identifier("import") { Start = s, End = lastTokEndLoc };
            Next();
            var hadEsc = containsEsc;
            var property = ParseIdent(liberal: true);
            if (property.Name != "meta" || hadEsc)
            {
                throw Raise(property.Start.Offset, "Unexpected identifier '" + property.Name + "'");
            }

            if (!inModule)
            {
                throw Raise(s.Offset, "Cannot use 'import.meta' outside a module");
            }

            return Done(new MetaProperty(meta, property), s);
        }

        throw Unexpected();
    }

    private Expression ParseParenAndDistinguish(bool canBeArrow, bool forInit)
    {
        var s = startLoc;
        Next();
        var innerStart = startLoc;
        var exprList = new List<Expression>();
        var first = true;
        var lastIsComma = false;
        var errors = new DestructuringErrors();
        int oldYieldPos = yieldPos, oldAwaitPos = awaitPos;
        var spreadStart = -1;
        yieldPos = awaitPos = 0;
        while (type != TokenType.ParenR)
        {
            if (first)
            {
                first = false;
            }
            else
            {
                Expect(TokenType.Comma);
            }

            if (AfterTrailingComma(TokenType.ParenR, notNext: true))
            {
                lastIsComma = true;
                break;
            }

            if (type == TokenType.Ellipsis)
            {
                spreadStart = start;
                exprList.Add(ParseRestBinding());
                if (type == TokenType.Comma)
                {
                    throw Raise(start, "Rest parameter must be last formal parameter");
                }

                break;
            }

            exprList.Add(ParseMaybeAssign(false, errors, parenItem: true));
        }

        var innerEnd = lastTokEndLoc;
        Expect(TokenType.ParenR);
        if (canBeArrow && !CanInsertSemicolon() && type == TokenType.Arrow)
        {
            Next();
            CheckPatternErrors(errors, false);
            CheckYieldAwaitInDefaultParams();
            yieldPos = oldYieldPos;
            awaitPos = oldAwaitPos;
            return ParseArrowExpression(s, exprList, isAsync: false, forInit);
        }

        if (exprList.Count == 0 || lastIsComma)
        {
            throw Unexpected(lastTokStart);
        }

        if (spreadStart >= 0)
        {
            throw Raise(spreadStart, "Unexpected token '...'");
        }

        CheckExpressionErrors(errors, true);
        yieldPos = oldYieldPos != 0 ? oldYieldPos : yieldPos;
        awaitPos = oldAwaitPos != 0 ? oldAwaitPos : awaitPos;
        Expression val;
        if (exprList.Count > 1)
        {
            val = new SequenceExpression(exprList.ToArray()) { Start = innerStart, End = innerEnd };
        }
        else
        {
            val = exprList[0];
        }

        return Done(new ParenthesizedExpression(val), s);
    }

    private Expression ParseNew()
    {
        CheckStack();
        var s = startLoc;
        Next();
        if (type == TokenType.Dot)
        {
            var meta = new Identifier("new") { Start = s, End = lastTokEndLoc };
            Next();
            var hadEsc = containsEsc;
            var property = ParseIdent(liberal: true);
            if (property.Name != "target" || hadEsc)
            {
                throw Raise(property.Start.Offset, "Unexpected identifier '" + property.Name + "'");
            }

            if (!AllowNewDotTarget)
            {
                throw Raise(s.Offset, "new.target expression is not allowed here");
            }

            return Done(new MetaProperty(meta, property), s);
        }

        var cs = startLoc;
        var callee = ParseSubscripts(ParseExprAtom(null, false, forNew: true), cs, noCalls: true, false);
        IReadOnlyList<Expression> arguments = Eat(TokenType.ParenL)
            ? NonNull(ParseExprList(TokenType.ParenR, allowTrailingComma: true, allowEmpty: false, null))
            : [];
        return Done(new NewExpression(callee, arguments), s);
    }

    private TemplateLiteral ParseTemplate(bool tagged)
    {
        var s = startLoc;
        var quasis = new List<TemplateElement>();
        var expressions = new List<Expression>();
        while (true)
        {
            if (literalValue is null && !tagged)
            {
                throw Raise(templateInvalidEscape, templateInvalidMessage ?? "Invalid escape sequence in template");
            }

            var tail = templateTail;
            var elementStart = new SourcePosition(start + 1, startLoc.Line, startLoc.Column + 1);
            var delimiter = tail ? 1 : 2;
            var elementEnd = new SourcePosition(end - delimiter, endLoc.Line, endLoc.Column - delimiter);
            quasis.Add(new TemplateElement((string?)literalValue, value, tail) { Start = elementStart, End = elementEnd });
            if (tail)
            {
                Next();
                break;
            }

            Next();
            expressions.Add(ParseExpression());
            if (type != TokenType.BraceR)
            {
                throw Unexpected();
            }

            ReadTemplateChunk(pos);
        }

        return Done(new TemplateLiteral(quasis.ToArray(), expressions.ToArray()), s);
    }

    private Expression ParseObjectExpression(DestructuringErrors? errors)
    {
        var s = startLoc;
        Next();
        var properties = new List<Node>();
        var first = true;
        var sawProto = false;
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

            var property = ParseProperty(isPattern: false, errors);
            CheckPropClash(property, ref sawProto, errors);
            properties.Add(property);
        }

        return Done(new ObjectExpression(properties.ToArray()), s);
    }

    private Expression ParseObjectPattern()
    {
        CheckStack();
        var s = startLoc;
        Next();
        var properties = new List<Node>();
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

            properties.Add(ParseProperty(isPattern: true, null));
        }

        return Done(new ObjectPattern(properties.ToArray()), s);
    }

    private Node ParseProperty(bool isPattern, DestructuringErrors? errors)
    {
        var s = startLoc;
        if (Eat(TokenType.Ellipsis))
        {
            if (isPattern)
            {
                var argument = ParseIdent(false);
                if (type == TokenType.Comma)
                {
                    throw Raise(start, "Rest element must be last element");
                }

                return Done(new RestElement(argument), s);
            }

            var spread = ParseMaybeAssign(false, errors);
            if (type == TokenType.Comma && errors is not null && errors.TrailingComma < 0)
            {
                errors.TrailingComma = start;
            }

            return Done(new SpreadElement(spread), s);
        }

        var isGenerator = !isPattern && Eat(TokenType.Star);
        var hadEsc = containsEsc;
        var (key, computed) = ParsePropertyName();
        var isAsync = false;
        if (!isPattern && !hadEsc && !isGenerator && !computed && key is Identifier { Name: "async" } &&
            (type is TokenType.Name or TokenType.Num or TokenType.BigInt or TokenType.String or TokenType.BracketL or TokenType.Star or TokenType.PrivateId || IsKeyword(type)) &&
            !newlineBefore)
        {
            isAsync = true;
            isGenerator = Eat(TokenType.Star);
            (key, computed) = ParsePropertyName();
        }

        if ((isGenerator || isAsync) && type == TokenType.Colon)
        {
            throw Unexpected();
        }

        if (Eat(TokenType.Colon))
        {
            var propertyValue = isPattern ? ParseMaybeDefault(startLoc, null) : ParseMaybeAssign(false, errors);
            return Done(new Property(key, propertyValue, PropertyKind.Init, false, false, computed), s);
        }

        if (type == TokenType.ParenL)
        {
            if (isPattern)
            {
                throw Unexpected();
            }

            var method = ParseMethod(isGenerator, isAsync, false);
            return Done(new Property(key, method, PropertyKind.Init, true, false, computed), s);
        }

        if (!isPattern && !hadEsc && !computed && key is Identifier { Name: "get" or "set" } accessor &&
            type is not (TokenType.Comma or TokenType.BraceR or TokenType.Eq))
        {
            if (isGenerator || isAsync)
            {
                throw Unexpected();
            }

            var kind = accessor.Name == "get" ? PropertyKind.Get : PropertyKind.Set;
            var (accessorKey, accessorComputed) = ParsePropertyName();
            var function = ParseMethod(false, false, false);
            CheckAccessorParams(kind, function);
            return Done(new Property(accessorKey, function, kind, false, false, accessorComputed), s);
        }

        if (!computed && key is Identifier name)
        {
            if (isGenerator || isAsync)
            {
                throw Unexpected();
            }

            if (Keywords.ContainsKey(name.Name))
            {
                throw Raise(name.Start.Offset, $"Unexpected token '{name.Name}'");
            }

            CheckUnreserved(name.Name, name.Start.Offset, name.End.Offset, isReference: true);
            if (name.Name == "await" && awaitIdentPos == 0)
            {
                awaitIdentPos = s.Offset;
            }

            if (name.Name == "arguments")
            {
                CheckArgumentsReference(name.Start.Offset);
                MarkThis(true);
            }

            Expression propertyValue;
            var copy = new Identifier(name.Name) { Start = name.Start, End = name.End };
            if (isPattern)
            {
                propertyValue = ParseMaybeDefault(s, copy);
            }
            else if (type == TokenType.Eq && errors is not null)
            {
                if (errors.ShorthandAssign < 0)
                {
                    errors.ShorthandAssign = start;
                }

                propertyValue = ParseMaybeDefault(s, copy);
            }
            else
            {
                propertyValue = copy;
            }

            return Done(new Property(key, propertyValue, PropertyKind.Init, false, true, false), s);
        }

        throw Unexpected();
    }

    private (Expression Key, bool Computed) ParsePropertyName()
    {
        if (Eat(TokenType.BracketL))
        {
            var key = ParseMaybeAssign();
            Expect(TokenType.BracketR);
            return (key, true);
        }

        if (type is TokenType.Num or TokenType.String or TokenType.BigInt)
        {
            return (ParseExprAtom(null, false), false);
        }

        return (ParseIdent(liberal: true), false);
    }

    private FunctionExpression ParseMethod(bool isGenerator, bool isAsync, bool allowDirectSuper)
    {
        var s = startLoc;
        int oldYieldPos = yieldPos, oldAwaitPos = awaitPos, oldAwaitIdentPos = awaitIdentPos;
        yieldPos = awaitPos = awaitIdentPos = 0;
        var scope = EnterScope(FunctionFlags(isAsync, isGenerator) | ScopeSuper | (allowDirectSuper ? ScopeDirectSuper : 0));
        Expect(TokenType.ParenL);
        var parameters = NonNull(ParseBindingList(TokenType.ParenR, allowEmpty: false, allowTrailingComma: true));
        CheckYieldAwaitInDefaultParams();
        var (body, functionStrict) = ParseFunctionBody(null, parameters, scope, isArrow: false, isMethod: true, false);
        yieldPos = oldYieldPos;
        awaitPos = oldAwaitPos;
        awaitIdentPos = oldAwaitIdentPos;
        return Done(new FunctionExpression(null, parameters, body, isGenerator, isAsync, functionStrict, scope), s);
    }

    private Expression ParseArrowExpression(SourcePosition s, IReadOnlyList<Expression> parameters, bool isAsync, bool forInit)
    {
        int oldYieldPos = yieldPos, oldAwaitPos = awaitPos, oldAwaitIdentPos = awaitIdentPos;
        var scope = EnterScope(FunctionFlags(isAsync, false) | ScopeArrow);
        yieldPos = awaitPos = awaitIdentPos = 0;
        var targets = new Expression[parameters.Count];
        for (var i = 0; i < parameters.Count; i++)
        {
            targets[i] = ToAssignable(parameters[i], true, null);
        }

        var isExpression = type != TokenType.BraceL;
        var (body, functionStrict) = ParseFunctionBody(null, targets, scope, isArrow: true, isMethod: false, forInit);
        yieldPos = oldYieldPos;
        awaitPos = oldAwaitPos;
        awaitIdentPos = oldAwaitIdentPos;
        return Done(new ArrowFunctionExpression(targets, body, isAsync, isExpression, functionStrict, scope), s);
    }

    private Expression?[] ParseExprList(TokenType close, bool allowTrailingComma, bool allowEmpty, DestructuringErrors? errors)
    {
        var elements = new List<Expression?>();
        var first = true;
        while (!Eat(close))
        {
            if (!first)
            {
                Expect(TokenType.Comma);
                if (allowTrailingComma && AfterTrailingComma(close))
                {
                    break;
                }
            }
            else
            {
                first = false;
            }

            if (allowEmpty && type == TokenType.Comma)
            {
                elements.Add(null);
            }
            else if (type == TokenType.Ellipsis)
            {
                var s = startLoc;
                Next();
                var argument = ParseMaybeAssign(false, errors);
                elements.Add(Done(new SpreadElement(argument), s));
                if (errors is not null && type == TokenType.Comma && errors.TrailingComma < 0)
                {
                    errors.TrailingComma = start;
                }
            }
            else
            {
                elements.Add(ParseMaybeAssign(false, errors));
            }
        }

        return elements.ToArray();
    }

    private void CheckUnreserved(string name, int at, int endAt, bool isReference)
    {
        // The names first: the scope walks are only needed for yield and await.
        if (name == "yield" && InGenerator)
        {
            throw Raise(at, "Unexpected identifier 'yield'");
        }

        if (name == "await" && (inModule || InAsync || InClassStaticBlock))
        {
            throw Raise(at, "Unexpected reserved word");
        }

        if (strict && IsStrictReservedWord(name))
        {
            throw Raise(at, "Unexpected strict mode reserved word");
        }

        if (name is "enum")
        {
            throw Raise(at, "Unexpected reserved word");
        }
    }

    /// <summary>A reference to <c>arguments</c> is an early error in a class field initializer and a static block.</summary>
    private void CheckArgumentsReference(int at)
    {
        if ((CurrentThisScope.Flags & (ScopeClassFieldInit | ScopeClassStaticBlock)) != 0)
        {
            throw Raise(at, "'arguments' is not allowed in class field initializer or static initialization block");
        }
    }

    private Identifier ParseIdent(bool liberal)
    {
        var s = startLoc;
        string name;
        if (type == TokenType.Name)
        {
            name = value;
        }
        else if (liberal && IsKeyword(type))
        {
            name = value;
        }
        else
        {
            throw Unexpected();
        }

        var at = start;
        var identEnd = end;
        Next(liberal);
        var node = Done(new Identifier(name), s);
        if (!liberal)
        {
            CheckUnreserved(name, at, identEnd, isReference: false);
            if (name == "await" && awaitIdentPos == 0)
            {
                awaitIdentPos = at;
            }
        }

        return node;
    }

    private PrivateIdentifier ParsePrivateIdent(bool declaring)
    {
        var s = startLoc;
        var name = value;
        Next();
        var node = Done(new PrivateIdentifier(name), s);
        if (!declaring)
        {
            if (privateNameStack.Count == 0)
            {
                throw Raise(s.Offset, $"Private field '#{name}' must be declared in an enclosing class");
            }

            privateNameStack[^1].Used.Add(node);
        }

        return node;
    }

    private Expression ParseYield(bool forInit)
    {
        if (yieldPos == 0)
        {
            yieldPos = start;
        }

        CurrentVarScope.Info.ContainsYield = true;
        var s = startLoc;
        Next();
        if (type == TokenType.Semi || CanInsertSemicolon() || type != TokenType.Star && !StartsExpression())
        {
            return Done(new YieldExpression(null, false), s);
        }

        var isDelegate = Eat(TokenType.Star);
        var argument = ParseMaybeAssign(forInit);
        return Done(new YieldExpression(argument, isDelegate), s);
    }

    private Expression ParseAwait(bool forInit)
    {
        if (awaitPos == 0)
        {
            awaitPos = start;
        }

        CurrentVarScope.Info.ContainsAwait = true;
        var s = startLoc;
        Next();
        var argument = ParseMaybeUnary(null, true, false, forInit);
        return Done(new AwaitExpression(argument), s);
    }
}
