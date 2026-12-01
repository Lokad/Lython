using System.Numerics;
using Lokad.Lython.Runtime;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class ListSliceAccountingTests
{
    private static readonly LythonSourceSpan Span = new(0, 1, 1, 1);

    [Theory]
    [InlineData(19, 500, 1, 481)]
    [InlineData(511, 0, -2, 256)]
    [InlineData(1, 1, 1, 0)]
    public void RepeatedSlicesFundOnlyTheirFinalBackingAndKeepAliases(int start, int end, int step, int count)
    {
        var sourceBudget = new LythonMemoryBudget(128 * 1024);
        var resultBudget = new LythonMemoryBudget(256 * 1024);
        using var sourceOwner = sourceBudget.CreateScope();
        using var resultOwner = resultBudget.CreateScope();
        var sourceGovernor = new MemoryGovernor(sourceOwner);
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = resultOwner });
        var input = Enumerable.Range(0, 512).Select(index => (object)new BigInteger(index)).ToArray();
        var source = new PyList(input, sourceGovernor, Span);
        var sourceBaseline = sourceBudget.ReservedBytes;
        var resultBaseline = resultBudget.ReservedBytes;

        for (var iteration = 0; iteration < 4; iteration++)
        {
            var slice = Assert.IsType<PyList>(PyIndexing.ReadSliceCore(source, start, end, step, Span, context));
            Assert.Same(context.MemoryGovernor, slice.OwnerMemoryGovernor);
            Assert.Equal(count, slice.Count);
            if (count != 0)
            {
                Assert.Same(input[start], slice[0]);
                Assert.Same(input[start + (count - 1) * step], slice[count - 1]);
            }
        }

        Assert.Equal(sourceBaseline, sourceBudget.ReservedBytes);
        Assert.Equal(resultBaseline + 4 * PyList.EstimateCapacityBytes(count), resultBudget.ReservedBytes);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        resultOwner.Dispose();
        Assert.Equal(0, resultBudget.ReservedBytes);
        Assert.Equal(sourceBaseline, sourceBudget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SliceReadsAfterAdmissionAndRejectsChangedSourceCount(bool grows)
    {
        var root = new LythonMemoryBudget(128 * 1024);
        using var owner = root.CreateScope();
        var budget = new AdmissionHookMemoryBudget(owner);
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = budget });
        var source = new PyList(8, context.MemoryGovernor, Span);
        var before = new object();
        var after = new object();
        source.Add(before);
        var baseline = root.ReservedBytes;
        budget.AfterGrowth = _ =>
        {
            budget.AfterGrowth = null;
            if (grows) source.Add(after);
            else source[0] = after;
        };

        object Slice() => PyIndexing.ReadSliceCore(source, null, null, null, Span, context);

        if (grows)
        {
            var failure = Assert.Throws<LythonRuntimeException>(Slice);
            Assert.Equal("list changed during memory admission.", failure.Message);
            Assert.Equal(2, source.Count);
            Assert.Same(before, source[0]);
            Assert.Same(after, source[1]);
            Assert.Equal(baseline, root.ReservedBytes);
        }
        else
        {
            var slice = Assert.IsType<PyList>(Slice());
            Assert.Single(slice);
            Assert.Same(after, slice[0]);
            Assert.Equal(baseline + PyList.EstimateCapacityBytes(1), root.ReservedBytes);
        }
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
    }
}
