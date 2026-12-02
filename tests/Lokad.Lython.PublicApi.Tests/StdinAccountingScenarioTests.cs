using System.Numerics;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

/// <summary>
/// Standard input admits each decoded line or stream through the execution budget.
/// </summary>
public sealed class StdinAccountingScenarioTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadToEndReusesThePendingSuffixWhenTheHostTailIsEmpty(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import shlex, sys
            lexer = shlex.shlex(sys.stdin, posix=True)
            lexer.whitespace_split = True
            assert lexer.get_token() == 'head'
            suffix = sys.stdin.read() if read_all else sys.stdin.readline()
            assert sys.stdin.read() == ''
            return suffix
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var expected = new string('é', 8192) + "\n";
        var linePeak = await RunAsync(readAll: false);
        var allPeak = await RunAsync(readAll: true);
        Assert.True(allPeak <= linePeak + 4096,
            $"Reading only the pending suffix grew the peak from {linePeak} to {allPeak} bytes.");

        async Task<long> RunAsync(bool readAll)
        {
            var host = new MockLythonHost();
            host.SeedStandardInput("head " + expected);
            var budget = new LythonMemoryBudget(256 * 1024);
            var options = new LythonRunOptions
            {
                MemoryBudget = budget,
                Globals = new Dictionary<string, object?> { ["read_all"] = readAll },
            };
            long peak;
            using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
            {
                Assert.True(result.Success, result.Failure?.Message);
                Assert.Equal(expected, result.ReturnValue);
                peak = result.PeakExecutionMemoryBytes;
            }
            Assert.Equal(0, budget.ReservedBytes);
            return peak;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScalarConsumptionReleasesLinesWhileRetainedRemaindersStayReadable(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import shlex, sys
            lexer = shlex.shlex(sys.stdin, posix=True)
            lexer.whitespace_split = True
            assert lexer.get_token() == 'head'
            line = sys.stdin.readline()
            assert lexer.get_token() == 'then'
            assert sys.stdin.read() == '🌍\nlast\n'
            assert line == 'é' * 128 + '\n'
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var comment = "#" + new string('x', 4094) + "\n";
        var shortInputPeak = await RunAsync(commentCount: 1);
        var longerInputPeak = await RunAsync(commentCount: 6);
        Assert.True(longerInputPeak <= shortInputPeak + comment.Length,
            $"Consuming five additional lines grew the peak from {shortInputPeak} to {longerInputPeak} bytes.");

        async Task<long> RunAsync(int commentCount)
        {
            var host = new MockLythonHost();
            host.SeedStandardInput(string.Concat(Enumerable.Repeat(comment, commentCount)) + "head " + new string('é', 128) + "\nthen 🌍\nlast\n");
            var budget = new LythonMemoryBudget(128 * 1024);
            var options = new LythonRunOptions { MemoryBudget = budget };
            long peak;
            using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
            {
                Assert.True(result.Success, $"After seeding {commentCount} comments: {result.Failure?.Message} ({result.FailureAttribution}) at {result.Failure?.Span}.");
                peak = result.PeakExecutionMemoryBytes;
            }
            Assert.Equal(0, budget.ReservedBytes);
            return peak;
        }
    }

    private static MockLythonHost SeededHost()
    {
        var host = new MockLythonHost();
        host.SeedStandardInput(new string('x', 200000) + "\n");
        return host;
    }

    [Fact]
    public async Task OversizedInputLineRespectsBudget()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("v = input()\nreturn len(v)\n");
        Assert.True(script.IsValid);
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) };
        var sync = script.Run(SeededHost(), options);
        Assert.False(sync.Success);
        Assert.Equal("MemoryError", sync.Failure?.ExceptionType);

        var asyncResult = await script.RunAsync(SeededHost(), options);
        Assert.False(asyncResult.Success);
        Assert.Equal("MemoryError", asyncResult.Failure?.ExceptionType);
    }

    [Fact]
    public async Task OversizedStdinReadRespectsBudget()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("import sys\ndata = sys.stdin.read()\nreturn len(data)\n");
        Assert.True(script.IsValid);
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) };
        var sync = script.Run(SeededHost(), options);
        Assert.False(sync.Success);
        Assert.Equal("MemoryError", sync.Failure?.ExceptionType);

        var asyncResult = await script.RunAsync(SeededHost(), options);
        Assert.False(asyncResult.Success);
        Assert.Equal("MemoryError", asyncResult.Failure?.ExceptionType);
    }

    [Fact]
    public async Task RoomyStdinReadsBack()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("v = input()\nreturn len(v)\n");
        Assert.True(script.IsValid);
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(1048576) };
        var expected = new BigInteger(200000);
        var sync = script.Run(SeededHost(), options);
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(SeededHost(), options);
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }
}
