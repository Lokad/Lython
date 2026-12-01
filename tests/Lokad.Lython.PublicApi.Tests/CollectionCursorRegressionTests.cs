using System.Numerics;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class CollectionCursorRegressionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReverseDictionaryViewsReadLiveEntriesAndStayExhausted(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import json
            from collections import Counter, defaultdict
            def check(d):
                del d["b"]
                keys = reversed(d.keys())
                values = reversed(d.values())
                items = reversed(d.items())
                d["c"] = 9
                print(next(keys), next(values), next(items))
                d["a"] = 8
                print(next(keys), next(values), next(items))
                print(next(keys, "-"), next(values, "-"), next(items, "-"))
                d["d"] = 7
                print(next(keys, "-"), next(values, "-"), next(items, "-"))
            check({"a": 1, "b": 2, "c": 3})
            check(json.loads('[{"a":1,"b":2,"c":3},{"a":4,"b":5,"c":6}]')[1])
            check(Counter(a=1, b=2, c=3))
            check(defaultdict(int, {"a": 1, "b": 2, "c": 3}))
            class Holder: pass
            holder = Holder()
            holder.a = 1
            holder.b = 2
            holder.c = 3
            check(holder.__dict__)
            """);
        var host = new MockLythonHost();
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        const string expected = "c 9 ('c', 9)\na 8 ('a', 8)\n- - -\n- - -\n";
        Assert.Equal(string.Concat(Enumerable.Repeat(expected, 5)), result.StandardOutput);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoundedDequeDrainsLargeInputAndConsumesZeroCapacitySource(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            from collections import deque
            seen = []
            def source():
                for i in range(3):
                    seen.append(i)
                    yield i
            empty = deque(source(), maxlen=0)
            print(list(empty), seen)
            print(list(deque(range(8192), maxlen=2)))
            """);
        var budget = new LythonMemoryBudget(64 * 1024);
        var options = new LythonRunOptions { MemoryBudget = budget };
        var host = new MockLythonHost();
        using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("[] [0, 1, 2]\n[8190, 8191]\n", result.StandardOutput);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task DequeConstructionJoinsDelayedInputAndReturnsItsAllowance()
    {
        var budget = new LythonMemoryBudget(256 * 1024);
        using var script = new LythonEngine().Compile("""
            from collections import deque
            def source():
                yield 0
                with open('/rows') as rows:
                    for row in rows:
                        yield int(row)
            return list(deque(source(), maxlen=2))
            """, budget);
        var baseline = budget.ReservedBytes;
        var host = new DelayedLythonHost();
        host.SeedFile("/rows", "1\n2\n3\n");
        var entered = host.PauseReadUntilCancellation("/rows");
        using var cancellation = new CancellationTokenSource();
        var pending = script.RunAsync(host, cancellationToken: cancellation.Token);
        try
        {
            Assert.Same(entered, await Task.WhenAny(entered, pending).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(budget.ReservedBytes > baseline);
            cancellation.Cancel();
            using var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
        }
        finally
        {
            cancellation.Cancel();
            using var drained = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(baseline, budget.ReservedBytes);

        var succeedingHost = new DelayedLythonHost();
        succeedingHost.SeedFile("/rows", "1\n2\n3\n");
        using (var result = await script.RunAsync(succeedingHost))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.True(succeedingHost.CompletedAsynchronously > 0);
            Assert.Equal(new List<object?> { new BigInteger(2), new BigInteger(3) }, result.ReturnValue);
        }
        Assert.Equal(baseline, budget.ReservedBytes);
    }
}
