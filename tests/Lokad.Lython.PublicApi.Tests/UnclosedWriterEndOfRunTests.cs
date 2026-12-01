using System.Numerics;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

// Execution-end ownership for open text writers: successful execution
// publishes outstanding writers (flush + close) instead of silently
// discarding accepted writes. A top-level return publishes too, while a
// publication failure replaces the outcome. Failures still attempt
// publication without masking the original error; cancellation publishes
// nothing, so a cancelled run leaves no file behind.
public sealed class UnclosedWriterEndOfRunTests
{
    [Fact]
    public void AnonymousWrite_PublishesAtSuccessfulEnd()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run("print(open('/out.txt', 'w').write('yes'))", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("3\n", result.StandardOutput);
        Assert.True(host.Exists("/out.txt"));
        Assert.Equal("yes", host.ReadText("/out.txt"));
    }

    [Fact]
    public async Task AnonymousWrite_PublishesAtSuccessfulEndAsync()
    {
        var host = new MockLythonHost();
        var result = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync("print(open('/out.txt', 'w').write('yes'))", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("3\n", result.StandardOutput);
        Assert.True(await host.ExistsAsync(new LythonPathRequest("/out.txt", "/"), CancellationToken.None));
        Assert.Equal("yes", host.ReadText("/out.txt"));
    }

    [Fact]
    public async Task AnonymousWrite_AwaitsDelayedPublication()
    {
        var host = new DelayedLythonHost();
        var result = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync("print(open('/out.txt', 'w').write('yes'))", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.True(host.CompletedAsynchronously > 0);
        Assert.Equal("yes", host.ReadText("/out.txt"));
    }

    [Fact]
    public void AssignedHandleWithoutClose_Publishes()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run("f = open('/out.txt', 'w')\nf.write('yes')", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("yes", host.ReadText("/out.txt"));
    }

    [Fact]
    public void HandleReassignedToNone_Publishes()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run("f = open('/out.txt', 'w')\nf.write('yes')\nf = None", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("yes", host.ReadText("/out.txt"));
    }

    [Fact]
    public void TopLevelReturn_PublishesDirtyWriter()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run("f = open('/out.txt', 'w')\nf.write('yes')\nreturn 7", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(new BigInteger(7), result.ReturnValue);
        Assert.Equal("yes", host.ReadText("/out.txt"));
    }

    [Fact]
    public async Task TopLevelReturn_PublishesDirtyWriterAsync()
    {
        var host = new MockLythonHost();
        var result = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync("f = open('/out.txt', 'w')\nf.write('yes')\nreturn 7", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(new BigInteger(7), result.ReturnValue);
        Assert.Equal("yes", host.ReadText("/out.txt"));
    }

    [Theory]
    [InlineData(false, "pass")]
    [InlineData(true, "pass")]
    [InlineData(false, "return None")]
    [InlineData(true, "return None")]
    [InlineData(false, "return 7")]
    [InlineData(true, "return 7")]
    public async Task PublicationFailureReplacesCompletionAndPreservesCapturedOutput(bool asynchronous, string ending)
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("f = open('/out.txt', 'w')\nf.write('yes')\nprint('before')\n" + ending);
        Assert.True(script.IsValid);
        var host = new MockLythonHost();
        host.OnStandardOutputWrite = () => host.FailNextFileWrite("/out.txt", "publication blocked");

        var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.False(result.Success);
        Assert.Equal("publication blocked", result.Failure?.Message);
        Assert.Equal(LythonFailureReason.HostOperationFailed, result.FailureAttribution?.Reason);
        Assert.Null(result.ReturnValue);
        Assert.Equal("before\n", result.StandardOutput);
        // Failed close retires staging; cleanup must not replay publication.
        Assert.Empty(host.ReadText("/out.txt"));

        host.OnStandardOutputWrite = null;
        var retry = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(retry.Success, retry.Failure?.Message);
        Assert.Equal("yes", host.ReadText("/out.txt"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicationFailureStillClosesOtherOutstandingWriters(bool asynchronous)
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            good = open('/good.txt', 'w')
            good.write('kept')
            bad = open('/bad.txt', 'w')
            bad.write('denied')
            return 7
            """);
        Assert.True(script.IsValid);
        var host = new MockLythonHost();
        host.FailFileWrite("/bad.txt", "publication blocked");

        var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.False(result.Success);
        Assert.Equal("publication blocked", result.Failure?.Message);
        Assert.Equal(LythonFailureReason.HostOperationFailed, result.FailureAttribution?.Reason);
        Assert.Null(result.ReturnValue);
        Assert.Equal("kept", host.ReadText("/good.txt"));
        Assert.False(host.Exists("/bad.txt"));
    }

    [Fact]
    public void FlushThenDirtySuffix_PublishesBoth()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run("f = open('/out.txt', 'w')\nf.write('yes')\nf.flush()\nf.write('!')", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("yes!", host.ReadText("/out.txt"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task OutstandingWritersCloseOnceInReverseOpenOrder(bool asynchronous, bool fail)
    {
        var source = """
            for i in range(12):
                open('/out.txt', 'a').write(str(i) + ',')
            """;
        if (fail) source += "\nraise ValueError('original')";
        using var script = new LythonEngine().Compile(source);
        var host = new MockLythonHost();
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);

        Assert.Equal(!fail, result.Success);
        if (fail) Assert.Equal("original", result.Failure?.Message);
        Assert.Equal("11,10,9,8,7,6,5,4,3,2,1,0,", host.ReadText("/out.txt"));
        Assert.Equal(12, host.OpenFileCount);
        Assert.Equal(12, host.ClosedFileCount);
    }

    [Fact]
    public void BareOpen_PublishesEmptyFile()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run("open('/out.txt', 'w')", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.True(host.Exists("/out.txt"));
        Assert.Equal(string.Empty, host.ReadText("/out.txt"));
    }

    [Fact]
    public void AppendWithoutClose_Publishes()
    {
        var host = new MockLythonHost();
        host.SeedFile("/out.txt", "old");
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run("f = open('/out.txt', 'a')\nf.write('yes')", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("oldyes", host.ReadText("/out.txt"));
    }

    [Fact]
    public void FailureStillPublishes_PreservesFailure()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run("f = open('/out.txt', 'w')\nf.write('yes')\nraise ValueError('boom')", host);
        Assert.False(result.Success);
        Assert.Equal("ValueError", result.Failure?.ExceptionType);
        Assert.Equal("yes", host.ReadText("/out.txt"));
    }

    [Fact]
    public async Task FailureStillPublishes_PreservesFailureAsync()
    {
        var host = new DelayedLythonHost();
        var result = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync("f = open('/out.txt', 'w')\nf.write('yes')\nraise ValueError('boom')", host);
        Assert.False(result.Success);
        Assert.Equal("ValueError", result.Failure?.ExceptionType);
        Assert.Equal("yes", host.ReadText("/out.txt"));
    }

    [Fact]
    public void ExplicitClose_RemainsIdempotent()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run("f = open('/out.txt', 'w')\nf.write('yes')\nf.close()\nf.close()", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("yes", host.ReadText("/out.txt"));
    }

    [Fact]
    public void ContextManager_Publishes()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run("with open('/out.txt', 'w') as f:\n    f.write('yes')", host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("yes", host.ReadText("/out.txt"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledRunLeavesOpenedOutputEmpty(bool asynchronous)
    {
        using var cts = new CancellationTokenSource();
        var budget = new LythonMemoryBudget(4 * 1024 * 1024);
        using (var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            "f = open('/out.txt', 'w')\nf.write('yes')\nprint('buffered')\nprint('after')", budget))
        {
            Assert.True(script.IsValid);
            var baseline = budget.ReservedBytes;
            // The real host callback runs after the file writer accepts bytes.
            // This finite fixture tests cancelled publication; active pure-loop
            // cancellation has its own quiet-scheduler coverage.
            var host = new MockLythonHost { OnStandardOutputWrite = cts.Cancel };
            var options = new LythonRunOptions { CancellationToken = cts.Token };
            using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
            {
                Assert.True(cts.IsCancellationRequested);
                Assert.False(result.Success);
                Assert.Equal("RuntimeError", result.Failure?.ExceptionType);
                Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
                Assert.DoesNotContain("after", result.StandardOutput);
                Assert.True(host.Exists("/out.txt"));
                Assert.Empty(host.ReadBytes("/out.txt"));
            }
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }
}
