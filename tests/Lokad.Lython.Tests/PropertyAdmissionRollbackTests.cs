using System.Numerics;
using Lokad.Lython.Runtime;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class PropertyAdmissionRollbackTests
{
    [Fact]
    public void ReentrantDocShrinkCannotPublishAnUnderfundedReplacement()
    {
        var budget = new LythonMemoryBudget(65536);
        using var owner = budget.CreateScope();
        var hook = new AdmissionHookMemoryBudget(owner);
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = hook });
        var governor = context.MemoryGovernor;
        var before = governor.CurrentCommittedBytes;
        var span = new LythonSourceSpan(0, 0, 0, 0);
        var property = PyProperty.Create(PyNone.Instance, PyNone.Instance, PyNone.Instance, BigInteger.One, context, span);
        hook.AfterGrowth = _ =>
        {
            hook.AfterGrowth = null;
            Assert.True(property.TrySetMember("__doc__", PyNone.Instance));
        };

        var error = Assert.Throws<LythonRuntimeException>(() => property.TrySetMember("__doc__", BigInteger.One << 800));
        Assert.Equal("RuntimeError", error.ExceptionType);
        Assert.True(property.TryGetMember("__doc__", out var doc));
        Assert.Same(PyNone.Instance, doc);
        Assert.Equal(PyProperty.ShellBytes, property.CommittedBytes);
        Assert.Equal(before + PyProperty.ShellBytes, governor.CurrentCommittedBytes);
        Assert.Equal(governor.CurrentCommittedBytes, budget.ReservedBytes);
        Assert.Equal(0, governor.CurrentReservedBytes);
        Assert.Null(governor.AdmissionFailure);
    }

    [Fact]
    public void DescriptorAdmissionDenialLeavesStorageAndReservationsUnchanged()
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(),
            new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) },regexProvider:Utf8RegexProvider.Instance);
        var governor = context.MemoryGovernor;
        var before = governor.CurrentCommittedBytes;
        var span = new LythonSourceSpan(0, 0, 0, 0);
        using (governor.ReserveTemporary(65536 - governor.CurrentAccountedBytes - PyProperty.ShellBytes + 1, span))
        {
            var error = Assert.Throws<LythonRuntimeException>(() =>
                PyProperty.Create(PyNone.Instance, PyNone.Instance, PyNone.Instance, PyNone.Instance, context, span));
            Assert.Equal("MemoryError", error.ExceptionType);
            Assert.Equal(before, governor.CurrentCommittedBytes);
        }
        Assert.Equal(0, governor.CurrentReservedBytes);
        Assert.Equal(before, governor.CurrentCommittedBytes);
    }
}
