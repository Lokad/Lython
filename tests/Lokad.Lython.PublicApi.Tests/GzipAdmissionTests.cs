using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class GzipAdmissionTests
{
    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task ValidatedEofReleasesInflateWindowBeforeTheReaderCloses(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import gzip, io, sys
            data = bytes.fromhex('1F8B08000000000002FFCB48CDC9C9070086A6103605000000')
            source = io.BytesIO(data)
            reader = gzip.GzipFile(fileobj=source)
            assert reader.read() == b'hello'
            assert reader.read() == b''
            assert reader.tell() == 5
            assert not reader.closed
            sys.stdout.write('before')
            reader.close()
            sys.stdout.write('after')
            assert reader.closed
            assert not source.closed
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var budget = new LythonMemoryBudget(512 * 1024);
        var observed = new List<long>();
        var host = new MockLythonHost { OnStandardOutputWrite = () => observed.Add(budget.ReservedBytes) };
        var options = new LythonRunOptions { MemoryBudget = budget };
        using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("beforeafter", result.StandardOutput);
            Assert.Equal(2, observed.Count);
            // Both samples follow valid EOF. Closing should no longer return an inflate window.
            Assert.InRange(observed[0] - observed[1], -1024, 1024);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData("gzip.compress(b'payload',mtime=0)")]
    [InlineData("gzip.decompress(data)")]
    public async Task BulkNativeStorageRefusalIsTerminalAndReturnsAllowance(string expression)
    {
        using var script = new LythonEngine().Compile("import gzip,time\ndata=gzip.compress(b'payload',mtime=0)\ntime.time()\ntry:\n " + expression + "\nexcept MemoryError:\n pass\nprint('continued')");
        foreach (var asynchronous in new[] { false, true })
        {
            var budget = new AdmissionGateBudget();
            var host = new AdmissionGateHost(budget, 32768);
            using (var result = asynchronous ? await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget })
                : script.Run(host, new LythonRunOptions { MemoryBudget = budget }))
            {
                Assert.False(result.Success);
                Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
                Assert.DoesNotContain("continued", result.StandardOutput);
            }
            Assert.Equal(0, budget.Root.ReservedBytes);
        }
    }

    [Theory]
    [InlineData(false, "gzip.GzipFile", "wb")]
    [InlineData(true, "gzip.GzipFile", "wb")]
    [InlineData(false, "gzip.open", "wb")]
    [InlineData(true, "gzip.open", "wb")]
    [InlineData(false, "gzip.open", "wt")]
    [InlineData(true, "gzip.open", "wt")]
    public async Task RefusedCompressorDoesNotCreateOrTruncate(bool exists, string factory, string mode)
    {
        using var script = new LythonEngine().Compile("import gzip,time\ntime.time()\n" + factory + "('data.gz','" + mode + "')");
        foreach (var asynchronous in new[] { false, true })
        {
            var immediate = new MockLythonHost();
            var delayed = new DelayedLythonHost();
            byte[] original = [1, 2, 3];
            if (exists) { immediate.SeedBytes("/data.gz", original); delayed.SeedBytes("/data.gz", original); }
            var budget = new AdmissionGateBudget();
            ILythonHost files = asynchronous ? delayed : immediate;
            var host = new AdmissionGateHost(budget, 32768, files);
            using (var result = asynchronous ? await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget })
                : script.Run(host, new LythonRunOptions { MemoryBudget = budget }))
            {
                Assert.False(result.Success);
                Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
                Assert.Equal(exists, await files.ExistsAsync(new LythonPathRequest("/data.gz", "/"), CancellationToken.None));
                if (exists) Assert.Equal(original, asynchronous ? delayed.ReadBytes("/data.gz") : immediate.ReadBytes("/data.gz"));
            }
            Assert.Equal(0, budget.Root.ReservedBytes);
        }
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task TextReaderTransfersPreflightWhenOnlyAdmittedStorageCanBeUsed(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("import gzip\ngzip.open('data.gz','rt')");
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var budget = new AdmissionGateBudget();
        var host = new MockLythonHost();
        host.SeedBytes("/data.gz", Convert.FromHexString("1F8B08000000000002FFCB48CDC9C9070086A6103605000000"));
        // Host acquisition stays funded. After the binary wrapper acquires
        // its own shell, only storage that already has an owner can be used.
        host.OnFileOpen = () => budget.OnNextResizeGrowth = () => budget.Gate(0);
        var options = new LythonRunOptions { MemoryBudget = budget };
        using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
            Assert.True(result.Success, result.Failure?.Message);
        Assert.True(budget.AtGate > 0);
        Assert.Equal(1, host.OpenFileCount);
        Assert.Equal(1, host.ClosedFileCount);
        Assert.Equal(0, budget.Root.ReservedBytes);
    }

    [Theory]
    [InlineData("gzip.GzipFile")]
    [InlineData("gzip.open")]
    public async Task LargeFilenameUsesOrdinaryOpenAdmission(string factory)
    {
        using var script = new LythonEngine().Compile("import gzip,time\nname='x'*262144\ntime.time()\n" + factory + "(name,'rb')");
        foreach (var asynchronous in new[] { false, true })
        {
            var budget = new AdmissionGateBudget();
            var host = new AdmissionGateHost(budget, 32768, new MockLythonHost());
            using (var result = asynchronous ? await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget })
                : script.Run(host, new LythonRunOptions { MemoryBudget = budget }))
            {
                Assert.False(result.Success);
                Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
            }
            Assert.Equal(0, budget.Root.ReservedBytes);
        }
    }
}
