using System.IO.Compression;
using System.Numerics;
using System.Text;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

/// <summary>
/// Z2 read surface: <c>is_zipfile</c>, <c>ZipInfo</c>, and read-only
/// <c>ZipFile</c> (listing, lookup, governed reads, validation, lifecycle)
/// against the trusted fixture catalog in both execution modes.
/// </summary>
public sealed class ZipReadSurfaceTests
{
    private static readonly string CasesRoot = FindCasesRoot();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidationReusesAllowanceForOneDecodedMemberAtATime(bool asynchronous)
    {
        const int memberBytes = 64 * 1024;
        using var buffer = new MemoryStream();
        using (var fixture = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var data = new byte[memberBytes];
            foreach (var name in new[] { "first", "second" })
            {
                using var member = fixture.CreateEntry(name, CompressionLevel.Fastest).Open();
                member.Write(data);
            }
        }

        using var script = new LythonEngine().Compile("""
            import zipfile
            with zipfile.ZipFile('/t.zip') as archive:
                print('ready')
                assert archive.testzip() is None
                assert archive.testzip() is None
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        const long limit = 1024 * 1024;
        var budget = new LythonMemoryBudget(limit);
        var host = new MockLythonHost();
        host.SeedBytes("/t.zip", buffer.ToArray());
        ILythonMemoryReservation? padding = null;
        host.OnStandardOutputWrite = () =>
        {
            if (padding is null)
                Assert.True(budget.TryReserve(limit - budget.ReservedBytes - memberBytes - 8192, out padding));
        };
        var options = new LythonRunOptions { MemoryBudget = budget };
        try
        {
            using var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options);
            Assert.NotNull(padding);
            Assert.True(result.Success, $"{result.Failure?.Message} ({result.FailureAttribution})");
        }
        finally { padding?.Dispose(); }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractAllAwaitsMemberSelectionBeforeWriting(bool cancel)
    {
        using var script = new LythonEngine().Compile("""
            import zipfile
            def members():
                yield 'first'
                with open('/selection') as selection:
                    yield selection.read()
            with zipfile.ZipFile('/t.zip') as archive:
                archive.extractall('/out', members=members())
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var host = new DelayedLythonHost();
        host.SeedBytes("/t.zip", BuildRawArchive(("first"u8.ToArray(), 0, 0, [1]), ("second"u8.ToArray(), 0, 0, [2])));
        host.SeedFile("/selection", "second");
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var started = cancel ? host.PauseReadUntilCancellation("/selection") : null;
        var pending = script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget, CancellationToken = cancellation.Token });
        var destination = new LythonPathRequest("/out", "/");
        if (started is not null)
        {
            await started.WaitAsync(cancellation.Token);
            Assert.False(pending.IsCompleted);
            Assert.False(await host.ExistsAsync(destination, cancellation.Token));
            cancellation.Cancel();
        }
        using (var result = await pending)
        {
            if (cancel)
            {
                Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
                Assert.False(await host.ExistsAsync(destination, CancellationToken.None));
            }
            else
            {
                Assert.True(result.Success, result.Failure?.Message);
                Assert.Equal(new byte[] { 1 }, host.ReadBytes("/out/first"));
                Assert.Equal(new byte[] { 2 }, host.ReadBytes("/out/second"));
            }
            Assert.True(host.CompletedAsynchronously > 0);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    private static string FindCasesRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "tests", "Fixtures", "zipfile", "cases");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            "Could not locate tests/Fixtures/zipfile/cases from " + AppContext.BaseDirectory);
    }

    private static MockLythonHost SeedFixture(string caseId, string path = "/t.zip")
    {
        var host = new MockLythonHost();
        host.SeedWorkbook(path, File.ReadAllBytes(Path.Combine(CasesRoot, caseId, "input.zip")));
        return host;
    }

    private static byte[] BuildRawArchive(params (byte[] Name, ushort Flags, ushort Method, byte[] Content)[] records)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            var offsets = new List<long>();
            foreach (var (name, flags, method, content) in records)
            {
                offsets.Add(stream.Position);
                var crc = ComputeCrc32(content);
                writer.Write(0x04034B50u);
                writer.Write((ushort)20);
                writer.Write(flags);
                writer.Write(method);
                writer.Write((ushort)0x5C64);
                writer.Write((ushort)0xD938);
                writer.Write(crc);
                writer.Write((uint)content.Length);
                writer.Write((uint)content.Length);
                writer.Write((ushort)name.Length);
                writer.Write((ushort)0);
                writer.Write(name);
                writer.Write(content);
            }

            var directoryOffset = stream.Position;
            for (var i = 0; i < records.Length; i++)
            {
                var (name, flags, method, content) = records[i];
                var crc = ComputeCrc32(content);
                writer.Write(0x02014B50u);
                writer.Write((ushort)20);
                writer.Write((ushort)20);
                writer.Write(flags);
                writer.Write(method);
                writer.Write((ushort)0x5C64);
                writer.Write((ushort)0xD938);
                writer.Write(crc);
                writer.Write((uint)content.Length);
                writer.Write((uint)content.Length);
                writer.Write((ushort)name.Length);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write(0u);
                writer.Write((uint)offsets[i]);
                writer.Write(name);
            }

            var directorySize = stream.Position - directoryOffset;
            writer.Write(0x06054B50u);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)records.Length);
            writer.Write((ushort)records.Length);
            writer.Write((uint)directorySize);
            writer.Write((uint)directoryOffset);
            writer.Write((ushort)0);
        }

        return stream.ToArray();
    }

    private static uint ComputeCrc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 1 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }








































    [Fact]
    public async Task WriterHonorsRunCancellation()
    {
        var host = new DelayedLythonHost("/");
        using var cancellation = new CancellationTokenSource();
        // Park archive publication until cancellation fires, so it provably
        // lands mid-operation instead of racing run startup.
        var publishStarted = host.PauseWriteUntilCancellation("/out.zip");
        var task = new LythonEngine(Utf8RegexProvider.Instance).RunAsync(
            """
import zipfile
with zipfile.ZipFile("/out.zip", "w") as archive:
    handle = archive.open("a.txt", "w")
    for i in range(200):
        handle.write(b"Z")
    handle.close()
return 1
""",
            host,
            cancellationToken: cancellation.Token);
        await publishStarted.WaitAsync(TimeSpan.FromSeconds(30));
        cancellation.Cancel();
        var result = await task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(result.Success);
        Assert.Equal("RuntimeError", result.Failure?.ExceptionType);
        Assert.Contains("execution canceled", result.Failure?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriterCancellationWithOpenMemberPropagatesCancellation()
        => await AssertWriterCancellationWithOpenMember(1);

    internal static async Task AssertWriterCancellationWithOpenMember(int writes)
    {
        // Await a host operation inside the write loop with the member open.
        // Cancellation must win over the open-handle lifecycle error.
        var host = new MockLythonHost();
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.UseSubprocessHandler(async (request, token) =>
        {
            opened.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new LythonSubprocessResult(0, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, request.MemoryBudget!.CreateScope());
        });
        using var cancellation = new CancellationTokenSource();
        var task = new LythonEngine(Utf8RegexProvider.Instance).RunAsync(
            $"""
import zipfile, subprocess
with zipfile.ZipFile("/out.zip", "w") as archive:
    handle = archive.open("a.txt", "w")
    for i in range({writes}):
        handle.write(b"Z")
        if i == {writes - 1}:
            subprocess.run(["hold"])
    handle.close()
return 1
""",
            host,
            cancellationToken: cancellation.Token);
        LythonExecutionResult? result = null;
        try
        {
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(task.IsCompleted);
            cancellation.Cancel();
            result = await task.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.False(result.Success);
            Assert.Equal("RuntimeError", result.Failure?.ExceptionType);
            Assert.Contains("execution canceled", result.Failure?.Message, StringComparison.Ordinal);
        }
        finally
        {
            cancellation.Cancel();
            (result ?? await task.WaitAsync(TimeSpan.FromSeconds(60))).Dispose();
        }
    }

    [Fact]
    public async Task ZipMemberReadlineWithHugeSizeStaysBounded()
    {
        // R05: readline must clamp the requested size against remaining bytes before
        // addition, so cursor 1 plus 2147483647 cannot overflow into a CLR range failure.
        const string scriptText = """
            import zipfile
            with zipfile.ZipFile("/r05.zip", "w") as archive:
                archive.writestr("a.txt", bytes([97, 98, 99, 10]))
            with zipfile.ZipFile("/r05.zip") as archive:
                with archive.open("a.txt") as f:
                    first = f.read(1)
                    rest = f.readline(2147483647)
                    eof = f.readline(2147483647)
                    zero = f.readline(0)
                with archive.open("a.txt") as g:
                    neg = g.readline(-1)
                    after = g.readline(10)
                with archive.open("a.txt") as h:
                    huge0 = h.readline(2147483647)
                return [first, rest, eof, zero, neg, after, huge0]
            """;
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(scriptText);
        Assert.True(script.IsValid);
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        CheckR05Bounded(sync.ReturnValue);
        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        CheckR05Bounded(asyncResult.ReturnValue);
    }

    private static void CheckR05Bounded(object? value)
    {
        var values = Assert.IsType<List<object?>>(value);
        Assert.Equal(7, values.Count);
        Assert.Equal(new byte[] { 97 }, Assert.IsType<byte[]>(values[0]));
        Assert.Equal(new byte[] { 98, 99, 10 }, Assert.IsType<byte[]>(values[1]));
        Assert.Equal(Array.Empty<byte>(), Assert.IsType<byte[]>(values[2]));
        Assert.Equal(Array.Empty<byte>(), Assert.IsType<byte[]>(values[3]));
        Assert.Equal(new byte[] { 97, 98, 99, 10 }, Assert.IsType<byte[]>(values[4]));
        Assert.Equal(Array.Empty<byte>(), Assert.IsType<byte[]>(values[5]));
        Assert.Equal(new byte[] { 97, 98, 99, 10 }, Assert.IsType<byte[]>(values[6]));
    }

    [Fact]
    public async Task ZipMemberReaderExposesIterAndNextDunders()
    {
        // Read handles expose __iter__ (identity) and __next__ (line advance
        // or empty StopIteration); closed handles raise like CPython files.
        const string scriptText = """
            import zipfile
            def closed_next(f):
                return f.__next__()
            with zipfile.ZipFile("/m.zip", "w") as archive:
                archive.writestr("lines.txt", bytes([97, 10, 98, 10]))
            results = []
            with zipfile.ZipFile("/m.zip") as archive:
                with archive.open("lines.txt") as f:
                    results.append(str(f.__iter__() is f))
                    results.append(str(f.__next__() == bytes([97, 10])))
                    results.append(str(f.__next__() == bytes([98, 10])))
                    try:
                        f.__next__()
                    except StopIteration as e:
                        results.append(type(e).__name__)
                        results.append(str(e.args))
                g = archive.open("lines.txt")
                g.close()
                try:
                    closed_next(g)
                except ValueError as e:
                    results.append(type(e).__name__)
                    results.append(str(e))
            return results
            """;
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(scriptText);
        Assert.True(script.IsValid);
        var expected = new List<object?> { "True", "True", "True", "StopIteration", "()", "ValueError", "I/O operation on closed member." };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);
        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }
    private static byte[] BuildDeflatedArchive(byte[] name, byte[] payload, int uncompressedSize, uint crc)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x04034B50u);
            writer.Write((ushort)20);
            writer.Write((ushort)0);
            writer.Write((ushort)8);
            writer.Write((ushort)0x5C64);
            writer.Write((ushort)0xD938);
            writer.Write(crc);
            writer.Write((uint)payload.Length);
            writer.Write((uint)uncompressedSize);
            writer.Write((ushort)name.Length);
            writer.Write((ushort)0);
            writer.Write(name);
            writer.Write(payload);
            var directoryOffset = stream.Position;
            writer.Write(0x02014B50u);
            writer.Write((ushort)20);
            writer.Write((ushort)20);
            writer.Write((ushort)0);
            writer.Write((ushort)8);
            writer.Write((ushort)0x5C64);
            writer.Write((ushort)0xD938);
            writer.Write(crc);
            writer.Write((uint)payload.Length);
            writer.Write((uint)uncompressedSize);
            writer.Write((ushort)name.Length);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(name);
            var directorySize = stream.Position - directoryOffset;
            writer.Write(0x06054B50u);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)1);
            writer.Write((uint)directorySize);
            writer.Write((uint)directoryOffset);
            writer.Write((ushort)0);
        }

        return stream.ToArray();
    }

    private static byte[] BclDeflate(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var compressor = new DeflateStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            compressor.Write(data, 0, data.Length);
        }

        return buffer.ToArray();
    }

    [Fact]
    public async Task TruncatedDeflatedMemberFailsReadAndTestzip()
    {
        // Strict end-of-stream: the payload is missing its final byte while the
        // declared size and CRC still describe the complete text, so only an
        // end-of-stream check can reject it. CPython itself accepts this input.
        const string scriptText = """
            import zipfile
            with zipfile.ZipFile("/t.zip") as archive:
                return archive.read("a.txt")
            """;
        var text = new byte[300];
        for (var i = 0; i < text.Length; i++) text[i] = (byte)(65 + (i % 26));
        var full = BclDeflate(text);
        var archive = BuildDeflatedArchive(Encoding.ASCII.GetBytes("a.txt"), full[..^1], text.Length, ComputeCrc32(text));
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(scriptText);
        Assert.True(script.IsValid);
        var syncHost = new MockLythonHost();
        syncHost.SeedWorkbook("/t.zip", archive);
        var sync = script.Run(syncHost);
        Assert.False(sync.Success);
        Assert.Equal("BadZipFile", sync.Failure?.ExceptionType);
        Assert.Contains("truncated", sync.Failure?.Message ?? string.Empty, StringComparison.Ordinal);
        var asyncHost = new MockLythonHost();
        asyncHost.SeedWorkbook("/t.zip", archive);
        var asyncResult = await script.RunAsync(asyncHost);
        Assert.False(asyncResult.Success);
        Assert.Equal("BadZipFile", asyncResult.Failure?.ExceptionType);
        Assert.Contains("truncated", asyncResult.Failure?.Message ?? string.Empty, StringComparison.Ordinal);
        var zipHost = new MockLythonHost();
        zipHost.SeedWorkbook("/t.zip", archive);
        var tested = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
            import zipfile
            with zipfile.ZipFile("/t.zip") as archive:
                return archive.testzip()
            """,
            zipHost);
        Assert.True(tested.Success, tested.Failure?.Message);
        Assert.Equal("a.txt", tested.ReturnValue);
    }

    private static MockLythonHost SeedMany(params (string CaseId, string Path)[] seeds)
    {
        var host = new MockLythonHost();
        foreach (var (caseId, path) in seeds)
        {
            host.SeedWorkbook(path, File.ReadAllBytes(Path.Combine(CasesRoot, caseId, "input.zip")));
        }

        return host;
    }

    private static byte[] HexToBytes(string hex)
    {
        var result = new byte[hex.Length / 2];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        }

        return result;
    }
}

