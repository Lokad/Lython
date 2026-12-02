
namespace Lokad.Lython.Frontend;

internal static class LythonFrontend
{
    public static FrontendResult Compile(string source, Runtime.MemoryGovernor? governor = null, ILythonRegexProvider? regexProvider = null,
        CancellationToken cancellationToken = default, CompiledRegexPrograms? regexPrograms = null)
    {
        governor?.ThrowIfAdmissionFailed();
        PythonTokenization.CheckCancellation(cancellationToken, 0);
        source = NormalizeSourceText(source, out var nullOffset);
        PythonTokenization.CheckCancellation(cancellationToken, 0);
        if (nullOffset >= 0)
        {
            var line = 1;
            var lineStart = 0;
            for (var i = 0; i < nullOffset; i++)
            {
                PythonTokenization.CheckCancellation(cancellationToken, i);
                if (source[i] != '\n') continue;
                line++;
                lineStart = i + 1;
            }
            return new FrontendResult(null, [new LythonDiagnostic("LA0001",
                "Source code string cannot contain null bytes.", LythonDiagnosticSeverity.Error,
                new LythonSourceSpan(nullOffset, 1, line, nullOffset - lineStart + 1))]);
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            return new FrontendResult(new ScriptSyntax(Array.Empty<StatementSyntax>()), Array.Empty<LythonDiagnostic>());
        }

        var tokens = PythonTokenization.Read(source, cancellationToken, module: true);
        if (tokens.LexicalDiagnostic is { } lexicalDiagnostic)
        {
            return new FrontendResult(null, [lexicalDiagnostic]);
        }

        if (tokens.HasInvalidTokens)
        {
            var invalid = tokens.Tokens.First(t => t.Token == Token.Error);
            return new FrontendResult(
                null,
                [CreateLexicalDiagnostic(source, tokens, invalid.Start, invalid.Length)]);
        }

        var parsed = new Parser(tokens, governor, cancellationToken).Parse();
        governor?.ThrowIfAdmissionFailed();
        PythonTokenization.CheckCancellation(cancellationToken, 0);
        if (parsed.Script is null)
        {
            return parsed;
        }

        var syntaxDiagnostics = SyntaxValidityDiagnostics.Analyze(parsed.Script, out var hasScopeDirectives, out var postponedAnnotations,
            out var statementFacts, out var annotationChecks, out var importsRegex, cancellationToken);
        governor?.ThrowIfAdmissionFailed();
        PythonTokenization.CheckCancellation(cancellationToken, 0);
        if (syntaxDiagnostics.Count > 0)
        {
            return new FrontendResult(null, syntaxDiagnostics);
        }

        // Parsing/name rewriting is finished. Prepare the immutable lexical facts
        // once for analysis, lowering and the remaining runtime scope consumers.
        LexicalScopePreparation.Prepare(parsed.Script, source, postponedAnnotations, statementFacts, governor, cancellationToken);
        PythonTokenization.CheckCancellation(cancellationToken, 0);

        using var analysis = new StaticAnalysisContext(parsed.Script, regexProvider, governor, cancellationToken, regexPrograms, statementFacts);
        try
        {
            AnnotationDiagnostics.Analyze(parsed.Script, annotationChecks, importsRegex, analysis);
            var diagnostics = StaticAnalyzer.Analyze(analysis, hasScopeDirectives).ToArray();
            governor?.ThrowIfAdmissionFailed();
            PythonTokenization.CheckCancellation(cancellationToken, 0);
            return new FrontendResult(parsed.Script, diagnostics);
        }
        catch (Runtime.LythonRuntimeException error) when (error.Attribution?.Reason == LythonFailureReason.HostCapabilityUnavailable)
        {
            return new FrontendResult(null, [new LythonDiagnostic("LA2010", error.Message,
                LythonDiagnosticSeverity.Error, error.Span)]);
        }
    }

