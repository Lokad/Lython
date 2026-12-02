namespace Lokad.Lython.Frontend;

internal static partial class StaticBindingEngine
{
    public static bool TryResolveFunctionCallReturn(
        AbstractFunctionSummary summary,
        ConcreteCallArguments arguments,
        AbstractState callBindings,
        LythonSourceSpan span,
        out AbstractValue value)
    {
        if (summary.IsGenerator ||
            !TryBindFunctionArguments(summary, arguments, callBindings, out var functionBindings) ||
            !TryInferStraightLineReturn(summary.Body, functionBindings, out var returnValue))
        {
            value = default;
            return false;
        }

        value = returnValue.WithSpan(span);
        return true;
    }

    public static bool TryInstantiateUserClass(
        AbstractDataclassSummary summary,
        ConcreteCallArguments arguments,
        AbstractState bindings,
        LythonSourceSpan span,
        out AbstractValue value)
    {
        if (!TryBindDataclassArguments(summary, arguments, out _, out _, out var fields, (bindings, span)))
        {
            value = default;
            return false;
        }

        value = AbstractValue.UserInstance(new AbstractInstanceSummary(summary, fields!, span), span, bindings.AnalysisContext);
        return true;
    }

    public static bool TryGetUserInstanceMemberValue(AbstractValue instanceValue, string memberName, LythonSourceSpan span, out AbstractValue value)
    {
        var instance = instanceValue.RequireInstanceSummary();
        if (instance.Fields.TryGetValue(memberName, out value))
        {
            value = value.WithSpan(span);
            return true;
        }

        value = default;
        return false;
    }

    public static bool TryResolveUserInstanceMethodReturn(
        AbstractValue instanceValue,
        string methodName,
        ConcreteCallArguments arguments,
        AbstractState callBindings,
        LythonSourceSpan span,
        out AbstractValue value)
    {
        var instance = instanceValue.RequireInstanceSummary();
        if (!instance.Class.Methods.TryGetValue(methodName, out var methodSummary) ||
            methodSummary.IsGenerator ||
            !TryBindInstanceMethodArguments(methodSummary, instanceValue, arguments, callBindings, out var methodBindings) ||
            !TryInferStraightLineReturn(methodSummary.Body, methodBindings, out value))
        {
            value = default;
            return false;
        }

        value = value.WithSpan(span);
        return true;
    }

    public static bool TryGetFunctionCallShapeFailure(
        AbstractFunctionSummary summary,
        ConcreteCallArguments arguments,
        out string reason,
        out ExpressionSyntax? offendingExpression)
        => TryGetParameterCallShapeFailure(
            summary,
            firstParameterIndex: 0,
            arguments,
            out reason,
            out offendingExpression);

    public static bool TryGetUserInstanceMethodCallShapeFailure(
        AbstractValue instanceValue,
        string methodName,
        ConcreteCallArguments arguments,
        out string reason,
        out ExpressionSyntax? offendingExpression)
    {
        var instance = instanceValue.RequireInstanceSummary();
        if (!instance.Class.Methods.TryGetValue(methodName, out var methodSummary))
        {
            reason = string.Empty;
            offendingExpression = null;
            return false;
        }

        return TryGetParameterCallShapeFailure(
            methodSummary,
            firstParameterIndex: 1,
            arguments,
            out reason,
            out offendingExpression);
    }

    public static bool TryGetDataclassConstructorShapeFailure(
        AbstractDataclassSummary summary,
        ConcreteCallArguments arguments,
        out string reason,
        out ExpressionSyntax? offendingExpression)
        => !TryBindDataclassArguments(summary, arguments, out reason, out offendingExpression, out _);

    private static bool TryBindDataclassArguments(
        AbstractDataclassSummary summary,
        ConcreteCallArguments arguments,
        out string reason,
        out ExpressionSyntax? offendingExpression,
        out Dictionary<string, AbstractValue>? fields,
        (AbstractState Bindings, LythonSourceSpan Span)? projection = null)
    {
        reason = string.Empty;
        offendingExpression = null;
        fields = null;
        var positionalFields = summary.PositionalInitFields;
        if (arguments.PositionalCount > positionalFields.Length)
        {
            reason = "too many positional arguments";
            return false;
        }

        if (projection.HasValue) fields = new Dictionary<string, AbstractValue>(StringComparer.Ordinal);
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < arguments.PositionalCount; i++)
        {
            var field = positionalFields[i];
            assigned.Add(field.Name);
            if (field.StoreOnInstance && projection is { } inference)
                fields![field.Name] = arguments.ResolvePositionalValue(i, inference.Bindings).WithSpan(inference.Span);
        }

        foreach (var (keyword, expression) in arguments.Keywords)
        {
            if (!summary.FieldsByName.TryGetValue(keyword, out var field) || !field.IncludeInInit)
            {
                if (!projection.HasValue) reason = $"unexpected keyword '{keyword}'";
                offendingExpression = expression;
                return false;
            }

            if (!assigned.Add(keyword))
            {
                if (!projection.HasValue) reason = $"duplicate binding for '{keyword}'";
                offendingExpression = expression;
                return false;
            }

            if (field.StoreOnInstance && projection is { } inference)
                fields![keyword] = arguments.ResolveKeywordValue(keyword, inference.Bindings, expression).WithSpan(inference.Span);
        }

        foreach (var field in summary.Fields)
        {
            if (projection is { } inference)
            {
                // Inference has always kept unknown placeholders for missing
                // instance fields. Constructor diagnostics check requiredness.
                if (field.StoreOnInstance && !assigned.Contains(field.Name))
                    fields![field.Name] = field.HasDefault
                        ? field.DefaultValue.WithSpan(inference.Span)
                        : AbstractValue.Unknown(inference.Span);
            }
            else if (field.IncludeInInit && !field.HasDefault && !assigned.Contains(field.Name))
            {
                reason = $"missing required argument '{field.Name}'";
                return false;
            }
        }

        return true;
    }
}
