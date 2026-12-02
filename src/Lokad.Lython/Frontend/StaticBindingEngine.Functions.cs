namespace Lokad.Lython.Frontend;

internal static partial class StaticBindingEngine
{
    private static bool TryBuildSimpleFunctionSummary(
        FunctionDefinitionStatementSyntax functionDefinition,
        AbstractState bindings,
        [MaybeNullWhen(false)] out AbstractFunctionSummary summary)
    {
        if (functionDefinition.Decorators.Count != 0 ||
            functionDefinition.ParameterLayout.VariadicListIndex >= 0 ||
            functionDefinition.ParameterLayout.VariadicDictionaryIndex >= 0 ||
            !IsStraightLineSummaryBody(functionDefinition.Body))
        {
            summary = default;
            return false;
        }

        var capturedBindings = bindings.CloneForDeferredBody();
        capturedBindings.BindUnknown(functionDefinition.Name);
        // Type parameters belong to the function's annotation scope, not to
        // a same-named value inferred in the defining module or outer function.
        if (functionDefinition.TypeParameters is { } typeParameters)
            foreach (var typeParameter in typeParameters) capturedBindings.BindUnknown(typeParameter.Name);
        var defaultBindings = bindings.IsClassSuite && functionDefinition.Parameters.Any(static p => p.DefaultValue is not null)
            ? bindings.CloneForDeferredBody(includeClassLocals: true)
            : null;
        summary = new AbstractFunctionSummary(functionDefinition, capturedBindings, defaultBindings);
        return true;
    }

    private static bool IsStraightLineSummaryBody(IReadOnlyList<StatementSyntax> statements)
        => IsStraightLineSummaryBody(statements, out var hasReturn) && hasReturn;

