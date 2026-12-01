using System.Text;

namespace Lokad.Lython.Frontend;

internal sealed partial class Parser
{
    private StatementSyntax? ParseMatchStatement()
    {
        var matchToken = ReadToken();
        var subject = ParseExpressionList(restrictUnpackingOperand: true);
        if (subject is null)
        {
            AddDiagnostic("LA1080", "Expected subject expression after 'match'.", matchToken);
            return null;
        }

        if (!TryRead(Token.Colon, out _))
        {
            AddDiagnostic("LA1081", "Expected ':' after match subject.", subject.Span);
            return null;
        }

        if (!TryRead(Token.Eol, out _))
        {
            AddDiagnostic("LA1082", "Expected end-of-line before match cases.", _position);
            return null;
        }

        if (!TryRead(Token.Indent, out _))
        {
            AddDiagnostic("LA1083", "Expected indented case block after 'match'.", _position);
            return null;
        }

        var cases = new List<MatchCaseSyntax>();
        SkipEndOfLines();

        while (CurrentToken is not Token.Dedent and not Token.End)
        {
            if (CurrentToken != Token.Case)
            {
                AddDiagnostic("LA1084", "Expected 'case' inside match block.", _position);
                return null;
            }

            var parsedCase = ParseMatchCase();
            if (parsedCase is null)
            {
                return null;
            }

            cases.Add(parsedCase);
            SkipEndOfLines();
        }

        if (cases.Count == 0)
        {
            AddDiagnostic("LA1085", "Expected at least one case in match block.", _position);
            return null;
        }

        if (!TryRead(Token.Dedent, out _))
        {
            AddDiagnostic("LA1086", "Expected dedent after match block.", _position);
            return null;
        }

        for (var i = 0; i + 1 < cases.Count; i++)
        {
            // Like CPython, an unguarded irrefutable case makes the cases
            // after it unreachable; guarded and trailing irrefutables stay valid.
            if (cases[i].Guard is not null)
            {
                continue;
            }

            if (ReportIrrefutablePattern(cases[i].Pattern)) return null;
        }

        return new MatchStatementSyntax(subject, cases, Merge(matchToken, cases[^1].Span));
    }

    private bool ReportIrrefutablePattern(PatternSyntax pattern)
    {
        if (!FindIrrefutableCapture(pattern, out var name)) return false;
        AddDiagnostic("LA1106", name is null ? "wildcard makes remaining patterns unreachable" : $"name capture '{name}' makes remaining patterns unreachable", pattern.Span);
        return true;
    }

    private static bool FindIrrefutableCapture(PatternSyntax pattern, out string? name)
    {
        switch (pattern)
        {
            case MatchCapturePatternSyntax capture:
                name = capture.Name;
                return true;
            case MatchWildcardPatternSyntax:
                name = null;
                return true;
            case MatchAsPatternSyntax alias:
                return FindIrrefutableCapture(alias.Pattern, out name);
            case MatchOrPatternSyntax or:
                // Every earlier alternative was checked when parsing the OR.
                return FindIrrefutableCapture(or.Patterns[^1], out name);
        }

        name = null;
        return false;
    }

    private MatchCaseSyntax? ParseMatchCase()
    {
        var caseToken = ReadToken();
        var pattern = ParseCasePattern();
        if (pattern is null)
        {
            AddDiagnostic("LA1087", "Expected pattern after 'case'.", caseToken);
            return null;
        }

        ExpressionSyntax? guard = null;
        if (CurrentToken == Token.If)
        {
            ReadToken();
            guard = ParseExpression();
            if (guard is null)
            {
                AddDiagnostic("LA1088", "Expected guard expression after 'if' in case.", pattern.Span);
                return null;
            }
        }

        if (!TryRead(Token.Colon, out _))
        {
            AddDiagnostic("LA1089", "Expected ':' after case pattern.", pattern.Span);
            return null;
        }

        var body = ParseSuite("LA1090", "Expected indented block after 'case'.");
        if (body is null)
        {
            return null;
        }

        return new MatchCaseSyntax(pattern, guard, body, Merge(caseToken, body[^1].Span));
    }

    private PatternSyntax? ParseCasePattern()
    {
        var firstToken = _position;
        var first = ParseMaybeStarPattern();
        if (first is null) return null;
        if (CurrentToken != Token.Comma)
        {
            if (first is not MatchStarPatternSyntax) return first;
            AddDiagnostic("LA1100", "An open starred sequence pattern requires a comma.", firstToken);
            return null;
        }

        var items = new List<PatternSyntax> { first };
        var lastSpan = first.Span;
        while (CurrentToken == Token.Comma)
        {
            lastSpan = SpanOf(ReadToken());
            if (CurrentToken is Token.Colon or Token.If) break;
            var next = ParseMaybeStarPattern();
            if (next is null) return null;
            items.Add(next);
            lastSpan = next.Span;
        }
        if (!ValidateSequenceStarPattern(items, firstToken)) return null;
        return new MatchSequencePatternSyntax(items, Merge(first.Span, lastSpan));
    }

