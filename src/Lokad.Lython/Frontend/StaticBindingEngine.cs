
namespace Lokad.Lython.Frontend;

internal static partial class StaticBindingEngine
{
    public static void UpdateBindings(StatementSyntax statement, AbstractState bindings)
    {
        var mutatedReceivers = InvalidateCollectionBindings(statement, bindings);

        switch (statement)
        {
            case ImportStatementSyntax importStatement:
                if (importStatement.ImportedMembers is null)
                {
                    if (StaticContracts.IsKnownBuiltinModule(importStatement.BoundModuleName))
                    {
                        bindings.Set(importStatement.BindingName, AbstractValue.Module(importStatement.BoundModuleName, importStatement.Span));
                    }
                    else
                    {
                        bindings.BindUnknown(importStatement.BindingName);
                    }
                }
                else
                {
                    if (ImportSyntaxFacts.IsStarImport(importStatement.ImportedMembers))
                    {
                        foreach (var memberName in StaticContracts.GetModuleExportedMemberNames(importStatement.ModuleName))
                        {
                            if (StaticContracts.TryGetModuleMemberValue(importStatement.ModuleName, memberName, importStatement.Span, out var memberValue))
                            {
                                bindings.Set(memberName, memberValue);
                            }
                            else
                            {
                                bindings.BindUnknown(memberName);
                            }
                        }

                        break;
                    }

                    foreach (var member in importStatement.ImportedMembers)
                    {
                        if (StaticContracts.TryGetModuleMemberValue(importStatement.ModuleName, member.Name, importStatement.Span, out var memberValue))
                        {
                            bindings.Set(member.BindingName, memberValue);
                        }
                        else
                        {
                            bindings.BindUnknown(member.BindingName);
                        }
                    }
                }
                break;

            case TypeAliasStatementSyntax alias:
                bindings.BindUnknown(alias.Name);
                break;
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

            case UnpackingAssignmentStatementSyntax unpacking:
                if (!TryBindUnpackingTargets(unpacking.Targets, unpacking.Expression, bindings))
                {
                    foreach (var target in unpacking.Targets)
                    {
                        ForgetAssignmentTargetBindings(target, bindings);
                    }
                }
                break;

            case AugmentedAssignmentStatementSyntax augmented:
                ForgetAssignmentTargetBindings(augmented.Target, bindings);
                break;

            case DeleteStatementSyntax deleteStatement:
                StatementSyntaxTraversal.VisitDeletionTargets(deleteStatement.Target, bindings, static (state, target) =>
                {
                    if (target is IdentifierExpressionSyntax name) state.DeleteBinding(name.Name);
                });
                break;

            case FunctionDefinitionStatementSyntax functionDefinition:
                if (TryBuildSimpleFunctionSummary(functionDefinition, bindings, out var summary))
                {
                    bindings.Set(functionDefinition.Name, AbstractValue.Function(summary, functionDefinition.Span));
                }
                else
                {
                    bindings.BindUnknown(functionDefinition.Name);
                }
                break;

            case ClassDefinitionStatementSyntax classDefinition:
                if (TryBuildDataclassSummary(classDefinition, bindings, out var classSummary))
                {
                    bindings.Set(classDefinition.Name, AbstractValue.UserClass(classSummary, classDefinition.Span, bindings.AnalysisContext));
                }
                else
                {
                    bindings.BindUnknown(classDefinition.Name);
                }
                break;

            case SubscriptAssignmentStatementSyntax subscript when subscript.Target is IdentifierExpressionSyntax subscriptIdentifier:
                bindings.ForgetValue(subscriptIdentifier.Name);
                break;

            case SliceAssignmentStatementSyntax slice when slice.Target is IdentifierExpressionSyntax sliceIdentifier:
                bindings.ForgetValue(sliceIdentifier.Name);
                break;

            case MemberAssignmentStatementSyntax member when member.Target is IdentifierExpressionSyntax memberIdentifier:
                bindings.ForgetValue(memberIdentifier.Name);
                break;

        }

        ForgetMutatedReceiverBindings(mutatedReceivers, bindings);
    }

    // The abstract interpreter has already applied each name deletion in order.
    internal static void CompleteOrderedDeletion(DeleteStatementSyntax statement, AbstractState bindings)
        => ForgetMutatedReceiverBindings(InvalidateCollectionBindings(statement, bindings), bindings);

    private static HashSet<string>? InvalidateCollectionBindings(StatementSyntax statement, AbstractState bindings)
    {
        var mutatedReceivers = CollectMutatedReceiverNames(statement, bindings);
        // Class suites, construction hooks and assignments can mutate collection
        // aliases without a direct call on the affected binding.
        if (statement is ClassDefinitionStatementSyntax || AssignmentMayMutateCollections(statement) ||
            mutatedReceivers?.Any(bindings.IsKnownMutableSequence) == true)
            bindings.InvalidateCollectionFacts();
        else if (mutatedReceivers is not null)
            bindings.InvalidateDictionaryFacts();
        return mutatedReceivers;
    }

