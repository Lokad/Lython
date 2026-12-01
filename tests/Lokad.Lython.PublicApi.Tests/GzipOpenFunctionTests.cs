using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class GzipOpenFunctionTests
{
    [Fact]
    public void BinaryHandlesSupportSequentialReadWriteFlushAndIteration()
    {
        var host = new MockLythonHost("/repo");
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import gzip
from pathlib import Path

writer = gzip.open(Path("/repo/data.gz"), "wb", 6)
values = [str(writer.writable()), str(writer.readable()), str(writer.seekable())]
values.append(str(writer.write(b"alpha\nbeta\nlast")))
writer.flush()
writer.flush()
values.append(str(writer.tell()))
writer.close()
writer.close()
values.append(str(writer.closed))

with gzip.open("/repo/data.gz") as reader:
    values.append(reader.read(5).decode())
    values.append(reader.readline().decode().replace("\n", "<n>"))
    values.append(str([line.decode().rstrip() for line in reader]))
    values.append(str(reader.read() == b""))

return "|".join(values)
""",
            host);

        Assert.True(result.Success, Describe(result));
        Assert.Equal("True|False|False|15|15|True|alpha|<n>|['beta', 'last']|True", result.ReturnValue);
        Assert.Equal(0x1f, host.ReadBytes("/repo/data.gz")[0]);
    }

    [Fact]
    public void TextHandlesReuseCodecAndNewlineSemantics()
    {
        var host = new MockLythonHost("/repo");
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import gzip

with gzip.open("/repo/text.gz", "wt", encoding="latin-1", newline="\r\n") as writer:
    count = writer.write("café\nline\n")
    encoding = writer.encoding
    errors = writer.errors

with gzip.open("/repo/text.gz", "rt", encoding="latin1") as reader:
    translated = reader.read().replace("\n", "<n>")

with gzip.open("/repo/text.gz", "rt", encoding="iso-8859-1", newline="") as reader:
    preserved = reader.read().replace("\r", "<r>").replace("\n", "<n>")

with gzip.open("/repo/text.gz", "rt", encoding="latin-1") as reader:
    lines = [line.rstrip() for line in reader]

with gzip.open("/repo/sig.gz", "wt", encoding="utf-8-sig") as writer:
    writer.write("a")
    writer.write("b")
sig_bytes = gzip.open("/repo/sig.gz", "rb").read()

return "|".join([str(count), encoding, errors, translated, preserved, str(lines), str(sig_bytes == b"\xef\xbb\xbfab")])
""",
            host);

        Assert.True(result.Success, Describe(result));
        Assert.Equal("10|iso8859-1|strict|café<n>line<n>|café<r><n>line<r><n>|['café', 'line']|True", result.ReturnValue);
    }

    [Fact]
    public void AppendWritesOneStableAdditionalMemberWithoutFlushDuplication()
    {
        var host = new MockLythonHost("/repo");
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import gzip

with gzip.open("/repo/data.gz", "wb") as writer:
    writer.write(b"alpha")

appender = gzip.open("/repo/data.gz", "ab")
appender.write(b"beta")
appender.flush()
appender.flush()
appender.write(b"gamma")
appender.close()

with gzip.open("/repo/data.gz", "rb") as reader:
    return reader.read()
""",
            host);

        Assert.True(result.Success, Describe(result));
        Assert.Equal("alphabetagamma"u8.ToArray(), Assert.IsType<byte[]>(result.ReturnValue));
        Assert.Equal(2, CountMagicHeaders(host.ReadBytes("/repo/data.gz")));
    }

    [Fact]
    public async Task AsyncHandlesUseAsyncHostReadsAndWrites()
    {
        var host = new DelayedLythonHost("/repo");
        var result = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(
            """
import gzip

with gzip.open("/repo/data.gz", "wt") as writer:
    writer.write("alpha\nbeta")
with gzip.open("/repo/data.gz", "rt") as reader:
    return reader.read()
""",
            host);

        Assert.True(result.Success, Describe(result));
        Assert.Equal("alpha\nbeta", result.ReturnValue);
        Assert.True(host.CompletedAsynchronously > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TextReadRetainsValuesAndCarriesSplitScalarAndNewline(bool asynchronous)
    {
        // CPython gzip.compress with mtime=0, for x*8191 + 🌍 + y*8188 + CRLF + tail.
        var fixture = Convert.FromHexString("1f8b08000000000002ffedc1310900201000c05d30a4a3e0e8f076d00c563482391eee2e020000000000000048eedd7d1600000000000000905a2db3f5f10106dde80f05400000");
        var immediate = new MockLythonHost();
        var delayed = new DelayedLythonHost();
        immediate.SeedBytes("/data.gz", fixture);
        delayed.SeedBytes("/data.gz", fixture);
        using var script = new LythonEngine().Compile("""
            import gzip
            with gzip.open('data.gz', 'rt', encoding='utf-8') as stream:
                first = stream.read(8190)
                assert stream.read(2) == 'x🌍'
                assert stream.readline() == 'y' * 8188 + '\n'
                assert stream.read() == 'tail'
            assert first == 'x' * 8190
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var budget = new LythonMemoryBudget(1024 * 1024);
        var options = new LythonRunOptions { MemoryBudget = budget };
        using (var result = asynchronous ? await script.RunAsync(delayed, options) : script.Run(immediate, options))
            Assert.True(result.Success, Describe(result));
        Assert.Equal(0, budget.ReservedBytes);
        if (asynchronous) Assert.True(delayed.CompletedAsynchronously > 0);
    }

    [Fact]
    public async Task TextReadArgumentsArePositionalAndValidatedBeforeClosedState()
    {
        using var script = new LythonEngine().Compile("""
            import gzip
            events = []
            class Index:
                def __index__(self):
                    events.append('index')
                    return 1
            def reject(method, **kwargs):
                try:
                    method(**kwargs)
                except TypeError:
                    return
                raise AssertionError('keyword accepted')

            with gzip.open('data.gz', 'rt') as source:
                reject(source.read, size=1)
                reject(source.readline, size=1)
                reject(source.readlines, hint=1)
                assert source.tell() == 0
                assert source.read(None) == 'hello'
            with gzip.open('data.gz', 'rt') as source:
                assert source.readlines(None) == ['hello']
            for method in [source.read, source.readline, source.readlines]:
                try:
                    method(Index())
                except ValueError:
                    pass
                else:
                    raise AssertionError('read after close accepted')
            assert events == ['index', 'index', 'index']
            try:
                source.readline(None)
            except TypeError:
                pass
            else:
                raise AssertionError('readline accepted None')
            with gzip.open('data.gz', 'rb') as binary:
                assert binary.read(size=1) == b'h'
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));

        var synchronous = new MockLythonHost("/repo");
        synchronous.SeedBytes("/repo/data.gz", PythonHelloGzip);
        using (var result = script.Run(synchronous))
            Assert.True(result.Success, Describe(result));
        Assert.Equal(3, synchronous.ClosedFileCount);

        var asynchronous = new DelayedLythonHost("/repo");
        asynchronous.SeedBytes("/repo/data.gz", PythonHelloGzip);
        using (var result = await script.RunAsync(asynchronous))
            Assert.True(result.Success, Describe(result));
        Assert.Equal(3, asynchronous.ClosedFileCount);
        Assert.True(asynchronous.CompletedAsynchronously > 0);
    }

    [Fact]
    public async Task AsyncOpenHonorsRunCancellation()
    {
        var host = new DelayedLythonHost("/repo");
        host.SeedBytes("/repo/data.gz", PythonHelloGzip);
        using var cancellation = new CancellationTokenSource();

        var task = new LythonEngine(Utf8RegexProvider.Instance).RunAsync(
            """
import gzip
gzip.open("/repo/data.gz", "rb").read()
""",
            host,
            cancellationToken: cancellation.Token);
        cancellation.Cancel();
        var result = await task;

        Assert.False(result.Success);
        Assert.Equal("RuntimeError", result.Failure?.ExceptionType);
        Assert.Contains("execution canceled", result.Failure?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingBinaryCapabilityFailsExplicitly()
    {
        var textOnly = new TextOnlyHost();
        textOnly.SeedFile("/repo/data.gz", "not binary");
        var unavailable = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import gzip
gzip.open("/repo/data.gz", "rb").read(1)
""",
            textOnly);
        var unavailableWrite = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import gzip
with gzip.open("/repo/out.gz", "wb") as writer:
    writer.write(b"alpha")
""",
            textOnly);

        Assert.Equal("RuntimeError", unavailable.Failure?.ExceptionType);
        Assert.Equal(LythonFailureReason.HostCapabilityUnavailable, unavailable.FailureAttribution?.Reason);
        Assert.Contains("host owned byte-file I/O is not available", unavailable.Failure?.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("RuntimeError", unavailableWrite.Failure?.ExceptionType);
        Assert.Equal(LythonFailureReason.HostCapabilityUnavailable, unavailableWrite.FailureAttribution?.Reason);
        Assert.Contains("host owned byte-file I/O is not available", unavailableWrite.Failure?.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EncodingFailurePreservesPythonWriteOpenEffects()
    {
        var host = new MockLythonHost("/repo");
        host.SeedBytes("/repo/data.gz", PythonHelloGzip);

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import gzip
with gzip.open("/repo/data.gz", "wt", encoding="latin-1") as writer:
    writer.write("€")
""",
            host);

        Assert.False(result.Success);
        Assert.Equal("UnicodeEncodeError", result.Failure?.ExceptionType);
        using var bytes = new MemoryStream(host.ReadBytes("/repo/data.gz"));
        using var gzip = new System.IO.Compression.GZipStream(bytes, System.IO.Compression.CompressionMode.Decompress);
        Assert.Equal(-1, gzip.ReadByte());
    }

    [Fact]
    public void UnsupportedModesTypesAndBinaryTextOptionsFailPrecisely()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import gzip

