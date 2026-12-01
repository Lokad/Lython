using Lokad.Lython.Runtime;
using static Lokad.Lython.Frontend.StaticKnownCallArgumentChecks;

namespace Lokad.Lython.Frontend;

internal static class StaticArgparseContractFamily
{
    public static bool AnalyzeKnownCallArgumentTypes(
        string targetName,
        CallExpressionSyntax call,
        ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (string.Equals(targetName, LythonKnownCallableSignatures.Argparse.ArgumentParser.Name, StringComparison.Ordinal))
        {
            var direct = call.Target is MemberExpressionSyntax
            {
                Target: IdentifierExpressionSyntax { Name: "argparse" }, MemberName: "ArgumentParser"
            };
            var emitted = AnalyzeParserText(0, "prog");
            emitted |= AnalyzeParserText(1, "usage");
            emitted |= AnalyzeParserText(2, "description");
            emitted |= AnalyzeParserText(3, "epilog");
            return emitted;

            bool AnalyzeParserText(int position, string keyword)
            {
                if (!TryGetArgument(arguments, position, keyword, bindings, out var expression, out var value) ||
                    IsUnknown(value) || value.IsStringLike || value.Kind == AbstractValueKind.None)
                    return false;

                // Preserve the established direct-literal diagnostic once per argument.
                if (direct && value.IsLiteralLike)
                    AddDiagnostic(diagnostics, "LA3088", $"argparse.ArgumentParser(..., {keyword}=...) expects {keyword} to be a string or None when it is statically known.", expression.Span);
                else
                    AddDiagnostic(diagnostics, "LA3158", $"argparse.ArgumentParser(..., {keyword}=...) expects a string or None.", DiagnosticSpan(expression, value));
                return true;
            }
        }

        if (string.Equals(targetName, LythonKnownCallableSignatures.Argparse.FileType.Name, StringComparison.Ordinal))
        {
            var emitted = false;
            emitted |= AnalyzeStringArgument(arguments, 0, "mode", "argparse.FileType(..., mode=...) expects a string.", diagnostics, bindings);
            emitted |= AnalyzeIntegerOrNoneArgument(arguments, 1, "bufsize", "argparse.FileType(..., bufsize=...) expects an integer or None.", diagnostics, bindings);
            emitted |= AnalyzeStringOrNoneArgument(arguments, 2, "encoding", "argparse.FileType(..., encoding=...) expects a string or None.", diagnostics, bindings);
            emitted |= AnalyzeStringOrNoneArgument(arguments, 3, "errors", "argparse.FileType(..., errors=...) expects a string or None.", diagnostics, bindings);
            emitted |= AnalyzeTextEncoding(arguments, 2, "encoding", "argparse.FileType only supports encoding='utf-8', 'utf-8-sig', 'latin-1', 'ascii', 'cp1252', 'utf-16', 'utf-16-le', or 'utf-16-be'.", diagnostics, bindings);
            emitted |= StaticContractChecks.AnalyzeSupportedTextErrorArgument(arguments, 3, "errors", "LA3151", "argparse.FileType only supports text error handlers 'strict', 'ignore', 'replace', and 'backslashreplace'.", diagnostics, bindings);
            return emitted;
        }

        return false;
    }

    public static bool TryAnalyze(
        CallExpressionSyntax call,
        ConcreteCallArguments arguments,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (call.Target is not MemberExpressionSyntax { MemberName: var memberName })
        {
            return false;
        }

        switch (memberName)
        {
            case "add_argument":
                AnalyzeArgparseAddArgumentCall(arguments, diagnostics, bindings);
                return true;
            case "add_mutually_exclusive_group":
                return true;
            case "parse_args":
                AnalyzeArgparseParseArgsCall(arguments, diagnostics, bindings);
                return true;
            case "parse_known_args":
                AnalyzeArgparseParseArgsCall(arguments, diagnostics, bindings);
                return true;
            default:
                return false;
        }
    }

