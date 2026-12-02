namespace Lokad.Lython.Frontend;

internal static class StaticScopeDirectiveDiagnostics
{
    private sealed class EnclosingFunctionBindings
    {
        private readonly List<ScopeDirectiveFacts> _scopes = [];

        public int Depth => _scopes.Count(facts => !ReferenceEquals(facts, ScopeDirectiveFacts.ClassCellScope));

        public ScopeDirectiveFacts? FindBinding(string name)
        {
            for (var i = _scopes.Count - 1; i >= 0; i--)
            {
                if (_scopes[i].IsGlobal(name)) return null;
                if (_scopes[i].LocalNames.Contains(name)) return _scopes[i];
            }
            return null;
        }

        public bool Contains(string name) => FindBinding(name) is not null;

        public void Enter(ScopeDirectiveFacts facts) => _scopes.Add(facts);

        public void Leave() => _scopes.RemoveAt(_scopes.Count - 1);
    }

    public static void Analyze(StaticAnalysisContext context)
    {
        var moduleFacts = ScopeDirectiveFactsCollector.ForModule(context.Script);
        if (moduleFacts.GlobalNames.Count != 0)
            AnalyzeUseBeforeDirective(context.Script.Statements, moduleFacts,
                new HashSet<string>(StringComparer.Ordinal), context, forbidDeclaredAnnotations: false);

        AnalyzeStatements(context.Script.Statements, context, new EnclosingFunctionBindings());
    }

