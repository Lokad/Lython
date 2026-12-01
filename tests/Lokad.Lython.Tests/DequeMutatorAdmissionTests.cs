using Lokad.Lython.Runtime;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class DequeMutatorAdmissionTests
{
    private static readonly LythonSourceSpan Span = new(0, 1, 1, 1);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AppendReusesTheNodeAddedDuringAdmission(bool left)
    {
        var (budget, hook, governor, deque) = CreateDeque(1);
        var callbackValue = new object();
        var replacement = new object();
        var nodes = Assert.IsType<LinkedList<object>>(deque.Iterate());
        LinkedListNode<object>? fundedNode = null;
        var fundedBytes = 0L;
        hook.AfterGrowth = _ =>
        {
            hook.AfterGrowth = null;
            deque.Append(callbackValue);
            fundedNode = nodes.First;
            fundedBytes = deque.CommittedStorageBytes;
        };

        if (left) deque.AppendLeft(replacement);
        else deque.Append(replacement);

        Assert.Same(replacement, Assert.Single(deque.Iterate()));
        Assert.NotNull(fundedNode);
        Assert.Same(fundedNode, nodes.First);
        Assert.Equal(fundedBytes, deque.CommittedStorageBytes);
        Assert.Equal(fundedBytes, budget.ReservedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
    }

    [Fact]
    public void InsertReportsFullAfterAdmissionAndRefundsUnusedNode()
    {
        var (budget, hook, governor, deque) = CreateDeque(1);
        var callbackValue = new object();
        var fundedBytes = 0L;
        hook.AfterGrowth = _ =>
        {
            hook.AfterGrowth = null;
            deque.Append(callbackValue);
            fundedBytes = deque.CommittedStorageBytes;
        };

        Assert.Throws<PyDequeFullException>(() => deque.Insert(0, new object()));
        Assert.Same(callbackValue, Assert.Single(deque.Iterate()));
        Assert.Equal(fundedBytes, budget.ReservedBytes);
        Assert.Equal(fundedBytes, deque.CommittedStorageBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
    }

    [Fact]
    public void InsertNormalizesNegativeIndexAgainstTheLiveCount()
    {
        var (_, hook, _, deque) = CreateDeque(4);
        var first = new object();
        var second = new object();
        var last = new object();
        var value = new object();
        deque.Append(first);
        deque.Append(second);
        hook.AfterGrowth = _ =>
        {
            hook.AfterGrowth = null;
            deque.Append(last);
        };

        deque.Insert(-1, value);

        Assert.Equal(new[] { first, second, value, last }, deque.Iterate());
    }

    [Fact]
    public void ClearDetachesAndPublishesRefundBeforeTheHostCanAppend()
    {
        var (budget, hook, governor, deque) = CreateDeque(null);
        var shell = deque.CommittedStorageBytes;
        deque.Append(new object());
        deque.Append(new object());
        var callbackValue = new object();
        hook.AfterShrink = _ =>
        {
            hook.AfterShrink = null;
            Assert.Empty(deque.Iterate());
            Assert.Equal(shell, deque.CommittedStorageBytes);
            deque.Append(callbackValue);
        };

        deque.Clear();

        Assert.Same(callbackValue, Assert.Single(deque.Iterate()));
        Assert.Equal(deque.CommittedStorageBytes, budget.ReservedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PopPublishesNodeRefundBeforeReentrantClear(bool left)
    {
        var (budget, hook, governor, deque) = CreateDeque(null);
        var shell = deque.CommittedStorageBytes;
        var first = new object();
        var last = new object();
        deque.Append(first);
        deque.Append(last);
        hook.AfterShrink = _ =>
        {
            hook.AfterShrink = null;
            Assert.Same(left ? last : first, Assert.Single(deque.Iterate()));
            deque.Clear();
        };

        var removed = left ? deque.PopLeft() : deque.Pop();

        Assert.Same(left ? first : last, removed);
        Assert.Empty(deque.Iterate());
        Assert.Equal(shell, deque.CommittedStorageBytes);
        Assert.Equal(shell, budget.ReservedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
    }

    [Fact]
    public void CancellationDuringAdmissionRefundsAdditionalNodeBeforeReplacement()
    {
        var budget = new LythonMemoryBudget(32 * 1024);
        var hook = new AdmissionHookMemoryBudget(budget);
        using var cancellation = new CancellationTokenSource();
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions
        { MemoryBudget = hook, CancellationToken = cancellation.Token });
        var baseline = budget.ReservedBytes;
        var deque = new PyDeque(1, context.MemoryGovernor, Span);
        var callbackValue = new object();
        var fundedBytes = 0L;
        hook.AfterGrowth = _ =>
        {
            hook.AfterGrowth = null;
            deque.Append(callbackValue);
            fundedBytes = deque.CommittedStorageBytes;
            cancellation.Cancel();
        };

        var failure = Assert.Throws<LythonRuntimeException>(() => deque.Append(new object(), context, Span));

        Assert.Equal(LythonFailureReason.Cancelled, failure.Attribution?.Reason);
        Assert.Same(callbackValue, Assert.Single(deque.Iterate()));
        Assert.Equal(fundedBytes, deque.CommittedStorageBytes);
        Assert.Equal(baseline + fundedBytes, budget.ReservedBytes);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
    }

    private static (LythonMemoryBudget Budget, AdmissionHookMemoryBudget Hook, MemoryGovernor Governor, PyDeque Deque)
        CreateDeque(int? maxLength)
    {
        var budget = new LythonMemoryBudget(32 * 1024);
        var hook = new AdmissionHookMemoryBudget(budget);
        var governor = new MemoryGovernor(hook);
        return (budget, hook, governor, new PyDeque(maxLength, governor, Span));
    }
}
