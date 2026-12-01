namespace Lokad.Lython.Frontend;

internal static partial class StaticAbstractInterpreter
{
    public static void Analyze(StaticAnalysisContext context)
    {
        AnalyzeStatements(context.Script.Statements, context.DiagnosticList, new AbstractState(context));
    }

    private static void AnalyzeStatements(
        IReadOnlyList<StatementSyntax> statements,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        foreach (var statement in statements)
        {
            if (statement is DeleteStatementSyntax deletion)
            {
                StatementSyntaxTraversal.VisitDeletionTargets(deletion.Target, (diagnostics, bindings),
                    static (state, target) =>
                    {
                        if (target is IdentifierExpressionSyntax name)
                            state.bindings.DeleteBinding(name.Name);
                        else
                            AnalyzeExpression(target, state.diagnostics, state.bindings);
                    });
                StaticBindingEngine.CompleteOrderedDeletion(deletion, bindings);
                continue;
            }

            AnalyzeStatement(statement, diagnostics, bindings);
            StaticBindingEngine.UpdateBindings(statement, bindings);
        }
    }

    private static void AnalyzeAssignmentTarget(
        AssignmentTargetSyntax target,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings,
        bool bindUnknownNames = false)
    {
        switch (target)
        {
            case NameAssignmentTargetSyntax name:
                if (bindUnknownNames) bindings.BindUnknown(name.Name);
                break;
            case UnpackingAssignmentTargetGroupSyntax unpacking:
                foreach (var child in unpacking.Targets) AnalyzeAssignmentTarget(child, diagnostics, bindings, bindUnknownNames);
                break;
            case SubscriptAssignmentTargetSyntax subscript:
                AnalyzeExpression(subscript.Target, diagnostics, bindings);
                AnalyzeExpression(subscript.Index, diagnostics, bindings);
                break;
            case SliceAssignmentTargetSyntax slice:
                AnalyzeExpression(slice.Target, diagnostics, bindings);
                AnalyzeExpressionIfPresent(slice.Start, diagnostics, bindings);
                AnalyzeExpressionIfPresent(slice.End, diagnostics, bindings);
                AnalyzeExpressionIfPresent(slice.Step, diagnostics, bindings);
                break;
            case MemberAssignmentTargetSyntax member:
                AnalyzeExpression(member.Target, diagnostics, bindings);
                break;
        }
    }

    private static void AnalyzeExpressionIfPresent(
        ExpressionSyntax? expression,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (expression is not null)
        {
            AnalyzeExpression(expression, diagnostics, bindings);
        }
    }
}
