using System.Runtime.InteropServices;
using Lokad.Lython.Frontend;
using Lokad.Lython.Runtime;
using Lokad.Lython.Runtime.Text;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

/// <summary>
/// Compilation and cached patterns retain their owners; invalid patterns close
/// backend scratch while Python error metadata stays funded until owner cleanup.
/// </summary>
public sealed class RegexCompilationAccountingTests
{
    [Fact]
    public void CancellationDuringNativeErrorMessageAdmissionRefundsItsReservation()
    {
        var budget = new LythonMemoryBudget();
        using var owner = budget.CreateScope();
        var hook = new AdmissionHookMemoryBudget(owner);
        var governor = new MemoryGovernor(hook);
        using var cancellation = new CancellationTokenSource();
        var message = new string('x', 721);
        var renderedBytes = 32L + 2L * message.Length;
        long admitted = 0;
        hook.AfterGrowth = bytes =>
        {
            if (bytes != renderedBytes) return;
            admitted = budget.ReservedBytes;
            cancellation.Cancel();
        };

        var failure = Assert.Throws<LythonRuntimeException>(() => LythonRuntime.CreatePatternErrorFailure(
            message, null, null, governor, cancellation.Token, null));

        Assert.Equal(LythonFailureReason.Cancelled, failure.Attribution?.Reason);
        Assert.True(admitted > 0);
        Assert.Equal(admitted - renderedBytes, budget.ReservedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
        owner.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData("😀x尾", false)]
    [InlineData("😀x尾é漢字😀尾é", true)]
    public void PreparedSubjectBacksBothCompiledLiteralConsumers(string text, bool usesBacking)
    {
        var source = $"import re\np=re.compile('x')\nm=p.search('{text}')";
        var budget = new LythonMemoryBudget(1024 * 1024);
        using (var owner = budget.CreateScope())
        {
            var estimate = RuntimeMemoryEstimates.EstimateCompilationBytes(source.Length);
            Assert.True(owner.TryReserve(estimate, out _));
            var governor = new MemoryGovernor(owner);
            using var programs = new CompiledRegexPrograms(governor);
            var frontend = LythonFrontend.Compile(source, governor, Utf8RegexProvider.Instance, regexPrograms: programs);
            Assert.Empty(frontend.Diagnostics);
            Assert.True(programs.HasPrograms);
            Assert.Equal(0, governor.CurrentReservedBytes);
            var assignments = frontend.Script!.Statements.OfType<AssignmentStatementSyntax>();
            var match = Assert.IsType<CallExpressionSyntax>(assignments.Last().Expression);
            var literal = Assert.IsType<StringLiteralExpressionSyntax>(Assert.Single(match.Arguments).Expression);
            var lowered = new LoweredStringLiteralExpression(literal).Value;
            var executable = ExecutableScript.Compile(frontend.Script, governor: governor);
            var emitted = Assert.Single(executable.EntryPoint.Constants.OfType<PyString>(), value => value.AsString() == text);
            Assert.Equal(text, lowered.AsString());
            if (usesBacking)
            {
                Assert.True(MemoryMarshal.TryGetArray(lowered.Utf8Bytes, out var loweredBytes));
                Assert.True(MemoryMarshal.TryGetArray(emitted.Utf8Bytes, out var emittedBytes));
                Assert.Same(Assert.IsType<byte[]>(literal.PreparedRegexUtf8), emittedBytes.Array);
                Assert.Same(emittedBytes.Array, loweredBytes.Array);
            }
            else Assert.Null(literal.PreparedRegexUtf8);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    private static object CreatePattern(object pattern, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
        => LythonRuntime.RegexCompiler.CreatePattern([pattern], "re.compile(pattern[, flags])", span, context,
            asynchronous: false).GetAwaiter().GetResult();

    [Theory]
    [InlineData("a(b|c)*d")]
    [InlineData("(a)(a)(a)(a)(a)(a)(a)(a)(a)(a)")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void CompiledStorageAndCacheBorrowOwnerUntilCleanup(string source)
    {
        var budget = new LythonMemoryBudget(1024 * 1024);
        using (var owner = budget.CreateScope())
        {
            var context = new LythonRuntime.ExecutionContext(new MockLythonHost(),
                new LythonRunOptions { MemoryBudget = owner }, regexProvider: Utf8RegexProvider.Instance);
            var span = new LythonSourceSpan(0, 0, 0, 0);
            var pattern = CreatePattern(PyString.FromString(source), context, span);
            using var compiled = Assert.IsType<LythonRuntime.RePatternObject>(pattern).Regex;
            var retained = budget.ReservedBytes;
            Assert.True(retained > 0);
            Assert.Same(pattern, CreatePattern(PyString.FromString(source), context, span));
            Assert.Equal(retained, budget.ReservedBytes);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task CacheSlotDenialIsAResourceFailureWithoutCachePublication()
    {
        // Coverage item: denial rollback in regex compilation caching. A denied
        // slot charge fails before publication; a separate funded owner
        // caches the same key facts normally.
        var host = new MockLythonHost();
        using var owner = new LythonMemoryBudget().CreateScope();
        var funded = new LythonRuntime.ExecutionContext(host, new LythonRunOptions { MemoryBudget = owner },regexProvider:Utf8RegexProvider.Instance);
        var span = new LythonSourceSpan(0, 0, 0, 0);
        var pattern = Assert.IsType<LythonRuntime.RePatternObject>(CreatePattern(PyString.FromString("a"), funded, span));
        using var compiled = pattern.Regex;
        var cache = new RegexPatternCache();
        var key = RegexPatternCache.Key.Exact(PyString.FromString("a"), null, 0, default, span);
        var failure = await Assert.ThrowsAsync<LythonRuntimeException>(async () =>
        {
            _ = await cache.GetOrAdd(key, pattern, new MemoryGovernor(new LythonMemoryBudget(0)), span);
        });
        Assert.Equal("MemoryError", failure.ExceptionType);
        Assert.Equal(0, cache.Count);
        Assert.Same(pattern, await cache.GetOrAdd(key, pattern, funded.MemoryGovernor, span));
        Assert.Equal(1, cache.Count);
        Assert.Same(pattern, await cache.Find(key, default, span));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("(?P<item>a)")]
    public void CacheAdmissionReentryKeepsTheAlreadyPublishedPattern(string pattern)
    {
        var budget = new LythonMemoryBudget(1024 * 1024);
        var key = PyString.FromString(pattern);
        var span = new LythonSourceSpan(0, 0, 0, 0);
        long ordinaryBytes;
        using (var ordinary = budget.CreateScope())
        {
            var reference = new LythonRuntime.ExecutionContext(new MockLythonHost(),
                new LythonRunOptions { MemoryBudget = ordinary }, regexProvider: Utf8RegexProvider.Instance);
            try { _ = CreatePattern(key, reference, span); ordinaryBytes = budget.ReservedBytes; }
            finally { reference.State.CloseResources(); }
        }
        Assert.Equal(0, budget.ReservedBytes);

        using (var owner = budget.CreateScope())
        {
            var hook = new AdmissionHookMemoryBudget(owner);
            var context = new LythonRuntime.ExecutionContext(new MockLythonHost(),
                new LythonRunOptions { MemoryBudget = hook }, regexProvider: Utf8RegexProvider.Instance);
            object? reentered = null;
            hook.AfterGrowth = bytes =>
            {
                if (bytes != RegexPatternCache.SlotBytesPerEntry) return;
                hook.AfterGrowth = null;
                reentered = CreatePattern(key, context, span);
            };
            try
            {
                var result = CreatePattern(key, context, span);
                Assert.NotNull(reentered);
                Assert.Same(reentered, result);
                Assert.Same(result, CreatePattern(key, context, span));
                Assert.Equal(ordinaryBytes, budget.ReservedBytes);
                Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
            }
            finally { context.State.CloseResources(); }
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void CancellationDuringCacheAdmissionClosesTheUnpublishedPattern()
    {
        var budget = new LythonMemoryBudget();
        using var owner = budget.CreateScope();
        using var cancellation = new CancellationTokenSource();
        var hook = new AdmissionHookMemoryBudget(owner);
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(),
            new LythonRunOptions { MemoryBudget = hook, CancellationToken = cancellation.Token },
            regexProvider: Utf8RegexProvider.Instance);
        var baseline = budget.ReservedBytes;
        var span = new LythonSourceSpan(0, 0, 0, 0);
        hook.AfterGrowth = bytes =>
        {
            if (bytes == RegexPatternCache.SlotBytesPerEntry) cancellation.Cancel();
        };

        try
        {
            var error = Assert.Throws<LythonRuntimeException>(() =>
                CreatePattern(PyString.FromString("(?P<item>a)"), context, span));
            Assert.Equal(LythonFailureReason.Cancelled, error.Attribution?.Reason);
            Assert.Equal(0, context.State.RegexCache!.Count);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        finally { context.State.CloseResources(); }
    }

    [Fact]
    public void FailedCompilationFundsErrorMetadataUntilOwnerCleanup()
    {
        var host = new MockLythonHost();
        var budget = new LythonMemoryBudget(1024 * 1024);
        using (var owner = budget.CreateScope())
        {
            var context = new LythonRuntime.ExecutionContext(host, new LythonRunOptions { MemoryBudget = owner }, regexProvider: Utf8RegexProvider.Instance);
            var span = new LythonSourceSpan(0, 0, 0, 0);
            var baseline = budget.ReservedBytes;
            var error = Assert.Throws<LythonRuntimeException>(() => CreatePattern(PyString.FromString("a([invalid"), context, span));
            Assert.Equal("PatternError", error.ExceptionType);
            Assert.NotNull(error.OriginalPythonException?.CustomDict);
            // The exception can escape/carry its original pattern and fields.
            // Refund backend scratch, but keep this new retained payload funded.
            Assert.True(budget.ReservedBytes > baseline);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }
}
