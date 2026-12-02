using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class BinaryFileWindowAndLifecycleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedReadLinesRefundsPrivateLinesAndLeavesRemainingInputReadable(bool asynchronous)
    {
        const int lineLength = 8192;
        var source = new byte[lineLength + 4];
        Array.Fill(source, (byte)'x', 0, lineLength - 1);
        source[lineLength - 1] = (byte)'\n';
        "tail"u8.CopyTo(source.AsSpan(lineLength));
        var budget = new LythonMemoryBudget(256 * 1024);
        long beforeFailure = 0;
        long afterFailure = 0;
        var host = new WindowHost
        {
            MaximumChunk = lineLength,
            OnRead = call =>
            {
                if (call == 2)
                {
                    beforeFailure = budget.ReservedBytes;
                    throw new LythonHostException(LythonHostFailureKind.Transport, "test read failed");
                }
                if (call == 3) afterFailure = budget.ReservedBytes;
            }
        };
        host.Inner.SeedBytes("/source.bin", source);
        using var script = new LythonEngine().Compile($"""
            with open('/source.bin', 'rb') as file:
                try:
                    file.readlines()
                except OSError as failure:
                    assert str(failure) == 'test read failed'
                else:
                    raise AssertionError('readlines unexpectedly succeeded')
                assert file.tell() == {lineLength}
                assert file.read() == b'tail'
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var options = new LythonRunOptions { MemoryBudget = budget };
        using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.True(afterFailure > 0);
            Assert.True(beforeFailure - afterFailure >= lineLength / 2,
                $"Expected the private line to be refunded. During failure: {beforeFailure}; after: {afterFailure}.");
        }
        Assert.Equal(1, host.Inner.ClosedFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyBinaryReadsReuseTheirResultAndPreserveBufferedData(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            with open('/source.bin', 'rb') as file:
                empty = file.read(0)
                assert empty == b'' and file.readline(0) is empty
                assert file.tell() == 0
                assert file.read(1) == b'a'
                assert file.readline(0) is empty and file.tell() == 1
                assert file.readline() == b'\n'
                assert file.read() is empty
                assert next(file, None) is None and file.readlines() == []
                assert file.readline() is empty and file.tell() == 2
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var host = new WindowHost();
        host.Inner.SeedBytes("/source.bin", [97, 10]);
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(1, host.LengthHintReads);
        Assert.Equal(1, host.Inner.ClosedFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WritersSkipReadHintsAndDirectExitReturnsNone(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            def close(stream):
                assert stream.__exit__(None, None, None) is None
                assert stream.closed
            with open('/output.bin', 'wb') as file:
                assert file.tell() == 0
                file.write(b'a')
            file = open('/output.bin', 'ab')
            assert file.tell() == 1
            file.write(b'b')
            close(file)
            text = open('/output.txt', 'w')
            text.write('finished')
            close(text)
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var host = new WindowHost();
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(0, host.LengthHintReads);
        Assert.Equal(3, host.Inner.ClosedFileCount);
        Assert.Equal(new byte[] { 97, 98 }, host.Inner.ReadBytes("/output.bin"));
        Assert.Equal("finished", host.Inner.ReadText("/output.txt"));
    }

    [Fact]
    public async Task SequentialBatchesUseBoundedManagedReadWindows()
    {
        var source = """
            count = 0
            with open('/source.bin', 'rb') as f:
                while True:
                    piece = f.read(4096)
                    if not piece: break
                    count += len(piece)
            print(count)
            """;
        var budget = new LythonMemoryBudget(512 * 1024);
        using var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(source, budget);
        var baseline = budget.ReservedBytes;
        Assert.True(script.IsValid, string.Join("; ", script.Diagnostics));
        foreach (var asynchronous in new[] { false, true })
        {
            var reads = 0;
            var total = 0;
            for (var batch = 0; batch < 256; batch++)
            {
                var host = new MockLythonHost();
                host.SeedBytes("/source.bin", new byte[16 * 1024]);
                var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(128 * 1024) };
                using var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options);
                Assert.True(result.Success, result.Failure?.Message);
                Assert.Equal("16384\n", result.StandardOutput);
                reads += host.RangedReadCount;
                total += 16 * 1024;
                Assert.InRange(host.MaxRangeBytesServed, 1, 16 * 1024);
                result.Dispose();
                Assert.Equal(baseline, budget.ReservedBytes);
            }
            Assert.Equal(4194304, total);
            Assert.True(reads > 250);
        }
        script.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task LinesAndSizedReadsCrossWindowsWithoutTranslation()
    {
        var payload = Enumerable.Repeat((byte)'A', 16 * 1024 - 1)
            .Concat(new byte[] { 13, 10, 255, 0, 10, (byte)'B' }).ToArray();
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            with open('/source.bin','rb') as f:
                line = f.readline()
                print(len(line),line[-2:].hex(),f.tell())
                print(f.read(2).hex(),f.readline().hex(),f.read().hex())
            """);
        Assert.True(script.IsValid);
        foreach (var asynchronous in new[] { false, true })
        {
            var host = new MockLythonHost();
            host.SeedBytes("/source.bin", payload);
            var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("16385 0d0a 16385\nff00 0a 42\n", result.StandardOutput);
        }
    }

    [Fact]
    public async Task ShortHostWindowsDoNotMeanEndOfFile()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            with open('/source.bin','rb') as f:
                print(f.read(7).hex(),f.tell())
                print(f.read(5).hex(),f.tell(),f.read().hex())
            """);
        Assert.True(script.IsValid);
        foreach (var asynchronous in new[] { false, true })
        {
            var host = new WindowHost { MaximumChunk = 3 };
            host.Inner.SeedBytes("/source.bin", Enumerable.Range(0, 10).Select(i => (byte)i).ToArray());
            var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("00010203040506 7\n070809 10 \n", result.StandardOutput);
            Assert.True(host.Inner.RangedReadCount >= 5);
        }
    }

    [Theory]
    [InlineData("open('/output.bin','wb').write(b'abc')", true)]
    [InlineData("open('/output.bin','ab').write(b'abc')", true)]
    [InlineData("f=open('/output.bin','wb'); f.write(b'abc'); return 7", true)]
    [InlineData("f=open('/output.bin','wb'); f.write(b'ab'); f.flush(); f.write(b'c')", true)]
    [InlineData("f=open('/output.bin','wb'); f.write(b'abc'); raise ValueError('original')", false)]
    public async Task UnclosedBinaryWritersFollowExecutionEndPublication(string source, bool success)
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);
        Assert.True(script.IsValid);
        foreach (var asynchronous in new[] { false, true })
        {
            var host = new MockLythonHost();
            var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
            Assert.Equal(success, result.Success);
            Assert.Equal(new byte[] { 97, 98, 99 }, host.ReadBytes("/output.bin"));
            if (!success) Assert.Contains("original", result.Failure?.Message);
        }
    }

    [Fact]
    public async Task UnclosedBinaryWriterAwaitsPublication()
    {
        var host = new DelayedLythonHost();
        var result = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync("open('/output.bin','wb').write(b'abc')", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(new byte[] { 97, 98, 99 }, host.ReadBytes("/output.bin"));
        Assert.True(host.CompletedAsynchronously >= 2);
    }

    private sealed class WindowHost : ILythonHost, ILythonSynchronousHostCapability
    {
        private int _readCalls;
        public MockLythonHost Inner { get; } = new();
        public int MaximumChunk { get; init; } = int.MaxValue;
        public Action<int>? OnRead { get; init; }
        public int LengthHintReads { get; private set; }
        public bool CompletesSynchronously => true;
        public string Cwd => Inner.Cwd;
        public DateTimeOffset LocalNow => Inner.LocalNow;
        public DateTimeOffset UtcNow => Inner.UtcNow;
        public async ValueTask<ILythonByteFile> OpenFileAsync(LythonPathRequest request, LythonFileOpenOptions options,
            ILythonMemoryBudget budget, CancellationToken token)
            => new WindowFile(await Inner.OpenFileAsync(request, options, budget, token), this);
        private sealed class WindowFile(ILythonByteFile file, WindowHost host) : ILythonByteFile, ILythonSynchronousHostCapability
        {
            public bool CompletesSynchronously => true;
            public long Position => file.Position;
            public long? LengthHint
            {
                get { host.LengthHintReads++; return file.LengthHint; }
            }
            public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token)
            {
                host.OnRead?.Invoke(++host._readCalls);
                return file.ReadAsync(buffer[..Math.Min(buffer.Length, host.MaximumChunk)], token);
            }
            public ValueTask<LythonFileWriteResult> WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token) => file.WriteAsync(buffer, token);
            public ValueTask FlushAsync(CancellationToken token) => file.FlushAsync(token);
            public ValueTask DisposeAsync() => file.DisposeAsync();
        }
        public ValueTask<LythonPathStat> StatAsync(LythonPathRequest path, CancellationToken token) => Inner.StatAsync(path, token);
        public ValueTask<bool> ExistsAsync(LythonPathRequest path, CancellationToken token) => Inner.ExistsAsync(path, token);
        public ValueTask<IReadOnlyList<string>> ListDirAsync(LythonPathRequest path, CancellationToken token) => Inner.ListDirAsync(path, token);
        public ValueTask MkDirAsync(LythonPathRequest path, CancellationToken token) => Inner.MkDirAsync(path, token);
        public ValueTask RemoveAsync(LythonPathRequest path, CancellationToken token) => Inner.RemoveAsync(path, token);
        public ValueTask CopyAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken token) => Inner.CopyAsync(source, destination, token);
        public ValueTask MoveAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken token) => Inner.MoveAsync(source, destination, token);
    }
}
