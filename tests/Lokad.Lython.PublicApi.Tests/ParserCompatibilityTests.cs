using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class ParserCompatibilityTests
{
    [Theory]
    [InlineData("f(x for x in [1], 2)")]
    [InlineData("f(x for x in [1],)")]
    [InlineData("f(2, x for x in [1])")]
    public void BareGeneratorMustBeTheOnlyCallArgument(string source)
    {
        using var compiled = new LythonEngine().Compile(source);
        Assert.False(compiled.IsValid);
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA1100" &&
            d.Message == "Generator expression must be parenthesized.");
    }

    [Fact]
    public async Task SoleBareAndExplicitlyGroupedGeneratorsRemainCallArguments()
    {
        using var compiled = new LythonEngine().Compile("""
            def collect(values, extra=0): return list(values), extra
            print(collect(x for x in [1]))
            print(collect((x for x in [1]), 2))
            print(collect((x for x in [1]),))
            """);
        Assert.True(compiled.IsValid);
        using var sync = compiled.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal("([1], 0)\n([1], 2)\n([1], 0)\n", sync.StandardOutput);
        using var asyncResult = await compiled.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(sync.StandardOutput, asyncResult.StandardOutput);
    }

    [Theory]
    [InlineData("def f(*, **options): pass", "Named parameters must follow bare '*'.")]
    [InlineData("f = lambda *, **options: 0", "Named parameters must follow bare '*'.")]
    [InlineData("def f(**options, extra): pass", "Parameters cannot follow a variadic keyword parameter.")]
    [InlineData("f = lambda **options, extra: 0", "Parameters cannot follow a variadic keyword parameter.")]
    public void VariadicParametersRejectInvalidOrder(string source, string message)
    {
        using var compiled = new LythonEngine().Compile(source);
        Assert.False(compiled.IsValid);
        Assert.Contains(compiled.Diagnostics, d => d.Message == message);
    }

    [Fact]
    public async Task VariadicParametersAcceptFinalKeywordCapture()
    {
        using var compiled = new LythonEngine().Compile("""
            def bind(*, required, **rest,):
                return required, rest["other"]

            compute = lambda *values, **extras: values[0] + extras["offset"]
            print(bind(required=2, other=3), compute(4, offset=5))
            """);
        Assert.True(compiled.IsValid);
        using var sync = compiled.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal("(2, 3) 9\n", sync.StandardOutput);
        using var asyncResult = await compiled.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(sync.StandardOutput, asyncResult.StandardOutput);
    }

    [Fact]
    public async Task AdjacentFormattedStrings_Concatenate()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            n = 2
            s = (f"a{n}"
                 f"b{n}")
            return s
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal("a2b2", sync.ReturnValue);
        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal("a2b2", asyncResult.ReturnValue);
    }

    [Fact]
    public async Task MixedPlainAndFormattedSegments_AssembleInOrder()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            n = 2
            return [("a" f"b{n}" "c"), (f"a{n}" "b" f"c{n}")]
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var expected = new List<object?> { "ab2c", "a2bc2" };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);
        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task RawPlainSegment_PreservesBackslashNextToFormatted()
    {
        var backslash = (char)92;
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """s = r"a""" + backslash + """
            n" f"{1}"
            return s
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var expected = "a" + backslash + "n1";
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);
        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task RawFormattedPrefixes_Concatenate()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            n = 2
            return [fr"x{n}y", rf"z{n}"]
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var expected = new List<object?> { "x2y", "z2" };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);
        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task EscapedBracesConversionsAndSpecs_SpanSegments()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            n = 2
            return [f"{{}}", f"{n!r}", f"{n:03d}", f"{{}}" f"{n!r}" f"{n:03d}"]
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var expected = new List<object?> { "{}", "2", "002", "{}2002" };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);
        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task AdjacentSegments_EvaluateOnceLeftToRight()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            calls = []
            def p(v):
                calls.append(v)
                return v
            return [f"{p(1)}" f"{p(2)}", calls]
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var expected = new List<object?> { "12", new List<object?> { new System.Numerics.BigInteger(1), new System.Numerics.BigInteger(2) } };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);
        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task EmptySegments_ConcatenateToEmpty()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            return "" f""
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal("", sync.ReturnValue);
        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal("", asyncResult.ReturnValue);
    }

    [Fact]
    public void MixedBytesAndText_StillRejected()
    {
        var cases = new List<string>
        {
            """
            return "a" b"b"
            """,
            """
            return f"a" b"b"
            """,
        };
        foreach (var source in cases)
        {
            var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);
            Assert.False(script.IsValid, source);
            Assert.Contains(script.Diagnostics, d => d.Code == "LA1007");
        }
    }

    [Fact]
    public void MalformedFieldAcrossSegments_StillRejected()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            return f"a{1" "b"
            """);
        Assert.False(script.IsValid);
        Assert.Contains(script.Diagnostics, d => d.Code == "LA1007");
    }

    [Fact]
    public void Run_NormalizesUtf8BomAndPhysicalSourceNewlines()
    {
        var source = "\uFEFFvalue = '''a\r\nb'''\r\nreturn chr(13) in value\r\n";

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(source, new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(FormatDiagnostic)));
        Assert.False(Assert.IsType<bool>(result.ReturnValue));
    }

    [Fact]
    public void Run_AcceptsPythonFloatAndDecimalSeparatorSpellings()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            "return [.5, 5., 1_000.5, 1.2_3, 1e1_0, 1_000, 00, 0_0]\n",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(FormatDiagnostic)));
        Assert.Equal(
            new object?[]
            {
                0.5,
                5.0,
                1000.5,
                1.23,
                1e10,
                new System.Numerics.BigInteger(1000),
                System.Numerics.BigInteger.Zero,
                System.Numerics.BigInteger.Zero
            },
            Assert.IsType<List<object?>>(result.ReturnValue));
    }

    [Fact]
    public void Run_AcceptsAndNormalizesPythonUnicodeIdentifiers()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            "café = 3\nK = café + 1\nreturn K\n",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(FormatDiagnostic)));
        Assert.Equal(new System.Numerics.BigInteger(4), result.ReturnValue);
    }

    [Fact]
    public async Task SupplementaryIdentifiersRetainBindingsAndAnnotationText()
    {
        using var compiled = new LythonEngine().Compile("""
            from __future__ import annotations

            def 𐐀(𝐱):
                return x

            class Box:
                𐐀 = 4

            box = Box()
            prefix𝟙 = 6

            def shown(value: space.𐐀) -> (lambda: (𐐀 := 7)):
                pass

            print(𐐀(box.𐐀), prefix1, f"{box.𐐀}")
            print(shown.__annotations__["value"], shown.__annotations__["return"])
            """);
        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(FormatDiagnostic)));
        using var sync = compiled.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal("4 6 4\nspace.𐐀 lambda: (𐐀 := 7)\n", sync.StandardOutput);
        using var asyncResult = await compiled.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(sync.StandardOutput, asyncResult.StandardOutput);
    }

    [Theory]
    [InlineData("𐐀 = 😀", 5, 1, 6, "😀")]
    [InlineData("𝟙prefix = 1", 0, 1, 1, "𝟙")]
    [InlineData("pass\n😀 = 2", 5, 2, 1, "😀")]
    [InlineData("value = $", 8, 1, 9, "$")]
    public void InvalidSymbolsReportTheWholeCharacter(string source, int position, int line, int column, string character)
    {
        using var compiled = new LythonEngine().Compile(source);
        Assert.False(compiled.IsValid);
        var error = Assert.Single(compiled.Diagnostics, d => d.Code == "LA0001");
        Assert.Equal(new LythonSourceSpan(position, character.Length, line, column), error.Span);
        Assert.Equal($"Invalid character '{character}'.", error.Message);
    }

    [Theory]
    [InlineData("print('a\0b')", 8, 1, 9)]
    [InlineData("# comment\0\nprint('executed')", 9, 1, 10)]
    [InlineData("pass\r\n#\0", 6, 2, 2)]
    [InlineData("pass\r#\0", 6, 2, 2)]
    public void RawNullCharactersAreRejectedThroughoutSource(string source, int position, int line, int column)
    {
        using var compiled = new LythonEngine().Compile(source);
        Assert.False(compiled.IsValid);
        var error = Assert.Single(compiled.Diagnostics, d => d.Code == "LA0001");
        Assert.Equal(new LythonSourceSpan(position, 1, line, column), error.Span);
        Assert.Equal("Source code string cannot contain null bytes.", error.Message);
    }

    [Fact]
    public void EscapedNullCharactersRemainValid()
    {
        using var result = new LythonEngine().Run("print(len('\\0'), ord('\\x00'))", new MockLythonHost());
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("1 0\n", result.StandardOutput);
    }

    [Fact]
    public void Run_DecodesPythonStringEscapesAndRetainsUnknownEscapes()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
