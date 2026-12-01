using System.Numerics;
using Lokad.Lython.Runtime;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class ZipStatePreflightTests
{
    private static readonly LythonSourceSpan Span = new(0, 0, 1, 1);

    private static object Pull(PyZipIterator zip)
    {
        var nextValue = zip.TryMoveNext();
        Assert.True(nextValue.HasValue);
        var value = nextValue.Value;
        return value;
    }

    [Fact]
    public void FailedPartialInitializationRefundsItsCursorStorage()
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) },regexProvider:Utf8RegexProvider.Instance);
        var held = new PyList([BigInteger.One]);
        var before = context.MemoryGovernor.CurrentCommittedBytes;
        var failure = Assert.Throws<PyNotIterableException>(() => new PyZipIterator([held, PyNone.Instance], false, Span, context));
        Assert.Equal("'NoneType' object is not iterable", failure.Message);
        Assert.Equal(before, context.MemoryGovernor.CurrentCommittedBytes);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        Assert.Equal(BigInteger.One, held[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RowTransfersItsPreflightOnceIntoTheYieldedTuple(bool asynchronous)
    {
        var budget = new LythonMemoryBudget(65536);
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = budget });
        var source = new CountingSource();
        var zip = new PyZipIterator([source], false, Span, context);
        var bytes = PyTuple.EstimateStorageBytes([BigInteger.One]);
        var committed = context.MemoryGovernor.CurrentCommittedBytes;
        var funding = budget.LimitBytes!.Value - committed - bytes;
        context.MemoryGovernor.Reserve(funding, Span);
        try
        {
            var row = await (asynchronous ? zip.TryMoveNextAsync() : new ValueTask<PyIterationResult>(zip.TryMoveNext()));
            Assert.Equal(1, source.Pulls);
            Assert.Equal(BigInteger.One, Assert.IsType<PyTuple>(row.Value)[0]);
            Assert.Equal(committed + bytes, context.MemoryGovernor.CurrentCommittedBytes);
            Assert.Equal(funding, context.MemoryGovernor.CurrentReservedBytes);
        }
        finally { context.MemoryGovernor.ReleaseReserved(funding); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeniedRowPreflightDoesNotConsumeAndStopsFurtherPulls(bool asynchronous)
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) },regexProvider:Utf8RegexProvider.Instance);
        var source = new CountingSource();
        var zip = new PyZipIterator([source], false, Span, context);
        // Reserve all remaining allowance: even row allocation must fail first.
        var funding = ((LythonMemoryBudget)context.MemoryGovernor.Budget!).LimitBytes!.Value
            - context.MemoryGovernor.CurrentCommittedBytes - context.MemoryGovernor.CurrentReservedBytes;
        context.MemoryGovernor.Reserve(funding, Span);
        var reserved = context.MemoryGovernor.CurrentReservedBytes;
        var committed = context.MemoryGovernor.CurrentCommittedBytes;
        try
        {
            var failure = asynchronous
                ? await Assert.ThrowsAsync<LythonRuntimeException>(async () => await zip.TryMoveNextAsync())
                : Assert.Throws<LythonRuntimeException>(() => zip.TryMoveNext().HasValue);
            Assert.Equal("MemoryError", failure.ExceptionType);
            Assert.Equal(0, source.Pulls);
            Assert.Equal(reserved, context.MemoryGovernor.CurrentReservedBytes);
            Assert.Equal(committed, context.MemoryGovernor.CurrentCommittedBytes);
        }
        finally { context.MemoryGovernor.ReleaseReserved(funding); }
        var denied = asynchronous
            ? await Assert.ThrowsAsync<LythonRuntimeException>(async () => await zip.TryMoveNextAsync())
            : Assert.Throws<LythonRuntimeException>(() => zip.TryMoveNext().HasValue);
        Assert.Same(context.MemoryGovernor.AdmissionFailure, denied);
        Assert.Equal(0, source.Pulls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeniedTupleStorageReturnsFreshRowAdmissionAndPreservesHeldRows(bool asynchronous)
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) },regexProvider:Utf8RegexProvider.Instance);
        var source = new CountingSource();
        var zip = new PyZipIterator([source], false, Span, context);
        var held = Assert.IsType<PyTuple>(asynchronous ? (await zip.TryMoveNextAsync()).Value : Pull(zip));
        source.Value = BigInteger.One << 1024;
        var rowBytes = PyTuple.EstimateStorageBytes([source.Value]);
        // The large scalar exceeds the ordinary preflight headroom. Leave one
        // byte too little for that payload while funding the earlier row.
        var funding = ((LythonMemoryBudget)context.MemoryGovernor.Budget!).LimitBytes!.Value
            - context.MemoryGovernor.CurrentCommittedBytes - rowBytes + 1;
        context.MemoryGovernor.Reserve(funding, Span);
        var reserved = context.MemoryGovernor.CurrentReservedBytes;
        var committed = context.MemoryGovernor.CurrentCommittedBytes;
        try
        {
            var failure = asynchronous
                ? await Assert.ThrowsAsync<LythonRuntimeException>(async () => await zip.TryMoveNextAsync())
                : Assert.Throws<LythonRuntimeException>(() => zip.TryMoveNext().HasValue);
            Assert.Equal("MemoryError", failure.ExceptionType);
            Assert.Equal(2, source.Pulls);
            Assert.Equal(reserved, context.MemoryGovernor.CurrentReservedBytes);
            Assert.Equal(committed, context.MemoryGovernor.CurrentCommittedBytes);
            Assert.Equal(BigInteger.One, held[0]);
        }
        finally { context.MemoryGovernor.ReleaseReserved(funding); }
        var denied = asynchronous
            ? await Assert.ThrowsAsync<LythonRuntimeException>(async () => await zip.TryMoveNextAsync())
            : Assert.Throws<LythonRuntimeException>(() => zip.TryMoveNext().HasValue);
        Assert.Same(context.MemoryGovernor.AdmissionFailure, denied);
        Assert.Equal(2, source.Pulls);
        Assert.Equal(BigInteger.One, held[0]);
    }

    private sealed class CountingSource : IPyAsyncIteratorValue
    {
        internal int Pulls;
        internal BigInteger Value = BigInteger.One;
        public PyIterationResult TryMoveNext() { Pulls++; return PyIterationResult.Yield(Value); }
        public async ValueTask<PyIterationResult> TryMoveNextAsync()
        {
            await Task.Yield();
            Pulls++;
            return PyIterationResult.Yield(Value);
        }
        public IEnumerable<object> Iterate() => PyIteration.EnumerateIterator(this);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(32)]
    public void ConstructorFundingCoversMeasuredCursorStorage(int count)
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) },regexProvider:Utf8RegexProvider.Instance);
        var source = new PyList([BigInteger.One]);
        var sources = Enumerable.Repeat<object>(source, count).ToArray();
        _ = new PyZipIterator(sources, false, Span, context);
        var initial = context.MemoryGovernor.CurrentCommittedBytes;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var iterator = new PyZipIterator(sources, false, Span, context);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var admitted = context.MemoryGovernor.CurrentCommittedBytes - initial;
        Assert.True(admitted >= allocated, $"admitted {admitted}, allocated {allocated}");
        GC.KeepAlive(iterator);
    }

}
