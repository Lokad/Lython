namespace Lokad.Lython.Frontend;

internal static class StaticIterationDiagnostics
{
    internal static bool IsKnownEmptyIterable(ExpressionSyntax expression, AbstractState bindings, bool requireImmutable = false)
    {
        return StaticAbstractValueResolver.TryResolve(expression, bindings, out var value) &&
            value.Kind is (AbstractValueKind.String or AbstractValueKind.Bytes or AbstractValueKind.Tuple or
                AbstractValueKind.List or AbstractValueKind.Set or AbstractValueKind.Dict) &&
            (!requireImmutable || !AbstractState.ContainsMutableCollectionFacts(value, bindings.AnalysisContext)) &&
            StaticAbstractFacts.TryGetTruthiness(value, out var hasItems) && !hasItems;
    }

    public static void AnalyzeLoopTarget(
        LoopTargetSyntax target,
        ExpressionSyntax iterableExpression,
        LythonSourceSpan span,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (!AnalyzeIterable(iterableExpression, diagnostics, bindings))
            AnalyzeLoopUnpackingTarget(target, iterableExpression, span, diagnostics, bindings);
    }

    internal static bool AnalyzeIterable(ExpressionSyntax iterableExpression, List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (StaticAbstractFacts.IsDefinitelyKnownNonIterable(iterableExpression, bindings))
        {
            AddDiagnostic(diagnostics, "LA3031", "Object is not iterable.", iterableExpression.Span);
            return true;
        }

        if (StaticAbstractValueResolver.TryResolveKnownTextFileHandle(iterableExpression, bindings, out var textFileMode) &&
            textFileMode is AbstractTextFileMode.Write or AbstractTextFileMode.Append)
        {
            AddDiagnostic(diagnostics, "LA3109", "file is not open for reading.", iterableExpression.Span);
            return true;
        }

        return false;
    }

    internal static void AnalyzeLoopUnpackingTarget(LoopTargetSyntax target, ExpressionSyntax iterableExpression,
        LythonSourceSpan span, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        if (target is not LoopTupleTargetSyntax tupleTarget)
        {
            return;
        }

        switch (iterableExpression)
        {
            case ListLiteralExpressionSyntax { Items: var listItems, HasUnpacking: false }:
                AnalyzeTupleLoopItems(tupleTarget, listItems, span, diagnostics, bindings);
                break;
            case TupleLiteralExpressionSyntax { Items: var tupleItems, HasUnpacking: false }:
                AnalyzeTupleLoopItems(tupleTarget, tupleItems, span, diagnostics, bindings);
                break;
            case SetLiteralExpressionSyntax { Items: var setItems, HasUnpacking: false }:
                AnalyzeTupleLoopItems(tupleTarget, setItems, span, diagnostics, bindings);
                break;
        }
    }

    private static void AnalyzeTupleLoopItems(
        LoopTupleTargetSyntax target,
        IReadOnlyList<CollectionDisplayItemSyntax> items,
        LythonSourceSpan span,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        foreach (var item in items)
        {
            if (!StaticAbstractFacts.TryGetKnownSequenceArity(item.Expression, bindings, out var count))
            {
                if (StaticAbstractFacts.IsDefinitelyKnownNonIterable(item.Expression, bindings))
                {
                    StaticAbstractFacts.TryGetNonIterablePrimitiveTypeName(item.Expression, bindings, out var primitiveTypeName);
                    AddDiagnostic(diagnostics, "LA3031", primitiveTypeName is null ? "Object is not iterable." : $"cannot unpack non-iterable {primitiveTypeName} object", item.Span);
                    return;
                }

                continue;
            }

            var required = target.Items.Count;
            foreach (var targetItem in target.Items)
            {
                if (AssignmentTargetFacts.IsStarred(targetItem))
                {
                    required--;
                }
            }

            if (required != target.Items.Count)
            {
                if (count < required)
                {
                    AddDiagnostic(diagnostics, "LA3030", $"not enough values to unpack (expected at least {required}, got {count})", span);
                    return;
                }

                continue;
            }

            if (count != target.Items.Count)
            {
                var message = count > target.Items.Count
                    ? $"too many values to unpack (expected {target.Items.Count})"
                    : $"not enough values to unpack (expected {target.Items.Count}, got {count})";
                AddDiagnostic(diagnostics, "LA3030", message, span);
                return;
            }
        }
    }

}
