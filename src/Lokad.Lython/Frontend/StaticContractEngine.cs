using Lokad.Lython.Runtime;
using static Lokad.Lython.Frontend.StaticKnownCallArgumentChecks;

namespace Lokad.Lython.Frontend;

internal static class StaticContractEngine
{
    private delegate bool StaticCallMatcher(CallExpressionSyntax call);

    private delegate void StaticCallAnalyzer(
        CallExpressionSyntax call,
        ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings);

    private sealed record StaticCallContract(StaticCallMatcher Matches, StaticCallAnalyzer Analyze);

    private static readonly StaticCallContract[] RegisteredCallContracts =
    [
        new(IsDefaultDictCall, AnalyzeDefaultDictCall),
        new(IsArgumentParserConstructorCall, AnalyzeArgumentParserConstructorCall),
        new(IsSysStreamWriteCall, AnalyzeSysStreamWriteCall),
    ];

    public static bool TryAnalyzeCall(
        CallExpressionSyntax call,
        string? builtinName,
        ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (builtinName == "input")
        {
            StaticContractChecks.AnalyzeKnownStringArgument(arguments, 0, "prompt", "LA3086",
                "input([prompt]) expects zero or one string argument.", diagnostics, bindings);
            return true;
        }

        if (TryAnalyzeRegisteredCall(call, arguments, diagnostics, bindings)) return true;

        if (StaticTextIoContractFamily.TryAnalyze(call, builtinName, arguments, diagnostics, bindings))
        {
            return true;
        }

        if (StaticCollectionContractFamily.TryAnalyze(call, builtinName, arguments, diagnostics, bindings))
        {
            return true;
        }

        if (StaticStringContractFamily.TryAnalyze(call, arguments, diagnostics, bindings))
        {
            return true;
        }

        if (StaticArgparseContractFamily.TryAnalyze(call, arguments, diagnostics, bindings))
        {
            return true;
        }

        if (StaticDataclassContractFamily.TryAnalyze(call, arguments, diagnostics, bindings))
        {
            return true;
        }

        if (StaticDataModuleContractFamily.TryAnalyze(call, arguments, diagnostics, bindings))
        {
            return true;
        }

        return false;
    }

    private static bool TryAnalyzeRegisteredCall(
        CallExpressionSyntax call,
        ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        foreach (var contract in RegisteredCallContracts)
        {
            if (contract.Matches(call))
            {
                contract.Analyze(call, arguments, diagnostics, bindings);
                return true;
            }
        }

        return false;
    }

    public static bool TryResolveMemberValue(MemberExpressionSyntax member, AbstractState bindings, out AbstractValue value)
    {
        if (StaticAbstractValueResolver.TryResolve(member.Target, bindings, out var receiverValue) &&
            (TryResolveModuleMemberValue(receiverValue, member.MemberName, member.Span, out value) ||
             StaticContracts.TryGetMemberValue(receiverValue, member.MemberName, member.Span, out value)))
        {
            return true;
        }

        value = default;
        return false;
    }

    public static bool TryResolveCallReturn(CallExpressionSyntax call, AbstractState bindings, out AbstractValue value)
    {
        if (TryResolveKnownCallReturn(call, bindings, out value))
        {
            return true;
        }

        if (call.Target is not MemberExpressionSyntax { Target: var target, MemberName: var memberName } ||
            !StaticAbstractValueResolver.TryResolve(target, bindings, out var receiver))
        {
            value = default;
            return false;
        }

        switch (receiver.Kind)
        {
            case AbstractValueKind.RegexPattern or AbstractValueKind.RegexMatch
                when StaticRegexReturnResolver.TryResolveMemberCallReturn(call, receiver, memberName, bindings, out value):
            case AbstractValueKind.Dict
                when TryResolveDictionaryMemberCallReturn(call, receiver, memberName, bindings, out value):
                return true;
        }

        if (StaticContracts.TryGetMemberReturn(receiver, memberName, call.Span, bindings.AnalysisContext, out value))
        {
            if (StaticCallArguments.TryGetConcreteArguments(call, bindings, out var arguments) &&
                StaticContracts.TryGetCallableContract(receiver, memberName, out var contract) &&
                !contract.AcceptsArgumentShape(arguments))
            {
                value = default;
                return false;
            }

            return true;
        }

        value = default;
        return false;
    }