    private static bool AnalyzeStatements(
        IReadOnlyList<StatementSyntax> statements,
        StaticAnalysisContext context,
        EnclosingFunctionBindings enclosingFunctions)
    {
        var containsDirectives = false;
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case ScopeDirectiveStatementSyntax directive:
                    containsDirectives = true;
                    if (directive.Kind == ScopeDirectiveKind.Nonlocal && enclosingFunctions.Depth == 0 &&
                        !directive.Names.All(enclosingFunctions.Contains))
                    {
                        context.AddError("LA3201", "`nonlocal` requires an enclosing function scope.", directive.Span);
                    }

                    break;

                case FunctionDefinitionStatementSyntax functionDefinition:
                    containsDirectives |= AnalyzeFunction(functionDefinition, context, enclosingFunctions);
                    break;

                case ClassDefinitionStatementSyntax classDefinition:
                    var classFacts = ScopeDirectiveFactsCollector.ForClass(classDefinition);
                    if (classFacts.GlobalNames.Count != 0 || classFacts.NonlocalNames.Count != 0)
                    {
                        AnalyzeDirectiveBindings(classFacts, classDefinition.Span, context, enclosingFunctions);
                        AnalyzeUseBeforeDirective(classDefinition.Body, classFacts,
                            new HashSet<string>(StringComparer.Ordinal), context);
                    }

                    enclosingFunctions.Enter(ScopeDirectiveFacts.ClassCellScope);
                    try
                    {
                        classFacts.ContainsDirectivesInBody = AnalyzeStatements(classDefinition.Body, context, enclosingFunctions);
                        containsDirectives |= classFacts.ContainsDirectivesInBody;
                    }
                    finally
                    {
                        enclosingFunctions.Leave();
                    }

                    break;

                default:
                    foreach (var body in StatementSyntaxTraversal.EnumerateChildBodies(statement))
                        containsDirectives |= AnalyzeStatements(body, context, enclosingFunctions);
                    break;
            }
        }

        return containsDirectives;
    }

    private static bool AnalyzeFunction(
        FunctionDefinitionStatementSyntax functionDefinition,
        StaticAnalysisContext context,
        EnclosingFunctionBindings enclosingFunctions)
    {
        var facts = ScopeDirectiveFactsCollector.ForFunction(functionDefinition);
        if (facts.GlobalNames.Count != 0 || facts.NonlocalNames.Count != 0)
        {
            AnalyzeDirectiveBindings(facts, functionDefinition.Span, context, enclosingFunctions);
            var seen = new HashSet<string>(
                functionDefinition.Parameters.Select(static parameter => parameter.Name),
                StringComparer.Ordinal);
            foreach (var name in facts.GlobalNames.Concat(facts.NonlocalNames))
            {
                if (seen.Contains(name))
                {
                    context.AddError("LA3204", $"Parameter '{name}' cannot also be declared global or nonlocal.", functionDefinition.Span);
                }
            }

            AnalyzeUseBeforeDirective(functionDefinition.Body, facts, seen, context);
        }

        enclosingFunctions.Enter(facts);
        try
        {
            facts.ContainsDirectivesInBody = AnalyzeStatements(functionDefinition.Body, context, enclosingFunctions);
            return facts.ContainsDirectivesInBody;
        }
        finally
        {
            enclosingFunctions.Leave();
        }
    }

    private static void AnalyzeDirectiveBindings(
        ScopeDirectiveFacts facts,
        LythonSourceSpan span,
        StaticAnalysisContext context,
        EnclosingFunctionBindings enclosingFunctions)
    {
        foreach (var name in facts.GlobalNames.Intersect(facts.NonlocalNames, StringComparer.Ordinal))
        {
            context.AddError("LA3203", $"Name '{name}' cannot be declared both global and nonlocal.", span);
        }

        foreach (var name in facts.NonlocalNames)
        {
            var target = enclosingFunctions.FindBinding(name);
            if (target is null)
            {
                context.AddError("LA3205", $"No enclosing function binding exists for nonlocal name '{name}'.", span);
            }
            else if (!ReferenceEquals(target, ScopeDirectiveFacts.ClassCellScope))
            {
                (target.NestedNonlocalNames ??= new(StringComparer.Ordinal)).Add(name);
            }
        }

    }

    private static void AnalyzeUseBeforeDirective(
        IReadOnlyList<StatementSyntax> statements,
        ScopeDirectiveFacts facts,
        HashSet<string> seen,
        StaticAnalysisContext context,
        bool forbidDeclaredAnnotations = true)
    {
        Action<ScopeDirectiveStatementSyntax> validateDirective = directive =>
        {
            foreach (var name in directive.Names)
            {
                if (seen.Contains(name) && DeclaredOutside(name))
                    context.AddError("LA3206", $"Name '{name}' is used or assigned before its scope directive.", directive.Span);
            }
        };
        Action<AnnotatedAssignmentStatementSyntax>? validateAnnotation = forbidDeclaredAnnotations ? annotated =>
        {
            if (annotated.Target is NameAssignmentTargetSyntax name && DeclaredOutside(name.Name))
                context.AddError("LA3207", $"Declared global or nonlocal name '{name.Name}' cannot be annotated.", annotated.Span);
        } : null;
        foreach (var statement in statements)
            CollectSeenNames(statement, seen, validateDirective, validateAnnotation, context.CancellationToken);

        bool DeclaredOutside(string name) => facts.IsGlobal(name) || facts.IsNonlocal(name);
    }

    private static void CollectSeenNames(StatementSyntax statement, HashSet<string> names,
        Action<ScopeDirectiveStatementSyntax> validateDirective,
        Action<AnnotatedAssignmentStatementSyntax>? validateAnnotation, CancellationToken cancellationToken)
    {
        switch (statement)
        {
            case ScopeDirectiveStatementSyntax directive:
                validateDirective(directive);
                break;
            case ImportStatementSyntax importStatement:
                names.UnionWith(ImportSyntaxFacts.EnumerateBindingNames(importStatement));
                break;
            case TypeAliasStatementSyntax alias:
                names.Add(alias.Name);
                break;
            case AssignmentStatementSyntax assignment:
                names.Add(assignment.Name);
                CollectSeenNames(assignment.Expression, names);
                break;
            case ChainedAssignmentStatementSyntax chained:
                foreach (var target in chained.Targets) CollectSeenNames(target, names);
                CollectSeenNames(chained.Expression, names);
                break;
            case AnnotatedAssignmentStatementSyntax annotated:
                validateAnnotation?.Invoke(annotated);
                CollectSeenNames(annotated.Target, names);
                CollectSeenNames(annotated.Annotation, names);
                if (annotated.Expression is not null) CollectSeenNames(annotated.Expression, names);
                break;
            case AugmentedAssignmentStatementSyntax { Target: NameAssignmentTargetSyntax nameTarget } augmented:
                names.Add(nameTarget.Name);
                CollectSeenNames(augmented.Expression, names);
                break;
            case AugmentedAssignmentStatementSyntax augmented:
                CollectSeenNames(augmented.Target, names);
                CollectSeenNames(augmented.Expression, names);
                break;
            case UnpackingAssignmentStatementSyntax unpacking:
                foreach (var target in unpacking.Targets) CollectSeenNames(target, names);
                CollectSeenNames(unpacking.Expression, names);
                break;
            case SubscriptAssignmentStatementSyntax subscript:
                CollectSeenNames(subscript.Target, names);
                CollectSeenNames(subscript.Index, names);
                CollectSeenNames(subscript.Expression, names);
                break;
            case SliceAssignmentStatementSyntax slice:
                CollectSeenNames(slice.Target, names);
                if (slice.Start is not null) CollectSeenNames(slice.Start, names);
                if (slice.End is not null) CollectSeenNames(slice.End, names);
                if (slice.Step is not null) CollectSeenNames(slice.Step, names);
                CollectSeenNames(slice.Expression, names);
                break;
            case MemberAssignmentStatementSyntax member:
                CollectSeenNames(member.Target, names);
                CollectSeenNames(member.Expression, names);
                break;
            case FunctionDefinitionStatementSyntax functionDefinition:
                foreach (var expression in StatementSyntaxTraversal.EnumerateDirectExpressions(functionDefinition))
                    CollectSeenNames(expression, names);
                names.Add(functionDefinition.Name);
                break;
            case ClassDefinitionStatementSyntax classDefinition:
                foreach (var expression in StatementSyntaxTraversal.EnumerateDirectExpressions(classDefinition))
                    CollectSeenNames(expression, names);
                names.Add(classDefinition.Name);
                break;
            case ForStatementSyntax forStatement:
                CollectSeenNames(forStatement.Target, names);
                CollectSeenNames(forStatement.Iterable, names);
                AnalyzeNestedSeen(forStatement.Body, names, validateDirective, validateAnnotation, cancellationToken);
                if (forStatement.ElseStatements is not null) AnalyzeNestedSeen(forStatement.ElseStatements, names, validateDirective, validateAnnotation, cancellationToken);
                break;
            case WithStatementSyntax withStatement:
                names.UnionWith(withStatement.BoundNames);
                if (withStatement.Target is not null)
                    foreach (var read in AssignmentTargetFacts.Reads(withStatement.Target)) CollectSeenNames(read, names);
                CollectSeenNames(withStatement.ContextExpression, names);
                AnalyzeNestedSeen(withStatement.Body, names, validateDirective, validateAnnotation, cancellationToken);
                break;
            case IfStatementSyntax ifStatement:
                CollectSeenNames(ifStatement.Condition, names);
                AnalyzeNestedSeen(ifStatement.ThenStatements, names, validateDirective, validateAnnotation, cancellationToken);
                if (ifStatement.ElseStatements is not null) AnalyzeNestedSeen(ifStatement.ElseStatements, names, validateDirective, validateAnnotation, cancellationToken);
                break;
            case WhileStatementSyntax whileStatement:
                CollectSeenNames(whileStatement.Condition, names);
                AnalyzeNestedSeen(whileStatement.Body, names, validateDirective, validateAnnotation, cancellationToken);
                if (whileStatement.ElseStatements is not null) AnalyzeNestedSeen(whileStatement.ElseStatements, names, validateDirective, validateAnnotation, cancellationToken);
                break;
            case ExpressionStatementSyntax expressionStatement:
                CollectSeenNames(expressionStatement.Expression, names);
                break;
            case MatchStatementSyntax matchStatement:
                CollectSeenNames(matchStatement.Subject, names);
                foreach (var matchCase in matchStatement.Cases)
                {
                    StatementSyntaxTraversal.VisitPatternExpressions(matchCase.Pattern, names,
                        static (seen, expression) => CollectSeenNames(expression, seen), cancellationToken);
                    if (matchCase.PreparedBindings is { } captures)
                        foreach (var entry in captures) names.Add(entry.Value);
                    if (matchCase.Guard is not null) CollectSeenNames(matchCase.Guard, names);
                    AnalyzeNestedSeen(matchCase.Body, names, validateDirective, validateAnnotation, cancellationToken);
                }
                break;
            case AssertStatementSyntax assertStatement:
                CollectSeenNames(assertStatement.Condition, names);
                if (assertStatement.Message is not null) CollectSeenNames(assertStatement.Message, names);
                break;
            case DeleteStatementSyntax deleteStatement:
                CollectSeenNames(deleteStatement.Target, names);
                break;
            case ReturnStatementSyntax { Expression: { } expression }:
                CollectSeenNames(expression, names);
                break;
            case RaiseStatementSyntax raiseStatement:
                if (raiseStatement.Expression is not null) CollectSeenNames(raiseStatement.Expression, names);
                if (raiseStatement.CauseExpression is not null) CollectSeenNames(raiseStatement.CauseExpression, names);
                break;
            case TryStatementSyntax tryStatement:
                AnalyzeNestedSeen(tryStatement.TryBody, names, validateDirective, validateAnnotation, cancellationToken);
                foreach (var exceptClause in tryStatement.ExceptClauses)
                {
                    if (exceptClause.ExceptionTypeExpression is { } header) CollectSeenNames(header, names);
                    if (exceptClause.ExceptionVariableName is not null) names.Add(exceptClause.ExceptionVariableName);
                    AnalyzeNestedSeen(exceptClause.Body, names, validateDirective, validateAnnotation, cancellationToken);
                }
                if (tryStatement.ElseBody is not null) AnalyzeNestedSeen(tryStatement.ElseBody, names, validateDirective, validateAnnotation, cancellationToken);
                if (tryStatement.FinallyBody is not null) AnalyzeNestedSeen(tryStatement.FinallyBody, names, validateDirective, validateAnnotation, cancellationToken);
                break;
        }
    }

    private static void AnalyzeNestedSeen(IReadOnlyList<StatementSyntax> statements, HashSet<string> names,
        Action<ScopeDirectiveStatementSyntax> validateDirective,
        Action<AnnotatedAssignmentStatementSyntax>? validateAnnotation, CancellationToken cancellationToken)
    {
        foreach (var statement in statements)
            CollectSeenNames(statement, names, validateDirective, validateAnnotation, cancellationToken);
    }

    private static void CollectSeenNames(AssignmentTargetSyntax target, HashSet<string> names)
    {
        switch (target)
        {
            case NameAssignmentTargetSyntax name:
                names.Add(name.Name);
                break;
            case UnpackingAssignmentTargetGroupSyntax group:
                foreach (var nested in group.Targets) CollectSeenNames(nested, names);
                break;
            case SubscriptAssignmentTargetSyntax subscript:
                CollectSeenNames(subscript.Target, names);
                CollectSeenNames(subscript.Index, names);
                break;
            case SliceAssignmentTargetSyntax slice:
                CollectSeenNames(slice.Target, names);
                if (slice.Start is not null) CollectSeenNames(slice.Start, names);
                if (slice.End is not null) CollectSeenNames(slice.End, names);
                if (slice.Step is not null) CollectSeenNames(slice.Step, names);
                break;
            case MemberAssignmentTargetSyntax member:
                CollectSeenNames(member.Target, names);
                break;
        }
    }

    private static void CollectSeenNames(LoopTargetSyntax target, HashSet<string> names)
    {
        switch (target)
        {
            case LoopStoreTargetSyntax store:
                foreach (var read in AssignmentTargetFacts.Reads(store.Target)) CollectSeenNames(read, names);
                foreach (var name in AssignmentTargetFacts.Names(store.Target)) names.Add(name);
                break;
            case LoopNameTargetSyntax name:
                names.Add(name.Name);
                break;
            case LoopStarredTargetSyntax starred:
                names.Add(starred.Name);
                break;
            case LoopTupleTargetSyntax tuple:
                foreach (var item in tuple.Items) CollectSeenNames(item, names);
                break;
        }
    }

    private static void CollectSeenNames(ExpressionSyntax expression, HashSet<string> names)
    {
        if (expression.PostponedAnnotation is not null) return;

        switch (expression)
        {
            case LambdaExpressionSyntax lambda:
                foreach (var parameter in lambda.Parameters)
                    if (parameter.DefaultValue is { } value) CollectSeenNames(value, names);
                return;
            case ComprehensionExpressionSyntax comprehension:
                // Only the first iterable's reads and outward assignments belong to this scope.
                CollectSeenNames(comprehension.Clauses[0].Iterable, names);
                ScopeDirectiveFactsCollector.CollectExpressionBindings(comprehension, names);
                return;
            case IdentifierExpressionSyntax identifier:
                names.Add(identifier.Name);
                break;
            case AssignmentExpressionSyntax assignment:
                names.Add(assignment.Name);
                break;
        }

        foreach (var child in ExpressionSyntaxTraversal.EnumerateChildren(expression))
        {
            CollectSeenNames(child, names);
        }
    }

}
