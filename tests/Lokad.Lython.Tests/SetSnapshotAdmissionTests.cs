using System.Numerics;
using Lokad.Lython.Runtime;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class SetSnapshotAdmissionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReentryThatGrowsSnapshotSourceFailsBeforeAllocation(bool symmetricDifference)
    {
        var root = new LythonMemoryBudget(2 * 1024 * 1024);
        using var owner = root.CreateScope();
        var host = new AdmissionHookMemoryBudget(owner);
        var governor = new MemoryGovernor(host);
        var span = new LythonSourceSpan(0, 1, 1, 1);
        var left = new PySet(governor, span);
        var right = new PySet(governor, span);
        var first = new BigInteger(1);
        Assert.True(left.Add(first));
        Assert.True(right.Add(first));

        var added = Enumerable.Range(2, 4096).Select(number => (object)new BigInteger(number)).ToArray();
        var source = symmetricDifference ? right : left;
        source.EnsureCapacity(added.Length + 1);
        var before = root.ReservedBytes;
        var allocatedAfterGrowth = 0L;
        host.AfterGrowth = _ =>
        {
            host.AfterGrowth = null;
            foreach (var key in added) source.Add(key);
            allocatedAfterGrowth = GC.GetAllocatedBytesForCurrentThread();
        };

        var failure = Assert.Throws<LythonRuntimeException>(() =>
        {
            if (symmetricDifference) left.SymmetricExceptWith(right);
            else left.ExceptWith(right);
        });
        var bytesAfterGrowth = GC.GetAllocatedBytesForCurrentThread() - allocatedAfterGrowth;

        Assert.Equal("Set changed size during iteration", failure.Message);
        Assert.Equal(added.Length + 1, source.Count);
        Assert.True(left.Contains(first));
        Assert.Equal(before, root.ReservedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
        // A second snapshot-sized allocation would require at least one key
        // reference per new entry. Allow room for the error and test runner.
        Assert.InRange(bytesAfterGrowth, 0, 16 * 1024);
    }
}
