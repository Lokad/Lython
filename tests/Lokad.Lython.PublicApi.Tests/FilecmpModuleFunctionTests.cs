using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class FilecmpModuleFunctionTests
{
    [Fact]
    public void CmpSupportsShallowSignaturesExactBytesAndPathLikeValues()
    {
        var host = new MockLythonHost("/repo");
        host.SeedBytes("/repo/a.bin", [0x61, 0x62, 0x63]);
        host.SeedBytes("/repo/b.bin", [0x78, 0x79, 0x7a]);
        host.SeedBytes("/repo/c.bin", [0x61, 0x62, 0x63]);
        host.SeedBytes("/repo/short.bin", [0x61]);

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import filecmp
from pathlib import Path

class PathLike:
    def __init__(self, value):
        self.value = value
    def __fspath__(self):
        return self.value

checks = [
    filecmp.cmp("a.bin", "b.bin"),
    filecmp.cmp("a.bin", "b.bin", shallow=False),
    filecmp.cmp(Path("a.bin"), PathLike("c.bin"), False),
    filecmp.cmp("a.bin", "short.bin", False),
    filecmp.cmp("a.bin", "a.bin", False),
    filecmp.clear_cache() is None,
    "cmp" in dir(filecmp),
]
return str(checks)
""",
            host);

        Assert.True(result.Success, Describe(result));
        Assert.Equal("[True, False, True, False, True, True, True]", result.ReturnValue);
    }

    [Fact]
    public void DirectoriesReturnFalseAndMissingFilesRaiseFileNotFoundError()
    {
        var host = new MockLythonHost("/repo");
        host.MkDir("/repo/left");
        host.MkDir("/repo/right");

        var directories = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import filecmp
return filecmp.cmp("/repo/left", "/repo/right", False)
""",
            host);
        var missing = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import filecmp
filecmp.cmp("/repo/missing", "/repo/right")
""",
            host);

        Assert.True(directories.Success, Describe(directories));
        Assert.Equal(false, directories.ReturnValue);
        Assert.False(missing.Success);
        Assert.Equal("FileNotFoundError", missing.Failure?.ExceptionType);
        Assert.Contains("/repo/missing", missing.Failure?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AsyncExactComparisonUsesAsyncBoundedBinaryReads()
    {
        var host = new DelayedLythonHost("/repo");
        host.SeedBytes("/repo/a.bin", [0x00, 0x7f, 0x80, 0xff]);
        host.SeedBytes("/repo/b.bin", [0x00, 0x7f, 0x80, 0xff]);

        var result = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(
            """
import filecmp
return filecmp.cmp("a.bin", "b.bin", shallow=False)
""",
            host);

        Assert.True(result.Success, Describe(result));
        Assert.Equal(true, result.ReturnValue);
        Assert.True(host.CompletedAsynchronously > 0);
    }

    [Fact]
    public async Task FirstStatFailureSkipsTheSecondPathProtocol()
    {
        using var script = new LythonEngine().Compile("""
            import filecmp
            events = []

            class First:
                def __init__(self, path): self.path = path
                def __fspath__(self):
                    events.append('first')
                    return self.path

            class Second:
                def __fspath__(self):
                    events.append('second')
                    with open('/repo/control.txt') as control:
                        return control.read()

            try:
                filecmp.cmp(First('/repo/missing'), Second())
            except FileNotFoundError:
                assert events == ['first']
            else:
                assert False

            events.clear()
            assert filecmp.cmp(First('/repo/existing'), Second())
            return events == ['first', 'second']
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics.Select(d => d.Message)));
        var immediate = new MockLythonHost("/repo");
        immediate.SeedFile("/repo/control.txt", "/repo/existing");
        immediate.SeedFile("/repo/existing", "content");
        using var sync = script.Run(immediate);
        Assert.True(sync.Success, Describe(sync));
        Assert.Equal(true, sync.ReturnValue);

        var delayed = new DelayedLythonHost("/repo");
        delayed.SeedFile("/repo/control.txt", "/repo/existing");
        delayed.SeedFile("/repo/existing", "content");
        using var asynchronous = await script.RunAsync(delayed);
        Assert.True(asynchronous.Success, Describe(asynchronous));
        Assert.Equal(true, asynchronous.ReturnValue);
        Assert.True(delayed.CompletedAsynchronously > 0);
    }

    [Fact]
    public void ExactComparisonAccountsForBothSimultaneousHostBuffers()
    {
        var host = new MockLythonHost("/repo");
        host.SeedBytes("/repo/a.bin", Enumerable.Repeat((byte)0x61, 40).ToArray());
        host.SeedBytes("/repo/b.bin", Enumerable.Repeat((byte)0x61, 40).ToArray());

        using var compiledAdmission1 = new LythonEngine(Utf8RegexProvider.Instance).Compile(            """
import filecmp
filecmp.cmp("a.bin", "b.bin", shallow=False)
""");
        using var result = compiledAdmission1.Run(
            host,            new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(120) });

        Assert.False(result.Success);
        Assert.Equal("MemoryError", result.Failure?.ExceptionType);
        Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
        Assert.True(result.DeniedReservationBytes > 0);
    }

    [Fact]
    public void OptionalBinaryCapabilityIsNeededOnlyWhenMetadataCannotAnswer()
    {
        var host = new TextOnlyHost();
        host.SeedFile("/repo/a.txt", "abc");

        var shallow = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import filecmp
return filecmp.cmp("/repo/a.txt", "/repo/a.txt")
""",
            host);
        var exact = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import filecmp
filecmp.cmp("/repo/a.txt", "/repo/a.txt", False)
""",
            host);

        Assert.True(shallow.Success, Describe(shallow));
        Assert.Equal(true, shallow.ReturnValue);
        Assert.False(exact.Success);
        Assert.Equal("RuntimeError", exact.Failure?.ExceptionType);
        Assert.Contains("host owned byte-file I/O is not available", exact.Failure?.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RecursiveDirectoryComparisonFailsExplicitly()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import filecmp
filecmp.dircmp("/repo/a", "/repo/b")
""",
            new MockLythonHost("/repo"));

        Assert.False(result.Success);
        Assert.Equal("NotImplementedError", result.Failure?.ExceptionType);
        Assert.Contains("recursive directory comparison", result.Failure?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StaticContractsRecognizeFilecmpAndItsCallShapes()
    {
        var valid = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
import filecmp
from filecmp import cmp, clear_cache

same = cmp("a", "b", shallow=False)
filecmp.cmp("a", "b")
clear_cache()
""");
        var invalid = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
import filecmp
filecmp.cmp("a")
filecmp.clear_cache(1)
filecmp.dircmp("a")
""");

        Assert.True(valid.IsValid, string.Join(" | ", valid.Diagnostics.Select(d => d.Message)));
        Assert.False(invalid.IsValid);
        Assert.Equal(3, invalid.Diagnostics.Count(d => d.Code == "LA3151"));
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
