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
        var classLocalNames = ScopeDirectiveFactsCollector.ForClass(classDefinition).LocalNames;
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
                    if (ResolveDataclassFieldOptions(annotated, bindings, classLocalNames, decorator.KwOnly) is not { } options)
                        return false;
                    var (defaultValue, hasDefault, includeInInit, keywordOnly) = options;
                    var field = new AbstractClassFieldSummary(
                        name.Name,
                        defaultValue,
                        hasDefault,
                        includeInInit,
                        keywordOnly,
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

    private static (AbstractValue Value, bool HasDefault, bool IncludeInInit, bool KeywordOnly)? ResolveDataclassFieldOptions(
        AnnotatedAssignmentStatementSyntax field, AbstractState bindings, IReadOnlyCollection<string> classLocalNames,
        bool defaultKeywordOnly)
    {
        if (field.Expression is not { } expression)
            return (AbstractValue.Unknown(field.Span), false, true, defaultKeywordOnly);
        if (expression is not CallExpressionSyntax call || !StaticDataclassFacts.IsFieldCall(call, bindings))
            return (StaticAbstractValueResolver.ResolveOrUnknown(expression, bindings), true, true, defaultKeywordOnly);
        if (!StaticCallArguments.TryGetConcreteArguments(call, bindings, out var arguments))
            return null;

        if (ResolveBooleanOption(2, "init", defaultValue: true) is not { } includeInInit ||
            ResolveBooleanOption(7, "kw_only", defaultKeywordOnly) is not { } keywordOnly)
            return null;

        var hasDefault = true;
        if (!arguments.TryResolveValue(0, "default", bindings, out var value))
        {
            if (arguments.TryGetValue(1, "default_factory", out var factory))
                value = ResolveDataclassDefaultFactoryValue(factory, expression.Span);
            else
            {
                hasDefault = false;
                value = AbstractValue.Unknown(field.Span);
            }
        }

        return (value, hasDefault, includeInInit, keywordOnly);

        bool? ResolveBooleanOption(int position, string keyword, bool defaultValue)
        {
            if (!arguments.TryResolveValue(position, keyword, bindings, out var option, out var resolved))
                return defaultValue;
            if (resolved.Kind != AbstractValueKind.Boolean)
                return null;

            while (option is ParenthesizedExpressionSyntax parenthesized)
                option = parenthesized.Inner;

            // The summary observes outer bindings. The executed class namespace
            // can shadow them, so only simple reads with a known source qualify.
            return option is BooleanLiteralExpressionSyntax ||
                option is IdentifierExpressionSyntax identifier && !classLocalNames.Contains(identifier.Name)
                ? resolved.RequireBoolean()
                : null;
        }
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
