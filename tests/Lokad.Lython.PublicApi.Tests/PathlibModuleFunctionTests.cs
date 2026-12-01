using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class PathlibModuleFunctionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LargeWriteTextAwaitsBatchesAndRetirement(bool cancel)
    {
        using var script = new LythonEngine().Compile("""
            from pathlib import Path
            return Path('/large.txt').write_text('é😀\n' * 12000, newline='\r\n')
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var host = new DelayedLythonHost();
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var entered = cancel ? host.PauseWriteUntilCancellation("/large.txt") : null;
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closeRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (cancel)
        {
            host.BeforeFileClose = async () =>
            {
                closing.TrySetResult();
                await closeRelease.Task;
            };
        }

        var run = script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget, CancellationToken = cancellation.Token });
        LythonExecutionResult? result = null;
        try
        {
            if (entered is not null)
            {
                Assert.Same(entered, await Task.WhenAny(entered, run).WaitAsync(cancellation.Token));
                Assert.False(run.IsCompleted);
                cancellation.Cancel();
                await closing.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.False(run.IsCompleted);
                Assert.True(budget.ReservedBytes >= 64 * 1024);
                Assert.Equal(0, host.ClosedFileCount);
                closeRelease.TrySetResult();
            }

            result = await run;
            if (cancel)
            {
                Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
                Assert.Empty(host.ReadBytes("/large.txt"));
            }
            else
            {
                Assert.True(result.Success, result.Failure?.Message);
                Assert.Equal(new System.Numerics.BigInteger(36000), result.ReturnValue);
                Assert.Equal(string.Concat(Enumerable.Repeat("é😀\r\n", 12000)), host.ReadText("/large.txt"));
            }
            Assert.Equal(1, host.ClosedFileCount);
            Assert.True(host.CompletedAsynchronously > 0);
        }
        finally
        {
            closeRelease.TrySetResult();
            if (result is null)
            {
                cancellation.Cancel();
                result = await run;
            }
            result.Dispose();
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData("glob")]
    [InlineData("rglob")]
    public void GlobRejectsPositionalOptionsDuringCompilation(string method)
    {
        using var script = new LythonEngine().Compile($"from pathlib import Path\nPath('.').{method}('*.txt', True)");
        Assert.False(script.IsValid);
        Assert.Contains(script.Diagnostics, diagnostic => diagnostic.Code == "LA3114");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DynamicGlobCallsRejectPositionalOptionsBeforeTheirProtocols(bool asynchronous)
    {
        using var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            from pathlib import Path
            class Flag:
                def __bool__(self): raise AssertionError('must not evaluate option')
            def invoke(method,args,kwargs):
                return list(method(*args,**kwargs))
            for name in ['glob','rglob']:
                method = getattr(Path('/repo'),name)
                try: invoke(method,['*.txt',Flag()],{})
                except TypeError: print('keyword-only')
                matches = invoke(method,[],{'pattern':'*.txt','case_sensitive':True,'recurse_symlinks':False})
                print([path.name for path in matches])
            """);
        Assert.True(script.IsValid);
        var host = new MockLythonHost("/repo");
        host.SeedFile("/repo/input.txt", "text");
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("keyword-only\n['input.txt']\nkeyword-only\n['input.txt']\n", result.StandardOutput);
    }

    [Fact]
    public void PurePathsReportMissingHostMethodsNormally()
    {
        using var script = new LythonEngine().Compile("""
            from pathlib import PurePath
            path = PurePath('file.txt')
            for name in ['glob','read_bytes','write_bytes']:
                try: getattr(path,name)
                except AttributeError as error: print(name, 'has no attribute' in str(error))
            """);
        Assert.True(script.IsValid);
        using var result = script.Run(new MockLythonHost());
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("glob True\nread_bytes True\nwrite_bytes True\n", result.StandardOutput);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteTextBindsDataAndRejectsBadKeywordsBeforeWriting(bool asynchronous)
    {
        var host = new MockLythonHost("/repo");
        host.SeedFile("/repo/kept.txt", "original");
        using var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
from pathlib import Path

print(Path('keyword.txt').write_text(data='é\n', encoding='utf-8'))
parts = ['expanded']
print(Path('expanded.txt').write_text(*parts))

def reject_bad_keywords(write):
    for args, kwargs in [((), {'text': 'legacy'}), (('first',), {'data': 'duplicate'})]:
        try:
            write(*args, **kwargs)
        except TypeError:
            print('type')

reject_bad_keywords(Path('kept.txt').write_text)
""");
        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(diagnostic => diagnostic.Message)));

        using var result = asynchronous ? await compiled.RunAsync(host) : compiled.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("2\n8\ntype\ntype\n", result.StandardOutput);
        Assert.Equal("é\n", host.ReadText("/repo/keyword.txt"));
        Assert.Equal("expanded", host.ReadText("/repo/expanded.txt"));
        Assert.Equal("original", host.ReadText("/repo/kept.txt"));
    }

    [Theory]
    [InlineData("data=b'bytes'", "LA3046")]
    [InlineData("*[b'bytes']", "LA3046")]
    [InlineData("data=3", "LA3072")]
    [InlineData("text='legacy'", "LA3114")]
    public void WriteTextDiagnosticsUseTheBoundDataArgument(string arguments, string code)
    {
        using var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            $"from pathlib import Path\nPath('out.txt').write_text({arguments})\n");

        Assert.False(compiled.IsValid);
        Assert.Equal(code, Assert.Single(compiled.Diagnostics).Code);
    }

    [Fact]
    public void PathlibModule_PreservesLexicalParentSegmentsUntilResolution()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from pathlib import Path, PurePosixPath

pure = PurePosixPath("a/../b")
concrete = Path("a/../b")
print(pure)
print(pure.parts)
print(pure.parent)
print(concrete.absolute())
print(concrete.resolve())
""",
            new MockLythonHost("/repo"));

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal("a/../b\n('a', '..', 'b')\na/..\n/repo/a/../b\n/repo/b\n", result.StandardOutput);
    }

    [Fact]
    public void PathlibModule_EmptyComponents_AreCurrentDirectoryPaths()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from pathlib import Path, PurePath, PurePosixPath

