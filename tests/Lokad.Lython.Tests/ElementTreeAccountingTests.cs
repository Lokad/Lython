using System.Runtime.CompilerServices;
using Lokad.Lython.Runtime;
using Lokad.Lython.Runtime.Text;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

[Collection("AllocationSensitive")]
public sealed class ElementTreeAccountingTests
{
    private static readonly LythonSourceSpan Span = new(0, 0, 0, 0);
    private static object Parse(string source, LythonRuntime.ExecutionContext context)
    {
        Assert.True(LythonRuntime.ElementTreeModule.Instance.TryGetMember("fromstring", out var member));
        return Assert.IsAssignableFrom<LythonRuntime.ICallable>(member).Invoke(
            [CallArgumentValue.Positional(PyString.FromString(source))], Span, context);
    }

    [Fact]
    public void MalformedGraphsRefundWithoutCollectingGuestValues()
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions(),regexProvider:Utf8RegexProvider.Instance);
        var governor = context.MemoryGovernor;
        var initial = governor.CurrentCommittedBytes;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var error = Assert.Throws<LythonRuntimeException>(() =>
                Parse("<r a='value'>before<x>inside</x>tail<y a='one' b='two'>broken", context));
            Assert.Equal(PythonExceptionIdentity.Module("xml.etree.ElementTree", "ParseError"), error.Identity);
            Assert.Equal(initial, governor.CurrentCommittedBytes);
            Assert.Equal(0, governor.CurrentReservedBytes);
        }
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(20000)]
    [InlineData(30000)]
    [InlineData(40000)]
    [InlineData(50000)]
    [InlineData(60000)]
    [InlineData(80000)]
    public void ParserAndGraphDenialsRefund(long cap)
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(),
            new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(cap) },regexProvider:Utf8RegexProvider.Instance);
        var source = "<r>" + string.Concat(Enumerable.Repeat("<x a='value'>inside</x>tail", 50)) + "</r>";
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var error = Assert.Throws<LythonRuntimeException>(() => Parse(source, context));
            Assert.Equal("MemoryError", error.ExceptionType);
            Assert.Equal(0, context.MemoryGovernor.CurrentCommittedBytes);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        }
    }

    [Fact]
    public void DepthAndDtdPolicyRemainControlledAndRefund()
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions(),regexProvider:Utf8RegexProvider.Instance);
        foreach (var source in new[]
        {
            "<!DOCTYPE r [<!ENTITY a 'expanded'>]><r>&a;</r>",
            "<!DOCTYPE r SYSTEM 'file:///ambient.xml'><r/>",
            string.Concat(Enumerable.Repeat("<r>", 1026)) + string.Concat(Enumerable.Repeat("</r>", 1026)),
        })
        {
            var error = Assert.Throws<LythonRuntimeException>(() => Parse(source, context));
            Assert.Equal(PythonExceptionIdentity.Module("xml.etree.ElementTree", "ParseError"), error.Identity);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        }
        var valid = Parse(string.Concat(Enumerable.Repeat("<r>", 1025)) +
            string.Concat(Enumerable.Repeat("</r>", 1025)), context);
        Assert.IsType<LythonRuntime.ElementTreeModule.Element>(valid);
    }

    [Fact]
    public void PreCanceledParsingDoesNotCommitOrReserve()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(),
            new LythonRunOptions { CancellationToken = cancellation.Token },regexProvider:Utf8RegexProvider.Instance);
        var error = Assert.Throws<LythonRuntimeException>(() => Parse("<r/>", context));
        Assert.Equal("execution canceled", error.Message);
        Assert.Equal(0, context.MemoryGovernor.CurrentCommittedBytes);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
    }

    [Fact]
    public async Task IterparseCancellationDuringAdmissionPrecedesItsReadBufferAllocation()
    {
        var host = new MockLythonHost();
        host.SeedFile("/input.xml", "<r/>");
        var budget = new LythonMemoryBudget();
        using var owner = budget.CreateScope();
        using var cancellation = new CancellationTokenSource();
        var hook = new AdmissionHookMemoryBudget(owner);
        var context = new LythonRuntime.ExecutionContext(host,
            new LythonRunOptions { MemoryBudget = hook, CancellationToken = cancellation.Token });

        Assert.True(LythonRuntime.ElementTreeModule.Instance.TryGetMember("iterparse", out var member));
        var callable = Assert.IsAssignableFrom<LythonRuntime.ICallable>(member);
        var iterator = Assert.IsAssignableFrom<IPyAsyncIteratorValue>(await callable.InvokeAsync(
            [CallArgumentValue.Positional(PyString.FromString("/input.xml"))], Span, context));
        long? allocatedAtCancellation = null;
        long? allocatedBeforeRefund = null;
        hook.AfterGrowth = bytes =>
        {
            if (bytes < 128 * 1024) return;
            cancellation.Cancel();
            allocatedAtCancellation = GC.GetAllocatedBytesForCurrentThread();
        };
        hook.AfterShrink = _ =>
        {
            if (allocatedAtCancellation is { } before)
                allocatedBeforeRefund ??= GC.GetAllocatedBytesForCurrentThread() - before;
        };

        var failure = await Assert.ThrowsAsync<LythonRuntimeException>(async () => await iterator.TryMoveNextAsync());
        Assert.Equal(LythonFailureReason.Cancelled, failure.Attribution?.Reason);
        Assert.InRange(Assert.IsType<long>(allocatedBeforeRefund), 0, 8 * 1024);
        Assert.Equal(0, host.RangedReadCount);
        Assert.Equal(1, host.ClosedFileCount);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        owner.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void AChildAliasDoesNotRetainItsParent()
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions(),regexProvider:Utf8RegexProvider.Instance);
        var (parent, child) = ChildAlias(context);
        GC.Collect();
        Assert.False(parent.IsAlive);
        Assert.Equal("text", ((PyString)child.Text).AsString());
        GC.KeepAlive(child);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Parent, LythonRuntime.ElementTreeModule.Element Child) ChildAlias(
        LythonRuntime.ExecutionContext context)
    {
        var root = (LythonRuntime.ElementTreeModule.Element)Parse("<r><x a='one'>text</x><y/></r>", context);
        return (new WeakReference(root), (LythonRuntime.ElementTreeModule.Element)root.GetIndex(0));
    }

    [Fact]
    public void TextAndMapAliasesKeepTheirOwnChargesAfterAllNodesDrop()
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions(),regexProvider:Utf8RegexProvider.Instance);
        var (root, child, attributes, text) = ScalarAliases(context);
        GC.Collect();
        Assert.False(root.IsAlive);
        Assert.False(child.IsAlive);
        Assert.True(context.MemoryGovernor.CurrentCommittedBytes >= attributes.CommittedStorageBytes + text.CommittedOwnedBytes);
        Assert.Equal("text", text.AsString());
        Assert.True(attributes.TryGetValue(PyString.FromString("a"), out var value));
        Assert.Equal("one", Assert.IsType<PyString>(value).AsString());
        GC.KeepAlive(attributes);
        GC.KeepAlive(text);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Root, WeakReference Child, PyDict Attributes, PyString Text) ScalarAliases(
        LythonRuntime.ExecutionContext context)
    {
        var root = (LythonRuntime.ElementTreeModule.Element)Parse("<r><x a='one'>text</x></r>", context);
        var child = (LythonRuntime.ElementTreeModule.Element)root.GetIndex(0);
        return (new WeakReference(root), new WeakReference(child), child.Attributes, (PyString)child.Text);
    }

    [Fact]
    public void AnEmptyAttributeAliasRetainsItsFixedWrapperStorage()
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions(),regexProvider:Utf8RegexProvider.Instance);
        var (root, attributes) = EmptyAttributeAlias(context);
        GC.Collect();
        Assert.False(root.IsAlive);
        Assert.Equal(0, attributes.Count);
        Assert.True(context.MemoryGovernor.CurrentCommittedBytes >= 256);
        GC.KeepAlive(attributes);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Root, PyDict Attributes) EmptyAttributeAlias(LythonRuntime.ExecutionContext context)
    {
        var root = (LythonRuntime.ElementTreeModule.Element)Parse("<r/>", context);
        return (new WeakReference(root), root.Attributes);
    }
}