    public static bool AnalyzeKnownCallContract(
        CallExpressionSyntax call,
        AbstractValue targetValue,
        ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (targetValue.Kind != AbstractValueKind.KnownCallable)
            return false;
        var targetName = targetValue.RequireText();
        if (!StaticContracts.TryGetKnownCallContract(targetName, out var contract))
        {
            return false;
        }

        if (!contract.TryGetArgumentShapeFailure(arguments, out _, out var offendingExpression))
        {
            _ = AnalyzeKnownCallSemanticContract(targetName, call, arguments, diagnostics, bindings);
            return false;
        }

        StaticDiagnosticSink.AddError(
            diagnostics,
            contract.DiagnosticCode,
            contract.Message,
            offendingExpression?.Span ?? call.Span);
        return true;
    }

    public static bool AnalyzeCallableContract(
        CallExpressionSyntax call,
        ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (call.Target is not MemberExpressionSyntax member ||
            !StaticAbstractValueResolver.TryResolve(member.Target, bindings, out var receiver) ||
            !StaticContracts.TryGetCallableContract(receiver, member.MemberName, out var contract))
        {
            return false;
        }

        if (!contract.TryGetArgumentShapeFailure(arguments, out _, out var offendingExpression))
        {
            return StaticRegexArgumentContracts.AnalyzeCallableSemanticContract(
                arguments,
                diagnostics,
                bindings,
                receiver,
                member.MemberName);
        }

        StaticDiagnosticSink.AddError(
            diagnostics,
            contract.DiagnosticCode,
            contract.Message,
            offendingExpression?.Span ?? call.Span);
        return true;
    }

    private static bool TryResolveModuleMemberValue(AbstractValue receiverValue, string memberName, LythonSourceSpan span, out AbstractValue value)
    {
        if (receiverValue.Kind == AbstractValueKind.Module)
        {
            return StaticContracts.TryGetModuleMemberValue(receiverValue.RequireText(), memberName, span, out value);
        }

        value = default;
        return false;
    }

    private static bool TryResolveKnownCallReturn(CallExpressionSyntax call, AbstractState bindings, out AbstractValue value)
    {
        if (!TryResolveKnownCallableTarget(call.Target, bindings, out var targetName) ||
            !StaticCallArguments.TryGetConcreteArguments(call, bindings, out var arguments) ||
            !StaticContracts.TryGetKnownCallContract(targetName, out var contract) ||
            !contract.AcceptsArgumentShape(arguments))
        {
            value = default;
            return false;
        }

        switch (StaticContracts.KnownCallModule(targetName))
        {
            case "dataclasses" when StaticDataclassContractFamily.TryResolveKnownCallReturn(targetName, arguments, bindings, call.Span, out value):
            case "re" when StaticRegexReturnResolver.TryResolveKnownCallReturn(targetName, arguments, bindings, call.Span, out value):
            case "typing" when StaticTypingContractFamily.TryResolveKnownCallReturn(targetName, arguments, bindings, call.Span, out value):
                return true;
            default:
                return StaticContracts.TryGetKnownCallReturn(contract, call.Span, out value);
        }
    }

    public static bool TryResolveKnownCallableTarget(ExpressionSyntax target, AbstractState bindings, out string targetName)
    {
        if (StaticAbstractValueResolver.TryResolve(target, bindings, out var value) &&
            value.Kind == AbstractValueKind.KnownCallable)
        {
            targetName = value.RequireText();
            return true;
        }

        targetName = string.Empty;
        return false;
    }