return [
    "\u0061" == "a",
    "\U0001F600" == "😀",
    "\101" == "A",
    "\a\b\f\v" == chr(7) + chr(8) + chr(12) + chr(11),
    "\q" == "\\q",
]
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(FormatDiagnostic)));
        Assert.All(
            Assert.IsType<List<object?>>(result.ReturnValue),
            item => Assert.True(Assert.IsType<bool>(item)));
    }

    [Fact]
    public void Compile_RejectsNonAsciiBytesSourceAndRetainsBytesUnicodeEscapes()
    {
        var invalid = new LythonEngine(Utf8RegexProvider.Instance).Compile("return b\"é\"\n");
        var valid = new LythonEngine(Utf8RegexProvider.Instance).Run("return b\"\\u0061\" == b\"\\\\u0061\"\n", new MockLythonHost());

        Assert.False(invalid.IsValid);
        Assert.Contains(invalid.Diagnostics, d => d.Message.Contains("ASCII", StringComparison.Ordinal));
        Assert.True(valid.Success, valid.Failure?.Message);
        Assert.True(Assert.IsType<bool>(valid.ReturnValue));
    }

    [Theory]
    [InlineData("return 1__0\n")]
    [InlineData("return 1_\n")]
    [InlineData("return 01\n")]
    public void Compile_InvalidDecimalSeparatorsAndLeadingZerosAreStructuredSyntaxFailures(string source)
    {
        LythonCompiledScript? compiled = null;

        var exception = Record.Exception(() => compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source));

        Assert.Null(exception);
        Assert.NotNull(compiled);
        Assert.False(compiled.IsValid);
        Assert.NotEmpty(compiled.Diagnostics);
    }

    [Fact]
    public void Run_ParsesUnsignedPrefixedMagnitudesAcrossByteBoundaries()
    {
        var source = $"return [0b1_{new string('0', 320)}, 0o_{new string('7', 101)}, 0x_{new string('F', 80)}]";
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(source, new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(FormatDiagnostic)));
        var one = System.Numerics.BigInteger.One;
        Assert.Equal(
            new object?[] { one << 320, (one << 303) - one, (one << 320) - one },
            Assert.IsType<List<object?>>(result.ReturnValue));
    }

    [Fact]
    public void Compile_AcceptsOrdinarySoftKeywordContinuationAndPostfixShapes()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
