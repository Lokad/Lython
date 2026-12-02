using System.Numerics;
using Lokad.Lython.Runtime;
using Lokad.Lython.Runtime.Text;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class FailureAttributionGuardTests
{
    private static readonly LythonSourceSpan Span = new(0, 0, 0, 0);

    [Fact]
    public void ArithmeticExhaustionReportsTheActualReservation()
    {
        var governor = new MemoryGovernor(new LythonMemoryBudget(null));
        governor.Reserve(long.MaxValue, Span);
        governor.Commit(long.MaxValue);
        var error = Assert.Throws<LythonRuntimeException>(() => governor.Reserve(1, Span));
        Assert.Equal(new LythonFailureAttribution(LythonFailureReason.ByteBufferCapacityLimit, null, long.MaxValue, 1), error.Attribution);
        Assert.Equal(long.MaxValue, governor.CurrentAccountedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void StructuralEntryDistinguishesConfiguredRecursionAndFixedNesting(bool pair, bool interpreter)
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MaxRecursionDepth = 3 },regexProvider:Utf8RegexProvider.Instance);
        if (interpreter) context.State.CurrentInterpreterDepth = ExecutionState.MaxInterpreterDepth;
        else context.State.CurrentRecursionDepth = 3;
        var value = new object();
        var error = Assert.Throws<LythonRuntimeException>(() =>
        {
            using var scope = pair ? PyStructuralGuard.EnterPair(value, new object(), Span, context)
                : PyStructuralGuard.EnterSingle(value, Span, context);
        });
        var limit = interpreter ? ExecutionState.MaxInterpreterDepth : 3;
        Assert.Equal(new LythonFailureAttribution(interpreter ? LythonFailureReason.InterpreterStackLimit : LythonFailureReason.RecursionDepthLimit,
            limit, limit, limit + 1), error.Attribution);
        Assert.Equal(0, context.State.StructuralTraversal.Depth);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BufferedPipelineAdmitsEachCompletionBeforeBorrowingFromTheHost(bool asynchronous)
    {
        var host = new MockLythonHost();
        host.EnableSubprocess();
        var budget = new LythonMemoryBudget(256 * 1024);
        using (var owner = budget.CreateScope())
        {
            var context = new LythonRuntime.ExecutionContext(host, new LythonRunOptions { MemoryBudget = owner });
            var module = Assert.IsAssignableFrom<PyModule>(LythonRuntime.ResolveBuiltinModule("subprocess", context));
            Assert.True(module.TryGetCachedMember("Popen", out var member));
            Assert.True(module.TryGetCachedMember("PIPE", out var pipe));
            var popen = Assert.IsAssignableFrom<LythonRuntime.ICallable>(member);
            var producer = await Invoke(popen,
                [CallArgumentValue.Positional(new PyList([PyString.FromString("produce")])), CallArgumentValue.Keyword("stdout", pipe!)]);
            Assert.True(LythonRuntime.TryResolveRuntimeMember(producer, "stdout", context, Span, out var output));
            var consumer = await Invoke(popen,
                [CallArgumentValue.Positional(new PyList([PyString.FromString("consume")])), CallArgumentValue.Keyword("stdin", output!)]);
            Assert.True(LythonRuntime.TryResolveRuntimeMember(consumer, "wait", context, Span, out var waitMember));
            var wait = Assert.IsAssignableFrom<LythonRuntime.ICallable>(waitMember);
            var baseline = budget.ReservedBytes;

            var available = ExecutionState.MaxInterpreterDepth - 1;
            context.State.CurrentInterpreterDepth = available;
            var failure = await Assert.ThrowsAsync<LythonRuntimeException>(async () => await Invoke(wait, []));
            Assert.Equal(LythonFailureReason.InterpreterStackLimit, failure.Attribution?.Reason);
            Assert.Equal(available, context.State.CurrentInterpreterDepth);
            Assert.Empty(host.SubprocessRequests);
            Assert.Equal(baseline, budget.ReservedBytes);

            ValueTask<object> Invoke(LythonRuntime.ICallable callable, CallArgumentValue[] arguments)
                => asynchronous ? callable.InvokeAsync(arguments, Span, context) : new(callable.Invoke(arguments, Span, context));
        }
        Assert.Equal(0, budget.ReservedBytes);
    }
}