    private PatternSyntax? ParsePattern()
    {
        var pattern = ParseOrPattern();
        if (pattern is null)
        {
            return null;
        }

        if (CurrentToken == Token.As)
        {
            ReadToken();
            if (!TryReadNameToken(out var nameToken))
            {
                AddDiagnostic("LA1091", "Expected capture name after 'as' in pattern.", _position);
                return null;
            }

            var name = IdentifierText(nameToken, out var originalName);
            if (name == "_")
            {
                AddDiagnostic("LA1092", "Wildcard '_' cannot be used as an 'as' capture target.", nameToken);
                return null;
            }

            pattern = new MatchAsPatternSyntax(pattern, name, Merge(pattern.Span, nameToken))
            {
                OriginalBindingName = originalName
            };
        }

        return pattern;
    }

    private PatternSyntax? ParseOrPattern()
    {
        var first = ParseClosedPattern();
        if (first is null || CurrentToken != Token.Pipe) return first;

        var patterns = new List<PatternSyntax> { first };
        do
        {
            ReadToken();
            var next = ParseClosedPattern();
            if (next is null)
            {
                AddDiagnostic("LA1093", "Expected pattern after '|'.", _position);
                return null;
            }

            if (ReportIrrefutablePattern(patterns[^1])) return null;
            patterns.Add(next);
        } while (CurrentToken == Token.Pipe);

        return new MatchOrPatternSyntax(patterns, Merge(first.Span, patterns[^1].Span));
    }

    private PatternSyntax? ParseClosedPattern()
    {
        if (CurrentToken == Token.OpenBracket)
        {
            return ParseBracketSequencePattern();
        }

        if (CurrentToken == Token.OpenBrace)
        {
            return ParseMappingPattern();
        }

        if (CurrentToken == Token.OpenParen)
        {
            return ParseParenthesizedPattern();
        }

        if (CurrentToken == Token.True)
        {
            var token = ReadToken();
            return new MatchSingletonPatternSyntax(MatchSingletonKind.True, SpanOf(token));
        }

        if (CurrentToken == Token.False)
        {
            var token = ReadToken();
            return new MatchSingletonPatternSyntax(MatchSingletonKind.False, SpanOf(token));
        }

        if (CurrentToken == Token.None)
        {
            var token = ReadToken();
            return new MatchSingletonPatternSyntax(MatchSingletonKind.None, SpanOf(token));
        }

        if (TryParseLiteralPatternExpression(out var literalExpression))
        {
            return new MatchValuePatternSyntax(literalExpression, literalExpression.Span);
        }

        if (IsNameToken(CurrentToken))
        {
            if (!TryReadNameToken(out var nameToken))
            {
                return null;
            }

            var name = IdentifierText(nameToken, out var originalName);
            if (CurrentToken is Token.Dot or Token.OpenParen)
            {
                var expression = ParseNameOrAttributeExpressionFromName(nameToken, name);
                if (CurrentToken == Token.OpenParen) return ParseClassPattern(expression);
                if (expression is not IdentifierExpressionSyntax)
                    return new MatchValuePatternSyntax(expression, expression.Span);
            }

            var span = SpanOf(nameToken);
            return name == "_" ? new MatchWildcardPatternSyntax(span)
                : new MatchCapturePatternSyntax(name, span) { OriginalBindingName = originalName };
        }

        AddDiagnostic("LA1094", "Expected pattern.", _position);
        return null;
    }

    private PatternSyntax? ParseParenthesizedPattern()
    {
        var openParen = ReadToken();
        if (CurrentToken == Token.CloseParen)
        {
            var closeEmpty = ReadToken();
            return new MatchSequencePatternSyntax(Array.Empty<PatternSyntax>(), Merge(openParen, closeEmpty));
        }

        var first = ParseMaybeStarPattern();
        if (first is null)
        {
            AddDiagnostic("LA1094", "Expected pattern.", openParen);
            return null;
        }

        if (CurrentToken != Token.Comma)
        {
            if (!TryRead(Token.CloseParen, out var closeGroup))
            {
                AddDiagnostic("LA1095", "Expected ')' after grouped pattern.", openParen);
                return null;
            }

            return first;
        }

        var items = new List<PatternSyntax> { first };
        while (CurrentToken == Token.Comma)
        {
            ReadToken();
            if (CurrentToken == Token.CloseParen)
            {
                break;
            }

            var item = ParseMaybeStarPattern();
            if (item is null)
            {
                AddDiagnostic("LA1094", "Expected pattern.", _position);
                return null;
            }

            items.Add(item);
        }

        if (!TryRead(Token.CloseParen, out var closeTuple))
        {
            AddDiagnostic("LA1095", "Expected ')' after sequence pattern.", openParen);
            return null;
        }

        if (!ValidateSequenceStarPattern(items, openParen))
        {
            return null;
        }

        return new MatchSequencePatternSyntax(items, Merge(openParen, closeTuple));
    }