print(Path(""))
print(PurePath(""))
print(PurePosixPath("", "child"))
print(PurePosixPath(" "))
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(".\n.\nchild\n \n", result.StandardOutput);
    }

    [Fact]
    public void PathlibModule_AliasesClassHelpersAndPathProtocol_HaveDirectCoverage()
    {
        var host = new MockLythonHost("/repo");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import os
from pathlib import Path, PosixPath, PurePath, PurePosixPath

cwd = Path.cwd()
relative = PurePath("src") / PurePosixPath("docs") / PosixPath("guide.md")
full = cwd / relative
vals = []
vals.append(cwd.as_posix())
vals.append(relative.as_posix())
vals.append(full.__fspath__())
vals.append(os.fspath(full))
vals.append(str(Path("/").is_mount()))
vals.append(str(Path("src").is_mount()))
vals.append(str(Path("nul").is_reserved()))
vals.append(str(full.is_relative_to(cwd)))
vals.append(str(PurePath("src").joinpath(PosixPath("docs"), "page.md")))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal("/repo|src/docs/guide.md|/repo/src/docs/guide.md|/repo/src/docs/guide.md|True|False|False|True|src/docs/page.md", host.ReadText("/out.txt"));
    }

    [Fact]
    public void PathlibModule_PurePathHelpers_HaveDirectCoverage()
    {
        var host = new MockLythonHost("/repo");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from pathlib import Path

base = Path("/repo", "docs", "page.md")
vals = []
vals.append(Path().as_posix())
vals.append(Path(Path("/repo"), "docs").as_posix())
vals.append(base.name)
vals.append(base.suffix)
vals.append(str(Path("/repo/docs/archive.tar.gz").suffixes))
vals.append(base.stem)
vals.append(base.parent.as_posix())
vals.append(str([str(parent) for parent in base.parents]))
vals.append(str(base.parts))
vals.append(str(base.is_absolute()))
vals.append(base.joinpath("nested", "guide.txt").as_posix())
vals.append(base.with_name("intro.md").as_posix())
vals.append(base.with_suffix(".txt").as_posix())
vals.append(base.with_stem("chapter").as_posix())
assert base.with_stem(".").name == "..md"
assert Path("/repo/docs/é.some.gz").with_stem("界").as_posix() == "/repo/docs/界.gz"
vals.append(base.relative_to("/repo").as_posix())
vals.append(str(base.is_relative_to("/repo")))
vals.append(str(base.is_relative_to("/other")))
vals.append(Path("docs/page.md").absolute().as_posix())
vals.append(base.anchor + ":" + base.root + ":" + base.drive)
vals.append(str(base.match("*.md")))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(".|/repo/docs|page.md|.md|['.tar', '.gz']|page|/repo/docs|['/repo/docs', '/repo', '/']|('/', 'repo', 'docs', 'page.md')|True|/repo/docs/page.md/nested/guide.txt|/repo/docs/intro.md|/repo/docs/page.txt|/repo/docs/chapter.md|docs/page.md|True|False|/repo/docs/page.md|/:/:|True", host.ReadText("/out.txt"));
    }

    [Fact]
    public void PathlibModule_HostMediatedTextAndTreeHelpers_HaveDirectCoverage()
    {
        var host = new MockLythonHost("/repo");
        host.SeedFile("/repo/docs/a.md", "alpha\nbeta\n");
        host.SeedFile("/repo/docs/sub/b.md", "bravo");
        host.SeedFile("/repo/docs/c.txt", "skip");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from pathlib import Path

src = Path("/repo/docs/a.md")
dst = Path("/repo/docs/out.md")
dst.write_text(src.read_text(encoding="utf-8-sig", errors="strict"), encoding="utf-8-sig", errors="strict", newline="")
entries = sorted(Path("/repo/docs").iterdir())
items = sorted(Path("/repo/docs").glob("*.md"))
tree = sorted(Path("/repo/docs").rglob("*.md"))
Path("/repo/deep/nested").mkdir(parents=True, exist_ok=True)
touched = Path("/repo/deep/nested/touched.txt")
touched.touch()
touched.unlink(missing_ok=True)
touched.unlink(missing_ok=True)
Path("/repo/deep/nested").rmdir()
replaced = Path("/repo/docs/c.txt").replace(Path("/repo/docs/replaced.txt"))
renamed = Path("/repo/docs/out.md").rename(Path("/repo/docs/final.md"))
Path("/repo/docs/final.md").unlink()
Path("/repo/newdir").mkdir()
with src.open(encoding="utf-8", errors="strict", newline="") as f:
    first = f.readline().rstrip()
vals = []
vals.append(first)
vals.append(str([item.name for item in entries]))
vals.append(str([item.name for item in items]))
vals.append(str([item.relative_to(Path("/repo/docs")).as_posix() for item in tree]))
vals.append(str(src.stat().st_size))
vals.append(str(src.stat().st_mtime))
vals.append(str(Path("/repo/deep/nested").exists()))
vals.append(replaced.name)
vals.append(str(src.is_symlink()))
vals.append(str(src.samefile(Path("/repo/docs/a.md"))))
vals.append(str(renamed.name))
vals.append(str(Path("/repo/newdir").is_dir()))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal("alpha|['a.md', 'c.txt', 'out.md', 'sub']|['a.md', 'out.md']|['a.md', 'out.md', 'sub/b.md']|11|0.0|False|replaced.txt|False|True|final.md|True", host.ReadText("/out.txt"));
    }

    [Fact]
    public void PathlibModule_TextHandleCapabilitiesAndUnsupportedSeek_AreExplicit()
    {
        var host = new MockLythonHost("/repo");
        host.SeedFile("/repo/input.txt", "alpha\nbeta\n");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from pathlib import Path

vals = []
with Path("input.txt").open("r") as reader:
    vals.append(str(reader.closed))
    vals.append(str(reader.readable()))
    vals.append(str(reader.writable()))
    vals.append(str(reader.seekable()))
    vals.append(str(reader.tell()))
    vals.append(str([line.rstrip() for line in reader]))
vals.append(str(reader.closed))

with Path("output.txt").open("w") as writer:
    vals.append(str(writer.readable()))
    vals.append(str(writer.writable()))
    vals.append(str(writer.seekable()))
    vals.append(str(writer.tell()))
    vals.append(str(writer.write("xyz")))
    vals.append(str(writer.tell()))
    vals.append(str(writer.flush()))
    vals.append(str(writer.closed))
vals.append(str(writer.closed))

try:
    Path("input.txt").open("r").seek(0)
except NotImplementedError as ex:
    vals.append(ex.type + ":" + ex.message)

__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal("False|True|False|False|0|['alpha', 'beta']|True|False|True|False|0|3|3|None|False|True|NotImplementedError:file.seek(...) is not supported by Lython text handles.", host.ReadText("/out.txt"));
        Assert.Equal("xyz", host.ReadText("/repo/output.txt"));
    }

    [Fact]
    public void PathlibModule_GlobFinePrintAndUnsupportedPathApis_AreExplicit()
    {
        var host = new MockLythonHost("/repo");
        host.SeedFile("/repo/docs/a.md", "a");
        host.SeedFile("/repo/docs/b.txt", "b");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from pathlib import Path, WindowsPath

vals = []
vals.append(str([item.name for item in Path("docs").glob("*.md", case_sensitive=True)]))
try:
    Path.home()
except NotImplementedError as ex:
    vals.append(ex.type)
try:
    Path("~").expanduser()
except NotImplementedError as ex:
    vals.append(ex.type)
try:
    Path("docs").glob("*.md", case_sensitive=False)
except NotImplementedError as ex:
    vals.append(ex.type)
try:
    Path("docs").rglob("*.md", recurse_symlinks=True)
except NotImplementedError as ex:
    vals.append(ex.type)
try:
    Path("docs/a.md").readlink()
except NotImplementedError as ex:
    vals.append(ex.type)
try:
    Path("docs/a.md").chmod(0)
except NotImplementedError as ex:
    vals.append(ex.type)
try:
    Path("docs/a.md").stat().st_mode
except NotImplementedError as ex:
    vals.append(ex.type)
try:
    WindowsPath("C:/tmp")
except NotImplementedError as ex:
    vals.append(ex.type)

__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal("['a.md']|NotImplementedError|NotImplementedError|NotImplementedError|NotImplementedError|NotImplementedError|NotImplementedError|NotImplementedError|NotImplementedError", host.ReadText("/out.txt"));
    }

    [Fact]
    public void PathlibModule_StaticContractsAcceptExpandedSurface()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
