using System.Numerics;
using Lokad.Lython.Runtime;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class ListCapacityOwnershipTests
{
    [Fact]
    public void ListExtensionRefundsItsSnapshotWhileRetainingAliases()
    {
        var budget = new LythonMemoryBudget(4096);
        using var owner = budget.CreateScope();
        var governor = new MemoryGovernor(owner);
        var item = new object();
        var source = new PyList([item, item], governor);
        var target = new PyList(8, governor, null);
        var retained = budget.ReservedBytes;

        target.AddRange(source);
        Assert.Equal(retained, budget.ReservedBytes);
        target.AddRange(target);
        Assert.Equal(retained, budget.ReservedBytes);
        Assert.Equal(4, target.Count);
        Assert.All(target, actual => Assert.Same(item, actual));
        Assert.Equal(source.CommittedStorageBytes + target.CommittedStorageBytes, governor.CurrentCommittedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ListExtensionKeepsItsSnapshotAndDetectsTargetMutationAtAdmission(bool mutateTarget)
    {
        var budget = new LythonMemoryBudget(32 * 1024);
        using var owner = budget.CreateScope();
        var hook = new AdmissionHookMemoryBudget(owner);
        var governor = new MemoryGovernor(hook);
        var span = new LythonSourceSpan(0, 0, 0, 0);
        object item = new BigInteger(7);
        var replacement = new object();
        var prefix = new object();
        var input = Enumerable.Repeat(item, 65).ToArray();
        var source = new PyList(input, governor, span);
        var target = new PyList(2, governor, span);
        target.Add(prefix);
        var baseline = budget.ReservedBytes;
        var admissions = 0;
        hook.AfterGrowth = _ =>
        {
            if (++admissions != 2) return;
            hook.AfterGrowth = null;
            if (mutateTarget) target.Add(replacement);
            else source[0] = replacement;
        };

        if (mutateTarget)
        {
            var failure = Assert.Throws<LythonRuntimeException>(() => target.AddRange(source));
            Assert.Equal("list changed during memory admission.", failure.Message);
            Assert.Collection(target, first => Assert.Same(prefix, first), second => Assert.Same(replacement, second));
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        else
        {
            target.AddRange(source);
            Assert.Equal(66, target.Count);
            Assert.Same(prefix, target[0]);
            Assert.Same(replacement, source[0]);
            Assert.Same(item, target[1]);
            Assert.Same(item, target[^1]);
            Assert.Equal(source.CommittedStorageBytes + target.CommittedStorageBytes, budget.ReservedBytes);
        }
        Assert.Equal(2, admissions);
        Assert.Equal(0, governor.CurrentReservedBytes);
    }

    [Fact]
    public void CapacityFundsMixedValuesWithoutClassifyingOrLosingAliases()
    {
        var governor = new MemoryGovernor(new LythonMemoryBudget(4096));
        object value = new BigInteger(7);
        var list = new PyList([value, value, true, false, new object()], governor);
        var charge = list.CommittedStorageBytes;
        Assert.Equal(new PyList(Enumerable.Repeat<object>(PyNone.Instance, list.Count).ToArray(), governor).CommittedStorageBytes, charge);
        Assert.Same(value, list[0]);
        Assert.Same(value, list[1]);
        list[2] = value;
        list.RemoveAt(0);
        list.Add(new object());
        Assert.Equal(charge, list.CommittedStorageBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
    }

    [Fact]
    public void LargePayloadKeepsItsIndependentFunding()
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions(), regexProvider: Utf8RegexProvider.Instance);
        object value = BigInteger.One << 4000;
        LythonRuntime.OwnFreshInteger(value, context.MemoryGovernor, null);
        var payload = context.MemoryGovernor.CurrentCommittedBytes;
        var list = new PyList([value, value], context.MemoryGovernor);
        Assert.Equal(payload + list.CommittedStorageBytes, context.MemoryGovernor.CurrentCommittedBytes);
        list.RemoveAt(0);
        Assert.Same(value, list[0]);
        Assert.Equal(payload + list.CommittedStorageBytes, context.MemoryGovernor.CurrentCommittedBytes);
    }

    [Theory]
    [InlineData("append")]
    [InlineData("insert")]
    [InlineData("extend")]
    [InlineData("repeat")]
    public void DeniedCapacityGrowthPreservesContentsAndFunding(string operation)
    {
        var governor = new MemoryGovernor(new LythonMemoryBudget(PyList.EstimateCapacityBytes(8)));
        object value = new BigInteger(7);
        var list = new PyList(Enumerable.Repeat(value, 8), governor);
        var before = governor.CurrentCommittedBytes;
        var failure = Assert.Throws<LythonRuntimeException>(() =>
        {
            if (operation == "append") list.Add(value);
            else if (operation == "insert") list.Insert(0, value);
            else if (operation == "extend") list.AddRange(new object[] { value, value });
            else list.RepeatInPlace(2, new LythonSourceSpan(0, 0, 0, 0));
        });
        Assert.Same(governor.AdmissionFailure, failure);
        Assert.Equal("MemoryError", failure.ExceptionType);
        Assert.Equal(8, list.Count);
        foreach (var item in list) Assert.Same(value, item);
        Assert.Equal(before, governor.CurrentCommittedBytes);
        Assert.Equal(list.CommittedStorageBytes, before);
        Assert.Equal(0, governor.CurrentReservedBytes);
    }

    [Fact]
    public void ReplacementRefundCanGrowTheFullyFundedListAgain()
    {
        var budget = new LythonMemoryBudget(4096);
        using var owner = budget.CreateScope();
        var hook = new AdmissionHookMemoryBudget(owner);
        var governor = new MemoryGovernor(hook);
        var list = new PyList(1, governor, null);
        var value = new object();
        list.Add(value);
        var afterFirstGrowth = PyList.EstimateCapacityBytes(2);
        var afterNestedGrowth = PyList.EstimateCapacityBytes(5);
        hook.AfterShrink = refunded =>
        {
            hook.AfterShrink = null;
            Assert.Equal(PyList.EstimateCapacityBytes(1), refunded);
            Assert.Equal(afterFirstGrowth, list.CommittedStorageBytes);
            Assert.Equal(afterFirstGrowth, governor.CurrentCommittedBytes);
            list.EnsureCapacity(5);
        };

        list.Add(value);

        Assert.Equal(5, list.Capacity);
        Assert.Equal(2, list.Count);
        Assert.All(list, actual => Assert.Same(value, actual));
        Assert.Equal(afterNestedGrowth, list.CommittedStorageBytes);
        Assert.Equal(afterNestedGrowth, budget.ReservedBytes);
        Assert.Equal(afterFirstGrowth + afterNestedGrowth, governor.PeakAccountedBytes);
        list.DiscardUnpublishedStorage();
        Assert.Equal(0, governor.CurrentReservedBytes);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChangedLengthDuringAdmissionPreservesOnlyCallbackEffects(bool snapshot)
    {
        var budget = new LythonMemoryBudget(4096);
        using var owner = budget.CreateScope();
        var hook = new AdmissionHookMemoryBudget(owner);
        var governor = new MemoryGovernor(hook);
        var span = new LythonSourceSpan(0, 0, 0, 0);
        var list = new PyList(1, governor, span);
        var original = new object();
        var added = new object();
        list.Add(original);
        hook.AfterGrowth = _ =>
        {
            hook.AfterGrowth = null;
            list.EnsureCapacity(5);
            list.Add(added);
            list.Add(added);
        };

        var failure = Assert.Throws<LythonRuntimeException>(() =>
        {
            if (snapshot) _ = list.ToArray();
            else list.Add(new object());
        });

        Assert.Equal("RuntimeError", failure.ExceptionType);
        Assert.Equal(span, failure.Span);
        Assert.Null(governor.AdmissionFailure);
        Assert.Collection(list, item => Assert.Same(original, item),
            item => Assert.Same(added, item), item => Assert.Same(added, item));
        Assert.Equal(PyList.EstimateCapacityBytes(5), budget.ReservedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
        list.DiscardUnpublishedStorage();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void GrowthAdmissionReusesCapacitySuppliedByTheCallback()
    {
        var budget = new LythonMemoryBudget(4096);
        using var owner = budget.CreateScope();
        var hook = new AdmissionHookMemoryBudget(owner);
        var governor = new MemoryGovernor(hook);
        var list = new PyList(1, governor, null);
        var value = new object();
        list.Add(value);
        hook.AfterGrowth = _ =>
        {
            hook.AfterGrowth = null;
            list.EnsureCapacity(5);
        };

        list.Add(value);

        Assert.Equal(5, list.Capacity);
        Assert.Equal(2, list.Count);
        Assert.All(list, item => Assert.Same(value, item));
        Assert.Equal(PyList.EstimateCapacityBytes(5), budget.ReservedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
    }

    [Fact]
    public void RefusalSuppressedByTheRefundCallbackStopsTheOuterAppend()
    {
        var budget = new LythonMemoryBudget(4096);
        using var owner = budget.CreateScope();
        var hook = new AdmissionHookMemoryBudget(owner);
        var governor = new MemoryGovernor(hook);
        var list = new PyList(1, governor, null);
        var value = new object();
        list.Add(value);
        hook.AfterShrink = _ =>
        {
            hook.AfterShrink = null;
            hook.RefuseGrowth = _ => true;
            Assert.Throws<LythonRuntimeException>(() => list.EnsureCapacity(5));
        };

        var failure = Assert.Throws<LythonRuntimeException>(() => list.Add(new object()));

        Assert.Same(governor.AdmissionFailure, failure);
        Assert.Equal(LythonFailureReason.SharedMemoryAllowance, failure.Attribution?.Reason);
        Assert.Same(value, Assert.Single(list));
        Assert.Equal(list.CommittedStorageBytes, budget.ReservedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    public void AttachmentFundsExistingBackingAndPreservesFirstOwner(int count)
    {
        object value = new BigInteger(7);
        var list = new PyList(Enumerable.Repeat(value, count));
        var governor = new MemoryGovernor(new LythonMemoryBudget(4096));
        list.AttachMemoryGovernor(governor);
        var before = governor.CurrentCommittedBytes;
        Assert.True(before >= PyList.EstimateCapacityBytes(count));
        list.RemoveAt(0);
        Assert.Equal(before, governor.CurrentCommittedBytes);
        Assert.Same(value, list[0]);
        var other = new MemoryGovernor(new LythonMemoryBudget(4096));
        list.AttachMemoryGovernor(other);
        Assert.Same(governor, list.OwnerMemoryGovernor);
        Assert.Equal(0, other.CurrentAccountedBytes);
        Assert.Equal(list.CommittedStorageBytes, governor.CurrentCommittedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
    }

    [Fact]
    public void DeniedAttachmentLeavesNonnumericBackingAndOwnerUnchanged()
    {
        var value = new object();
        var list = new PyList([value]);
        var budget = new LythonMemoryBudget(4096);
        Assert.True(budget.TryReserve(budget.LimitBytes!.Value, out var blocked));
        using var padding = blocked;
        var governor = new MemoryGovernor(budget);
        var failure = Assert.Throws<LythonRuntimeException>(() => list.AttachMemoryGovernor(governor));
        Assert.Same(governor.AdmissionFailure, failure);
        Assert.Null(list.OwnerMemoryGovernor);
        Assert.Equal(0, governor.CurrentCommittedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
        Assert.Same(value, Assert.Single(list));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClearingNeedsNoFreshAllowanceAndKeepsRetainedAliasesFunded(bool repeat)
    {
        var budget = new LythonMemoryBudget(8192);
        using (var owner = budget.CreateScope())
        {
            var governor = new MemoryGovernor(owner);
            var value = Lokad.Lython.Runtime.Text.PyString.FromString(new string('x', 256), governor, null);
            var list = new PyList([value, value, BigInteger.One], governor);
            var alias = list;
            var retained = new PyList([value], governor);
            var before = governor.CurrentCommittedBytes;
            var oldCapacity = list.CommittedStorageBytes;
            Assert.True(budget.TryReserve(budget.LimitBytes!.Value - budget.ReservedBytes, out var blocked));
            using (blocked)
            {
                if (repeat) list.RepeatInPlace(0, new LythonSourceSpan(0, 1, 1, 1));
                else list.Clear();
                Assert.Empty(alias);
                Assert.Same(value, Assert.Single(retained));
                var returned = oldCapacity - list.CommittedStorageBytes;
                Assert.True(returned > 0);
                Assert.Equal(before - returned, governor.CurrentCommittedBytes);
                Assert.Equal(0, governor.CurrentReservedBytes);
                Assert.True(budget.TryReserve(returned, out var reused));
                reused.Dispose();
                Assert.True(governor.CurrentCommittedBytes >= value.CommittedOwnedBytes + retained.CommittedStorageBytes);
            }
        }
        Assert.Equal(0, budget.ReservedBytes);
    }
}
