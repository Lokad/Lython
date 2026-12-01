using Lokad.Lython.Runtime;

namespace Lokad.Lython.Frontend;

internal static class StaticDataclassContractFamily
{
    public static bool TryAnalyze(
        CallExpressionSyntax call,
        ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (!StaticContractEngine.TryResolveKnownCallableTarget(call.Target, bindings, out var targetName))
        {
            return false;
        }

        if (string.Equals(targetName, LythonKnownCallableSignatures.Dataclasses.AsDict.Name, StringComparison.Ordinal))
        {
            AnalyzeDataclassesAsDictCall(arguments, diagnostics, bindings);
            return true;
        }

        if (string.Equals(targetName, LythonKnownCallableSignatures.Dataclasses.AsTuple.Name, StringComparison.Ordinal))
        {
            AnalyzeDataclassesAsTupleCall(arguments, diagnostics, bindings);
            return true;
        }

        return false;
    }

    public static bool AnalyzeKnownCallSemanticContract(
        string targetName,
        ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (string.Equals(targetName, LythonKnownCallableSignatures.Dataclasses.Replace.Name, StringComparison.Ordinal))
        {
            return AnalyzeDataclassesReplaceContract(arguments, diagnostics, bindings);
        }

        return false;
    }

    public static bool TryResolveKnownCallReturn(
        string targetName,
        ConcreteCallArguments arguments,
        AbstractState bindings,
        LythonSourceSpan span,
        out AbstractValue value)
    {
        if (targetName == LythonKnownCallableSignatures.Dataclasses.IsDataclass.Name)
        { value = AbstractValue.BooleanType(span); return true; }
        if (targetName == LythonKnownCallableSignatures.Dataclasses.Fields.Name ||
            targetName == LythonKnownCallableSignatures.Dataclasses.AsDict.Name ||
            targetName == LythonKnownCallableSignatures.Dataclasses.AsTuple.Name)
        { value = AbstractValue.Unknown(span); return true; }

        if (string.Equals(targetName, LythonKnownCallableSignatures.Dataclasses.Replace.Name, StringComparison.Ordinal) &&
            TryResolveDataclassInstance(arguments, bindings, out var instance))
        {
            var fields = new Dictionary<string, AbstractValue>(instance.Fields, StringComparer.Ordinal);
            foreach (var (keyword, expression) in arguments.Keywords)
            {
                if (string.Equals(keyword, "obj", StringComparison.Ordinal))
                {
                    continue;
                }

                if (instance.Class.FieldsByName.TryGetValue(keyword, out var field) &&
                    field.StoreOnInstance &&
                    field.IncludeInInit)
                {
                    fields[keyword] = arguments.ResolveKeywordValue(keyword, bindings).WithSpan(span);
                }
            }

            value = AbstractValue.UserInstance(new AbstractInstanceSummary(instance.Class, fields, span), span, bindings.AnalysisContext);
            return true;
        }

        value = default;
        return false;
    }

    private static bool AnalyzeDataclassesReplaceContract(
        ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (!TryResolveDataclassInstance(arguments, bindings, out var instance))
        {
            return false;
        }

        var emitted = false;
        foreach (var (keyword, expression) in arguments.Keywords)
        {
            if (string.Equals(keyword, "obj", StringComparison.Ordinal))
            {
                continue;
            }

            if (!instance.Class.FieldsByName.ContainsKey(keyword))
            {
                AddDiagnostic(diagnostics, "LA3156", $"dataclasses.replace() got an unexpected field '{keyword}'.", expression.Span);
                emitted = true;
            }
        }

        return emitted;
    }

    private static bool TryResolveDataclassInstance(ConcreteCallArguments arguments, AbstractState bindings, [MaybeNullWhen(false)] out AbstractInstanceSummary instance)
    {
        if (arguments.TryResolveValue(0, "obj", bindings, out var target) &&
            target.Kind == AbstractValueKind.UserInstance)
        {
            instance = target.RequireInstanceSummary();
            return true;
        }

        instance = default;
        return false;
    }

    private static void AnalyzeDataclassesAsDictCall(ConcreteCallArguments arguments, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        StaticContractChecks.AnalyzeCallableOrNoneArgument(arguments, 1, "dict_factory", "LA3039", "asdict(..., dict_factory=...) expects a callable or None.", diagnostics, bindings);
    }

    private static void AnalyzeDataclassesAsTupleCall(ConcreteCallArguments arguments, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        StaticContractChecks.AnalyzeCallableOrNoneArgument(arguments, 1, "tuple_factory", "LA3042", "astuple(..., tuple_factory=...) expects a callable or None.", diagnostics, bindings);
    }

}