from pathlib import Path, PosixPath, PurePath, PurePosixPath
import os

root = Path("repo")
path = PurePath("src") / PurePosixPath("docs") / PosixPath("guide.md")
text_path = root.joinpath(path)
name = os.fspath(text_path)
items = text_path.parent.glob("*.md", case_sensitive=True)
more = text_path.parent.rglob("*.md", case_sensitive=True, recurse_symlinks=False)
is_root = Path("/").is_mount()
reserved = text_path.is_reserved()
stat = text_path.lstat()
with text_path.open("w") as handle:
    handle.write("x")
    handle.flush()
    writable = handle.writable()
    where = handle.tell()
closed = handle.closed
""");

        Assert.Empty(compiled.Diagnostics);
    }

    [Fact]
    public async Task PathlibModule_RunAsync_AwaitsAsynchronousHostOperations()
    {
        var host = new DelayedLythonHost("/repo");
        host.SeedFile("/repo/docs/a.md", "alpha\nbeta\n");
        host.SeedFile("/repo/docs/sub/b.md", "bravo");
        host.SeedFile("/repo/docs/c.txt", "skip");

        var result = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(
            """
from pathlib import Path

src = Path("/repo/docs/a.md")
dst = Path("/repo/docs/out.md")
dst.write_text(src.read_text(encoding="utf-8-sig", errors="strict"), encoding="utf-8-sig", errors="strict", newline="")
with Path("/repo/docs/opened.md").open("w", encoding="utf-8-sig", errors="strict", newline="") as f:
    f.write("opened")
