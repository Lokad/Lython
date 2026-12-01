namespace Lokad.Lython.Frontend;

internal static class StaticAnalyzer
{
    internal static IReadOnlyList<LythonDiagnostic> Analyze(StaticAnalysisContext context, bool hasScopeDirectives = true)
    {
        if (hasScopeDirectives)
        {
            context.CheckExecution();
            StaticScopeDirectiveDiagnostics.Analyze(context);
        }
        context.CheckExecution();
        StaticAbstractInterpreter.Analyze(context);
        context.CheckExecution();
        StaticNameBindingDiagnostics.Analyze(context);
        context.CheckExecution();
        return context.Diagnostics;
    }
}