values = []
for mode in ["r+", "xb"]:
    try:
        gzip.open("/repo/data.gz", mode)
    except NotImplementedError as ex:
        values.append(ex.type)
try:
    gzip.open("/repo/data.gz", "rb", encoding="utf-8")
except ValueError as ex:
    values.append(ex.type)
try:
    gzip.open(None)
except TypeError as ex:
    values.append(ex.type)
return "|".join(values)
""",
            new MockLythonHost("/repo"));

        Assert.True(result.Success, Describe(result));
        Assert.Equal("NotImplementedError|NotImplementedError|ValueError|TypeError", result.ReturnValue);
    }

    [Fact]
    public void SeekAndArbitraryFileObjectsRemainExplicitlyUnsupported()
    {
        var host = new MockLythonHost("/repo");
        host.SeedBytes("/repo/data.gz", PythonHelloGzip);
        var seek = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import gzip
with gzip.open("/repo/data.gz", "rb") as reader:
    reader.seek(0)
""",
            host);
        var fileObject = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import gzip
gzip.open(gzip.open("/repo/data.gz", "rb"), "rb")
""",
            host);

        Assert.Equal("NotImplementedError", seek.Failure?.ExceptionType);
        Assert.Contains("random access", seek.Failure?.Message, StringComparison.Ordinal);
        Assert.Equal("TypeError", fileObject.Failure?.ExceptionType);
        Assert.Contains("path-like", fileObject.Failure?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CorruptHostPayloadIsValidatedWhenReading()
    {
        var host = new MockLythonHost("/repo");
        host.SeedBytes("/repo/bad.gz", [0x1f, 0x8b, 0x08]);

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import gzip
gzip.open("/repo/bad.gz", "rb").read()
""",
            host);

        Assert.False(result.Success);
        Assert.Equal("EOFError", result.Failure?.ExceptionType);
    }

    [Fact]
    public void StaticContractsRecognizeGzipOpenCallShape()
    {
        var valid = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
import gzip
from gzip import open as gzip_open

gzip.open("a.gz")
gzip_open("b.gz", "wt", 6, "utf-8", "strict", "")
""");
        var invalid = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
import gzip
gzip.open()
gzip.open("a", "rb", 9, None, None, None, "extra")
""");

        Assert.True(valid.IsValid, string.Join(" | ", valid.Diagnostics.Select(d => d.Message)));
        Assert.False(invalid.IsValid);
        Assert.Equal(2, invalid.Diagnostics.Count(d => d.Code == "LA3151"));
    }

    [Fact]
    public async Task HandlesExposeIterAndNextDundersLikeCpython()
    {
        // Gzip handles expose __iter__ (identity, closed-checked) and
        // __next__ (line advance or empty StopIteration) like CPython.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            import gzip
            def closed_next(f):
                return f.__next__()
            with gzip.open("/repo/lines.gz", "wt") as writer:
                writer.write("a\nb\n")
            results = []
            with gzip.open("/repo/lines.gz", "rt") as reader:
                results.append(str(reader.__iter__() is reader))
                results.append(reader.__next__().rstrip())
                results.append(reader.__next__().rstrip())
                try:
                    reader.__next__()
                except StopIteration as e:
                    results.append(type(e).__name__)
                    results.append(str(e.args))
            with gzip.open("/repo/lines.gz", "rb") as breader:
                results.append(breader.__next__().decode().rstrip())
            closed = gzip.open("/repo/lines.gz", "rt")
            closed.close()
            try:
                closed_next(closed)
            except ValueError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            arity = gzip.open("/repo/lines.gz", "rt")
            try:
                arity.__next__(1)
            except TypeError as e:
                results.append(type(e).__name__)
            arity.close()
            return "|".join(results)
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics.Select(d => d.Message)));
        const string expected = "True|a|b|StopIteration|()|a|ValueError|I/O operation on closed file|TypeError";
        var sync = script.Run(new MockLythonHost("/repo"));
        Assert.True(sync.Success, Describe(sync));
        Assert.Equal(expected, sync.ReturnValue);
        var asyncResult = await script.RunAsync(new MockLythonHost("/repo"));
        Assert.True(asyncResult.Success, Describe(asyncResult));
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    private static readonly byte[] PythonHelloGzip =
    [
        0x1f, 0x8b, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x02, 0xff,
        0xcb, 0x48, 0xcd, 0xc9, 0xc9, 0x07, 0x00, 0x86, 0xa6, 0x10,
        0x36, 0x05, 0x00, 0x00, 0x00,
    ];

    private static int CountMagicHeaders(byte[] payload)
    {
        var count = 0;
        for (var i = 0; i + 1 < payload.Length; i++)
        {
            if (payload[i] == 0x1f && payload[i + 1] == 0x8b)
            {
                count++;
            }
        }

        return count;
    }

    private static string Describe(LythonExecutionResult result)
        => result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(d => d.Message));

    private sealed class TextOnlyHost : ILythonHost, ILythonSynchronousHostCapability
    {
        public bool CompletesSynchronously => true;

        private readonly MockLythonHost _inner = new("/repo");

        public string Cwd => _inner.Cwd;
        public DateTimeOffset LocalNow => _inner.LocalNow;
        public DateTimeOffset UtcNow => _inner.UtcNow;

        public void SeedFile(string path, string text) => _inner.SeedFile(path, text);

        public ValueTask<bool> ExistsAsync(LythonPathRequest path, CancellationToken cancellationToken)
            => _inner.ExistsAsync(path, cancellationToken);

        public ValueTask<IReadOnlyList<string>> ListDirAsync(LythonPathRequest path, CancellationToken cancellationToken)
            => _inner.ListDirAsync(path, cancellationToken);

        public ValueTask MkDirAsync(LythonPathRequest path, CancellationToken cancellationToken)
            => _inner.MkDirAsync(path, cancellationToken);

        public ValueTask RemoveAsync(LythonPathRequest path, CancellationToken cancellationToken)
            => _inner.RemoveAsync(path, cancellationToken);

        public ValueTask CopyAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken cancellationToken)
            => _inner.CopyAsync(source, destination, cancellationToken);

        public ValueTask MoveAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken cancellationToken)
            => _inner.MoveAsync(source, destination, cancellationToken);

        public ValueTask<LythonPathStat> StatAsync(LythonPathRequest path, CancellationToken cancellationToken)
            => _inner.StatAsync(path, cancellationToken);
    }
}
