namespace Lokad.Lython.Frontend;

internal static partial class StaticBindingEngine
{
    private static bool TryBuildDataclassSummary(
        ClassDefinitionStatementSyntax classDefinition,
        AbstractState bindings,
        [MaybeNullWhen(false)] out AbstractDataclassSummary summary)
    {
        summary = null;
        if (classDefinition.DataclassDecorator is not { } decorator || classDefinition.HeaderArguments.Count != 0)
            return false;

        var fields = new List<AbstractClassFieldSummary>();
        var fieldsByName = new Dictionary<string, AbstractClassFieldSummary>(StringComparer.Ordinal);
        HashSet<string>? excludedNames = null;
        var methods = new Dictionary<string, AbstractFunctionSummary>(StringComparer.Ordinal);
        foreach (var statement in classDefinition.Body)
        {
            switch (statement)
            {
                case PassStatementSyntax:
                    break;

                case FunctionDefinitionStatementSyntax methodDefinition:
                    if (TryBuildSimpleFunctionSummary(methodDefinition, bindings, out var methodSummary))
                    {
                        methods[methodDefinition.Name] = methodSummary;
                    }
                    break;

                case AnnotatedAssignmentStatementSyntax { Target: NameAssignmentTargetSyntax name } annotated:
                    // A redeclaration needs the executed class namespace to
                    // determine its effective annotation and retained default.
                    if (IsClassOnlyDataclassField(annotated.Annotation))
                    {
                        if (fieldsByName.ContainsKey(name.Name) ||
                            !(excludedNames ??= new(StringComparer.Ordinal)).Add(name.Name))
                            return false;
                        break;
                    }

                    if (excludedNames?.Contains(name.Name) == true)
                        return false;
                    var initOnly = IsInitOnlyDataclassField(annotated.Annotation);
                    var (defaultValue, hasDefault, includeInInit, keywordOnly) =
                        ResolveDataclassFieldOptions(annotated, bindings);
                    var field = new AbstractClassFieldSummary(
                        name.Name,
                        defaultValue,
                        hasDefault,
                        includeInInit,
                        decorator.KwOnly || keywordOnly,
                        StoreOnInstance: !initOnly,
                        annotated.Span);
                    if (!fieldsByName.TryAdd(field.Name, field))
                        return false;
                    fields.Add(field);
                    break;

                default:
                    return false;
            }
        }

        if (fields.Count == 0)
            return false;

        summary = new AbstractDataclassSummary(classDefinition.Name, fields, fieldsByName, methods, classDefinition.Span);
        return true;
    }

    private static (AbstractValue Value, bool HasDefault, bool IncludeInInit, bool KeywordOnly) ResolveDataclassFieldOptions(
        AnnotatedAssignmentStatementSyntax field, AbstractState bindings)
    {
        if (field.Expression is not { } expression)
            return (AbstractValue.Unknown(field.Span), false, true, false);
        if (expression is not CallExpressionSyntax call || !StaticDataclassFacts.IsFieldCall(call, bindings))
            return (StaticAbstractValueResolver.ResolveOrUnknown(expression, bindings), true, true, false);
        if (!StaticCallArguments.TryGetConcreteArguments(call, bindings, out var arguments))
            return (AbstractValue.Unknown(field.Span), false, true, false);

        var hasDefault = true;
        AbstractValue value;
        if (arguments.TryGetValue(0, "default", out var defaultExpression))
            value = StaticAbstractValueResolver.ResolveOrUnknown(defaultExpression, bindings);
        else if (arguments.TryGetValue(1, "default_factory", out var factory))
            value = ResolveDataclassDefaultFactoryValue(factory, expression.Span);
        else
        {
            hasDefault = false;
            value = AbstractValue.Unknown(field.Span);
        }

        var includeInInit = !arguments.TryGetValue(2, "init", out var initExpression) ||
            !TryGetBooleanLiteral(initExpression, out var init) || init;
        var keywordOnly = arguments.TryGetValue(7, "kw_only", out var keywordOnlyExpression) &&
            TryGetBooleanLiteral(keywordOnlyExpression, out var kwOnly) && kwOnly;
        return (value, hasDefault, includeInInit, keywordOnly);
    }

    private static AbstractValue ResolveDataclassDefaultFactoryValue(ExpressionSyntax expression, LythonSourceSpan span)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Inner;
        }

        return expression switch
        {
            IdentifierExpressionSyntax { Name: "list" } => AbstractValue.List([], span),
            IdentifierExpressionSyntax { Name: "tuple" } => AbstractValue.Tuple([], span),
            IdentifierExpressionSyntax { Name: "dict" } => AbstractValue.Dict([], span),
            IdentifierExpressionSyntax { Name: "set" } => AbstractValue.Set([], span),
            IdentifierExpressionSyntax { Name: "str" } => AbstractValue.StringType(span),
            IdentifierExpressionSyntax { Name: "bytes" } => AbstractValue.BytesType(span),
            IdentifierExpressionSyntax { Name: "int" } => AbstractValue.IntegerType(span),
            IdentifierExpressionSyntax { Name: "float" } => AbstractValue.FloatType(span),
            IdentifierExpressionSyntax { Name: "bool" } => AbstractValue.BooleanType(span),
            _ => AbstractValue.Unknown(span),
        };
    }

    private static bool TryGetBooleanLiteral(ExpressionSyntax expression, out bool value)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Inner;
        }

        if (expression is BooleanLiteralExpressionSyntax boolean)
        {
            value = boolean.Value;
            return true;
        }

        value = false;
        return false;
    }

    private static bool IsClassOnlyDataclassField(ExpressionSyntax annotation)
    {
        while (annotation is ParenthesizedExpressionSyntax parenthesized)
        {
            annotation = parenthesized.Inner;
        }

        if (annotation is SubscriptExpressionSyntax subscript)
        {
            annotation = subscript.Target;
        }

        return annotation switch
        {
            IdentifierExpressionSyntax { Name: "ClassVar" or "KW_ONLY" } => true,
            MemberExpressionSyntax { Target: IdentifierExpressionSyntax { Name: "typing" }, MemberName: "ClassVar" } => true,
            MemberExpressionSyntax { Target: IdentifierExpressionSyntax { Name: "dataclasses" }, MemberName: "KW_ONLY" } => true,
            _ => false
        };
    }

    private static bool IsInitOnlyDataclassField(ExpressionSyntax annotation)
    {
        while (annotation is ParenthesizedExpressionSyntax parenthesized)
        {
            annotation = parenthesized.Inner;
        }

        if (annotation is SubscriptExpressionSyntax subscript)
        {
            annotation = subscript.Target;
        }

        return annotation switch
        {
            IdentifierExpressionSyntax { Name: "InitVar" } => true,
            MemberExpressionSyntax { Target: IdentifierExpressionSyntax { Name: "dataclasses" }, MemberName: "InitVar" } => true,
            _ => false
        };
    }

}