    private static bool IsStraightLineSummaryBody(IReadOnlyList<StatementSyntax> statements, out bool hasReturn)
    {
        hasReturn = false;
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case AssignmentStatementSyntax:
                case ChainedAssignmentStatementSyntax:
                case AnnotatedAssignmentStatementSyntax:
                case ExpressionStatementSyntax:
                case PassStatementSyntax:
                    break;

                case WithStatementSyntax withStatement:
                    if (!IsStraightLineSummaryBody(withStatement.Body, out var withHasReturn))
                    {
                        return false;
                    }

                    hasReturn |= withHasReturn;
                    break;

                case IfStatementSyntax ifStatement:
                    if (!IsStraightLineSummaryBody(ifStatement.ThenStatements, out var thenHasReturn))
                    {
                        return false;
                    }

                    if (ifStatement.ElseStatements is not null)
                    {
                        if (!IsStraightLineSummaryBody(ifStatement.ElseStatements, out var elseHasReturn))
                        {
                            return false;
                        }

                        hasReturn |= thenHasReturn && elseHasReturn;
                    }
                    else
                    {
                        hasReturn |= thenHasReturn;
                    }
                    break;

                case ReturnStatementSyntax:
                    hasReturn = true;
                    break;

                default:
                    return false;
            }
        }

        return true;
    }

    private static bool TryGetParameterCallShapeFailure(
        AbstractFunctionSummary summary,
        int firstParameterIndex,
        ConcreteCallArguments arguments,
        out string reason,
        out ExpressionSyntax? offendingExpression)
    {
        reason = MatchParameterArguments(summary, firstParameterIndex, arguments, out offendingExpression) ?? string.Empty;
        return reason.Length != 0;
    }

    // Both consumers use the same named slots. Only return inference resolves
    // supplied and default values from their respective binding states.
    private static string? MatchParameterArguments(
        AbstractFunctionSummary summary,
        int firstParameterIndex,
        ConcreteCallArguments arguments,
        out ExpressionSyntax? offendingExpression,
        (AbstractState Call, AbstractState Parameters)? inference = null)
    {
        offendingExpression = null;
        var parameters = summary.Parameters;
        var layout = summary.ParameterLayout;
        if (firstParameterIndex > parameters.Count)
            return "method has no receiver parameter";

        var positionalParameterCount = Math.Max(0, layout.PositionalCount - firstParameterIndex);
        if (arguments.PositionalCount > positionalParameterCount)
            return "too many positional arguments";

        var positionalEnd = firstParameterIndex + arguments.PositionalCount;
        var keywordSlotCount = arguments.Keywords.Count == 0 ? 0 : parameters.Count;
        Span<bool> keywordSlots = keywordSlotCount <= 128 ? stackalloc bool[keywordSlotCount] : new bool[keywordSlotCount];
        keywordSlots.Clear();
        foreach (var (keyword, expression) in arguments.Keywords)
        {
            if (!layout.LayoutParameterIndex.TryGetValue(keyword, out var parameterIndex) ||
                parameterIndex < firstParameterIndex || parameterIndex < layout.PositionalOnlyCount ||
                parameterIndex >= layout.NamedLayoutCount)
            {
                offendingExpression = expression;
                return $"unexpected keyword '{keyword}'";
            }

            if (parameterIndex < positionalEnd)
            {
                offendingExpression = expression;
                return $"duplicate binding for '{keyword}'";
            }

            keywordSlots[parameterIndex] = true;
        }

        var start = inference.HasValue ? firstParameterIndex : positionalEnd;
        for (var parameterIndex = start; parameterIndex < parameters.Count; parameterIndex++)
        {
            var parameter = parameters[parameterIndex];
            var fromPosition = parameterIndex < positionalEnd;
            var fromKeyword = !keywordSlots.IsEmpty && keywordSlots[parameterIndex];
            if (!fromPosition && !fromKeyword && parameter.DefaultValue is null)
                return $"missing required argument '{parameter.Name}'";

            if (inference is { } binding)
            {
                var value = fromPosition
                    ? arguments.ResolvePositionalValue(parameterIndex - firstParameterIndex, binding.Call)
                    : fromKeyword
                        ? arguments.ResolveKeywordValue(parameter.Name, binding.Call)
                        : StaticAbstractValueResolver.ResolveOrUnknown(parameter.DefaultValue!, summary.DefaultBindings ?? summary.CapturedBindings);
                binding.Parameters.Set(parameter.Name, value);
            }
        }

        return null;
    }

    private static bool TryBindFunctionArguments(
        AbstractFunctionSummary summary,
        ConcreteCallArguments arguments,
        AbstractState callBindings,
        out AbstractState functionBindings)
        => TryBindParameterArguments(summary, firstParameterIndex: 0, receiver: null, arguments, callBindings, out functionBindings);

    private static bool TryBindInstanceMethodArguments(
        AbstractFunctionSummary summary,
        AbstractValue selfValue,
        ConcreteCallArguments arguments,
        AbstractState callBindings,
        out AbstractState methodBindings)
        => TryBindParameterArguments(summary, firstParameterIndex: 1, selfValue, arguments, callBindings, out methodBindings);

    private static bool TryBindParameterArguments(
        AbstractFunctionSummary summary,
        int firstParameterIndex,
        AbstractValue? receiver,
        ConcreteCallArguments arguments,
        AbstractState callBindings,
        out AbstractState parameterBindings)
    {
        parameterBindings = summary.CapturedBindings.Clone();
        if (firstParameterIndex > summary.Parameters.Count)
        {
            return false;
        }

        if (receiver.HasValue)
        {
            if (firstParameterIndex != 1 ||
                summary.Parameters.Count == 0 ||
                summary.Parameters[0].Kind is not (FunctionParameterKind.Positional or FunctionParameterKind.PositionalOnly))
            {
                return false;
            }

            parameterBindings.Set(summary.Parameters[0].Name, receiver.Value.WithSpan(summary.Span));
        }

        return MatchParameterArguments(summary, firstParameterIndex, arguments, out _, (callBindings, parameterBindings)) is null;
    }

    private static bool TryInferStraightLineReturn(
        IReadOnlyList<StatementSyntax> statements,
        AbstractState bindings,
        out AbstractValue returnValue)
    {
        // This deliberately stops at unsupported control flow instead of guessing. For an if statement,
        // a returning branch is removed from the continuation state while two returning branches join values.
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case AssignmentStatementSyntax assignment:
                    UpdateBinding(assignment.Name, assignment.Expression, bindings);
                    break;

                case ChainedAssignmentStatementSyntax chained:
                    foreach (var target in chained.Targets)
                    {
                        if (target is NameAssignmentTargetSyntax nameTarget)
                        {
                            UpdateBinding(nameTarget.Name, chained.Expression, bindings);
                        }
                    }
                    break;

                case AnnotatedAssignmentStatementSyntax annotated when annotated.Expression is not null:
                    UpdateAnnotatedTargetBinding(annotated.Target, annotated.Expression, bindings);
                    break;

                case ExpressionStatementSyntax:
                case PassStatementSyntax:
                    break;

                case WithStatementSyntax withStatement:
                    {
                        var withBindings = bindings.Clone();
                        foreach (var name in withStatement.BoundNames) withBindings.BindUnknown(name);
                        if (withStatement.VariableName is not null &&
                            StaticAbstractValueResolver.TryResolve(withStatement.ContextExpression, bindings, out var contextValue) &&
                            contextValue.Kind is AbstractValueKind.TextFileHandle or AbstractValueKind.BinaryFileHandle or AbstractValueKind.StringIO or AbstractValueKind.BytesIO)
                        {
                            withBindings.Set(withStatement.VariableName, contextValue);
                        }

                        if (TryInferStraightLineReturn(withStatement.Body, withBindings, out returnValue))
                        {
                            return true;
                        }

                        bindings.TakeBranchResult(withBindings);
                        foreach (var name in withStatement.BoundNames) bindings.BindUnknown(name);

                        break;
                    }

                case IfStatementSyntax ifStatement:
                    {
                        var thenBindings = bindings.Clone();
                        StaticConditionRefinements.Apply(ifStatement.Condition, assumedTruth: true, thenBindings);
                        var thenReturned = TryInferStraightLineReturn(ifStatement.ThenStatements, thenBindings, out var thenReturnValue);
                        var elseBindings = bindings.Clone();
                        StaticConditionRefinements.Apply(ifStatement.Condition, assumedTruth: false, elseBindings);
                        AbstractValue elseReturnValue = default;
                        var elseReturned = ifStatement.ElseStatements is not null &&
                                           TryInferStraightLineReturn(ifStatement.ElseStatements, elseBindings, out elseReturnValue);

                        if (thenReturned && elseReturned)
                        {
                            returnValue = AbstractValue.Join(thenReturnValue, elseReturnValue, statement.Span, bindings.AnalysisContext);
                            return true;
                        }

                        if (thenReturned)
                        {
                            bindings.TakeBranchResult(elseBindings);
                        }
                        else if (elseReturned)
                        {
                            bindings.TakeBranchResult(thenBindings);
                        }
                        else
                        {
                            bindings.TakeJoinedBranches(thenBindings, elseBindings);
                        }

                        break;
                    }

                case ReturnStatementSyntax { Expression: null }:
                    returnValue = AbstractValue.None(statement.Span);
                    return true;

                case ReturnStatementSyntax { Expression: var expression }:
                    return StaticAbstractValueResolver.TryResolve(expression, bindings, out returnValue);

                default:
                    returnValue = default;
                    return false;
            }
        }

        returnValue = default;
        return false;
    }

}