    private static bool AnalyzeKnownCallSemanticContract(
        string targetName,
        CallExpressionSyntax call,
        ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
        => StaticContracts.KnownCallModule(targetName) switch
        {
            "dataclasses" => StaticDataclassContractFamily.AnalyzeKnownCallSemanticContract(targetName, call, arguments, diagnostics, bindings),
            "json" => StaticDataModuleContractFamily.AnalyzeJsonKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "csv" => StaticDataModuleContractFamily.AnalyzeCsvKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "copy" => StaticDataModuleContractFamily.AnalyzeCopyKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "functools" when call.Target is MemberExpressionSyntax { Target: IdentifierExpressionSyntax { Name: "functools" } }
                => AnalyzeFunctoolsArgumentTypes(targetName, arguments, diagnostics, bindings),
            "random" => StaticDataModuleContractFamily.AnalyzeRandomKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "difflib" => StaticDataModuleContractFamily.AnalyzeDifflibKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "pkgutil" => StaticDataModuleContractFamily.AnalyzePkgutilKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "re" => StaticRegexArgumentContracts.AnalyzeKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "argparse" => StaticArgparseContractFamily.AnalyzeKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "subprocess" => StaticProcessContractFamily.AnalyzeKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "pathlib" => StaticFilesystemContractFamily.AnalyzePathlibKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "os" => StaticFilesystemContractFamily.AnalyzeOsKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "shutil" => StaticFilesystemContractFamily.AnalyzeShutilKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "glob" => StaticFilesystemContractFamily.AnalyzeGlobKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "fnmatch" => StaticFilesystemContractFamily.AnalyzeFnmatchKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "math" => StaticMathContractFamily.AnalyzeKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            "statistics" => StaticStatisticsContractFamily.AnalyzeKnownCallArgumentTypes(targetName, arguments, diagnostics, bindings),
            _ => false,
        };

    private static bool TryResolveDictionaryMemberCallReturn(CallExpressionSyntax call, AbstractValue receiver,
        string memberName, AbstractState bindings, out AbstractValue value)
    {
        if (memberName is not ("get" or "pop" or "setdefault") ||
            !StaticCallArguments.TryGetConcreteArguments(call, bindings, out var arguments) ||
            !StaticContracts.TryGetCallableContract(receiver, memberName, out var contract) ||
            !contract.AcceptsArgumentShape(arguments) ||
            !arguments.TryGetValue(0, "key", out var keyExpression))
        {
            value = default;
            return false;
        }

        var pairs = receiver.RequireDictionaryItems();
        var fallback = TryGetDictionaryFallbackValue(memberName, arguments, bindings, call.Span, out var fallbackValue)
            ? fallbackValue
            : AbstractValue.Unknown(call.Span);

        if (arguments.TryResolveValue(0, "key", bindings, out var key))
        {
            foreach (var pair in pairs)
            {
                if (AbstractValue.LiteralValuesEqual(pair.Key, key))
                {
                    value = pair.Value.WithSpan(call.Span);
                    return true;
                }
            }

            if (memberName is "get" or "setdefault")
            {
                value = fallback.WithSpan(call.Span);
                return true;
            }

            value = default;
            return false;
        }

        if (memberName == "pop")
        {
            value = pairs.Count == 0 ? default : JoinDictValues(pairs, call.Span);
            return pairs.Count != 0;
        }

        value = pairs.Count == 0
            ? fallback.WithSpan(call.Span)
            : AbstractValue.Join(JoinDictValues(pairs, call.Span), fallback, call.Span);
        return true;
    }

    private static bool TryGetDictionaryFallbackValue(
        string memberName,
        ConcreteCallArguments arguments,
        AbstractState bindings,
        LythonSourceSpan span,
        out AbstractValue fallback)
    {
        if (memberName == "pop")
        {
            fallback = default;
            return false;
        }

        fallback = arguments.TryGetValue(1, "default", out _)
            ? arguments.TryResolveValue(1, "default", bindings, out var defaultValue) ? defaultValue : AbstractValue.Unknown(span)
            : AbstractValue.None(span);
        return true;
    }

    private static AbstractValue JoinDictValues(IReadOnlyList<KeyValuePair<AbstractValue, AbstractValue>> pairs, LythonSourceSpan span)
    {
        var result = AbstractValue.Never(span);
        foreach (var pair in pairs)
        {
            result = AbstractValue.Join(result, pair.Value, span);
        }

        return result.Kind == AbstractValueKind.Never ? AbstractValue.Unknown(span) : result;
    }

    private static bool IsDefaultDictCall(CallExpressionSyntax call)
        => call.Target is IdentifierExpressionSyntax { Name: "defaultdict" } or
            MemberExpressionSyntax { Target: IdentifierExpressionSyntax { Name: "collections" }, MemberName: "defaultdict" };

    private static bool IsArgumentParserConstructorCall(CallExpressionSyntax call)
        => call.Target is MemberExpressionSyntax
        {
            Target: IdentifierExpressionSyntax { Name: "argparse" },
            MemberName: "ArgumentParser"
        };

    private static bool IsSysStreamWriteCall(CallExpressionSyntax call)
        => call.Target is MemberExpressionSyntax
        {
            Target: MemberExpressionSyntax
            {
                Target: IdentifierExpressionSyntax { Name: "sys" },
                MemberName: "stdout" or "stderr"
            },
            MemberName: "write"
        };

    private static void AnalyzeDefaultDictCall(CallExpressionSyntax call, ConcreteCallArguments arguments, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        StaticContractChecks.AnalyzeCallableOrNoneArgument(arguments, 0, "default_factory", "LA3048", "defaultdict default_factory must be callable or None.", diagnostics, bindings);
    }

    private static void AnalyzeArgumentParserConstructorCall(CallExpressionSyntax call, ConcreteCallArguments arguments, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        StaticContractChecks.AnalyzeKnownStringOrNoneArgument(arguments, 0, "prog", "LA3088", "argparse.ArgumentParser(..., prog=...) expects prog to be a string or None when it is statically known.", diagnostics, bindings);
        StaticContractChecks.AnalyzeKnownStringOrNoneArgument(arguments, 1, "usage", "LA3088", "argparse.ArgumentParser(..., usage=...) expects usage to be a string or None when it is statically known.", diagnostics, bindings);
        StaticContractChecks.AnalyzeKnownStringOrNoneArgument(arguments, 2, "description", "LA3088", "argparse.ArgumentParser(..., description=...) expects description to be a string or None when it is statically known.", diagnostics, bindings);
        StaticContractChecks.AnalyzeKnownStringOrNoneArgument(arguments, 3, "epilog", "LA3088", "argparse.ArgumentParser(..., epilog=...) expects epilog to be a string or None when it is statically known.", diagnostics, bindings);
    }

    private static bool AnalyzeFunctoolsArgumentTypes(string targetName, ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        var startingCount = diagnostics.Count;
        switch (targetName)
        {
            case "functools.partial":
                AnalyzeCallable("func", "functools.partial(func, ...) expects the first argument to be callable.");
                break;
            case "functools.partialmethod":
                AnalyzeCallable("func", "functools.partialmethod(func, ...) expects the first argument to be callable.");
                break;
            case "functools.cmp_to_key":
                AnalyzeCallable("mycmp", "functools.cmp_to_key(mycmp) expects one callable argument.");
                break;
            case "functools.cache":
                AnalyzeCallable("user_function", "functools.cache(user_function) expects one callable argument.");
                break;
            case "functools.cached_property":
                AnalyzeCallable("func", "functools.cached_property(func) expects one callable argument.");
                break;
            case "functools.singledispatch":
                AnalyzeCallable("func", "functools.singledispatch(func) expects one callable argument.");
                break;
            case "functools.singledispatchmethod":
                AnalyzeCallable("func", "functools.singledispatchmethod(func) expects one callable argument.");
                break;
            case "functools.lru_cache":
                if (TryGetArgument(arguments, 0, "maxsize", bindings, out var expression, out var maxSizeValue) &&
                    StaticAbstractFacts.IsDefinitelyNonCallable(maxSizeValue))
                {
                    AnalyzeKnownArgumentValue(expression, maxSizeValue, "functools.lru_cache(maxsize=...) expects an integer or None.", diagnostics,
                        static value => value.Kind == AbstractValueKind.None || StaticAbstractFacts.IsIntegerLike(value));
                }

                AnalyzeBooleanArgument(arguments, 1, "typed", "functools.lru_cache(..., typed=...) expects a bool.", diagnostics, bindings);
                break;
            case "functools.recursive_repr":
                StaticContractChecks.AnalyzeKnownStringArgument(arguments, 0, "fillvalue", "LA3085", "functools.recursive_repr(fillvalue=...) expects a string fill value.", diagnostics, bindings);
                break;
            case "functools.update_wrapper":
                if (arguments.TryResolveValue(0, "wrapper", bindings, out var wrapperExpression, out var wrapper) && wrapper.IsLiteralLike)
                    AddDiagnostic(diagnostics, "LA3106", "functools.update_wrapper(wrapper, wrapped) expects a mutable callable wrapper and a wrapped object.", wrapperExpression.Span);
                break;
        }

        return diagnostics.Count != startingCount;

        void AnalyzeCallable(string keyword, string message)
        {
            if (arguments.TryResolveValue(0, keyword, bindings, out var expression, out var value) &&
                expression is not NoneLiteralExpressionSyntax && value.IsLiteralLike)
                AddDiagnostic(diagnostics, "LA3085", message, expression.Span);
        }
    }

    private static void AnalyzeSysStreamWriteCall(CallExpressionSyntax call, ConcreteCallArguments arguments, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        StaticContractChecks.AnalyzeTextBoundaryStringArgument(arguments, 0, "text", "LA3046", "Text-only host APIs do not accept bytes; Lython host boundaries are UTF-8 text-shaped only.", diagnostics, bindings);
    }

}
