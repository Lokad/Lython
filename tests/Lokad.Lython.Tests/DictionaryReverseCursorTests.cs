using System.Numerics;
using Lokad.Lython.Runtime;
using Lokad.Lython.Runtime.Text;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class DictionaryReverseCursorTests
{
    [Fact]
    public void NamespaceCursorFundsItsKeySnapshotAndResolvesTheLiveValue()
    {
        var span = new LythonSourceSpan(0, 1, 1, 1);
        var budget = new LythonMemoryBudget(32 * 1024);
        using var sourceOwner = budget.CreateScope();
        using var cursorOwner = budget.CreateScope();
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = cursorOwner });
        var sourceGovernor = new MemoryGovernor(sourceOwner);
        var attributes = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["a"] = new BigInteger(1),
            ["b"] = new BigInteger(2),
            ["c"] = new BigInteger(3)
        };
        var bridge = new PyDict(new ObjectNamespaceStorage(attributes, null, sourceGovernor, span), sourceGovernor, span);
        var before = context.MemoryGovernor.CurrentCommittedBytes;
        var values = bridge.CreateReversedValuesIterator(context.State, span);
        Assert.True(context.MemoryGovernor.CurrentCommittedBytes - before >= 8 * bridge.Count);

        attributes["c"] = new BigInteger(9);
        Assert.Equal(new BigInteger(9), values.TryMoveNext().Value);
    }

    [Fact]
    public void CursorSurvivesCompactingAndResharingRecordKeys()
    {
        var span = new LythonSourceSpan(0, 1, 1, 1);
        var budget = new LythonMemoryBudget(32 * 1024);
        using var owner = budget.CreateScope();
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = owner });
        var dictionary = new PyDict(context.MemoryGovernor, span);
        dictionary.SetItem(PyString.FromString("a"), new BigInteger(1));
        var removed = PyString.FromString("b");
        dictionary.SetItem(removed, new BigInteger(2));
        dictionary.SetItem(PyString.FromString("c"), new BigInteger(3));
        dictionary.SetItem(PyString.FromString("d"), new BigInteger(4));
        Assert.NotNull(dictionary.ShareRecordKeys(context, span));
        Assert.True(dictionary.Remove(removed));
        var values = dictionary.CreateReversedValuesIterator(context.State, span);
        Assert.Equal(new BigInteger(4), values.TryMoveNext().Value);

        dictionary.EnsureNativeCapacity(dictionary.Count, context.MemoryGovernor, span);
        Assert.NotNull(dictionary.ShareRecordKeys(context, span));
        Assert.Equal(new BigInteger(3), values.TryMoveNext().Value);
        Assert.Equal(new BigInteger(1), values.TryMoveNext().Value);
        Assert.False(values.TryMoveNext().HasValue);
    }
}
