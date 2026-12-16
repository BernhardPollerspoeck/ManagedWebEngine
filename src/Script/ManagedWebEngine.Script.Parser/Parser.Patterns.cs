namespace ManagedWebEngine.Script.Parser;

internal sealed partial class Parser
{
    /// <summary>Turns an expression of the cover grammar into an assignment or binding target (a new node).</summary>
    private Expression ToAssignable(Expression node, bool isBinding, DestructuringErrors? errors, bool inPattern = false)
    {
        CheckStack();
        switch (node)
        {
            case Identifier identifier:
                if (InAsync && identifier.Name == "await")
                {
                    throw Raise(identifier.Start.Offset, "Unexpected reserved word");
                }

                return node;
            case ObjectPattern or ArrayPattern or AssignmentPattern or RestElement:
                return node;
            case ObjectExpression obj:
            {
                CheckPatternErrors(errors, true);
                var properties = new Node[obj.Properties.Count];
                for (var i = 0; i < properties.Length; i++)
                {
                    var property = obj.Properties[i];
                    if (property is SpreadElement spread)
                    {
                        var argument = ToAssignable(spread.Argument, isBinding, null, true);
                        if (argument is ArrayPattern or ObjectPattern || argument is AssignmentPattern)
                        {
                            throw Raise(argument.Start.Offset, "`...` must be followed by an assignable reference in assignment contexts");
                        }

                        if (i != properties.Length - 1)
                        {
                            throw Raise(spread.Start.Offset, "Rest element must be last element");
                        }

                        properties[i] = Copy(new RestElement(argument), spread);
                    }
                    else
                    {
                        var p = (Property)property;
                        if (p.Kind != PropertyKind.Init || p.Method)
                        {
                            throw Raise(p.Key.Start.Offset, "Invalid destructuring assignment target");
                        }

                        properties[i] = Copy(p with { Value = ToAssignable(p.Value, isBinding, null, true) }, p);
                    }
                }

                return Copy(new ObjectPattern(properties), obj);
            }

            case ArrayExpression array:
            {
                CheckPatternErrors(errors, true);
                var elements = new Expression?[array.Elements.Count];
                for (var i = 0; i < elements.Length; i++)
                {
                    var element = array.Elements[i];
                    if (element is SpreadElement spread)
                    {
                        if (i != elements.Length - 1)
                        {
                            throw Raise(spread.Start.Offset, "Rest element must be last element");
                        }

                        var argument = ToAssignable(spread.Argument, isBinding, null, true);
                        if (argument is AssignmentPattern)
                        {
                            throw Raise(argument.Start.Offset, "Rest elements cannot have a default value");
                        }

                        elements[i] = Copy(new RestElement(argument), spread);
                    }
                    else
                    {
                        elements[i] = element is null ? null : ToAssignable(element, isBinding, null, true);
                    }
                }

                return Copy(new ArrayPattern(elements), array);
            }

            case SpreadElement spreadElement:
            {
                var argument = ToAssignable(spreadElement.Argument, isBinding, null, true);
                if (argument is AssignmentPattern)
                {
                    throw Raise(argument.Start.Offset, "Rest elements cannot have a default value");
                }

                return Copy(new RestElement(argument), spreadElement);
            }

            case AssignmentExpression assignment:
                if (assignment.Operator != "=")
                {
                    throw Raise(assignment.Left.End.Offset, "Invalid destructuring assignment target");
                }

                return Copy(new AssignmentPattern(ToAssignable(assignment.Left, isBinding, null, inPattern), assignment.Right), assignment);
            case ParenthesizedExpression paren:
                var inner = ToAssignable(paren.Expression, isBinding, errors, inPattern);
                return ReferenceEquals(inner, paren.Expression) ? node : Copy(new ParenthesizedExpression(inner), paren);
            case ChainExpression:
                throw Raise(node.Start.Offset, "Invalid left-hand side in assignment");
            case MemberExpression when !isBinding:
                return node;
            default:
                throw Raise(node.Start.Offset, isBinding || inPattern ? "Invalid destructuring assignment target" : "Invalid left-hand side in assignment");
        }
    }

    private Expression ParseRestBinding()
    {
        var s = startLoc;
        Next();
        var argument = ParseBindingAtom();
        return Done(new RestElement(argument), s);
    }