    private PatternSyntax? ParseBracketSequencePattern()
    {
        var openBracket = ReadToken();
        var items = new List<PatternSyntax>();
        if (CurrentToken != Token.CloseBracket)
        {
            while (true)
            {
                var item = ParseMaybeStarPattern();
                if (item is null)
                {
                    AddDiagnostic("LA1094", "Expected pattern.", openBracket);
                    return null;
                }

                items.Add(item);
                if (CurrentToken != Token.Comma)
                {
                    break;
                }

                ReadToken();
                if (CurrentToken == Token.CloseBracket)
                {
                    break;
                }
            }
        }

        if (!TryRead(Token.CloseBracket, out var closeBracket))
        {
            AddDiagnostic("LA1097", "Expected ']' after sequence pattern.", openBracket);
            return null;
        }

        if (!ValidateSequenceStarPattern(items, openBracket))
        {
            return null;
        }

        return new MatchSequencePatternSyntax(items, Merge(openBracket, closeBracket));
    }

    private PatternSyntax? ParseMaybeStarPattern()
    {
        if (CurrentToken != Token.Star)
        {
            return ParsePattern();
        }

        var starToken = ReadToken();
        if (!TryReadNameToken(out var targetToken))
        {
            AddDiagnostic("LA1098", "Expected capture name after '*' in sequence pattern.", starToken);
            return null;
        }

        var name = IdentifierText(targetToken, out var originalName);
        return name == "_"
            ? new MatchStarPatternSyntax(null, Merge(starToken, targetToken))
            : new MatchStarPatternSyntax(name, Merge(starToken, targetToken))
            {
                OriginalBindingName = originalName
            };
    }

    private bool ValidateSequenceStarPattern(IReadOnlyList<PatternSyntax> items, int openingToken)
    {
        var foundStar = false;
        foreach (var item in items)
        {
            if (item is not MatchStarPatternSyntax)
            {
                continue;
            }

            if (foundStar)
            {
                AddDiagnostic("LA1096", "Sequence pattern cannot contain multiple starred patterns.", openingToken);
                return false;
            }

            foundStar = true;
        }

        return true;
    }

    private PatternSyntax? ParseMappingPattern()
    {
        var openBrace = ReadToken();
        var items = new List<MatchMappingPatternItemSyntax>();
        string? restName = null;
        string? originalRestName = null;

        if (CurrentToken != Token.CloseBrace)
        {
            while (true)
            {
                if (CurrentToken == Token.StarStar)
                {
                    ReadToken();
                    if (!TryReadNameToken(out var restToken))
                    {
                        AddDiagnostic("LA1099", "Expected capture name after '**' in mapping pattern.", _position);
                        return null;
                    }

                    restName = IdentifierText(restToken, out originalRestName);
                    if (restName == "_")
                    {
                        AddDiagnostic("LA1100", "Wildcard '_' cannot be used as a mapping rest capture.", restToken);
                        return null;
                    }
                    TryRead(Token.Comma, out _);
                    break;
                }

                var key = ParseMappingPatternKey();
                if (key is null)
                {
                    AddDiagnostic("LA1101", "Expected literal or dotted-name key in mapping pattern.", _position);
                    return null;
                }

                if (!TryRead(Token.Colon, out _))
                {
                    AddDiagnostic("LA1102", "Expected ':' after mapping pattern key.", key.Span);
                    return null;
                }

                var valuePattern = ParsePattern();
                if (valuePattern is null)
                {
                    AddDiagnostic("LA1094", "Expected pattern.", _position);
                    return null;
                }

                items.Add(new MatchMappingPatternItemSyntax(key, valuePattern));
                if (CurrentToken != Token.Comma)
                {
                    break;
                }

                ReadToken();
                if (CurrentToken == Token.CloseBrace)
                {
                    break;
                }
            }
        }

        if (!TryRead(Token.CloseBrace, out var closeBrace))
        {
            AddDiagnostic("LA1103", "Expected '}' after mapping pattern.", openBrace);
            return null;
        }

        return new MatchMappingPatternSyntax(items, restName, Merge(openBrace, closeBrace))
        {
            OriginalBindingName = originalRestName
        };
    }

