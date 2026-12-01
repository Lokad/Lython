using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class DequeExtensionStreamingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoundedExtensionStreamsAndZeroCapacityStillPulls(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            from collections import deque
            right = deque(maxlen=2)
            right.extend(range(8192))
            left = deque(maxlen=2)
            left.extendleft(range(8192))
            seen = []
            def source():
                for value in range(3):
                    seen.append(value)
                    yield value
            empty = deque(maxlen=0)
            empty.extend(source())
            empty.extendleft(source())
            print(list(right), list(left), list(empty), seen)
            """);
        var budget = new LythonMemoryBudget(64 * 1024);
        var options = new LythonRunOptions { MemoryBudget = budget };
        var host = new MockLythonHost();
        using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("[8190, 8191] [8191, 8190] [] [0, 1, 2, 0, 1, 2]\n", result.StandardOutput);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExactSelfExtensionPreservesOrderAndAliases(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            from collections import deque
            first = [1]
            second = [2]
            right = deque([first, second], maxlen=3)
            right.extend(right)
            left = deque([first, second], maxlen=3)
            left.extendleft(left)
            unbounded = deque([1, 2])
            unbounded.extendleft(unbounded)
            print(list(right), right[1] is first, right[2] is second)
            print(list(left), left[0] is second, left[2] is first)
            print(list(unbounded))
            """);
        var host = new MockLythonHost();
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("[[2], [1], [2]] True True\n[[2], [1], [1]] True True\n[2, 1, 1, 2]\n", result.StandardOutput);
    }

    [Theory]
    [InlineData("extend", "[0, 1]\n[0, 1, 2]\n")]
    [InlineData("extendleft", "[1, 0]\n[2, 1, 0]\n")]
    public async Task SuspendedCustomIteratorSeesAndRetainsPublishedPrefix(string operation, string expected)
    {
        using var script = new LythonEngine().Compile($"""
            from collections import deque
            d = deque([0], maxlen=3)
            class Source:
                index = 0
                def __iter__(self): return self
                def __next__(self):
                    self.index += 1
                    if self.index == 1: return 1
                    if self.index == 2:
                        print(list(d))
                        with open('/values') as data:
                            return int(data.readline())
                    raise ValueError('end with an error')
            try: d.{operation}(Source())
            except ValueError: print(list(d))
            """);
        var host = new DelayedLythonHost();
        host.SeedFile("/values", "2\n");
        using var result = await script.RunAsync(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(expected, result.StandardOutput);
        Assert.True(host.CompletedAsynchronously > 0);
        Assert.Equal(1, host.ClosedFileCount);
    }

    [Fact]
    public async Task ExtensionCancellationAwaitsBorrowedInputCleanup()
    {
        var budget = new LythonMemoryBudget(256 * 1024);
        using var script = new LythonEngine().Compile("""
            from collections import deque
            d = deque([0], maxlen=2)
            def source():
                yield 1
                with open('/values') as data:
                    yield int(data.readline())
            d.extend(source())
            """, budget);
        var baseline = budget.ReservedBytes;
        var host = new DelayedLythonHost();
        host.SeedFile("/values", "2\n");
        var reading = host.PauseReadUntilCancellation("/values");
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.BeforeFileClose = () =>
        {
            closing.TrySetResult();
            return new ValueTask(release.Task);
        };
        using var cancellation = new CancellationTokenSource();
        var pending = script.RunAsync(host, cancellationToken: cancellation.Token);
        try
        {
            await reading.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(pending.IsCompleted);
            Assert.True(budget.ReservedBytes > baseline);
            release.TrySetResult();
            using var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
        }
        finally
        {
            cancellation.Cancel();
            release.TrySetResult();
            using var drained = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(1, host.ClosedFileCount);
        Assert.Equal(baseline, budget.ReservedBytes);
    }
}
