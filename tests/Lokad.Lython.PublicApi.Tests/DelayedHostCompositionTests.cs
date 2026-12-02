using System.Numerics;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

/// <summary>
/// H01: composed operations suspend through the async host boundary instead
/// of consuming async file capabilities synchronously. Enumerate/zip drive
/// async cursors, json.load reads asynchronously, and strict zip peeks tails
/// asynchronously; every run below completes at least one read asynchronously.
/// Investigation #4 extends the same composition to generator outers and the
/// dict/Counter/defaultdict/deque/bytes/join/fromkeys materializers, with
/// math/time constructors over host-derived values; synchronous runs keep
/// failing fast with RunAsync guidance instead of wedging.
/// </summary>
public sealed class DelayedHostCompositionTests
{
    [Fact]
    public async Task OperatorCallForwardsKeywordsThroughSuspendingTarget()
    {
        using var script = new LythonEngine().Compile("""
            import operator
            def read_value(base, *, multiplier):
                with open('/value') as source:
                    return base + int(source.read()) * multiplier
            return operator.call(read_value, 2, multiplier=4)
            """);
        Assert.True(script.IsValid);
        var host = new DelayedLythonHost();
        host.SeedFile("/value", "3");
        var budget = new LythonMemoryBudget(1024 * 1024);
        using (var result = await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget }))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal(new BigInteger(14), result.ReturnValue);
        }
        Assert.True(host.CompletedAsynchronously > 0);
        Assert.Equal(1, host.ClosedFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task DelayedAsyncEnumerateOverOpenFile()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
            with open("/s.txt") as f:
                pairs = [(i, line) for i, line in enumerate(f)]
            return [len(pairs), pairs[0][0], pairs[0][1], pairs[2][0], pairs[2][1]]
            """);
        Assert.True(script.IsValid);
        var host = new DelayedLythonHost();
        host.SeedFile("/s.txt", "a\nb\nc\n");
        var result = await script.RunAsync(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(new List<object?> { new BigInteger(3), new BigInteger(0), "a\n", new BigInteger(2), "c\n" }, result.ReturnValue);
        Assert.True(host.CompletedAsynchronously > 0);
    }

    [Fact]
    public async Task DelayedGeneratorOuterSharesTheNativeIteratorPosition()
    {
        using var script = new LythonEngine().Compile("""
            shared = []
            other = []
            def choose(line):
                return shared if line == 'a\n' else other
            with open('/choices') as f:
                source = map(choose, f)
                items = (item for item in source)
                first = next(items)
                second = next(source)
                remaining = list(items)
            print(first is shared, second is other, len(remaining), remaining[0] is shared)
            """);
        Assert.True(script.IsValid);
        var host = new DelayedLythonHost();
        host.SeedFile("/choices", "a\nb\na\n");
        var budget = new LythonMemoryBudget(1024 * 1024);
        using (var result = await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget }))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("True True 1 True\n", result.StandardOutput);
        }
        Assert.True(host.CompletedAsynchronously > 0);
        Assert.Equal(1, host.ClosedFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task DelayedAsyncJsonLoadOverOpenFile()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
            import json
            with open("/v.json") as f:
                value = json.load(f)
            return [value["a"], value["b"]]
            """);
        Assert.True(script.IsValid);
        var host = new DelayedLythonHost();
        host.SeedFile("/v.json", "{\"a\": 1, \"b\": \"x\"}");
        var result = await script.RunAsync(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(new List<object?> { new BigInteger(1), "x" }, result.ReturnValue);
        Assert.True(host.CompletedAsynchronously > 0);
    }

    [Fact]
    public async Task DelayedAsyncZipOverTwoDictReaders()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
            import csv
            with open("/a.csv") as before, open("/b.csv") as after:
                n = 0
                for a, b in zip(csv.DictReader(before), csv.DictReader(after)):
                    n = n + 1
            return n
            """);
        Assert.True(script.IsValid);
        var host = new DelayedLythonHost();
        host.SeedFile("/a.csv", "id,pad\n0,y\n1,y\n");
        host.SeedFile("/b.csv", "id,pad\n0,z\n1,z\n");
        var result = await script.RunAsync(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(new BigInteger(2), result.ReturnValue);
        Assert.True(host.CompletedAsynchronously > 0);
    }

    [Fact]
    public async Task DelayedAsyncStrictZipReportsLongerTail()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
            import csv
            def scan(one, two):
                a = None
                b = None
                last_a = last_b = None
                try:
                    for a, b in zip(csv.DictReader(one), csv.DictReader(two), strict=True):
                        last_a = a
                        last_b = b
                    return "no-error"
                except ValueError:
                    assert a is not None and a is last_a and b is last_b
                    return "longer"
            with open("/c.csv") as one, open("/d.csv") as two:
                return scan(one, two)
            """);
        Assert.True(script.IsValid);
        var host = new DelayedLythonHost();
        host.SeedFile("/c.csv", "id\n0\n");
        host.SeedFile("/d.csv", "id\n0\n1\n");
        var result = await script.RunAsync(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("longer", result.ReturnValue);
        Assert.True(host.CompletedAsynchronously > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledZipUnpackUnwindsAWaitingPartialRowOrStrictProbe(bool strictProbe)
    {
        var strict = strictProbe ? "True" : "False";
        using var script = new LythonEngine().Compile($$"""
            def first():
                print('left advanced')
                if not {{strict}}:
                    yield ['retained']
            with open('/paused') as later:
                for left, right in zip(first(), later, strict={{strict}}):
                    print('row published')
            """);
        Assert.True(script.IsValid);
        var host = new DelayedLythonHost();
        host.SeedFile("/paused", "right\n");
        var reached = host.PauseReadUntilCancellation("/paused");
        using var cancel = new CancellationTokenSource();
        var budget = new LythonMemoryBudget(1024 * 1024);
        var pending = script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget }, cancel.Token);
        try
        {
            await reached.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(pending.IsCompleted);
            Assert.True(budget.ReservedBytes > 0);
            cancel.Cancel();
            using var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(result.Success);
            Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
            Assert.Equal("left advanced\n", result.StandardOutput);
        }
        finally
        {
            cancel.Cancel();
            using var drained = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Equal(1, host.ClosedFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    private static DelayedLythonHost SeedCompositionHost()
    {
        var host = new DelayedLythonHost();
        host.SeedFile("/r.txt", "3\n1\n4\n1\n5\n");
        host.SeedFile("/n.txt", "3\n1\n4\n");
        host.SeedFile("/d.txt", "2020-01-02");
        return host;
    }

    private static MockLythonHost SeedCompositionSyncHost()
    {
        var host = new MockLythonHost();
        host.SeedFile("/r.txt", "3\n1\n4\n1\n5\n");
        host.SeedFile("/n.txt", "3\n1\n4\n");
        host.SeedFile("/d.txt", "2020-01-02");
        return host;
    }

    private static async Task AssertAsyncMatchesSync(string source, object? expected)
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);
        Assert.True(script.IsValid, string.Join("|", script.Diagnostics.Select(diagnostic => diagnostic.Code + ":" + diagnostic.Message)));

        var sync = script.Run(SeedCompositionSyncHost());
        Assert.True(sync.Success, sync.Failure?.Message);

        var delayed = SeedCompositionHost();
        var asyncResult = await script.RunAsync(delayed);
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.True(delayed.CompletedAsynchronously > 0);
        Assert.Equal(sync.ReturnValue, asyncResult.ReturnValue);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task NamedPowerCallsShareTheBinaryPowerSlots()
    {
        await AssertAsyncMatchesSync("""
            import operator

            class Base:
                def __pow__(self, exponent):
                    with open('/r.txt') as source:
                        return 'power:' + next(source).strip()

            class Reflected(Base):
                def __rpow__(self, other): return 'reflected'

            x = Base()
            x.__pow__ = lambda exponent: 'instance shadow'
            values = [x ** 2, pow(x, 2), pow(x, 2, None), operator.pow(x, 2), pow(x, Reflected())]
            return '|'.join(values)
            """, "power:3|power:3|power:3|power:3|reflected");
    }

    [Fact]
    public async Task RoundDispatchAwaitsTypeSlotAndNativeDigits()
    {
        await AssertAsyncMatchesSync("""
            calls = []

            class Digits:
                def __index__(self):
                    calls.append('index')
                    with open('/r.txt') as source:
                        return int(next(source))

            class Rounder:
                @property
                def __round__(self):
                    with open('/r.txt') as source:
                        label = next(source).strip()
                    return lambda *arguments: label + ':' + str(len(arguments))

            class Base:
                def __round__(self): return 'type slot'

            class Plain: pass

            digits = Digits()
            x = Base()
            x.__round__ = lambda: 'instance shadow'
            assert round(x) == 'type slot'
            assert round(Rounder(), None) == '3:0'
            assert round(Rounder(), digits) == '3:1'
            try:
                round(Plain(), digits)
            except TypeError:
                assert calls == []
            else:
                assert False
            assert round(1.23456, digits) == 1.235
            return calls == ['index']
            """, true);
    }

    [Fact]
    public async Task GenexpOuterSuspendsPerPull()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    return sum(1 for line in f)\n",
            new BigInteger(5));
    }

    [Fact]
    public async Task DictFromSuspendingIteratorComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    return dict(enumerate(f))[0]\n",
            "3\n");
    }

    [Fact]
    public async Task CounterFromSuspendingIteratorComposes()
    {
        await AssertAsyncMatchesSync(
            "from collections import Counter\nwith open(\"/r.txt\") as f:\n    return Counter(f)[\"1\\n\"]\n",
            new BigInteger(2));
    }

    [Fact]
    public async Task CounterTotalUsesSumSemanticsAndAwaitsAddition()
    {
        await AssertAsyncMatchesSync("""
            from collections import Counter

            class Term:
                def __radd__(self, total):
                    with open('/r.txt') as source:
                        return total + int(next(source))

            class MutatingTerm:
                def __radd__(self, total):
                    changing['new'] = 1
                    return total

            changing = Counter(first=MutatingTerm(), second=2)
            changed = False
            try:
                changing.total()
            except RuntimeError:
                changed = True

            compensated = Counter(a=1e16, b=1.0, c=-1e16).total()
            return (compensated == 1.0 and changed and Counter(a=Term(), b=2).total() == 5)
            """, true);
    }

    [Fact]
    public async Task DefaultDictFromSuspendingPairsComposes()
    {
        await AssertAsyncMatchesSync(
            "from collections import defaultdict\nwith open(\"/r.txt\") as f:\n    d = defaultdict(int, ((line, 1) for line in f))\n    return [len(d), d[\"1\\n\"]]\n",
            new List<object?> { new BigInteger(4), new BigInteger(1) });
    }

    [Theory]
    [InlineData("d[key]")]
    [InlineData("d.__getitem__(key)")]
    [InlineData("operator.getitem(d, key)")]
    [InlineData("ChainMap(d, {key: ['parent']})[key]")]
    [InlineData("ChainMap(d).__getitem__(key)")]
    [InlineData("d[1:2]", "slice(1, 2)")]
    public async Task DefaultDictSubscriptionAwaitsFactoryAndPublishesItsValue(string lookup, string key = "'value'")
    {
        await AssertAsyncMatchesSync($$"""
            from collections import ChainMap, defaultdict
            import operator
            key = {{key}}
            calls = []
            def failing():
                with open('/r.txt') as source:
                    source.readline()
                raise ValueError('factory failed')
            def factory():
                calls.append('factory')
                with open('/r.txt') as source:
                    result = [source.readline()]
                d[key] = ['reentrant write']
                d.default_factory = None
                return result
            d = defaultdict(failing)
            assert d.get(key) is None
            try: d[key]
            except ValueError as error: assert str(error) == 'factory failed'
            else: raise AssertionError('factory succeeded')
            assert key not in d
            d.default_factory = factory
            value = {{lookup}}
            assert value is d[key]
            assert calls == ['factory']
            return value
            """, new List<object?> { "3\n" });
    }

    [Fact]
    public async Task CancelledDefaultDictFactoryReturnsTheBorrowedAllowance()
    {
        using var script = new LythonEngine().Compile("""
            from collections import defaultdict
            def factory():
                with open('/paused') as source:
                    return source.read()
            d = defaultdict(factory)
            d['value']
            print('published')
            """);
        Assert.True(script.IsValid);
        var host = new DelayedLythonHost();
        host.SeedFile("/paused", "pending");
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
            Assert.Empty(result.StandardOutput);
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
    public async Task DequeFromSuspendingIteratorComposes()
    {
        await AssertAsyncMatchesSync(
            "from collections import deque\nwith open(\"/r.txt\") as f:\n    return len(deque(f))\n",
            new BigInteger(5));
    }

    [Fact]
    public async Task BytesFromSuspendingOperandsComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/n.txt\") as f:\n    return len(bytes(int(x) for x in f))\n",
            new BigInteger(3));
    }

    [Fact]
    public async Task JoinOverSuspendingIteratorComposes()
    {
        await AssertAsyncMatchesSync(
            "with open(\"/r.txt\") as f:\n    return \"|\".join(line.strip() for line in f)\n",
            "3|1|4|1|5");
    }

    [Theory]
    [InlineData("dict")]
    [InlineData("{}")]
    public async Task FromKeysOverSuspendingIteratorComposes(string receiver)
    {
        await AssertAsyncMatchesSync(
            $"with open(\"/r.txt\") as f:\n    return len({receiver}.fromkeys(f))\n",
            new BigInteger(4));
    }

    [Fact]
    public async Task MathAndTimeConstructorsOverHostValuesCompose()
    {
        await AssertAsyncMatchesSync(
            "import datetime\nimport math\nwith open(\"/d.txt\") as f:\n    day = datetime.date.fromisoformat(f.read().strip()).isoformat()\nwith open(\"/n.txt\") as f:\n    total = math.fsum(int(x) for x in f)\nreturn [day, total]\n",
            new List<object?> { "2020-01-02", 8.0 });
    }

    [Theory]
    [InlineData("dist", "1.0")]
    [InlineData("sumprod", "2")]
    public async Task MathPairedOperationsAwaitIteratorCreation(string operation, string expected)
    {
        await AssertAsyncMatchesSync($$"""
            import math
            class Coordinate:
                def __init__(self, value):
                    self.value = value
                def __iter__(self):
                    with open('/r.txt') as stream:
                        stream.read()
                    return iter([self.value])
            return str(math.{{operation}}(Coordinate(1), Coordinate(2)))
            """, expected);
    }

    [Fact]
    public async Task DictViewIsDisjointAwaitsIterationAndItemEquality()
    {
        await AssertAsyncMatchesSync("""
            seen = []
            class Source:
                def __init__(self, value):
                    self.value = value
                def __iter__(self):
                    with open('/r.txt') as stream:
                        seen.append(stream.readline().strip())
                    return iter([self.value])
            class Value:
                def __eq__(self, other):
                    with open('/r.txt') as stream:
                        seen.append('eq')
                        return stream.readline().strip() == other
            data = {'match': Value()}
            assert not data.keys().isdisjoint(Source('match'))
            assert not data.items().isdisjoint(Source(('match', '3')))
            return seen
            """, new List<object?> { "3", "3", "eq" });
    }

    [Fact]
    public async Task SetIsDisjointAwaitsCallbacksAndReusesExactSetHashes()
    {
        await AssertAsyncMatchesSync("""
            seen = []

            class Key:
                def __init__(self, label):
                    self.label = label
                def __hash__(self):
                    seen.append('hash ' + self.label)
                    return 1
                def __eq__(self, other):
                    with open('/r.txt') as stream:
                        seen.append(self.label + ' ' + other.label + ' ' + stream.readline().strip())
                    return self.label == other.label

            class Source:
                def __iter__(self):
                    with open('/r.txt') as stream:
                        seen.append('iter ' + stream.readline().strip())
                    return iter([right_key])

            left = {Key('left')}
            right_key = Key('right')
            right = {right_key}
            larger = {right_key, 2}
            seen.clear()
            assert left.isdisjoint(right)
            assert left.isdisjoint(larger)
            assert not left.isdisjoint(left)
            assert left.isdisjoint(Source())
            return seen
            """, new List<object?> { "left right 3", "right left 3", "iter 3", "hash right", "left right 3" });
    }

    [Fact]
    public async Task DequeSearchStopsAtItsBoundAndPreservesCallbackResults()
    {
        await AssertAsyncMatchesSync("""
            from collections import deque

            class Missing:
                def __repr__(self):
                    with open('/r.txt') as stream:
                        return 'missing ' + stream.readline().strip()

            class Mutator:
                def __init__(self, owner, matches):
                    self.owner = owner
                    self.matches = matches
                def __eq__(self, other):
                    self.owner.append(99)
                    return self.matches

            q = deque([0])
            q.append(Mutator(q, False))
            seen = []
            try:
                q.index(Missing(), 0, 1)
            except ValueError as error:
                seen.append(str(error))
            assert len(q) == 2
            try:
                q.index(2, 1, 2)
            except RuntimeError as error:
                seen.append(str(error))
            q.clear()
            q.append(Mutator(q, True))
            assert q.index(2, 0, 1) == 0
            try:
                q.remove(2)
            except IndexError as error:
                seen.append(str(error))
            q.clear()
            try:
                q.remove(Missing())
            except ValueError as error:
                seen.append(str(error))
            return seen
            """, new List<object?> { "missing 3 is not in deque", "deque mutated during iteration",
                "deque mutated during iteration", "missing 3 is not in deque" });
    }

    [Fact]
    public async Task DequeRotateAwaitsIndexWithoutChangingArgumentDiagnostics()
    {
        await AssertAsyncMatchesSync("""
            from collections import deque

            class Offset:
                def __index__(self):
                    with open('/r.txt') as stream:
                        return int(stream.readline())

            queue = deque([1, 2, 3, 4])
            queue.rotate(Offset())
            assert list(queue) == [2, 3, 4, 1]
            queue.rotate()
            try:
                queue.rotate('bad')
            except TypeError as error:
                return [str(error), list(queue)]
            """, new List<object?> { "'str' object cannot be interpreted as an integer",
                new List<object?> { BigInteger.One, new BigInteger(2), new BigInteger(3), new BigInteger(4) } });
    }

    [Fact]
    public async Task AttrGetterAwaitsEachDottedAttributeInOrder()
    {
        await AssertAsyncMatchesSync("""
            import operator
            seen = []

            class Child:
                @property
                def value(self):
                    with open('/r.txt') as stream:
                        seen.append(stream.readline().strip())
                    return 'value'

            class Root:
                @property
                def child(self):
                    seen.append('child')
                    return Child()

            get = operator.attrgetter('child.value', 'child.value')
            first, second = get(Root())
            return [first, second, seen]
            """, new List<object?> { "value", "value", new List<object?> { "child", "3", "child", "3" } });
    }

    [Fact]
    public async Task ZipValidatesKeywordsBeforeAwaitingTruthAndAcquiringSources()
    {
        await AssertAsyncMatchesSync("""
            seen = []

            class Strict:
                def __bool__(self):
                    with open('/r.txt') as stream:
                        seen.append('strict ' + stream.readline().strip())
                    return False

            class Source:
                def __init__(self, label, values):
                    self.label = label
                    self.values = values
                def __iter__(self):
                    with open('/r.txt') as stream:
                        seen.append(self.label + ' ' + stream.readline().strip())
                    return iter(self.values)

            def rows(options):
                return list(zip(Source('left', [1, 2]), Source('right', [3]), **options))

            try:
                rows({'strict': Strict(), 'bad': True})
            except TypeError:
                assert seen == []

            result = rows({'strict': Strict()})
            assert result == [(1, 3)]
            return seen
            """, new List<object?> { "strict 3", "left 3", "right 3" });
    }

    [Fact]
    public async Task EnumerateAwaitsIndexBeforeAcquiringItsSource()
    {
        await AssertAsyncMatchesSync("""
            seen = []

            class Start:
                def __index__(self):
                    with open('/r.txt') as stream:
                        seen.append('index')
                        return int(stream.readline())

            class Source:
                def __iter__(self):
                    with open('/r.txt') as stream:
                        seen.append('source')
                        return iter([stream.readline().strip(), 'next'])

            def enumerate_with(start):
                return enumerate(Source(), start)

            try:
                enumerate_with('bad')
            except TypeError:
                assert seen == []

            rows = enumerate_with(Start())
            assert seen == ['index', 'source']
            assert list(rows) == [(3, '3'), (4, 'next')]
            return seen
            """, new List<object?> { "index", "source" });
    }

    [Fact]
    public async Task SetNameAwaitsBindingAndKeepsTheOriginalClassDeclarations()
    {
        await AssertAsyncMatchesSync("""
            seen = []

            class Hook:
                def __get__(self, instance, owner):
                    with open('/r.txt') as stream:
                        seen.append('bind ' + stream.readline().strip())
                    return instance.set_name

            class Descriptor:
                __set_name__ = Hook()
                def __init__(self, label):
                    self.label = label
                def set_name(self, owner, name):
                    assert owner.identity() is owner
                    with open('/r.txt') as stream:
                        seen.append(name + ' ' + self.label + ' ' + stream.readline().strip())
                    if name == 'first':
                        owner.second = Descriptor('replacement')
                        del owner.third
                        owner.later = Descriptor('added')

            class Owner:
                first = Descriptor('one')
                second = Descriptor('two')
                third = Descriptor('three')
                @staticmethod
                def identity():
                    return __class__

            assert Owner.second.label == 'replacement'
            assert Owner.later.label == 'added'
            assert not hasattr(Owner, 'third')
            return seen
            """, new List<object?> { "bind 3", "first one 3", "bind 3", "second two 3", "bind 3", "third three 3" });
    }

    [Fact]
    public async Task InitSubclassAwaitsClassDescriptorBindingAndForwardsKeywords()
    {
        await AssertAsyncMatchesSync("""
            seen = []

            class Hook:
                def __get__(self, instance, owner):
                    assert instance is None
                    with open('/r.txt') as stream:
                        seen.append(owner.__name__ + ' ' + stream.readline().strip())
                    def callback(*, tag):
                        with open('/r.txt') as stream:
                            seen.append(tag + ' ' + stream.readline().strip())
                    return callback

            class Base:
                __init_subclass__ = Hook()
            class Derived(Base, tag='blue'):
                seen.append('body')
            return seen
            """, new List<object?> { "body", "Derived 3", "blue 3" });
    }

    [Fact]
    public async Task TeeAcquiresItsIteratorOnceBeforeReturningAndSkipsZeroForks()
    {
        await AssertAsyncMatchesSync("""
            from itertools import tee
            entered = []
            class Source:
                def __iter__(self):
                    entered.append(True)
                    with open('/r.txt') as stream:
                        line = stream.readline()
                    return iter([line])
            assert tee(Source(), 0) == ()
            assert entered == []
            left, right = tee(Source())
            assert entered == [True]
            return [next(left), next(right), len(entered)]
            """, new List<object?> { "3\n", "3\n", BigInteger.One });
    }

    [Fact]
    public async Task PairwiseEndsButAccumulateRecoversAfterSourceError()
    {
        await AssertAsyncMatchesSync("""
            from itertools import accumulate, pairwise

            class Source:
                def __init__(self, fail_at):
                    self.fail_at = fail_at
                    self.index = 0
                def __iter__(self):
                    return self
                def __next__(self):
                    with open('/r.txt') as stream:
                        stream.readline()
                    self.index += 1
                    if self.index == self.fail_at:
                        raise ValueError('source failure')
                    return self.index

            def expect_source_error(iterator):
                try:
                    next(iterator)
                except ValueError as error:
                    assert str(error) == 'source failure'
                    return
                assert False

            for fail_at in (1, 2):
                source = Source(fail_at)
                pairs = pairwise(source)
                expect_source_error(pairs)
                assert next(pairs, 'end') == 'end'
                assert next(source) == fail_at + 1

            total = accumulate(Source(1))
            expect_source_error(total)
            assert next(total) == 2 and next(total) == 5

            total = accumulate(Source(2))
            assert next(total) == 1
            expect_source_error(total)
            assert next(total) == 4
            return True
            """, true);
    }

    [Theory]
    [InlineData("with open(\"/r.txt\") as f:\n    return sorted(f)\n")]
    [InlineData("with open(\"/r.txt\") as f:\n    return dict(enumerate(f))\n")]
    [InlineData("from collections import Counter\nwith open(\"/r.txt\") as f:\n    return Counter(f)\n")]
    [InlineData("with open(\"/r.txt\") as f:\n    return \"|\".join(f)\n")]
    public void SyncRunsFailFastWithRunAsyncGuidance(string source)
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);
        Assert.True(script.IsValid);
        var result = script.Run(SeedCompositionHost());
        Assert.False(result.Success);
        Assert.Equal("RuntimeError", result.Failure?.ExceptionType);
        Assert.Contains("use RunAsync", result.Failure?.Message, StringComparison.Ordinal);
    }
}