match = "alpha"
case = "beta"
value = "a" + \
    "b"
items = [match, case]
line = items[0].upper().splitlines(True)[0]
""");

        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
        Assert.Empty(compiled.Diagnostics);
    }

    [Fact]
    public void Compile_AcceptsAnnotationRichOrdinaryPythonShapes()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
from __future__ import annotations

def helper(*parts, sep="|", suffix):
    typed: list[str] = ["x"]
    return sep.join(parts) + suffix + typed[0]

result = helper("a", "b", suffix="?")
""");

        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
        Assert.Empty(compiled.Diagnostics);
    }

    [Fact]
    public void Compile_AcceptsMixedStarredAndKeywordCallShapes()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
def helper(*parts, suffix):
    return suffix

result = helper(*["a", "b"], suffix="?")
""");

        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
        Assert.Empty(compiled.Diagnostics);
    }

    [Fact]
    public void Compile_AcceptsImplicitLineJoiningAcrossGroupedPythonSyntax()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
class Base:
    pass

class Child(
    Base,
):
    pass

def helper(
    first,
    second=[
        "b",
    ][
        0
    ],
    *,
    suffix="!",
):
    return first + second + suffix

rows = [
    (
        "a",
        "xx",
    ),
    (
        "b",
        "y",
    ),
]

items = [
    (
        name,
        len(value),
    )
    for name, value in rows
    if (
        len(value)
        > 0
    )
]

mapping = {
    "items": items,
    "unique": {
        "a",
        "b",
    },
}

result = helper(
    "a",
    suffix="?",
)

match [
    1,
    2,
]:
    case [
        first,
        *rest,
    ]:
        matched = first
    case _:
        matched = 0
""");

        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(FormatDiagnostic)));
        Assert.Empty(compiled.Diagnostics);
    }

    [Fact]
    public void Run_AcceptsContinuationIndentationThatClosesInsideCompoundHeaders()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
