using System.Diagnostics.CodeAnalysis;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class AsyncInvocationOwnershipTests
{
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public async Task ScopeCreationFailureKeepsTaskOutcomeAndDisposesEarlierOwners(int failingScope, bool cancelled)
    {
        using var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("print('guest ran')");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Exception expected = cancelled ? new OperationCanceledException(cancellation.Token)
            : new InvalidOperationException("scope creation failed");
        var budget = new FailingScopeBudget(failingScope, expected);
        var host = new MockLythonHost();
        var writes = 0;
        host.OnStandardOutputWrite = () => Interlocked.Increment(ref writes);

        // Setup failures belong to the returned task; entering RunAsync must
        // not synchronously throw or publish a guest result before cleanup.
        var pending = script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget });
        var actual = await Assert.ThrowsAnyAsync<Exception>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));
        if (cancelled)
        {
            var error = Assert.IsAssignableFrom<OperationCanceledException>(actual);
            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.True(pending.IsCanceled);
        }
        else
        {
            Assert.Same(expected, actual);
            Assert.True(pending.IsFaulted);
        }
        Assert.Equal(failingScope - 1, budget.DisposedScopes);
        Assert.Equal(0, budget.Root.ReservedBytes);
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecutionScopeFinalizationFailureReleasesTheUnreturnedResult(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("return 'payload' * 1024");
        var resultBudget = new LythonMemoryBudget();
        var expected = new InvalidOperationException("execution scope disposal failed");
        var budget = new FailingScopeBudget(1, afterDispose: () =>
        {
            Assert.True(resultBudget.ReservedBytes >= 1024);
            throw expected;
        });
        var options = new LythonRunOptions { MemoryBudget = budget, ResultMemoryBudget = resultBudget };
        var host = new MockLythonHost();

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options);
        });

        Assert.Same(expected, actual);
        Assert.Equal(1, budget.DisposedScopes);
        Assert.Equal(0, budget.Root.ReservedBytes);
        Assert.Equal(0, resultBudget.ReservedBytes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TransientCompilationCleanupFailureReleasesTheUnreturnedResult(bool asynchronous, bool resultCleanupThrows)
    {
        const string source = "return 'payload' * 1024";
        var engine = new LythonEngine();
        var projectionBudget = new FailingScopeBudget(1, afterDispose: () =>
        {
            if (resultCleanupThrows) throw new InvalidOperationException("result scope disposal failed");
        });
        var expected = new InvalidOperationException("compilation scope disposal failed");
        var budget = new FailingScopeBudget(1, afterDispose: () =>
        {
            Assert.True(projectionBudget.Root.ReservedBytes >= 1024);
            throw expected;
        });
        var options = new LythonRunOptions { MemoryBudget = budget, ResultMemoryBudget = projectionBudget };
        var host = new MockLythonHost();

        Exception actual;
        if (asynchronous)
        {
            var pending = engine.RunAsync(source, host, options);
            actual = await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
            Assert.True(pending.IsFaulted);
        }
        else
        {
            actual = Assert.Throws<InvalidOperationException>(() =>
            {
                using var result = engine.Run(source, host, options);
            });
        }

        Assert.Same(expected, actual);
        Assert.Equal(2, budget.DisposedScopes);
        Assert.Equal(1, projectionBudget.DisposedScopes);
        Assert.Equal(0, budget.Root.ReservedBytes);
        Assert.Equal(0, projectionBudget.Root.ReservedBytes);
    }

    private sealed class FailingScopeBudget(int failingScope, Exception? creationError = null,
        Action? afterDispose = null) : ILythonMemoryBudget
    {
        internal readonly LythonMemoryBudget Root = new();
        internal int DisposedScopes;
        private int _created;

        public ILythonMemoryScope CreateScope()
        {
            var selected = Interlocked.Increment(ref _created) == failingScope;
            if (selected && creationError is not null) throw creationError;
            return new Owner(this, Root.CreateScope(), selected ? afterDispose : null);
        }

        public bool TryReserve(long bytes, [NotNullWhen(true)] out ILythonMemoryReservation? reservation)
            => Root.TryReserve(bytes, out reservation);

        private sealed class Owner(FailingScopeBudget budget, ILythonMemoryScope inner, Action? afterDispose = null) : ILythonMemoryScope
        {
            private bool _disposed;
            public ILythonMemoryScope CreateScope() => new Owner(budget, inner.CreateScope());
            public bool TryReserve(long bytes, [NotNullWhen(true)] out ILythonMemoryReservation? reservation)
                => inner.TryReserve(bytes, out reservation);
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                inner.Dispose();
                Interlocked.Increment(ref budget.DisposedScopes);
                afterDispose?.Invoke();
            }
        }
    }
}
