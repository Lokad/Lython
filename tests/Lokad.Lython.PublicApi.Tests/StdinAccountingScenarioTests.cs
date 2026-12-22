using System.Numerics;
using System.Text;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

/// <summary>
/// Standard input admits each decoded line or stream through the execution budget.
/// </summary>
public sealed class StdinAccountingScenarioTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MixedReadersShareReusedHostStorageAndStopAtEof(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import csv, sys
            assert iter(sys.stdin) is sys.stdin
            if has_input:
                assert input() == "header"
                for line in sys.stdin:
                    assert line == "\n"
                    break
                retained = next(sys.stdin)
                assert next(csv.reader(sys.stdin)) == ["two\nlines", "3"]
                assert sys.stdin.read() == "last"
                assert line == "\n" and retained == "café\n"
            assert next(sys.stdin, None) is None
            for _ in range(2):
                try:
                    next(sys.stdin)
                    assert False
                except StopIteration:
                    pass
                try:
                    input()
                    assert False
                except EOFError:
                    pass
                assert sys.stdin.readline() == sys.stdin.read() == ""
            """);
        foreach (var hasInput in new[] { false, true })
        {
            var host = new MockLythonHost();
            var input = new ControlledLines(asynchronous, hasInput ? ["header\n", "\n", "café\n", "\"two\n", "lines\",3\n", "last"] : []);
            host.SetStandardInput(input);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var budget = new LythonMemoryBudget(256 * 1024);
            var options = new LythonRunOptions
            {
                MemoryBudget = budget,
                CancellationToken = timeout.Token,
                Globals = new Dictionary<string, object?> { ["has_input"] = hasInput }
            };
            if (asynchronous)
            {
                var pending = script.RunAsync(host, options);
                try { await input.Started.WaitAsync(timeout.Token); }
                finally { input.Resume(); }
                using var result = await pending;
                Assert.True(result.Success, $"{result.Failure?.Message} at {result.Failure?.Span}");
            }
            else
            {
                using var result = script.Run(host, options);
                Assert.True(result.Success, $"{result.Failure?.Message} at {result.Failure?.Span}");
            }
            Assert.Equal(0, budget.ReservedBytes);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IterationRequiresInputAndBreakNeverRequestsTheNextLine(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("import sys\nfor line in sys.stdin:\n break\nreturn line");
        var host = new MockLythonHost();
        using (var denied = asynchronous ? await script.RunAsync(host) : script.Run(host))
            Assert.Equal(LythonFailureReason.HostCapabilityUnavailable, denied.FailureAttribution?.Reason);

        var input = new ControlledLines(asynchronous, "line\n", "unavailable");
        host.SetStandardInput(input);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var options = new LythonRunOptions { CancellationToken = timeout.Token };
        using var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("line\n", result.ReturnValue);
        Assert.Equal(1, input.ReadCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StdinIterationSharesItsCursorWithReadlineNextAndCsv(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import csv
            import sys

            assert iter(sys.stdin) is sys.stdin
            assert sys.stdin.__iter__() is sys.stdin
            assert sys.stdin.readline() == "heading\n"
            for line in sys.stdin:
                assert line == "\n"
                break
            assert sys.stdin.__next__() == "name,count\n"
            assert list(csv.reader(sys.stdin)) == [["pear", "2"]]
            assert next(sys.stdin, None) is None
            assert line == "\n"
            """);
        var host = new MockLythonHost();
        var input = new ControlledLines(asynchronous, "heading\n", "\n", "name,count\n", "pear,2");
        host.SetStandardInput(input);
        var budget = new LythonMemoryBudget(128 * 1024);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var options = new LythonRunOptions { MemoryBudget = budget, CancellationToken = cancellation.Token };

        if (asynchronous)
        {
            var pending = script.RunAsync(host, options);
            try
            {
                await input.Started.WaitAsync(cancellation.Token);
                Assert.False(pending.IsCompleted);
                Assert.Equal(2, input.ReadCalls);
            }
            finally { input.Resume(); }
            using var result = await pending;
            Assert.True(result.Success, $"{result.Failure?.Message} ({result.FailureAttribution}) at {result.Failure?.Span}.");
        }
        else
        {
            using var result = script.Run(host, options);
            Assert.True(result.Success, $"{result.Failure?.Message} ({result.FailureAttribution}) at {result.Failure?.Span}.");
        }

        Assert.Equal(4, input.DeliveredLines);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StdinIteratorReadsOnDemandAndRefusesAnOversizedLine(bool asynchronous)
    {
        var host = new MockLythonHost();
        var input = new ControlledLines(false, "first\n", new string('x', 65536), "last\n");
        host.SetStandardInput(input);
        var budget = new LythonMemoryBudget(64 * 1024);
        var options = new LythonRunOptions { MemoryBudget = budget };
        var engine = new LythonEngine();
        using var earlyExit = engine.Compile("import sys\nfor line in sys.stdin:\n assert line == 'first\\n'\n break");
        using (var result = asynchronous ? await earlyExit.RunAsync(host, options) : earlyExit.Run(host, options))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal(1, input.ReadCalls);
        }
        Assert.Equal(0, budget.ReservedBytes);

        using var read = engine.Compile("import sys\ntry:\n next(sys.stdin)\nexcept MemoryError:\n print('suppressed')");
        using (var result = asynchronous ? await read.RunAsync(host, options) : read.Run(host, options))
        {
            Assert.False(result.Success);
            Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
            Assert.True(result.FailureAttribution?.Requested >= 65536);
            Assert.Equal("", result.StandardOutput);
            Assert.Equal(2, input.ReadCalls);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task StdinIterationJoinsCancelledRead()
    {
        var host = new MockLythonHost();
        var input = new ControlledLines(true, "first\n", "second\n") { HoldCleanup = true };
        host.SetStandardInput(input);
        var budget = new LythonMemoryBudget(128 * 1024);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var pending = new LythonEngine().RunAsync("import sys\nfor line in sys.stdin:\n print(line.strip())", host,
            new LythonRunOptions { MemoryBudget = budget, CancellationToken = cancellation.Token });
        try
        {
            await input.Started.WaitAsync(cancellation.Token);
            cancellation.Cancel();
            await input.CleaningUp.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.False(pending.IsCompleted);
        }
        finally { input.Resume(); }

        using (var result = await pending)
        {
            Assert.False(result.Success);
            Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
            Assert.Equal("first\n", result.StandardOutput);
        }
        Assert.Equal(1, input.DeliveredLines);
        Assert.Equal(0, budget.ReservedBytes);
    }

    private sealed class ControlledLines(bool delayed, params string[] lines) : ILythonTextInput, ILythonSynchronousHostCapability
    {
        private readonly byte[] _buffer = new byte[lines.Sum(Encoding.UTF8.GetByteCount)];
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CompletesSynchronously => !delayed;
        public Task Started => _started.Task;
        private readonly TaskCompletionSource _cleaningUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool HoldCleanup { get; init; }
        public Task CleaningUp => _cleaningUp.Task;
        public int ReadCalls { get; private set; }
        public int DeliveredLines { get; private set; }
        public void Resume() => _continue.TrySetResult();

        public async ValueTask<ReadOnlyMemory<byte>?> ReadLineUtf8Async(CancellationToken cancellationToken)
        {
            if (++ReadCalls == 2 && delayed)
            {
                _started.TrySetResult();
                try { await _continue.Task.WaitAsync(cancellationToken); }
                finally
                {
                    if (HoldCleanup)
                    {
                        _cleaningUp.TrySetResult();
                        await _continue.Task;
                    }
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (DeliveredLines == lines.Length) return null;
            return _buffer.AsMemory(0, Encoding.UTF8.GetBytes(lines[DeliveredLines++], _buffer));
        }

        public ValueTask<ReadOnlyMemory<byte>> ReadToEndUtf8Async(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = 0;
            while (DeliveredLines < lines.Length)
                count += Encoding.UTF8.GetBytes(lines[DeliveredLines++], _buffer.AsSpan(count));
            return ValueTask.FromResult<ReadOnlyMemory<byte>>(_buffer.AsMemory(0, count));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadToEndReusesThePendingSuffixWhenTheHostTailIsEmpty(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import shlex, sys
            lexer = shlex.shlex(sys.stdin, posix=True)
            lexer.whitespace_split = True
            assert lexer.get_token() == 'head'
            suffix = sys.stdin.read() if read_all else sys.stdin.readline()
            assert sys.stdin.read() == ''
            return suffix
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var expected = new string('é', 8192) + "\n";
        var linePeak = await RunAsync(readAll: false);
        var allPeak = await RunAsync(readAll: true);
        Assert.True(allPeak <= linePeak + 4096,
            $"Reading only the pending suffix grew the peak from {linePeak} to {allPeak} bytes.");

        async Task<long> RunAsync(bool readAll)
        {
            var host = new MockLythonHost();
            host.SeedStandardInput("head " + expected);
            var budget = new LythonMemoryBudget(256 * 1024);
            var options = new LythonRunOptions
            {
                MemoryBudget = budget,
                Globals = new Dictionary<string, object?> { ["read_all"] = readAll },
            };
            long peak;
            using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
            {
                Assert.True(result.Success, result.Failure?.Message);
                Assert.Equal(expected, result.ReturnValue);
                peak = result.PeakExecutionMemoryBytes;
            }
            Assert.Equal(0, budget.ReservedBytes);
            return peak;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScalarConsumptionReleasesLinesWhileRetainedRemaindersStayReadable(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import shlex, sys
            lexer = shlex.shlex(sys.stdin, posix=True)
            lexer.whitespace_split = True
            assert lexer.get_token() == 'head'
            line = sys.stdin.readline()
            assert lexer.get_token() == 'then'
            assert sys.stdin.read() == '🌍\nlast\n'
            assert line == 'é' * 128 + '\n'
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var comment = "#" + new string('x', 4094) + "\n";
        var shortInputPeak = await RunAsync(commentCount: 1);
        var longerInputPeak = await RunAsync(commentCount: 6);
        Assert.True(longerInputPeak <= shortInputPeak + comment.Length,
            $"Consuming five additional lines grew the peak from {shortInputPeak} to {longerInputPeak} bytes.");

        async Task<long> RunAsync(int commentCount)
        {
            var host = new MockLythonHost();
            host.SeedStandardInput(string.Concat(Enumerable.Repeat(comment, commentCount)) + "head " + new string('é', 128) + "\nthen 🌍\nlast\n");
            var budget = new LythonMemoryBudget(128 * 1024);
            var options = new LythonRunOptions { MemoryBudget = budget };
            long peak;
            using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
            {
                Assert.True(result.Success, $"After seeding {commentCount} comments: {result.Failure?.Message} ({result.FailureAttribution}) at {result.Failure?.Span}.");
                peak = result.PeakExecutionMemoryBytes;
            }
            Assert.Equal(0, budget.ReservedBytes);
            return peak;
        }
    }

    private static MockLythonHost SeededHost()
    {
        var host = new MockLythonHost();
        host.SeedStandardInput(new string('x', 200000) + "\n");
        return host;
    }

    [Fact]
    public async Task OversizedInputLineRespectsBudget()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("v = input()\nreturn len(v)\n");
        Assert.True(script.IsValid);
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) };
        var sync = script.Run(SeededHost(), options);
        Assert.False(sync.Success);
        Assert.Equal("MemoryError", sync.Failure?.ExceptionType);

        var asyncResult = await script.RunAsync(SeededHost(), options);
        Assert.False(asyncResult.Success);
        Assert.Equal("MemoryError", asyncResult.Failure?.ExceptionType);
    }

    [Fact]
    public async Task OversizedStdinReadRespectsBudget()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("import sys\ndata = sys.stdin.read()\nreturn len(data)\n");
        Assert.True(script.IsValid);
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) };
        var sync = script.Run(SeededHost(), options);
        Assert.False(sync.Success);
        Assert.Equal("MemoryError", sync.Failure?.ExceptionType);

        var asyncResult = await script.RunAsync(SeededHost(), options);
        Assert.False(asyncResult.Success);
        Assert.Equal("MemoryError", asyncResult.Failure?.ExceptionType);
    }

    [Fact]
    public async Task RoomyStdinReadsBack()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("v = input()\nreturn len(v)\n");
        Assert.True(script.IsValid);
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(1048576) };
        var expected = new BigInteger(200000);
        var sync = script.Run(SeededHost(), options);
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(SeededHost(), options);
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }
}