    private Expression ParseBindingAtom()
    {
        CheckStack();
        if (type == TokenType.BracketL)
        {
            var s = startLoc;
            Next();
            var elements = ParseBindingList(TokenType.BracketR, allowEmpty: true, allowTrailingComma: true);
            return Done(new ArrayPattern(elements), s);
        }

        if (type == TokenType.BraceL)
        {
            return ParseObjectPattern();
        }

        return ParseIdent(false);
    }

    private Expression?[] ParseBindingList(TokenType close, bool allowEmpty, bool allowTrailingComma)
    {
        var elements = new List<Expression?>();
        var first = true;
        while (!Eat(close))
        {
            if (first)
            {
                first = false;
            }
            else
            {
                Expect(TokenType.Comma);
            }

            if (allowEmpty && type == TokenType.Comma)
            {
                elements.Add(null);
            }
            else if (allowTrailingComma && AfterTrailingComma(close))
            {
                break;
            }
            else if (type == TokenType.Ellipsis)
            {
                elements.Add(ParseRestBinding());
                if (type == TokenType.Comma)
                {
                    throw Raise(start, close == TokenType.ParenR ? "Rest parameter must be last formal parameter" : "Rest element must be last element");
                }

                Expect(close);
                break;
            }
            else
            {
                elements.Add(ParseMaybeDefault(startLoc, null));
            }
        }

        return elements.ToArray();
    }

    private Expression ParseMaybeDefault(SourcePosition s, Expression? left)
    {
        left ??= ParseBindingAtom();
        if (!Eat(TokenType.Eq))
        {
            return left;
        }

        var right = ParseMaybeAssign();
        return Done(new AssignmentPattern(left, right), s);
    }

    private void CheckLValSimple(Expression expr, int bindingType, HashSet<string>? clashes, DeclarationKind kind)
    {
        var isBind = bindingType != BindNone;
        switch (expr)
        {
            case Identifier identifier:
                if (strict && IsStrictBindReservedWord(identifier.Name))
                {
                    throw Raise(identifier.Start.Offset, "Unexpected eval or arguments in strict mode");
                }

                if (isBind)
                {
                    if (bindingType == BindLexical && identifier.Name == "let")
                    {
                        throw Raise(identifier.Start.Offset, "let is disallowed as a lexically bound name");
                    }

                    if (clashes is not null && !clashes.Add(identifier.Name))
                    {
                        throw Raise(identifier.Start.Offset, "Duplicate parameter name not allowed in this context");
                    }

                    if (bindingType != BindOutside)
                    {
                        DeclareName(identifier.Name, bindingType, identifier.Start.Offset, kind);
                    }
                }

                break;
            case ChainExpression:
                throw Raise(expr.Start.Offset, "Invalid left-hand side in assignment");
            case MemberExpression:
                if (isBind)
                {
                    throw Raise(expr.Start.Offset, "Invalid destructuring assignment target");
                }

                break;
            case ParenthesizedExpression paren:
                if (isBind)
                {
                    throw Raise(expr.Start.Offset, "Invalid destructuring assignment target");
                }

                CheckLValSimple(paren.Expression, bindingType, clashes, kind);
                break;
            default:
                throw Raise(expr.Start.Offset, isBind ? "Invalid destructuring assignment target" : "Invalid left-hand side in assignment");
        }
    }

    private void CheckLValPattern(Expression expr, int bindingType, HashSet<string>? clashes, DeclarationKind kind)
    {
        CheckStack();
        switch (expr)
        {
            case ObjectPattern obj:
                foreach (var property in obj.Properties)
                {
                    CheckLValInnerPattern(property is Property p ? p.Value : (Expression)property, bindingType, clashes, kind);
                }

                break;
            case ArrayPattern array:
                foreach (var element in array.Elements)
                {
                    if (element is not null)
                    {
                        CheckLValInnerPattern(element, bindingType, clashes, kind);
                    }
                }

                break;
            default:
                CheckLValSimple(expr, bindingType, clashes, kind);
                break;
        }
    }

    private void CheckLValInnerPattern(Expression expr, int bindingType, HashSet<string>? clashes, DeclarationKind kind)
    {
        switch (expr)
        {
            case AssignmentPattern assignment:
                CheckLValPattern(assignment.Left, bindingType, clashes, kind);
                break;
            case RestElement rest:
                CheckLValPattern(rest.Argument, bindingType, clashes, kind);
                break;
            default:
                CheckLValPattern(expr, bindingType, clashes, kind);
                break;
        }
    }
}
