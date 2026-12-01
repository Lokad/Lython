using System.Numerics;
using Lokad.Lython.Runtime;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

// Enumerate results preserve value/alias semantics and own conservative storage
// under the execution batch; later batches reuse the allowance immediately.
[Collection("AllocationSensitive")]
public sealed class IteratorItemAccountingTests
{
    [Fact]
    public async Task EnumerateItemsKeepTheirStorageFunded()
    {
        var host = new MockLythonHost();
        var context = new LythonRuntime.ExecutionContext(host, new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(30000000) },regexProvider:Utf8RegexProvider.Instance);
        var span = new LythonSourceSpan(0, 0, 0, 0);
        var source = new PyList(new object[] { new PyList(), new PyList() }, context.MemoryGovernor, span);
        var committedBefore = context.MemoryGovernor.CurrentCommittedBytes;
        var iterator = await PyEnumerateIterator.CreateAsync(source, BigInteger.Zero, span, context, false);
        var committedWithIterator = context.MemoryGovernor.CurrentCommittedBytes;
        Assert.True(committedWithIterator > committedBefore + PyIteratorBase.IteratorValueBytes);
        var nextFirst = iterator.TryMoveNext();
        Assert.True(nextFirst.HasValue);
        var first = Assert.IsType<PyTuple>(nextFirst.Value);
        var nextSecond = iterator.TryMoveNext();
        Assert.True(nextSecond.HasValue);
        var second = Assert.IsType<PyTuple>(nextSecond.Value);
        Assert.Equal(new BigInteger(0), first[0]);
        Assert.Equal(new BigInteger(1), second[0]);
        Assert.Same(source[0], first[1]);
        Assert.Same(source[1], second[1]);
        Assert.Equal(committedWithIterator + first.CommittedStorageBytes +
            second.CommittedStorageBytes, context.MemoryGovernor.CurrentCommittedBytes);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        GC.KeepAlive(iterator);
        GC.KeepAlive(source);
        GC.KeepAlive(first);
        GC.KeepAlive(second);
    }

    [Fact]
    public async Task EnumerateBatchesReturnAllowanceAfterTheirUsersFinish()
    {
        var budget = new LythonMemoryBudget(16384);
        var span = new LythonSourceSpan(0, 0, 0, 0);
        for (var batch = 0; batch < 8; batch++)
        {
            using (var owner = budget.CreateScope())
            {
                var context = new LythonRuntime.ExecutionContext(new MockLythonHost(),
                    new LythonRunOptions { MemoryBudget = owner },regexProvider:Utf8RegexProvider.Instance);
                await AbandonEnumeratePulls(context, span);
                Assert.True(budget.ReservedBytes > 0);
                Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
            }
            Assert.Equal(0, budget.ReservedBytes);
        }
    }

    // All pulled tuples and the iterator die with this frame, so no test slots root them.
    private static async Task AbandonEnumeratePulls(LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        var range = new PyRange(BigInteger.Zero, new BigInteger(16), BigInteger.One);
        var iterator = await PyEnumerateIterator.CreateAsync(range, BigInteger.Zero, span, context, false);
        for (var i = 0; i < 16; i++)
        {
            Assert.True(iterator.TryMoveNext().HasValue);
        }
    }
}