    private static void ForgetMutatedReceiverBindings(HashSet<string>? mutatedReceivers, AbstractState bindings)
    {
        if (mutatedReceivers is null) return;
        foreach (var receiver in mutatedReceivers)
        {
            // A mutating method may also change the receiver's more specific abstract kind.
            bindings.ForgetValue(receiver);
        }
    }

    private static bool AssignmentMayMutateCollections(StatementSyntax statement)
    {
        return statement is SubscriptAssignmentStatementSyntax or SliceAssignmentStatementSyntax or
            MemberAssignmentStatementSyntax or AugmentedAssignmentStatementSyntax or DeleteStatementSyntax or
            UnpackingAssignmentStatementSyntax or
            AnnotatedAssignmentStatementSyntax { Target: not NameAssignmentTargetSyntax } ||
            statement is ChainedAssignmentStatementSyntax chained &&
                chained.Targets.Any(target => target is not NameAssignmentTargetSyntax);
    }

    private static void UpdateAnnotatedTargetBinding(AssignmentTargetSyntax target, ExpressionSyntax value, AbstractState bindings)
    {
        switch (target)
        {
            case NameAssignmentTargetSyntax name:
                UpdateBinding(name.Name, value, bindings);
                break;

            case SubscriptAssignmentTargetSyntax { Target: IdentifierExpressionSyntax subscriptIdentifier }:
                bindings.ForgetValue(subscriptIdentifier.Name);
                break;

            case SliceAssignmentTargetSyntax { Target: IdentifierExpressionSyntax sliceIdentifier }:
                bindings.ForgetValue(sliceIdentifier.Name);
                break;

            case MemberAssignmentTargetSyntax { Target: IdentifierExpressionSyntax memberIdentifier }:
                bindings.ForgetValue(memberIdentifier.Name);
                break;
        }
    }

    public static AbstractState BindComprehensionClauses(IReadOnlyList<ComprehensionClauseSyntax> clauses, AbstractState bindings)
    {
        var comprehensionBindings = bindings.CloneForNestedScope();
        for (var index = 0; index < clauses.Count; index++)
        {
            var clause = clauses[index];
            BindLoopTargetFromIterable(clause.Target, clause.Iterable, comprehensionBindings,
                iterableBindings: index == 0 && bindings.IsClassSuite ? bindings : null);
            if (clause.Condition is not null)
            {
                StaticConditionRefinements.Apply(clause.Condition, assumedTruth: true, comprehensionBindings);
            }
        }

        return comprehensionBindings;
    }

    public static void BindFunctionParametersUnknown(IReadOnlyList<FunctionParameterSyntax> parameters, AbstractState bindings)
    {
        foreach (var parameter in parameters)
        {
            bindings.Set(parameter.Name, AbstractValue.Unknown());
        }
    }

    public static void BindLoopTargetFromIterable(LoopTargetSyntax target, ExpressionSyntax iterableExpression,
        AbstractState bindings, AbstractState? iterableBindings = null)
    {
        if (TryGetIterableElementAbstractValue(iterableExpression, iterableBindings ?? bindings, out var itemValue))
        {
            BindLoopTargetValue(target, itemValue, bindings);
        }
        else
        {
            BindLoopTargetUnknown(target, bindings);
        }
    }

    public static bool TryGetIterableElementAbstractValue(ExpressionSyntax expression, AbstractState bindings, out AbstractValue itemValue)
    {
        if (!StaticAbstractValueResolver.TryResolve(expression, bindings, out var iterableValue))
        {
            itemValue = default;
            return false;
        }

        return TryGetIterableElementAbstractValue(iterableValue, expression.Span, bindings.AnalysisContext, out itemValue);
    }

