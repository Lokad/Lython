using System.Numerics;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

// N15: collection mutation consumers compose through async suspension instead
// of failing with synchronous-read guidance. Each awaited path shares its
// shaping, validation and accounting facts with the sync twin; only the
// iterable drain suspends.
public sealed class MutationAsyncCompositionTests
{
    private static DelayedLythonHost SeedDelayedHost()
    {
        var host = new DelayedLythonHost();
        host.SeedFile("/r.txt", "3\n1\n4\n");
        return host;
    }

    private static MockLythonHost SeedSyncHost()
    {
        var host = new MockLythonHost();
        host.SeedFile("/r.txt", "3\n1\n4\n");
        return host;
    }

    private static async Task AssertAsyncMatchesSync(string source, object? expected)
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);
        Assert.True(script.IsValid, string.Join("|", script.Diagnostics.Select(d => d.Code + ":" + d.Message)));
        var sync = script.Run(SeedSyncHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        var delayed = SeedDelayedHost();
        var asyncResult = await script.RunAsync(delayed);
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.True(delayed.CompletedAsynchronously > 0);
        Assert.Equal(sync.ReturnValue, asyncResult.ReturnValue);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task ListIndexMissAwaitsRepresentation()
    {
        await AssertAsyncMatchesSync("""
            class Missing:
                def __repr__(self):
                    with open('/r.txt') as stream:
                        return stream.readline().strip()
            try:
                [None].index(Missing())
            except ValueError as error:
                return str(error)
            """, "3 is not in list");
    }

    [Fact]
    public async Task SplitMethodsCoerceMaxSplitBeforeRejectingSeparator()
    {
        await AssertAsyncMatchesSync("""
            events = []
            class Count:
                def __index__(self):
                    with open('/r.txt') as stream:
                        events.append(stream.readline().strip())
                    return 1
            for subject, name in [('a', 'rsplit'), (b'a', 'split'), (b'a', 'rsplit')]:
                method = getattr(subject, name)
                for count in [Count(), 'invalid']:
                    try:
                        method(1, count)
                    except TypeError as error:
                        events.append(str(error))
            return '|'.join(events)
            """, "3|must be str or None, not int|'str' object cannot be interpreted as an integer"
            + "|3|a bytes-like object is required, not 'int'|'str' object cannot be interpreted as an integer"
            + "|3|a bytes-like object is required, not 'int'|'str' object cannot be interpreted as an integer");
    }

    [Fact]
    public async Task ListConstructorOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    return len(list(f))\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task TupleConstructorOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    return len(tuple(f))\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task SetConstructorOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    return len(set(f))\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task DictConstructorOverSuspendingPairsComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    return len(dict((l, 1) for l in f))\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task CounterConstructorOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "from collections import Counter\nwith open(\"/r.txt\") as f:\n    return sum(Counter(f).values())\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task DefaultdictConstructorOverSuspendingPairsComposes()
    {
        await AssertAsyncMatchesSync(
            "from collections import defaultdict\nwith open(\"/r.txt\") as f:\n    return len(defaultdict(int, ((l, 1) for l in f)))\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task DequeConstructorOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "from collections import deque\nwith open(\"/r.txt\") as f:\n    return len(deque(f))\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task ListAppendLoopOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    x = []\n    for l in f:\n        x.append(l)\n    return len(x)\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task ListExtendOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    x = []\n    x.extend(f)\n    return len(x)\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task ListInPlaceAddOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    x = [9]\n    x += f\n    return [len(x), x[0]]\n",
            new List<object?> { new BigInteger(4), new BigInteger(9) });
    }

    [Fact]
    public async Task DictUpdateOverSuspendingPairsComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    d = {}\n    d.update((l, 1) for l in f)\n    return len(d)\n",
            new BigInteger(3));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("defaultdict(int)")]
    [InlineData("Counter()")]
    public async Task ChainMapUpdateOverSuspendingPairsComposes(string map)
    {
        await AssertAsyncMatchesSync($$"""
            from collections import ChainMap, Counter, defaultdict
            first = {{map}}
            first['3\n'] = 99
            parent = {'parent': 9}
            chain = ChainMap(first, parent)
            with open('/r.txt') as source:
                update = chain.update
                assert update(((line, len(line)) for line in source), tail=4) is None
            assert list(first.items()) == [('3\n', 2), ('1\n', 2), ('4\n', 2), ('tail', 4)]
            assert 'parent' in chain and parent == {'parent': 9}
            return len(first)
            """, new BigInteger(4));
    }

    [Fact]
    public async Task ListPopAwaitsIndexAndUsesLengthAfterCallback()
    {
        await AssertAsyncMatchesSync("""
            items = []
            class Index:
                def __index__(self):
                    with open('/r.txt') as source:
                        items.append(int(source.readline()))
                    return 0
            return [items.pop(Index()), len(items)]
            """, new List<object?> { new BigInteger(3), BigInteger.Zero });
    }

    [Fact]
    public async Task ChainMapUpdateAwaitsBothInnerIteratorCreationAndPulls()
    {
        await AssertAsyncMatchesSync("""
            from collections import ChainMap
            first, replacement = {}, {}
            chain = ChainMap(first)

            def elements(key):
                yield key
                with open('/r.txt') as source:
                    value = int(source.readline())
                chain.maps[0] = replacement
                yield value

            class Pair:
                def __iter__(self):
                    with open('/r.txt') as source:
                        key = source.readline().strip()
                    return elements(key)

            chain.update([('early', 1), Pair()], tail=4)
            assert first == {'early': 1}
            assert list(replacement.items()) == [('3', 3), ('tail', 4)]
            return len(replacement)
            """, new BigInteger(2));
    }

    [Fact]
    public async Task CancelledChainMapUpdateUnwindsAnIncompleteInnerPair()
    {
        using var script = new LythonEngine().Compile("""
            from collections import ChainMap
            first = {}
            chain = ChainMap(first)

            def elements():
                yield 'pending'
                with open('/paused') as source:
                    yield int(source.readline())

            def rows():
                yield ('early', 1)
                print(first)
                yield elements()
                print('another row')

            chain.update(rows(), tail=4)
            print('update complete')
            """);
        Assert.True(script.IsValid);
        var host = new DelayedLythonHost();
        host.SeedFile("/paused", "2\n");
        var reached = host.PauseReadUntilCancellation("/paused");
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var cancellation = new CancellationTokenSource();
        var pending = script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget }, cancellation.Token);
        LythonExecutionResult? result = null;
        try
        {
            Assert.Same(reached, await Task.WhenAny(reached, pending).WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.False(pending.IsCompleted);
            Assert.True(budget.ReservedBytes > 0);
            cancellation.Cancel();
            result = await pending.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
            Assert.Equal("{'early': 1}\n", result.StandardOutput);
        }
        finally
        {
            cancellation.Cancel();
            (result ?? await pending.WaitAsync(TimeSpan.FromSeconds(10))).Dispose();
        }
        Assert.Equal(1, host.ClosedFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task DictInPlaceOrOverSuspendingPairsComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    d = {}\n    d |= ((l, 1) for l in f)\n    return len(d)\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task DefaultdictUpdateOverSuspendingPairsComposes()
    {
        await AssertAsyncMatchesSync(
            "from collections import defaultdict\nwith open(\"/r.txt\") as f:\n    d = defaultdict(int)\n    d.update((l, 1) for l in f)\n    return len(d)\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task DefaultdictInPlaceOrOverSuspendingPairsComposes()
    {
        await AssertAsyncMatchesSync(
            "from collections import defaultdict\nwith open(\"/r.txt\") as f:\n    d = defaultdict(int)\n    d |= ((l, 1) for l in f)\n    return len(d)\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task SetUpdateOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    s = set()\n    s.update(f)\n    return len(s)\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task SetIntersectionUpdateOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    s = set([\"3\\n\", \"9\\n\"])\n    s.intersection_update(l for l in f)\n    return len(s)\n",
            new BigInteger(1));
    }

    [Fact]
    public async Task SetDifferenceUpdateOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    s = set([\"3\\n\", \"9\\n\"])\n    s.difference_update(l for l in f)\n    return len(s)\n",
            new BigInteger(1));
    }

    [Fact]
    public async Task SetSymmetricDifferenceUpdateOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    s = set([\"9\\n\"])\n    s.symmetric_difference_update(l for l in f)\n    return len(s)\n",
            new BigInteger(4));
    }

    [Fact]
    public async Task DequeExtendOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "from collections import deque\nwith open(\"/r.txt\") as f:\n    d = deque()\n    d.extend(f)\n    return len(d)\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task DequeExtendLeftPreservesOrderOverSuspendingSource()
    {
        await AssertAsyncMatchesSync(
            "from collections import deque\nwith open(\"/r.txt\") as f:\n    d = deque()\n    d.extendleft(f)\n    return [len(d), d[0]]\n",
            new List<object?> { new BigInteger(3), "4\n" });
    }

    [Fact]
    public async Task DequeInPlaceAddOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "from collections import deque\nwith open(\"/r.txt\") as f:\n    d = deque()\n    d += f\n    return len(d)\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task CounterUpdateOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "from collections import Counter\nwith open(\"/r.txt\") as f:\n    c = Counter()\n    c.update(f)\n    return sum(c.values())\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task CounterSubtractOverSuspendingSourceComposes()
    {
        await AssertAsyncMatchesSync(
            "from collections import Counter\nwith open(\"/r.txt\") as f:\n    c = Counter([\"3\\n\", \"1\\n\"])\n    c.subtract(l for l in f)\n    return sum(c.values())\n",
            new BigInteger(-1));
    }

    [Fact]
    public async Task NamedTupleFieldNamesFromSuspendingSourceCompose()
    {
        await AssertAsyncMatchesSync(
            "from collections import namedtuple\nwith open(\"/r.txt\") as f:\n    T = namedtuple(\"T\", (l for l in f), rename=True)\n    return [len(T._fields), T._fields[0], T._fields[2]]\n",
            new List<object?> { new BigInteger(3), "_0", "_2" });
    }

    [Fact]
    public async Task NamedTupleDefaultsFromSuspendingSourceCompose()
    {
        await AssertAsyncMatchesSync(
            "from collections import namedtuple\nwith open(\"/r.txt\") as f:\n    T = namedtuple(\"T\", [\"a\", \"b\", \"c\"], defaults=(int(l) for l in f))\n    u = T(0)\n    return [u[0], u[1], u[2]]\n",
            new List<object?> { new BigInteger(0), new BigInteger(1), new BigInteger(4) });
    }

    [Fact]
    public async Task NamedTupleInvalidFieldNamesRejectInBothModes()
    {
        const string source = "from collections import namedtuple\nwith open(\"/r.txt\") as f:\n    return namedtuple(\"T\", (l for l in f))\n";
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);
        Assert.True(script.IsValid);
        var sync = script.Run(SeedSyncHost());
        Assert.False(sync.Success);
        Assert.Equal("ValueError", sync.Failure?.ExceptionType);
        var asyncResult = await script.RunAsync(SeedDelayedHost());
        Assert.False(asyncResult.Success);
        Assert.Equal(sync.Failure?.ExceptionType, asyncResult.Failure?.ExceptionType);
        Assert.Equal(sync.Failure?.Message, asyncResult.Failure?.Message);
    }

    [Theory]
    [InlineData("with open(\"/r.txt\") as f:\n    x = []\n    x.extend(f)\n    return x\n")]
    [InlineData("with open(\"/r.txt\") as f:\n    x = [9]\n    x += f\n    return x\n")]
    [InlineData("with open(\"/r.txt\") as f:\n    d = {}\n    d.update((l, 1) for l in f)\n    return d\n")]
    [InlineData("with open(\"/r.txt\") as f:\n    d = {}\n    d |= ((l, 1) for l in f)\n    return d\n")]
    [InlineData("with open(\"/r.txt\") as f:\n    s = set()\n    s.update(f)\n    return s\n")]
    [InlineData("with open(\"/r.txt\") as f:\n    s = set()\n    s.intersection_update(f)\n    return s\n")]
    [InlineData("from collections import deque\nwith open(\"/r.txt\") as f:\n    d = deque()\n    d.extend(f)\n    return d\n")]
    [InlineData("from collections import Counter\nwith open(\"/r.txt\") as f:\n    c = Counter()\n    c.update(f)\n    return c\n")]
    [InlineData("from collections import namedtuple\nwith open(\"/r.txt\") as f:\n    return namedtuple(\"T\", (l for l in f), rename=True)\n")]
    public void SyncRunsFailFastWithRunAsyncGuidance(string source)
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);
        Assert.True(script.IsValid);
        var result = script.Run(SeedDelayedHost());
        Assert.False(result.Success);
        Assert.Equal("RuntimeError", result.Failure?.ExceptionType);
        Assert.Contains("use RunAsync", result.Failure?.Message, StringComparison.Ordinal);
    }
}