    private static void AnalyzeArgparseAddArgumentCall(ConcreteCallArguments arguments, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        if (arguments.PositionalCount == 0)
        {
            return;
        }

        for (var i = 0; i < arguments.PositionalCount; i++)
        {
            var optionName = arguments.GetPositional(i);
            if (!StaticAbstractValueResolver.TryResolveKnownString(optionName, bindings, out var optionText))
            {
                if (StaticAbstractFacts.IsDefinitelyKnownLiteral(optionName, bindings))
                {
                    AddDiagnostic(diagnostics, "LA3055", "argparse.ArgumentParser.add_argument(...) expects option names to be strings.", optionName.Span);
                }

                continue;
            }

            if (string.IsNullOrWhiteSpace(optionText))
            {
                AddDiagnostic(diagnostics, "LA3056", "argparse.ArgumentParser.add_argument(...) expects a valid option name.", optionName.Span);
            }
        }

        StaticContractChecks.AnalyzeKnownStringKeywordArgument(
            arguments,
            "dest",
            "LA3057",
            "argparse.ArgumentParser.add_argument(..., dest=...) expects a string.",
            diagnostics,
            bindings);

        if (arguments.Keywords.TryGetValue("action", out var actionExpression))
        {
            if (actionExpression is not NoneLiteralExpressionSyntax &&
                !StaticAbstractValueResolver.TryResolveKnownString(actionExpression, bindings, out _))
            {
                if (StaticAbstractFacts.IsDefinitelyKnownLiteral(actionExpression, bindings))
                {
                    AddDiagnostic(diagnostics, "LA3058", "argparse.ArgumentParser.add_argument(..., action=...) expects a string.", actionExpression.Span);
                }
            }
            else if (actionExpression is not NoneLiteralExpressionSyntax &&
                     StaticAbstractValueResolver.TryResolveKnownString(actionExpression, bindings, out var actionText) &&
                     actionText is not ("store" or "store_true" or "store_false" or "append" or "store_const" or "count" or "version"))
            {
                AddDiagnostic(diagnostics, "LA3051", "argparse.ArgumentParser.add_argument(..., action=...) only supports 'store', 'store_true', 'store_false', 'append', 'store_const', 'count', or 'version'.", actionExpression.Span);
            }
        }

        StaticContractChecks.AnalyzeCallableOrNoneKeywordArgument(
            arguments,
            "type",
            "LA3050",
            "argparse.ArgumentParser.add_argument(..., type=...) expects a callable or None.",
            diagnostics,
            bindings);
        if (arguments.Keywords.TryGetValue("nargs", out var nargsExpression))
        {
            if (nargsExpression is not NoneLiteralExpressionSyntax &&
                !StaticAbstractValueResolver.TryResolveKnownString(nargsExpression, bindings, out _) &&
                !IsKnownPositiveInteger(nargsExpression, bindings))
            {
                if (StaticAbstractFacts.IsDefinitelyKnownLiteral(nargsExpression, bindings))
                {
                    AddDiagnostic(diagnostics, "LA3052", "argparse.ArgumentParser.add_argument(..., nargs=...) expects '?', '*', '+', or a positive integer.", nargsExpression.Span);
                }
            }
            else if (nargsExpression is not NoneLiteralExpressionSyntax &&
                     StaticAbstractValueResolver.TryResolveKnownString(nargsExpression, bindings, out var nargsText) &&
                     !IsSupportedNargsText(nargsText))
            {
                AddDiagnostic(diagnostics, "LA3052", "argparse.ArgumentParser.add_argument(..., nargs=...) expects '?', '*', '+', or a positive integer.", nargsExpression.Span);
            }
        }

        StaticContractChecks.AnalyzeKnownStringOrNoneKeywordArgument(
            arguments,
            "help",
            "LA3059",
            "argparse.ArgumentParser.add_argument(..., help=...) expects a string.",
            diagnostics,
            bindings);

        if (arguments.Keywords.TryGetValue("choices", out var choicesExpression) &&
            StaticAbstractValueResolver.ResolveOrUnknown(choicesExpression, bindings).Kind != AbstractValueKind.None &&
            StaticAbstractFacts.IsDefinitelyKnownNonIterableLiteral(choicesExpression, bindings))
        {
            AddDiagnostic(diagnostics, "LA3031", "Object is not iterable.", choicesExpression.Span);
        }
    }

    private static void AnalyzeArgparseParseArgsCall(ConcreteCallArguments arguments, List<LythonDiagnostic> diagnostics, AbstractState bindings)
    {
        if (!TryGetArgument(arguments, 0, "args", bindings, out var argsExpression, out var args) ||
            args.Kind == AbstractValueKind.None)
        {
            return;
        }

        if (args.Kind == AbstractValueKind.String)
        {
            AddDiagnostic(diagnostics, "LA3064", "argparse.ArgumentParser.parse_args(args) expects an iterable of strings, not a single string.", argsExpression.Span);
            return;
        }

        if (StaticAbstractValueResolver.TryGetKnownSequenceItems(args, out var sequenceItems))
        {
            StaticContractChecks.AnalyzeIterableOfStringsLiteral(sequenceItems, "LA3065", "argparse.ArgumentParser.parse_args(args) expects an iterable of strings.", diagnostics);
            return;
        }

        if (StaticAbstractValueResolver.IsDefinitelyKnownNonIterableLiteral(args))
        {
            AddDiagnostic(diagnostics, "LA3065", "argparse.ArgumentParser.parse_args(args) expects an iterable of strings.", argsExpression.Span);
        }
    }



    private static bool IsSupportedNargsText(string text)
        => text is "?" or "*" or "+" ||
           (int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count) && count > 0);

    private static bool IsKnownPositiveInteger(ExpressionSyntax expression, AbstractState bindings)
    {
        if (!StaticAbstractValueResolver.TryResolve(expression, bindings, out var value) ||
            !StaticAbstractFacts.IsIntegerLike(value))
        {
            return false;
        }

        return value.Kind != AbstractValueKind.Integer ||
               !value.TryGetInt32(out var literal, allowSeparators: false) ||
               literal > 0;
    }

    private static bool AnalyzeTextEncoding(
        ConcreteCallArguments arguments,
        int position,
        string keyword,
        string message,
        List<LythonDiagnostic> diagnostics,
        AbstractState bindings)
    {
        if (!arguments.TryGetValue(position, keyword, out var expression) ||
            expression is NoneLiteralExpressionSyntax ||
            !StaticAbstractValueResolver.TryResolveKnownString(expression, bindings, out var text) ||
            StaticTextContractFacts.IsSupportedEncodingName(text))
        {
            return false;
        }

        StaticDiagnosticSink.AddError(diagnostics, "LA3151", message, expression.Span);
        return true;
    }

}
