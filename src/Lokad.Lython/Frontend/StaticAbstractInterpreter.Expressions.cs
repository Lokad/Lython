namespace Lokad.Lython.Frontend;

internal static partial class StaticAbstractInterpreter
{
    private static void AnalyzeExpressions(
        IReadOnlyList<ExpressionSyntax> expressions,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        foreach (var expression in expressions)
        {
            AnalyzeExpression(expression, diagnostics, bindings);
        }
    }

    private static AbstractState AnalyzeComprehensionClauses(
        IReadOnlyList<ComprehensionClauseSyntax> clauses,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings,
        out bool reachable,
        bool deferred = false)
    {
        var comprehensionBindings = bindings.Clone();
        reachable = true;
        for (var index = 0; index < clauses.Count; index++)
        {
            var clause = clauses[index];
            AnalyzeExpression(clause.Iterable, diagnostics, comprehensionBindings);
            AbstractState? classIterableBindings = null;
            if (index == 0)
            {
                // Even a lazy generator evaluates its outer iterable now.
                bindings.ApplyContainerInvalidation(comprehensionBindings);
            }

            if (index == 0 && deferred)
            {
                if (StaticIterationDiagnostics.AnalyzeIterable(clause.Iterable, diagnostics, comprehensionBindings))
                {
                    reachable = false;
                    return comprehensionBindings;
                }

                // The first iterator is already acquired. A known empty
                // immutable source cannot expose the deferred body later.
                if (StaticAbstractValueResolver.TryResolve(clause.Iterable, comprehensionBindings, out var firstIterable) &&
                    !AbstractState.ContainsMutableCollectionFacts(firstIterable, comprehensionBindings.AnalysisContext) &&
                    StaticAbstractFacts.TryGetTruthiness(firstIterable, out var firstHasItems) && !firstHasItems)
                {
                    reachable = false;
                    return comprehensionBindings;
                }

                comprehensionBindings = comprehensionBindings.CreateDeferredGeneratorBindings();
                StaticIterationDiagnostics.AnalyzeLoopUnpackingTarget(clause.Target, clause.Iterable, clause.Span, diagnostics, comprehensionBindings);
            }
            else
            {
                StaticIterationDiagnostics.AnalyzeLoopTarget(clause.Target, clause.Iterable, clause.Span, diagnostics, comprehensionBindings);
                if (index == 0 && comprehensionBindings.IsClassSuite)
                {
                    // The class suite evaluates the first iterable. The
                    // comprehension body and subsequent iterables skip it.
                    classIterableBindings = comprehensionBindings;
                    comprehensionBindings = classIterableBindings.CloneForNestedScope();
                }
            }
            if (StaticAbstractValueResolver.TryResolve(clause.Iterable, classIterableBindings ?? comprehensionBindings, out var iterable) && StaticAbstractFacts.TryGetTruthiness(iterable, out var hasItems) && !hasItems)
            {
                reachable = false;
                return comprehensionBindings;
            }

            StaticBindingEngine.BindLoopTargetFromIterable(clause.Target, clause.Iterable, comprehensionBindings, classIterableBindings);
            if (clause.Condition is not null)
            {
                AnalyzeExpression(clause.Condition, diagnostics, comprehensionBindings);
                if (TryResolveConditionTruth(clause.Condition, comprehensionBindings, out var conditionTruth) && !conditionTruth)
                {
                    reachable = false;
                    return comprehensionBindings;
                }

                StaticConditionRefinements.Apply(clause.Condition, assumedTruth: true, comprehensionBindings);
            }
        }

        return comprehensionBindings;
    }

    private static bool TryResolveConditionTruth(
        ExpressionSyntax condition,
        AbstractState bindings,
        out bool truth)
    {
        while (condition is ParenthesizedExpressionSyntax parenthesized)
        {
            condition = parenthesized.Inner;
        }

        if (condition is UnaryExpressionSyntax { Operator: UnaryOperatorSyntax.Not, Operand: var operand } && TryResolveConditionTruth(operand, bindings, out var operandTruth))
        {
            truth = !operandTruth;
            return true;
        }

        if (condition is BinaryExpressionSyntax { Operator: BinaryOperatorSyntax.Or or BinaryOperatorSyntax.And, Left: var logicalLeft, Right: var logicalRight } logical)
        {
            var continueTruth = logical.Operator == BinaryOperatorSyntax.And;
            if (TryResolveConditionTruth(logicalLeft, bindings, out var leftTruth))
            {
                if (leftTruth != continueTruth)
                {
                    truth = leftTruth;
                    return true;
                }

                var rightBindings = bindings.Clone();
                StaticConditionRefinements.Apply(logicalLeft, continueTruth, rightBindings);
                return TryResolveConditionTruth(logicalRight, rightBindings, out truth);
            }

            var conditionalRightBindings = bindings.Clone();
            StaticConditionRefinements.Apply(logicalLeft, continueTruth, conditionalRightBindings);
            if (TryResolveConditionTruth(logicalRight, conditionalRightBindings, out var rightTruth) && rightTruth != continueTruth)
            {
                truth = rightTruth;
                return true;
            }

            truth = false;
            return false;
        }

        if (StaticAbstractValueResolver.TryResolve(condition, bindings, out var value))
        {
            if (StaticAbstractFacts.TryGetTruthiness(value, out truth))
            {
                return true;
            }
        }

        if (condition is BinaryExpressionSyntax { Operator: var op, Left: var left, Right: var right } && op is BinaryOperatorSyntax.Is or BinaryOperatorSyntax.IsNot && TryResolveNoneComparison(left, right, bindings, out var isNone))
        {
            truth = op == BinaryOperatorSyntax.Is ? isNone : !isNone;
            return true;
        }

        truth = false;
        return false;
        static bool TryResolveNoneComparison(ExpressionSyntax left, ExpressionSyntax right, AbstractState bindings, out bool isNone)
        {
            if (right is NoneLiteralExpressionSyntax && StaticAbstractValueResolver.TryResolve(left, bindings, out var leftValue))
            {
                if (leftValue.Kind == AbstractValueKind.None)
                {
                    isNone = true;
                    return true;
                }

                if (StaticAbstractFacts.IsDefinitelyNonNone(leftValue))
                {
                    isNone = false;
                    return true;
                }
            }

            if (left is NoneLiteralExpressionSyntax && StaticAbstractValueResolver.TryResolve(right, bindings, out var rightValue))
            {
                if (rightValue.Kind == AbstractValueKind.None)
                {
                    isNone = true;
                    return true;
                }

                if (StaticAbstractFacts.IsDefinitelyNonNone(rightValue))
                {
                    isNone = false;
                    return true;
                }
            }

            isNone = false;
            return false;
        }
    }

    private static bool StatementsAlwaysExit(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case ReturnStatementSyntax:
                case RaiseStatementSyntax:
                    return true;
                case IfStatementSyntax { ElseStatements: not null } ifStatement when StatementsAlwaysExit(ifStatement.ThenStatements) && StatementsAlwaysExit(ifStatement.ElseStatements):
                    return true;
            }
        }

        return false;
    }
}
