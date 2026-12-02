using System.Runtime.CompilerServices;
using Lokad.Lython.Runtime;
using Lokad.Lython.Runtime.Text;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

[Collection("AllocationSensitive")]
public sealed class PathByteAccountingTests
{
    private static readonly LythonSourceSpan Span = new(0, 0, 0, 0);

    [Fact]
    public void RepeatedHostRequestsValidateCwdWithoutMaterializingItsParts()
    {
        const string operation = "directory/../target/";
        const string cwd = "/repo//nested/é/";
        var request = PathOps.HostPathRequest(operation, cwd, Span, default);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 32; index++)
            request = PathOps.HostPathRequest(operation, cwd, Span, default);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Same(operation, request.Path);
        Assert.Same(cwd, request.Cwd);
        Assert.InRange(allocated, 0, 128);
    }

    [Theory]
    [InlineData("relative\\cwd", "must be absolute")]
    [InlineData("/./bad\0", "backslashes or NUL")]
    [InlineData("/./C:drive", "unresolved dot segments")]
    [InlineData("/C:drive/..", "Windows drive prefixes")]
    public void InvalidHostCwdKeepsValidationOrder(string cwd, string expectedMessage)
    {
        var failure = Assert.Throws<LythonRuntimeException>(() => PathOps.HostPathRequest("target/", cwd, Span, default));
        Assert.Equal("ValueError", failure.ExceptionType);
        Assert.Contains(expectedMessage, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(32768, 32768)]
    [InlineData(65537, 65536)]
    public async Task CancellationDuringTextWriteWindowAdmissionPrecedesAllocation(int length, int capacity)
    {
        var host = new MockLythonHost();
        var budget = new LythonMemoryBudget();
        using var owner = budget.CreateScope();
        using var cancellation = new CancellationTokenSource();
        var hook = new AdmissionHookMemoryBudget(owner);
        var context = new LythonRuntime.ExecutionContext(host,
            new LythonRunOptions { MemoryBudget = hook, CancellationToken = cancellation.Token });
        var text = PyString.FromString(new string('x', length), context.MemoryGovernor, Span);
        var file = await LythonRuntime.ExecutionContext.TextFileHandle.OpenAsync("/out", LythonRuntime.FileOpenMode.Write, context);
        var baseline = budget.ReservedBytes;
        long? allocatedAtCancellation = null;
        long? allocatedBeforeRefund = null;
        hook.AfterGrowth = bytes =>
        {
            if (bytes != capacity) return;
            cancellation.Cancel();
            allocatedAtCancellation = GC.GetAllocatedBytesForCurrentThread();
        };
        hook.AfterShrink = _ =>
        {
            if (allocatedAtCancellation is { } before)
                allocatedBeforeRefund ??= GC.GetAllocatedBytesForCurrentThread() - before;
        };

        try
        {
            var failure = await Assert.ThrowsAsync<LythonRuntimeException>(async () =>
            {
                _ = await file.WriteAsync(text, asynchronous: true);
            });
            Assert.Equal(LythonFailureReason.Cancelled, failure.Attribution?.Reason);
            Assert.InRange(Assert.IsType<long>(allocatedBeforeRefund), 0, capacity / 2);
            // The borrowed file still owns its host allocation until close.
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        finally { await file.ExitAsync(); }
        Assert.Empty(host.ReadBytes("/out"));
        Assert.Equal(1, host.ClosedFileCount);
        owner.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(16384, 0)]
    [InlineData(32768, 2)]
    public void CancellationDuringWholeFileWindowAdmissionPrecedesAllocation(int capacity, int reads)
    {
        var host = new MockLythonHost();
        host.SeedBytes("/blob", new byte[16385]);
        var budget = new LythonMemoryBudget();
        using var owner = budget.CreateScope();
        using var cancellation = new CancellationTokenSource();
        var hook = new AdmissionHookMemoryBudget(owner);
        var context = new LythonRuntime.ExecutionContext(host,
            new LythonRunOptions { MemoryBudget = hook, CancellationToken = cancellation.Token });
        var baseline = budget.ReservedBytes;
        long? allocatedAtCancellation = null;
        long? allocatedBeforeRefund = null;
        hook.AfterGrowth = bytes =>
        {
            if (bytes != capacity) return;
            cancellation.Cancel();
            allocatedAtCancellation = GC.GetAllocatedBytesForCurrentThread();
        };
        hook.AfterShrink = _ =>
        {
            if (allocatedAtCancellation is { } before)
                allocatedBeforeRefund ??= GC.GetAllocatedBytesForCurrentThread() - before;
        };

        var failure = Assert.Throws<LythonRuntimeException>(() => LythonRuntime.ReadGovernedHostBytes("/blob", context, Span));

        Assert.Equal(LythonFailureReason.Cancelled, failure.Attribution?.Reason);
        Assert.InRange(Assert.IsType<long>(allocatedBeforeRefund), 0, capacity / 2);
        Assert.Equal(reads, host.RangedReadCount);
        Assert.Equal(1, host.ClosedFileCount);
        Assert.Equal(baseline, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(200)]
    public void DeniedReadsRefundAcquisitionAndFreshResult(long cap)
    {
        var host = new MockLythonHost();
        host.SeedBytes("/blob", new byte[123]);
        var context = new LythonRuntime.ExecutionContext(host, new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(cap) },regexProvider:Utf8RegexProvider.Instance);
        var method = Method("read_bytes");
        for (var i = 0; i < 50; i++)
        {
            var failure = Assert.Throws<LythonRuntimeException>(() => method.Invoke([], Span, context));
            Assert.Equal("MemoryError", failure.ExceptionType);
            Assert.Equal(0, context.MemoryGovernor.CurrentCommittedBytes);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        }
    }

    [Fact]
    public void ReadBatchesReturnTheirOwnedCopiesAfterCleanup()
    {
        var host = new MockLythonHost();
        host.SeedBytes("/blob", new byte[1024]);
        var budget = new LythonMemoryBudget(16 * 1024);
        for (var batch = 0; batch < 8; batch++)
        {
            using (var owner = budget.CreateScope())
            {
                var context = new LythonRuntime.ExecutionContext(host,
                    new LythonRunOptions { MemoryBudget = owner },regexProvider:Utf8RegexProvider.Instance);
                Consume(context);
                Assert.True(budget.ReservedBytes >= 1024);
                Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
            }
            Assert.Equal(0, budget.ReservedBytes);
        }
    }

    [Fact]
    public void FailedWritesReleaseAcquisitionAndKeepCallerInputFunded()
    {
        var host = new MockLythonHost();
        var context = new LythonRuntime.ExecutionContext(host, new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(4096) },regexProvider:Utf8RegexProvider.Instance);
        var input = new PyBytes(new byte[1024], context.MemoryGovernor, Span);
        var before = context.MemoryGovernor.CurrentCommittedBytes;
        var method = Method("write_bytes");
        for (var i = 0; i < 50; i++)
        {
            host.FailNextFileWrite("/blob", "denied");
            var failure = Assert.Throws<HostOperationException>(() => method.Invoke([CallArgumentValue.Positional(input)], Span, context));
            Assert.Equal("OSError", failure.ExceptionType);
            Assert.Equal("denied", failure.Message);
            Assert.Equal(before, context.MemoryGovernor.CurrentCommittedBytes);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
            Assert.Equal(1024, input.Length);
        }
        GC.KeepAlive(input);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Consume(LythonRuntime.ExecutionContext context)
    {
        var value = Assert.IsType<PyBytes>(Method("read_bytes").Invoke([], Span, context));
        Assert.Equal(1024, value.Length);
        GC.KeepAlive(value);
    }

    private static LythonRuntime.ICallable Method(string name)
    {
        Assert.True(LythonRuntime.PathMembers.TryGetMember(new PyPath(PyString.FromString("/blob")), name, out var method));
        return Assert.IsAssignableFrom<LythonRuntime.ICallable>(method);
    }

}