values = []
for table in ["A4",
              "A5",
              "A6"]:
    values.append(table)

if all([True,
        True]):
    values.append("if")

while any([False,
           False]):
    values.append("never")

return values
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(FormatDiagnostic)));
        Assert.Equal(new object?[] { "A4", "A5", "A6", "if" }, Assert.IsType<List<object?>>(result.ReturnValue));
    }

    [Fact]
    public void Compile_ContinuationIndentationDoesNotHideRealSuiteDedents()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
if all([True,
        True]):
    values = [1,
              2]
after = 3
""");

        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(FormatDiagnostic)));
        Assert.Empty(compiled.Diagnostics);
    }

    [Fact]
    public void Run_AcceptsUnparenthesizedTupleExpressionLists()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
events = []

def mark(value):
    events.append(value)
    return value

def choose(flag):
    return 10 if flag else 20, 30

a, b = mark(1), mark(2)
single = mark(3),
left = right = mark(4), mark(5)
mark(6), mark(7)
a, b

seen = []
for item in mark(8), mark(9):
    seen.append(item)

return a, b, single, left is right, events, seen, choose(True), choose(False)
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(FormatDiagnostic)));
        var returned = Assert.IsType<object?[]>(result.ReturnValue);
        Assert.Equal(new System.Numerics.BigInteger(1), returned[0]);
        Assert.Equal(new System.Numerics.BigInteger(2), returned[1]);
        Assert.Equal(new object?[] { new System.Numerics.BigInteger(3) }, Assert.IsType<object?[]>(returned[2]));
        Assert.True(Assert.IsType<bool>(returned[3]));
        Assert.Equal(Enumerable.Range(1, 9).Select(value => (object?)new System.Numerics.BigInteger(value)), Assert.IsType<List<object?>>(returned[4]));
        Assert.Equal(new object?[] { new System.Numerics.BigInteger(8), new System.Numerics.BigInteger(9) }, Assert.IsType<List<object?>>(returned[5]));
        Assert.Equal(new object?[] { new System.Numerics.BigInteger(10), new System.Numerics.BigInteger(30) }, Assert.IsType<object?[]>(returned[6]));
        Assert.Equal(new object?[] { new System.Numerics.BigInteger(20), new System.Numerics.BigInteger(30) }, Assert.IsType<object?[]>(returned[7]));
    }

    [Fact]
    public void Compile_RejectsMissingTupleExpressionListItemsPrecisely()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile("return 1, , 2\n");

        Assert.False(compiled.IsValid);
        Assert.Contains(compiled.Diagnostics, diagnostic =>
            diagnostic.Code == "LA1004" && diagnostic.Message.Contains("after ','", StringComparison.Ordinal));
    }

    [Fact]
    public void Compile_AcceptsAdjacentTextLiteralConcatenation()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
plain = "hello" " " 'world'
raw = (
    r"alpha\s+"
    r"beta"
)
triple = (
    '''left'''
    '''right'''
)
items = [
    "a"
    "b",
]
mapping = {
    "k" "ey": "v" "alue",
}
unique = {
    "a" "b",
}
""");

        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(FormatDiagnostic)));
        Assert.Empty(compiled.Diagnostics);
    }

    [Fact]
    public void Run_FoldsAdjacentTextLiteralsBeforeExecution()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
text = (
    "hello"
    " "
    r"world"
    '''!'''
)
__lython_file = open("/out.txt", "w")
__lython_file.write(text)
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("hello world!", host.ReadText("/out.txt"));
    }

    [Fact]
    public void Compile_FoldedAdjacentTextLiteralsStayVisibleToStaticDiagnostics()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