with Path("/repo/docs/opened.md").open(encoding="utf-8-sig", errors="strict", newline="") as f:
    opened = f.read()
items = sorted(Path("/repo/docs").glob("*.md"))
tree = sorted(Path("/repo/docs").rglob("*.md"))
renamed = Path("/repo/docs/out.md").rename(Path("/repo/docs/final.md"))
Path("/repo/docs/final.md").unlink()
Path("/repo/newdir").mkdir()
Path("/repo/async/new").mkdir(parents=True, exist_ok=True)
touched = Path("/repo/async/new/file.txt")
touched.touch()
vals = []
vals.append(opened)
vals.append(str([item.name for item in items]))
vals.append(str([item.relative_to(Path("/repo/docs")).as_posix() for item in tree]))
vals.append(str(renamed.name))
vals.append(str(Path("/repo/newdir").exists()))
vals.append(str(Path("/repo/newdir").is_dir()))
vals.append(str(Path("/repo/docs/a.md").is_file()))
vals.append(str(touched.stat().st_size))
vals.append(str([item.name for item in sorted(Path("/repo/async/new").iterdir())]))
touched.unlink(missing_ok=True)
Path("/repo/async/new").rmdir()
vals.append(str(Path("/repo/async/new").exists()))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message ?? string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.True(host.CompletedAsynchronously > 0);
        Assert.Equal("opened|['a.md', 'opened.md', 'out.md']|['a.md', 'opened.md', 'out.md', 'sub/b.md']|final.md|True|True|True|0|['file.txt']|False", host.ReadText("/out.txt"));
    }

    [Theory]

    [InlineData(
        """
from pathlib import Path
Path("/repo/a.txt").touch(exist_ok=False)
""",
        "FileExistsError",
        "File exists")]

    public void PathlibModule_NearMissContracts_FailPrecisely(string source, string exceptionType, string messageFragment)
    {
        var host = new MockLythonHost("/repo");
        host.SeedFile("/repo/a.txt", "x");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(source, host);

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal(exceptionType, result.Failure?.ExceptionType);
        Assert.Contains(messageFragment, result.Failure?.Message, StringComparison.Ordinal);
    }
}