    private PatternSyntax? ParseClassPattern(ExpressionSyntax classExpression)
    {
        var openParen = ReadToken();
        var positionalPatterns = new List<PatternSyntax>();
        var keywordPatterns = new List<MatchClassKeywordPatternSyntax>();
        var sawKeyword = false;

        if (CurrentToken != Token.CloseParen)
        {
            while (true)
            {
                if (IsNameToken(CurrentToken) && PeekToken(1) == Token.Assign)
                {
                    sawKeyword = true;
                    var nameToken = ReadToken();
                    ReadToken();
                    var keywordPattern = ParsePattern();
                    if (keywordPattern is null)
                    {
                        AddDiagnostic("LA1094", "Expected pattern.", _position);
                        return null;
                    }

                    keywordPatterns.Add(new MatchClassKeywordPatternSyntax(RawIdentifierText(nameToken), keywordPattern));
                }
                else
                {
                    if (sawKeyword)
                    {
                        AddDiagnostic("LA1104", "Positional pattern cannot appear after keyword pattern in class pattern.", _position);
                        return null;
                    }

                    var positionalPattern = ParsePattern();
                    if (positionalPattern is null)
                    {
                        AddDiagnostic("LA1094", "Expected pattern.", _position);
                        return null;
                    }

                    positionalPatterns.Add(positionalPattern);
                }

                if (CurrentToken != Token.Comma)
                {
                    break;
                }

                ReadToken();
                if (CurrentToken == Token.CloseParen)
                {
                    break;
                }
            }
        }

        if (!TryRead(Token.CloseParen, out var closeParen))
        {
            AddDiagnostic("LA1105", "Expected ')' after class pattern.", openParen);
            return null;
        }

        return new MatchClassPatternSyntax(
            classExpression,
            positionalPatterns,
            keywordPatterns,
            Merge(classExpression.Span, closeParen));
    }

    private ExpressionSyntax? ParseMappingPatternKey()
    {
        if (TryParseLiteralPatternExpression(out var literal))
        {
            return literal;
        }

        if (!IsNameToken(CurrentToken))
        {
            return null;
        }

        if (!TryReadNameToken(out var nameToken))
        {
            return null;
        }

        var expression = ParseNameOrAttributeExpressionFromName(nameToken, IdentifierText(nameToken));
        return expression is MemberExpressionSyntax ? expression : null;
    }

    private bool TryParseLiteralPatternExpression([MaybeNullWhen(false)] out ExpressionSyntax expression)
    {
        expression = null;

        if (CurrentToken is Token.Integer or Token.Float or Token.Imaginary ||
            CurrentToken == Token.Minus && PeekToken(1) is Token.Integer or Token.Float or Token.Imaginary)
        {
            var parsed = CurrentToken == Token.Minus ? ParseUnaryExpression() : ParsePrimaryExpression();
            if (parsed is null) return false;
            if (CurrentToken is Token.Plus or Token.Minus && PeekToken(1) == Token.Imaginary)
            {
                if (parsed is ImaginaryLiteralExpressionSyntax or UnaryExpressionSyntax { Operand: ImaginaryLiteralExpressionSyntax })
                {
                    AddDiagnostic("LA1100", "Complex literal patterns require a real part followed by an imaginary part.", parsed.Span);
                    return false;
                }
                var operationToken = CurrentToken; ReadToken();
                var operation = operationToken == Token.Plus ? BinaryOperatorSyntax.Add : BinaryOperatorSyntax.Subtract;
                var imaginary = ParsePrimaryExpression();
                if (imaginary is null) return false;
                parsed = new BinaryExpressionSyntax(parsed, operation, imaginary, Merge(parsed.Span, imaginary.Span));
            }
            expression = parsed; return true;
        }
        if (CurrentToken is Token.String or Token.True or Token.False or Token.None)
        {
            var parsed = ParsePrimaryExpression();
            if (parsed is null) return false;
            expression = parsed; return true;
        }

        if (IsNameToken(CurrentToken) && PeekToken(1) == Token.String)
        {
            var parsed = ParsePrimaryExpression();
            if (parsed is BytesLiteralExpressionSyntax or StringLiteralExpressionSyntax)
            {
                expression = parsed;
                return true;
            }

            return false;
        }


        return false;
    }

    private ExpressionSyntax ParseNameOrAttributeExpressionFromName(int nameToken, string name)
    {
        ExpressionSyntax expression = new IdentifierExpressionSyntax(name, SpanOf(nameToken));
        while (CurrentToken == Token.Dot)
        {
            ReadToken();
            if (!TryReadMemberName(out var memberToken))
            {
                AddDiagnostic("LA1005", "Expected attribute name after '.'.", _position);
                break;
            }

            expression = new MemberExpressionSyntax(
                expression,
                IdentifierText(memberToken),
                Merge(expression.Span, memberToken));
        }

        return expression;
    }

}
