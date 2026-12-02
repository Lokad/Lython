using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class ComposedExpressionSyntaxTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChainedComparisonsSkipUnreachableOperands(bool asynchronous)
    {
        using var compiled = new LythonEngine().Compile("""
            print(0 > 1 > ('x' + 1))
            print(None is not None is ('x' + 1))
            left = 2
            print(left < ((left := 'changed'), 1)[1] < ('x' + 1), left)

            saved = 'original'
            print(3 < 1 < (saved := 'changed'), saved + '!')

            seen = []
            def mark(value):
                seen.append(value)
                return value
            print(0 < mark(1) < 2, seen)

            class Gate:
                def __lt__(self, value):
                    return []
            print(Gate() < 2 < 1 < ('x' + 1))
            """);
        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
        var host = new MockLythonHost();
        using var result = asynchronous ? await compiled.RunAsync(host) : compiled.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("False\nFalse\nFalse changed\nFalse original!\nTrue [1]\n[]\n", result.StandardOutput);
    }

    [Theory]
    [InlineData("print(0 < 1 < ('x' + 1))", "LA3141")]
    [InlineData("print(0 < 'x' < 1)", "LA3143")]
    public void ChainedComparisonsStillDiagnoseReachedOperands(string source, string code)
    {
        using var compiled = new LythonEngine().Compile(source);
        Assert.False(compiled.IsValid);
        Assert.Contains(compiled.Diagnostics, d => d.Code == code);
    }

    [Fact]
    public async Task RepeatedFiltersComposeWithNestedLoopsAndLazyEvaluation()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            events = []
            def mark(x):
                events.append(x)
                return True
            print([x for x in range(6) if x > 1 if x < 4])
            print(sorted({x for x in range(6) if x > 1 if x < 4}))
            print({x: x + 1 for x in range(6) if x > 1 if x < 4})
            g = (x * y for x in range(3) if x > 0 if mark(x) for y in range(3) if y > 0 if y < 2)
            print(events)
            print(list(g), events)
            """);
        Assert.True(compiled.IsValid);
        foreach (var result in new[] { compiled.Run(new MockLythonHost()), await compiled.RunAsync(new MockLythonHost()) })
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("[2, 3]\n[2, 3]\n{2: 3, 3: 4}\n[]\n[1, 2] [1, 2]\n", result.StandardOutput);
        }
    }

    [Fact]
    public async Task StarredArgumentsAfterKeywordsEvaluateBeforeThem()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            events = []
            def mark(value):
                events.append(value)
                return value
            def f(a, b, c):
                return (a, b, c)
            print(f(b=mark(2), *mark([1]), c=mark(3)), events)
            """);
        Assert.True(compiled.IsValid);
        foreach (var result in new[] { compiled.Run(new MockLythonHost()), await compiled.RunAsync(new MockLythonHost()) })
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("(1, 2, 3) [[1], 2, 3]\n", result.StandardOutput);
        }
    }

    [Theory]
    [InlineData("f(a=1, 2)")]
    [InlineData("f(**{}, *[1])")]
    public void IllegalArgumentOrderingStillFails(string source)
        => Assert.False(new LythonEngine(Utf8RegexProvider.Instance).Compile(source).IsValid);
}
