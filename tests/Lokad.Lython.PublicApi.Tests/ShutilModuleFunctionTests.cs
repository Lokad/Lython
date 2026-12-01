using Lokad.Lython.Benchmarks.Comparison;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class ShutilModuleFunctionTests
{
    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task CopyAndMoveReturnOriginalDestinationObjects(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import shutil
            from pathlib import Path
            class Name:
                def __init__(self,path):self.path=path
                def __fspath__(self):return self.path
            for operation in (shutil.copyfile,shutil.copy,shutil.move):
                for make in (lambda path:path,Path,Name):
                    source=Path('/source')
                    source.write_text('payload')
                    destination=make('/destination')
                    Path('/destination').unlink(missing_ok=True)
                    print(operation(source,destination) is destination)
            for operation in (shutil.copy,shutil.move):
                source=Path('/source')
                source.write_text('payload')
                Path('/directory/source').unlink(missing_ok=True)
                destination=Name('/directory')
                result=operation(source,destination)
                print(type(result) is str,result)
            source.write_text('payload')
            destination=Name('/destination')
            print(shutil.copyfile(source,destination).path)
            print(shutil.copy(source,destination).path)
            Path('/destination').unlink()
            print(shutil.move(source,destination).path)
            """);
        var host = new MockLythonHost(); host.MkDir("/directory");
        var budget = new LythonMemoryBudget(1048576);
        using (var result = asynchronous ? await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget })
            : script.Run(host, new LythonRunOptions { MemoryBudget = budget }))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal(string.Concat(Enumerable.Repeat("True\n", 9)) + string.Concat(Enumerable.Repeat("True /directory/source\n", 2))
                + string.Concat(Enumerable.Repeat("/destination\n", 3)), result.StandardOutput);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task ReturnedDestinationAliasesStayFundedUntilResultDisposal(bool asynchronous)
    {
        var budget = new LythonMemoryBudget(1048576);
        using (var script = new LythonEngine().Compile("import shutil\ndestination='/'+'x'*4096\nresult=shutil.copyfile('/source',destination)\nassert result is destination\nreturn result", budget))
        {
            var baseline = budget.ReservedBytes;
            for (var invocation = 0; invocation < 2; invocation++)
            {
                var host = new MockLythonHost(); host.SeedFile("/source", "payload");
                using (var result = asynchronous ? await script.RunAsync(host) : script.Run(host))
                {
                    Assert.True(result.Success, result.Failure?.Message);
                    Assert.Equal("/" + new string('x', 4096), result.ReturnValue);
                    Assert.True(budget.ReservedBytes > baseline);
                }
                Assert.Equal(baseline, budget.ReservedBytes);
            }
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void Shutil_CopyHelpers_AreHostMediatedAndPythonShaped()
    {
        var host = new MockLythonHost("/repo");
        host.SeedFile("/repo/src/a.txt", "alpha");
        host.SeedFile("/repo/src/b.txt", "beta");
        host.SeedFile("/repo/src/existing.txt", "old");
        host.MkDir("/repo/out");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import os
import shutil
from pathlib import Path

vals = []
vals.append(shutil.copyfile("/repo/src/a.txt", "/repo/out/a-copy.txt"))
vals.append(shutil.copy(Path("/repo/src/b.txt"), "/repo/out"))
vals.append(shutil.copyfile("/repo/src/a.txt", "/repo/src/existing.txt"))
vals.append(str(os.path.exists("/repo/out/b.txt")))
vals.append(Path("/repo/out/a-copy.txt").read_text())
vals.append(Path("/repo/out/b.txt").read_text())
vals.append(Path("/repo/src/existing.txt").read_text())
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("/repo/out/a-copy.txt|/repo/out/b.txt|/repo/src/existing.txt|True|alpha|beta|alpha", host.ReadText("/out.txt"));
    }

    [Fact]
    public void Shutil_Move_UsesDestinationDirectoryShape()
    {
        var host = new MockLythonHost("/repo");
        host.SeedFile("/repo/src/a.txt", "alpha");
        host.MkDir("/repo/out");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import os
import shutil
from pathlib import Path

target = shutil.move("/repo/src/a.txt", "/repo/out")
__lython_file = open("/out.txt", "w")
__lython_file.write(target + "|" + str(os.path.exists("/repo/src/a.txt")) + "|" + Path("/repo/out/a.txt").read_text())
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("/repo/out/a.txt|False|alpha", host.ReadText("/out.txt"));
    }

    [Fact]
    public void Shutil_CopyFileObj_CopiesTextFileLikeObjects()
    {
        var host = new MockLythonHost("/repo");
        host.SeedFile("/repo/src/a.txt", "alpha\nbeta");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import shutil
from pathlib import Path

with open("/repo/src/a.txt") as src:
    with open("/repo/out.txt", "w") as dst:
        shutil.copyfileobj(src, dst)

__lython_file = open("/check.txt", "w")
__lython_file.write(Path("/repo/out.txt").read_text())
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("alpha\nbeta", host.ReadText("/check.txt"));
    }

    [Fact]
    public void Shutil_SameFileError_IsCatchable()
    {
        var host = new MockLythonHost("/repo");
        host.SeedFile("/repo/a.txt", "alpha");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import shutil

try:
    shutil.copyfile("/repo/a.txt", "/repo/./a.txt")
except shutil.SameFileError as ex:
    __lython_file = open("/out.txt", "w")
    __lython_file.write(ex.type)
    __lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("SameFileError", host.ReadText("/out.txt"));
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task CopyUsesTheHostResolvedIdentity(bool asynchronous)
    {
        var host = new ResolvingCopyHost();
        using var script = new LythonEngine().Compile("""
            import shutil
            print(shutil.copyfile('link/../file','file'))
            try: shutil.copy('file','alias')
            except shutil.SameFileError: print('same file')
            """);
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("file\nsame file\n", result.StandardOutput);
        Assert.Equal("new", host.Files.ReadText("/repo/file"));
        Assert.Equal("new", host.Files.ReadText("/repo/other/file"));
        Assert.Equal(
            [
                (new LythonPathRequest("link/../file", "/repo"), new LythonPathRequest("file", "/repo")),
                (new LythonPathRequest("file", "/repo"), new LythonPathRequest("alias", "/repo")),
            ],
            host.Copies);
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task ResolvedCopyRefusalPreservesTheDestinationAndRemainsTerminal(bool asynchronous)
    {
        var host = new ResolvingCopyHost { RefuseCopy = true };
        var budget = new LythonMemoryBudget(256 * 1024);
        using var script = new LythonEngine().Compile("""
            import shutil
            try: shutil.copyfile('link/../file','file')
            except BaseException: print('suppressed')
            finally: return 7
            """, budget);
        var baseline = budget.ReservedBytes;
        using (var result = asynchronous ? await script.RunAsync(host) : script.Run(host))
        {
            Assert.False(result.Success);
            Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
            Assert.Equal(12345, result.FailureAttribution?.Requested);
            Assert.Equal("copy refused", result.Failure?.Message);
            Assert.Empty(result.StandardOutput);
        }
        Assert.Single(host.Copies);
        Assert.Equal("old", host.Files.ReadText("/repo/file"));
        Assert.Equal("new", host.Files.ReadText("/repo/other/file"));
        Assert.Equal(baseline, budget.ReservedBytes);
    }

    private sealed class ResolvingCopyHost : ILythonHost, ILythonSynchronousHostCapability
    {
        public MockLythonHost Files { get; } = new("/repo");
        public List<(LythonPathRequest Source, LythonPathRequest Destination)> Copies { get; } = [];
        public bool RefuseCopy { get; init; }
        public bool CompletesSynchronously => true;
        public string Cwd => Files.Cwd;
        public DateTimeOffset LocalNow => Files.LocalNow;
        public DateTimeOffset UtcNow => Files.UtcNow;

        public ResolvingCopyHost()
        {
            Files.SeedFile("/repo/file", "old");
            Files.SeedFile("/repo/other/file", "new");
        }

        private static LythonPathRequest Resolve(LythonPathRequest request) => request.Path switch
        {
            // A contained link can resolve into a deeper directory before '..'.
            "link/../file" => request with { Path = "other/file" },
            "alias" => request with { Path = "file" },
            _ => request,
        };

        public ValueTask<LythonPathStat> StatAsync(LythonPathRequest path, CancellationToken token)
            => Files.StatAsync(Resolve(path), token);
        public ValueTask CopyAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Copies.Add((source, destination));
            if (RefuseCopy) throw new LythonHostException(LythonHostFailureKind.MemoryAdmission, "copy refused", requestedBytes: 12345);
            return Files.CopyAsync(Resolve(source), Resolve(destination), token);
        }

        public ValueTask<bool> ExistsAsync(LythonPathRequest path, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<IReadOnlyList<string>> ListDirAsync(LythonPathRequest path, CancellationToken token) => throw new NotSupportedException();
        public ValueTask MkDirAsync(LythonPathRequest path, CancellationToken token) => throw new NotSupportedException();
        public ValueTask RemoveAsync(LythonPathRequest path, CancellationToken token) => throw new NotSupportedException();
        public ValueTask MoveAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken token) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("import shutil\nshutil.copyfile('/repo/missing.txt', '/repo/out.txt')\n", "FileNotFoundError")]
    [InlineData("import shutil\nshutil.copyfile('/repo/a.txt', '/repo/out')\n", "IsADirectoryError")]
    [InlineData("import shutil\nshutil.copyfile('/repo/a.txt', '/repo/b.txt', follow_symlinks=False)\n", "NotImplementedError")]
    [InlineData("import shutil\nshutil.copy2('/repo/a.txt', '/repo/b.txt')\n", "NotImplementedError")]
    public void Shutil_UnsupportedAndFailureCases_AreExplicit(string source, string exceptionType)
    {
        var host = new MockLythonHost("/repo");
        host.SeedFile("/repo/a.txt", "alpha");
        host.SeedFile("/repo/b.txt", "beta");
        host.MkDir("/repo/out");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(source, host);

        Assert.False(result.Success);
        Assert.Equal(exceptionType, result.Failure?.ExceptionType);
    }

    [Theory]
    [InlineData(false, false), InlineData(false, true)]
    [InlineData(true, false), InlineData(true, true)]
    public async Task DirectRenameAndMoveUseHostCollisionPolicy(bool asynchronous, bool renameReplacesFiles)
    {
        var files = new MockLythonHost("/repo") { RenameReplacesFiles = renameReplacesFiles };
        files.MkDir("/repo/nested");
        foreach (var route in new[] { "os", "path", "shutil" })
        {
            files.SeedFile($"/repo/{route}-source", "new");
            files.SeedFile($"/repo/{route}-destination", "old");
        }
        files.SeedFile("/repo/same", "same");
        files.SeedFile("/repo/collision", "source");
        files.SeedFile("/repo/out/collision", "destination");
        var host = new TracingLythonHost(files);
        using var script = new LythonEngine().Compile("""
            import os
            import shutil
            from pathlib import Path
            try: os.rename('nested/../os-source','os-destination')
            except FileExistsError: print('os conflict')
            try: print(Path('path-source').rename('path-destination'))
            except FileExistsError: print('path conflict')
            os.rename('same','same')
            print(shutil.move('shutil-source','shutil-destination'))
            try: shutil.move('collision','out')
            except shutil.Error: print('nested conflict')
            try: os.rename('missing','missing')
            except FileNotFoundError: print('missing')
            """);
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal((renameReplacesFiles ? "path-destination\n" : "os conflict\npath conflict\n") +
            "shutil-destination\nnested conflict\nmissing\n", result.StandardOutput);
        foreach (var route in new[] { "os", "path", "shutil" })
        {
            var replaced = renameReplacesFiles || route == "shutil";
            Assert.Equal(!replaced, files.Exists($"/repo/{route}-source"));
            Assert.Equal(replaced ? "new" : "old", files.ReadText($"/repo/{route}-destination"));
        }
        Assert.Equal("same", files.ReadText("/repo/same"));
        Assert.Equal("source", files.ReadText("/repo/collision"));
        Assert.Equal("destination", files.ReadText("/repo/out/collision"));
        Assert.Contains(("rename-source", new LythonPathRequest("nested/../os-source", "/repo")), host.PathRequests);
        Assert.DoesNotContain(host.Trace, entry => entry.StartsWith("remove:") || entry.StartsWith("copy:"));
    }

    [Fact]
    public async Task ComparisonHostAppliesRenameAndCopyIdentityPolicies()
    {
        var directory = Directory.CreateTempSubdirectory(OwnedWorkerProcess.FixtureDirectoryPrefix).FullName;
        try
        {
            var host = new ComparisonFileHost(new(
                new Dictionary<string, byte[]> { ["source"] = "new"u8.ToArray(), ["target"] = "old"u8.ToArray() },
                new Dictionary<string, byte[]> { ["target"] = "new"u8.ToArray() }), directory);
            host.Reset();
            var source = new LythonPathRequest("source", "/");
            var target = new LythonPathRequest("target", "/");
            if (OperatingSystem.IsWindows())
            {
                var error = await Assert.ThrowsAsync<LythonHostException>(
                    () => host.RenameAsync(source, target, LythonRenameDestination.HostDefault, default).AsTask());
                Assert.Equal(LythonHostFailureKind.AlreadyExists, error.Kind);
                Assert.True(await host.ExistsAsync(source, default));
                Assert.True(await host.ExistsAsync(target, default));
            }
            else
            {
                await host.RenameAsync(source, target, LythonRenameDestination.HostDefault, default);
                Assert.False(await host.ExistsAsync(source, default));
                host.ReadOutputs();
            }
            host.Reset();
            await host.RenameAsync(source, target, LythonRenameDestination.AllowFileReplacement, default);
            await host.RenameAsync(target, target, LythonRenameDestination.HostDefault, default);
            Assert.False(await host.ExistsAsync(source, default));
            var alias = new LythonPathRequest(OperatingSystem.IsWindows() ? "TARGET" : "./target", "/");
            var aliasError = await Assert.ThrowsAsync<LythonHostException>(
                () => host.CopyAsync(target, alias, default).AsTask());
            Assert.Equal(LythonHostFailureKind.SameFile, aliasError.Kind);
            host.ReadOutputs();
        }
        finally
        {
            OwnedWorkerProcess.ValidateFixtureDirectory(directory);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Shutil_StaticContracts_CoverCallShapeAndPathTypes()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
import shutil

shutil.copyfile(1, "/repo/out.txt")
shutil.copy("/repo/in.txt", 2)
shutil.copy2("/repo/in.txt")
shutil.move("/repo/in.txt", "/repo/out.txt", copy_function=shutil.copy)
""");

        Assert.False(compiled.IsValid);
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA3158" && d.Message.Contains("shutil.copyfile", StringComparison.Ordinal));
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA3158" && d.Message.Contains("shutil.copy", StringComparison.Ordinal));
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA3151" && d.Message.Contains("shutil.copy2", StringComparison.Ordinal));
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA3158" && d.Message.Contains("copy_function", StringComparison.Ordinal));
    }
}