    private static string NormalizeSourceText(string source, out int nullOffset)
    {
        if (source.Length > 0 && source[0] == '\uFEFF')
        {
            source = source[1..];
        }

        nullOffset = source.AsSpan().IndexOfAny('\r', '\0');
        if (nullOffset >= 0 && source[nullOffset] == '\r')
        {
            source = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            // Text before the first CR is unchanged by normalization.
            nullOffset = source.IndexOf('\0', nullOffset);
        }
        return source;
    }

    private static LythonSourceSpan SpanOf(TokenizedSource tokens, int start, int length)
    {
        tokens.LineOfPosition(start, out var line, out var column);
        return new LythonSourceSpan(start, length, line, column);
    }

    private static LythonDiagnostic CreateLexicalDiagnostic(TokenizedSource tokens, string message, int start, int length)
    {
        return new LythonDiagnostic(
            Code: "LA0001",
            Message: message,
            Severity: LythonDiagnosticSeverity.Error,
            Span: SpanOf(tokens, start, Math.Max(length, 1)));
    }

    private static LythonDiagnostic CreateLexicalDiagnostic(string source, TokenizedSource tokens, int start, int length)
    {
        if (TryClassifyStringLexicalError(source, start, out var message, out var spanStart, out var spanLength))
        {
            return CreateLexicalDiagnostic(tokens, message, spanStart, spanLength);
        }

        var invalidCharacter = start >= 0 && start < source.Length
            ? FormatInvalidCharacter(source.AsSpan(start, length))
            : "end-of-script";

        return CreateLexicalDiagnostic(tokens, $"Invalid character '{invalidCharacter}'.", start, length);
    }

    private static bool TryClassifyStringLexicalError(
        string source,
        int start,
        out string message,
        out int spanStart,
        out int spanLength)
    {
        message = string.Empty;
        spanStart = start;
        spanLength = 1;

        var quoteStart = start;
        if (quoteStart < source.Length &&
            source[quoteStart] is 'r' or 'R' &&
            quoteStart + 1 < source.Length &&
            IsQuote(source[quoteStart + 1]))
        {
            quoteStart++;
        }

        if (quoteStart < 0 || quoteStart >= source.Length || !IsQuote(source[quoteStart]))
        {
            return false;
        }

        var quote = source[quoteStart];
        while (quoteStart > 0 &&
            quoteStart > start - 2 &&
            source[quoteStart - 1] == quote)
        {
            quoteStart--;
        }

        var isTriple = quoteStart + 2 < source.Length &&
            source[quoteStart + 1] == quote &&
            source[quoteStart + 2] == quote;
        var contentStart = quoteStart + (isTriple ? 3 : 1);

        spanStart = quoteStart;
        if (isTriple)
        {
            if (source.IndexOf(new string(quote, 3), contentStart, StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            message = "Unterminated triple-quoted string literal.";
            spanLength = Math.Max(source.Length - quoteStart, 3);
            return true;
        }

        var lineEnd = contentStart;
        while (lineEnd < source.Length && source[lineEnd] is not '\r' and not '\n')
        {
            lineEnd++;
        }

        for (var i = contentStart; i < lineEnd; i++)
        {
            if (source[i] == quote)
            {
                return false;
            }

            if (source[i] != '\\')
            {
                continue;
            }

            if (i + 1 >= lineEnd)
            {
                message = lineEnd >= source.Length
                    ? "Unfinished string escape at end of file."
                    : "Unfinished string escape at end of line.";
                spanStart = i;
                spanLength = 1;
                return true;
            }

            i++;
        }

        message = quote == '"'
            ? "Unterminated double-quoted string literal."
            : "Unterminated single-quoted string literal.";
        spanLength = Math.Max(lineEnd - quoteStart, 1);
        return true;
    }

    private static bool IsQuote(char c) => c is '"' or '\'';

    private static string FormatInvalidCharacter(ReadOnlySpan<char> character)
        => character switch
        {
            "\r" => "\\r",
            "\n" => "\\n",
            "\t" => "\\t",
            _ => character.ToString()
        };
}