    internal static bool TryGetIterableElementAbstractValue(AbstractValue iterableValue, LythonSourceSpan span,
        StaticAnalysisContext? context, out AbstractValue itemValue)
    {
        switch (iterableValue.Kind)
        {
            case AbstractValueKind.String:
            case AbstractValueKind.StringType:
                itemValue = AbstractValue.StringType(span);
                return true;

            case AbstractValueKind.Bytes:
            case AbstractValueKind.BytesType:
                itemValue = AbstractValue.IntegerType(span);
                return true;

            case AbstractValueKind.ListType:
            case AbstractValueKind.SetType:
                itemValue = (iterableValue.RequireNestedValue()).WithSpan(span);
                return true;

            case AbstractValueKind.List:
            case AbstractValueKind.Tuple:
            case AbstractValueKind.Set:
                itemValue = JoinSequenceItems(iterableValue.RequireSequenceItems(), span, context);
                return true;

            case AbstractValueKind.Dict:
                itemValue = JoinDictKeys(iterableValue.RequireDictionaryItems(), span, context);
                return true;

            case AbstractValueKind.TextFileHandle:
                if (iterableValue.RequireTextFileMode() == AbstractTextFileMode.Read)
                {
                    itemValue = AbstractValue.StringType(span);
                    return true;
                }

                itemValue = default;
                return false;

            case AbstractValueKind.BinaryFileHandle:
            case AbstractValueKind.BytesIO:
                itemValue = AbstractValue.BytesType(span);
                return true;

            case AbstractValueKind.StringIO:
                itemValue = AbstractValue.StringType(span);
                return true;

            case AbstractValueKind.CsvReader:
                // Numeric quoting can mix floats with quoted or empty strings.
                itemValue = AbstractValue.ListOf(AbstractValue.Unknown(span), span);
                return true;

            case AbstractValueKind.CsvDictReader:
                itemValue = AbstractValue.Unknown(span);
                return true;

            default:
                itemValue = default;
                return false;
        }
    }

    public static bool TryGetOrderedUnpackingItems(
        ExpressionSyntax expression,
        AbstractState bindings,
        out IReadOnlyList<AbstractValue> items)
    {
        if (!StaticAbstractValueResolver.TryResolve(expression, bindings, out var value))
        {
            items = Array.Empty<AbstractValue>();
            return false;
        }

        return TryGetOrderedUnpackingItems(value, expression.Span, bindings.AnalysisContext, out items);
    }

    internal static bool TryGetOrderedUnpackingItems(AbstractValue value, LythonSourceSpan span,
        StaticAnalysisContext? context, out IReadOnlyList<AbstractValue> items)
    {
        switch (value.Kind)
        {
            case AbstractValueKind.List:
            case AbstractValueKind.Tuple:
                items = value.RequireSequenceItems();
                return true;

            case AbstractValueKind.String:
                {
                    var text = value.RequireText();
                    var chars = new List<AbstractValue>(text.Length);
                    StaticAbstractFacts.AppendTextItems(chars, text, span, context);
                    items = chars;
                    return true;
                }

            case AbstractValueKind.Bytes:
                {
                    var bytes = value.RequireBytes();
                    var integers = new List<AbstractValue>(bytes.Length);
                    foreach (var item in bytes)
                    {
                        integers.Add(AbstractValue.Integer(item, span));
                    }

                    items = integers;
                    return true;
                }

            default:
                items = Array.Empty<AbstractValue>();
                return false;
        }
    }

    public static AbstractValue JoinSequenceItems(IReadOnlyList<AbstractValue> items, LythonSourceSpan span, StaticAnalysisContext? context = null)
    {
        var result = AbstractValue.Never(span);
        foreach (var item in items)
        {
            context?.CheckExecution();
            result = AbstractValue.Join(result, item, span, context);
        }

        return result.Kind == AbstractValueKind.Never ? AbstractValue.Unknown(span) : result;
    }

    public static bool TryGetFixedSequenceItems(AbstractValue value, out IReadOnlyList<AbstractValue> items)
    {
        if (value.Kind is AbstractValueKind.List or AbstractValueKind.Tuple)
        {
            items = value.RequireSequenceItems();
            return true;
        }

        items = Array.Empty<AbstractValue>();
        return false;
    }

    private static void UpdateBinding(string name, ExpressionSyntax expression, AbstractState bindings)
    {
        if (StaticAbstractValueResolver.TryResolve(expression, bindings, out var value))
        {
            bindings.Set(name, value);
        }
        else
        {
            bindings.BindUnknown(name);
        }
    }

    private static bool TryBindUnpackingTargets(
        IReadOnlyList<AssignmentTargetSyntax> targets,
        ExpressionSyntax expression,
        AbstractState bindings)
    {
        if (!TryGetOrderedUnpackingItems(expression, bindings, out var items))
        {
            return false;
        }

        return BindUnpackingTargetList(targets, items, expression.Span, bindings);
    }