open("/repo/input.txt", "r" "+")
""");

        Assert.False(compiled.IsValid);
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA3002");
    }

    [Theory]
    [InlineData("text = 'unterminated\n", "LA0001", "Unterminated single-quoted string literal")]
    [InlineData("text = \"\"\"unterminated\nstill text\n", "LA0001", "Unterminated triple-quoted string literal")]
    [InlineData("text = \"abc\\\n", "LA0001", "Unfinished string escape")]
    [InlineData("items = [\n", "LA1021", "expected ']'")]
    [InlineData("value = (\n", "LA1008", "expected ')'")]
    [InlineData("value = 1]\n", "LA1000", "Unexpected closing delimiter ']'")]
    [InlineData("    value = 1\n", "LA1000", "Unexpected indentation")]
    [InlineData("text = \"\\xZ0\"\n", "LA1007", "Malformed \\x escape")]
    [InlineData("text = f\"{\"\n", "LA1007", "f-string")]
    [InlineData("text = ur\"hello\"\n", "LA1007", "Unsupported string prefix 'ur'")]
    public void Compile_CommonSyntaxFailures_ReportRepairableDiagnostics(
        string source,
        string expectedCode,
        string expectedMessageFragment)
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);

        Assert.False(compiled.IsValid);
        var diagnostic = Assert.Single(compiled.Diagnostics);
        Assert.Equal(expectedCode, diagnostic.Code);
        Assert.Equal(LythonDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains(expectedMessageFragment, diagnostic.Message, StringComparison.Ordinal);
        Assert.NotNull(diagnostic.Span);
        Assert.True(diagnostic.Span.Line > 0);
        Assert.True(diagnostic.Span.Column > 0);
    }

    [Theory]
    [InlineData('(', ')')]
    [InlineData('[', ']')]
    [InlineData('{', '}')]
    public void Compile_RejectsExcessiveNestingBeforeParsing(char open, char close)
    {
        var nesting = LythonEngine.MaxSyntaxNesting + 1;
        var source = "value = " + new string(open, nesting) + "0" + new string(close, nesting);

        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);

        Assert.False(compiled.IsValid);
        var diagnostic = Assert.Single(compiled.Diagnostics);
        Assert.Equal("LA0003", diagnostic.Code);
        Assert.Contains(LythonEngine.MaxSyntaxNesting.ToString(), diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_NestingLimitIgnoresStringAndCommentText()
    {
        var delimiters = new string('(', LythonEngine.MaxSyntaxNesting + 1);
        var source = $"text = '{delimiters}'\n# {delimiters}\n";

        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);

        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(FormatDiagnostic)));
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("'")]
    public async Task Compile_NestingLimitIgnoresSameQuoteNestedFStringLiteral(string quote)
    {
        var delimiters = new string('(', LythonEngine.MaxSyntaxNesting + 1);
        var source = "value = f" + quote + "{" + quote + delimiters + quote + "}" + quote + "\nreturn value\n";
        using var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);
        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(FormatDiagnostic)));
        using var sync = compiled.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(delimiters, sync.ReturnValue);
        using var asynchronous = await compiled.RunAsync(new MockLythonHost());
        Assert.True(asynchronous.Success, asynchronous.Failure?.Message);
        Assert.Equal(delimiters, asynchronous.ReturnValue);
    }

    [Fact]
    public void Compile_RejectsExcessiveUnaryOperatorNestingBeforeRecursiveLowering()
    {
        var source = "value = " + string.Concat(Enumerable.Repeat("not ", LythonEngine.MaxUnaryOperatorNesting + 1)) + "False\n";

        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);

        Assert.False(compiled.IsValid);
        var diagnostic = Assert.Single(compiled.Diagnostics);
        Assert.Equal("LA0004", diagnostic.Code);
        Assert.Contains(LythonEngine.MaxUnaryOperatorNesting.ToString(), diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_AcceptsUnaryOperatorNestingAtTheContainedFrontendLimit()
    {
        var source = "value = " + string.Concat(Enumerable.Repeat("not ", LythonEngine.MaxUnaryOperatorNesting)) + "False\n";

        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);

        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(FormatDiagnostic)));
    }

    private static string FormatDiagnostic(LythonDiagnostic diagnostic)
        => diagnostic.Span is null
            ? $"{diagnostic.Code}: {diagnostic.Message}"
            : $"{diagnostic.Code}: {diagnostic.Message} @ {diagnostic.Span.Line}:{diagnostic.Span.Column}";
}
