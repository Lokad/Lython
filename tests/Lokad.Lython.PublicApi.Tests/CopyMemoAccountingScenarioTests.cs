using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

/// <summary>
/// MG20: per-operation copy memos release their scratch when the copy
/// completes, so repeated small copies cannot accumulate memo charges.
/// </summary>
public sealed class CopyMemoAccountingScenarioTests
{
    [Theory]
    [InlineData("1")]
    [InlineData("(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16)")]
    public async Task RepeatedUnchangedCopiesHoldNoResultOrMemoCharge(string value)
    {
        // The reused result owns no newly allocated storage. Tuple staging and
        // internal memo storage must return their funding after each copy.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            $$"""
            import copy
            src = {{value}}
            i = 0
            while i < 500:
                m = copy.deepcopy(src)
                i = i + 1
            return 0
            """);
        Assert.True(script.IsValid);
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) };
        var sync = script.Run(new MockLythonHost(), options);
        Assert.True(sync.Success, sync.Failure?.Message);

        var asyncResult = await script.RunAsync(new MockLythonHost(), options);
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
    }

    [Fact]
    public async Task SmallCopyBatchesReleaseScratchAndExecutionFunding()
    {
        // One shared input list isolates per-operation costs: each result
        // leaks its own backing either way, but memo scratch must not add up.
        var ownerBudget = new LythonMemoryBudget(262144);
        using var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
            import copy
            src = [1, 2]
            i = 0
            while i < 16:
                m = copy.deepcopy(src)
                i = i + 1
            return 0
            """, ownerBudget);
        Assert.True(script.IsValid);
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) };
        var baseline = ownerBudget.ReservedBytes;
        for (var batch = 0; batch < 8; batch++)
        {
            var sync = script.Run(new MockLythonHost(), options);
            Assert.True(sync.Success, sync.Failure?.Message);

            var asyncResult = await script.RunAsync(new MockLythonHost(), options);
            Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
            sync.Dispose();
            asyncResult.Dispose();
            Assert.Equal(baseline, ownerBudget.ReservedBytes);
        }
        script.Dispose();
        Assert.Equal(0, ownerBudget.ReservedBytes);
    }

    [Fact]
    public async Task DeepCopySharingAndCyclesBehave()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
            import copy
            shared = [1]
            outer = [shared, shared]
            m = copy.deepcopy(outer)
            cycle = []
            cycle.append(cycle)
            mc = copy.deepcopy(cycle)
            return [m[0] is m[1], mc[0] is mc]
            """);
        Assert.True(script.IsValid);
        var expected = new List<object?> { true, true };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }
}
