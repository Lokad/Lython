using static Lokad.Lython.Frontend.StaticKnownCallArgumentChecks;

namespace Lokad.Lython.Frontend;

internal static class StaticCollectionContractFamily
{
    public static bool TryAnalyze(
        CallExpressionSyntax call,
        string? builtinName,
        ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        switch (builtinName)
        {
            case "list" or "tuple" or "set" or "any" or "all" or "min" or "max":
                AnalyzeLiteralIterableBuiltinCall(arguments, diagnostics, bindings);
                return true;
            case "len":
                AnalyzeLenCall(arguments, diagnostics, bindings);
                return true;
            case "dict":
                AnalyzeDictCall(arguments, diagnostics, bindings);
                return true;
            case "sum" or "sorted":
                AnalyzeIterableArgument(arguments, "LA3031", "Object is not iterable.", diagnostics, bindings);
                return true;
        }

        if (call.Target is MemberExpressionSyntax
            {
                Target: var listReceiver,
                MemberName: var listMember
            } &&
            StaticAbstractValueResolver.TryResolve(listReceiver, bindings, out var listValue) &&
            listValue.Kind is AbstractValueKind.List or AbstractValueKind.ListType)
        {
            AnalyzeListMemberCall(listMember, arguments, diagnostics, bindings);
            return true;
        }

        if (call.Target is MemberExpressionSyntax
            {
                Target: var dictReceiver,
                MemberName: "update"
            } &&
            StaticAbstractValueResolver.TryResolve(dictReceiver, bindings, out var dictReceiverValue) &&
            dictReceiverValue.Kind == AbstractValueKind.Dict)
        {
            AnalyzeDictUpdateCall(arguments, diagnostics, bindings);
            return true;
        }

        return false;
    }

    private static void AnalyzeLiteralIterableBuiltinCall(ConcreteCallArguments arguments, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        if (arguments.PositionalCount + arguments.Keywords.Count != 1)
        {
            return;
        }

        AnalyzeIterableArgument(arguments, "LA3031", "Object is not iterable.", diagnostics, bindings);
    }

    private static void AnalyzeIterableArgument(ConcreteCallArguments arguments, LythonDiagnosticCode code, string message,
        List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        if (!arguments.TryResolveValue(0, "iterable", bindings, out var expression, out var value))
        {
            return;
        }

        if (StaticAbstractFacts.IsDefinitelyNonIterable(value))
        {
            AddDiagnostic(diagnostics, code, message, expression.Span);
            return;
        }

        if (value.Kind == AbstractValueKind.TextFileHandle &&
            value.RequireTextFileMode() is AbstractTextFileMode.Write or AbstractTextFileMode.Append)
        {
            AddDiagnostic(diagnostics, "LA3109", "file is not open for reading.", expression.Span);
        }
    }

    private static void AnalyzeLenCall(ConcreteCallArguments arguments, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        if (arguments.PositionalCount + arguments.Keywords.Count != 1)
        {
            return;
        }

        if (!arguments.TryGetValue(0, "value", out var valueExpression))
        {
            return;
        }

        if (StaticAbstractFacts.IsDefinitelyKnownNonSized(valueExpression, bindings))
        {
            var message = arguments.TryResolveValue(0, "value", bindings, out var resolved) &&
                StaticStructuralDiagnostics.TryOperandTypeName(resolved, out var name)
                ? $"object of type '{name}' has no len()"
                : "Object has no len().";
            AddDiagnostic(diagnostics, "LA3032", message, valueExpression.Span);
        }
    }

    private static void AnalyzeDictCall(ConcreteCallArguments arguments, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        if (arguments.PositionalCount != 1)
        {
            return;
        }

        var iterableExpression = arguments.GetPositional(0);
        var iterable = arguments.ResolvePositionalValue(0, bindings, iterableExpression);
        if (StaticAbstractValueResolver.IsDefinitelyKnownNonIterableLiteral(iterable))
        {
            AddDiagnostic(diagnostics, "LA3031", "Object is not iterable.", iterableExpression.Span);
            return;
        }

        if (!StaticAbstractValueResolver.TryGetKnownSequenceItems(iterable, out var items))
        {
            return;
        }

        foreach (var item in items)
        {
            if (StaticAbstractFacts.TryGetKnownSequenceArity(item, bindings.AnalysisContext, out var pairArity) && pairArity != 2)
            {
                AddDiagnostic(diagnostics, "LA3033", "dict(iterable_of_pairs) expects key-value pairs.", item.Span);
                return;
            }
        }
    }

    private static void AnalyzeListMemberCall(string memberName, ConcreteCallArguments arguments, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        switch (memberName)
        {
            case "extend":
                AnalyzeIterableArgument(arguments, "LA3140", "list.extend(iterable) expects an iterable.", diagnostics, bindings);
                break;
            case "index":
                AnalyzeOptionalIntegerArgument(arguments, 1, "start", "list.index(value[, start[, stop]]) expects integer start/stop bounds.", diagnostics, bindings);
                AnalyzeOptionalIntegerArgument(arguments, 2, "stop", "list.index(value[, start[, stop]]) expects integer start/stop bounds.", diagnostics, bindings);
                break;
            case "insert":
                AnalyzeOptionalIntegerArgument(arguments, 0, "index", "list.insert(index, value) expects an integer index.", diagnostics, bindings);
                break;
            case "pop":
                AnalyzeOptionalIntegerArgument(arguments, 0, "index", "list.pop([index]) expects an integer index.", diagnostics, bindings);
                break;
        }
    }

    private static void AnalyzeOptionalIntegerArgument(
        ConcreteCallArguments arguments,
        int position,
        string keyword,
        string message,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (!TryGetArgument(arguments, position, keyword, bindings, out var expression, out var value))
        {
            return;
        }

        if (value.Kind != AbstractValueKind.Unknown &&
            !StaticAbstractFacts.IsIntegerLike(value))
        {
            AddDiagnostic(diagnostics, "LA3158", message, expression.Span);
            return;
        }
    }

    private static void AnalyzeDictUpdateCall(ConcreteCallArguments arguments, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        if (arguments.PositionalCount == 0) return;

        var source = arguments.GetPositional(0);
        if (StaticAbstractFacts.IsDefinitelyNonIterable(arguments.ResolvePositionalValue(0, bindings, source)))
            AddDiagnostic(diagnostics, "LA3104", "dict.update() expects a mapping or an iterable of key-value pairs.", source.Span);
    }

}
