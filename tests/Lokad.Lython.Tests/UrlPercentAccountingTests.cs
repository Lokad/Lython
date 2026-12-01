using Lokad.Lython.Runtime;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class UrlPercentAccountingTests
{
    private static readonly LythonSourceSpan Span = new(0, 0, 0, 0);

    [Fact]
    public void CancellationDuringPercentOutputAdmissionRefundsBeforeAllocation()
    {
        const int repeats = 16_384;
        var source = new byte[2 + 4 * repeats];
        "xy"u8.CopyTo(source);
        for (var i = 2; i < source.Length; i += 4) "%30a"u8.CopyTo(source.AsSpan(i));
        var budget = new LythonMemoryBudget();
        using var owner = budget.CreateScope();
        var hook = new AdmissionHookMemoryBudget(owner);
        using var cancellation = new CancellationTokenSource();
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(),
            new LythonRunOptions { MemoryBudget = hook, CancellationToken = cancellation.Token });
        var before = budget.ReservedBytes;
        long allocatedAtAdmission = 0;
        hook.AfterGrowth = _ =>
        {
            allocatedAtAdmission = GC.GetAllocatedBytesForCurrentThread();
            cancellation.Cancel();
        };

        var failure = Assert.Throws<LythonRuntimeException>(() =>
            LythonRuntime.UrllibParseModule.PercentDecodeBytes(source, context, Span));
        var allocatedAfterAdmission = GC.GetAllocatedBytesForCurrentThread() - allocatedAtAdmission;
        Assert.Equal(LythonFailureReason.Cancelled, failure.Attribution?.Reason);
        Assert.True(allocatedAtAdmission > 0);
        Assert.True(allocatedAfterAdmission < 2 + 2 * repeats);
        Assert.Equal(before, budget.ReservedBytes);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
    }

    [Theory]
    [InlineData(130)]
    public void DeniedQuotedOutputRefundsConstructionAndRegistration(long cap)
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(cap) },regexProvider:Utf8RegexProvider.Instance);
        var before = context.MemoryGovernor.CurrentCommittedBytes;
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var failure = Assert.Throws<LythonRuntimeException>(() => LythonRuntime.UrllibParseModule.QuoteBytes(
                new byte[] { 0xff }, default, false, context, Span));
            Assert.Equal("MemoryError", failure.ExceptionType);
            Assert.Equal(before, context.MemoryGovernor.CurrentCommittedBytes);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        }
    }

    [Theory]
    [InlineData(32)]
    public void DeniedPercentBytesLeavesPayloadAdmissionUnchanged(long cap)
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(cap) },regexProvider:Utf8RegexProvider.Instance);
        var before = context.MemoryGovernor.CurrentCommittedBytes;
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var failure = Assert.Throws<LythonRuntimeException>(() => LythonRuntime.UrllibParseModule.PercentDecodeBytes(
                "%ff"u8, context, Span));
            Assert.Equal("MemoryError", failure.ExceptionType);
            Assert.Equal(before, context.MemoryGovernor.CurrentCommittedBytes);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        }
    }
}