    private static bool BindUnpackingTargetList(
        IReadOnlyList<AssignmentTargetSyntax> targets,
        IReadOnlyList<AbstractValue> items,
        LythonSourceSpan span,
        AbstractState bindings)
    {
        var layout = UnpackingLayout.FromTargets(targets);
        if (!layout.AcceptsValueCount(items.Count))
        {
            return false;
        }

        if (!layout.HasStarredTarget)
        {
            for (var i = 0; i < targets.Count; i++)
            {
                BindUnpackingTarget(targets[i], items[i].WithSpan(span), bindings);
            }

            return true;
        }

        for (var i = 0; i < layout.StarredTargetIndex; i++)
        {
            BindUnpackingTarget(targets[i], items[i].WithSpan(span), bindings);
        }

        var starredValueCount = layout.StarredValueCount(items.Count);
        var rest = new List<AbstractValue>(starredValueCount);
        for (var i = 0; i < starredValueCount; i++)
        {
            rest.Add(items[layout.StarredTargetIndex + i].WithSpan(span));
        }

        BindUnpackingTarget(targets[layout.StarredTargetIndex], AbstractValue.List(rest, span, bindings.AnalysisContext), bindings);

        for (var i = layout.StarredTargetIndex + 1; i < targets.Count; i++)
        {
            var offset = layout.SourceIndexForTrailingTarget(i, items.Count);
            BindUnpackingTarget(targets[i], items[offset].WithSpan(span), bindings);
        }

        return true;
    }

    private static void BindUnpackingTarget(AssignmentTargetSyntax target, AbstractValue value, AbstractState bindings)
    {
        switch (target)
        {
            case NameAssignmentTargetSyntax name:
                bindings.Set(name.Name, value);
                return;

            case UnpackingAssignmentTargetGroupSyntax nested:
                if (TryGetFixedSequenceItems(value, out var nestedItems)
                    && BindUnpackingTargetList(nested.Targets, nestedItems, nested.Span, bindings))
                {
                    return;
                }

                break;
        }

        ForgetAssignmentTargetBindings(target, bindings);
    }

    private static void ForgetAssignmentTargetBindings(AssignmentTargetSyntax target, AbstractState bindings)
    {
        switch (target)
        {
            case NameAssignmentTargetSyntax name:
                bindings.BindUnknown(name.Name);
                break;

            case SubscriptAssignmentTargetSyntax { Target: IdentifierExpressionSyntax subscriptIdentifier }:
                bindings.ForgetValue(subscriptIdentifier.Name);
                break;

            case SliceAssignmentTargetSyntax { Target: IdentifierExpressionSyntax sliceIdentifier }:
                bindings.ForgetValue(sliceIdentifier.Name);
                break;

            case MemberAssignmentTargetSyntax { Target: IdentifierExpressionSyntax memberIdentifier }:
                bindings.ForgetValue(memberIdentifier.Name);
                break;

            case UnpackingAssignmentTargetGroupSyntax nested:
                foreach (var nestedItem in nested.Targets)
                {
                    ForgetAssignmentTargetBindings(nestedItem, bindings);
                }

                break;
        }
    }

    private static void BindLoopTargetValue(LoopTargetSyntax target, AbstractValue value, AbstractState bindings)
    {
        switch (target)
        {
            case LoopNameTargetSyntax nameTarget:
                bindings.Set(nameTarget.Name, value);
                break;

            case LoopTupleTargetSyntax tupleTarget:
                if (tupleTarget.Items.Any(static item => AssignmentTargetFacts.IsStarred(item)))
                {
                    BindLoopTargetUnknown(target, bindings);
                }
                else if (TryGetFixedSequenceItems(value, out var items) &&
                    items.Count == tupleTarget.Items.Count)
                {
                    for (var i = 0; i < tupleTarget.Items.Count; i++)
                    {
                        BindLoopTargetValue(tupleTarget.Items[i], items[i], bindings);
                    }
                }
                else
                {
                    BindLoopTargetUnknown(target, bindings);
                }
                break;
        }
    }

    private static void BindLoopTargetUnknown(LoopTargetSyntax target, AbstractState bindings)
    {
        switch (target)
        {
            case LoopNameTargetSyntax nameTarget:
                bindings.Set(nameTarget.Name, AbstractValue.Unknown());
                break;
            case LoopStoreTargetSyntax store:
                foreach (var name in AssignmentTargetFacts.Names(store.Target)) bindings.Set(name, AbstractValue.Unknown());
                break;
            case LoopStarredTargetSyntax starredTarget:
                bindings.Set(starredTarget.Name, AbstractValue.Unknown());
                break;
            case LoopTupleTargetSyntax tupleTarget:
                foreach (var item in tupleTarget.Items)
                {
                    BindLoopTargetUnknown(item, bindings);
                }
                break;
        }
    }

    private static AbstractValue JoinDictKeys(IReadOnlyList<KeyValuePair<AbstractValue, AbstractValue>> pairs,
        LythonSourceSpan span, StaticAnalysisContext? context)
    {
        var result = AbstractValue.Never(span);
        foreach (var pair in pairs)
        {
            context?.CheckExecution();
            result = AbstractValue.Join(result, pair.Key, span, context);
        }

        return result.Kind == AbstractValueKind.Never ? AbstractValue.Unknown(span) : result;
    }
}
