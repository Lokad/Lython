using System;
using System.IO;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Lokad.Lython.Runtime;
using Lokad.Lython.Runtime.Text;
using Lokad.Lython.Runtime.Zip;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

/// <summary>
/// R36: staged entries are counted, copied under reservation, and released together
/// with their references only once publication succeeds; failed-close storage stays
/// funded while retained by the closed handle. STORED reads reserve before copying, and extraction plans
/// are counted like any other growing collection.
/// </summary>
public sealed class ZipStagedAccountingTests
{
    [Theory]
    [InlineData("extract", false)]
    [InlineData("extract", true)]
    [InlineData("open", false)]
    [InlineData("open", true)]
    public async Task DeniedReturnedNameLeavesTheDestinationAndPrivatePayloadUntouched(string operation, bool asynchronous)
    {
        const string member = "retained-member-path.txt";
        const string destination = "/out/retained-member-path.txt";
        var host = new MockLythonHost("/out");
        using var fixture = new LythonEngine().Run("""
            import zipfile
            with zipfile.ZipFile('/input.zip', 'w') as archive:
                archive.writestr('retained-member-path.txt', b'contents')
            """, host);
        Assert.True(fixture.Success, fixture.Failure?.Message);
        host.SeedFile(destination, "original");
        var writes = 0;
        host.OnFileWrite = () => writes++;

        var budget = new LythonMemoryBudget();
        using (var owner = budget.CreateScope())
        {
            var hook = new AdmissionHookMemoryBudget(owner);
            var context = new LythonRuntime.ExecutionContext(host, new LythonRunOptions { MemoryBudget = hook });
            var span = new LythonSourceSpan(0, 0, 1, 1);
            var module = LythonRuntime.ResolveBuiltinModule("zipfile", context);
            Assert.NotNull(module);
            Assert.True(module.TryGetMember("ZipFile", out var constructor));
            var archive = Assert.IsAssignableFrom<IPyDynamicAttributes>(await Invoke(constructor, PyString.FromString("/input.zip")));
            try
            {
                Assert.True(archive.TryGetMember("getinfo", out var getInfo));
                var info = await Invoke(getInfo, PyString.FromString(member));
                Assert.True(archive.TryGetMember(operation, out var method));
                var baseline = budget.ReservedBytes;
                var expectedCharge = PyString.EstimateApproximateBytes(operation == "extract" ? destination.Length : member.Length);
                hook.RefuseGrowth = charge => charge == expectedCharge;

                var failure = await Assert.ThrowsAsync<LythonRuntimeException>(async () => await Invoke(method, info));

                Assert.Same(context.MemoryGovernor.AdmissionFailure, failure);
                Assert.Equal(LythonFailureReason.SharedMemoryAllowance, failure.Attribution?.Reason);
                Assert.Equal(expectedCharge, failure.Attribution?.Requested);
                Assert.Equal(baseline, budget.ReservedBytes);
                Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
                Assert.Equal(0, writes);
                Assert.Equal("original", host.ReadText(destination));
            }
            finally
            {
                if (asynchronous)
                    await ((IPyAsyncContextManager)archive).ExitAsync(PyNone.Instance, PyNone.Instance, PyNone.Instance);
                else ((IPyContextManager)archive).Exit(PyNone.Instance, PyNone.Instance, PyNone.Instance);
            }

            ValueTask<object> Invoke(object? value, object argument)
            {
                var callable = Assert.IsAssignableFrom<LythonRuntime.ICallable>(value);
                CallArgumentValue[] arguments = [CallArgumentValue.Positional(argument)];
                return asynchronous ? callable.InvokeAsync(arguments, span, context) : new(callable.Invoke(arguments, span, context));
            }
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("readline")]
    public void MemberReadAdmitsItsResultOnceAndAdvancesAfterPublication(string method)
    {
        var host = new MockLythonHost();
        using var built = new LythonEngine().Run("import zipfile\nwith zipfile.ZipFile('/input.zip','w') as archive:\n    archive.writestr('x', b'a'*8192+b'\\n')", host);
        Assert.True(built.Success, built.Failure?.Message);
        var budget = new LythonMemoryBudget();
        using var owner = budget.CreateScope();
        var hook = new AdmissionHookMemoryBudget(owner);
        var context = new LythonRuntime.ExecutionContext(host, new LythonRunOptions { MemoryBudget = hook });
        var span = new LythonSourceSpan(0, 0, 0, 0);
        var module = LythonRuntime.ResolveBuiltinModule("zipfile", context);
        Assert.NotNull(module);
        Assert.True(module.TryGetMember("ZipFile", out var constructor));
        var archive = Assert.IsAssignableFrom<IPyDynamicAttributes>(Assert.IsAssignableFrom<LythonRuntime.ICallable>(constructor)
            .Invoke([CallArgumentValue.Positional(PyString.FromString("/input.zip"))], span, context));
        object Invoke(IPyDynamicAttributes receiver, string member, params CallArgumentValue[] arguments)
        {
            Assert.True(receiver.TryGetMember(member, out var value));
            return Assert.IsAssignableFrom<LythonRuntime.ICallable>(value).Invoke(arguments, span, context);
        }

        var reader = Assert.IsAssignableFrom<IPyDynamicAttributes>(Invoke(archive, "open", CallArgumentValue.Positional(PyString.FromString("x"))));
        Assert.True(reader.TryGetMember("name", out var name));
        Assert.Same(context.MemoryGovernor, Assert.IsType<PyString>(name).OwnerMemoryGovernor);
        const int length = 509;
        var charge = PyBytes.EstimateApproximateBytes(length);
        var requests = 0;
        var before = budget.ReservedBytes;
        hook.RefuseGrowth = bytes => bytes == charge && ++requests > 1;
        try
        {
            var result = Assert.IsType<PyBytes>(Invoke(reader, method, CallArgumentValue.Positional(new BigInteger(length))));
            Assert.Equal(1, requests);
            Assert.Equal(new BigInteger(length), Invoke(reader, "tell"));
            Assert.Same(context.MemoryGovernor, result.OwnerMemoryGovernor);
            Assert.Equal(before + charge, budget.ReservedBytes);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
            Assert.Equal(length, result.Length);
            Assert.Equal((byte)'a', result.Bytes[^1]);
        }
        finally
        {
            try { ((IPyContextManager)reader).Exit(PyNone.Instance, PyNone.Instance, PyNone.Instance); }
            finally { ((IPyContextManager)archive).Exit(PyNone.Instance, PyNone.Instance, PyNone.Instance); }
        }
        owner.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task ClosedArchivesKeepPublicationFunded()
    {
        // Closed handles preserve behavior while conservative publication
        // storage remains funded by the bounded execution owner.
        const string script = "import zipfile\npayload = bytes(32768)\nhandles = []\nfor i in range(2):\n    z = zipfile.ZipFile(\"/a\" + str(i) + \".zip\", \"w\")\n    z.writestr(\"x\", payload)\n    z.close()\n    handles.append(z)\nwith zipfile.ZipFile(\"/a0.zip\") as archive:\n    return [len(handles), archive.read(\"x\") == payload]\n";
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(524288) };
        var sync = new LythonEngine(Utf8RegexProvider.Instance).Run(script, new MockLythonHost(), options);
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(new List<object?> { new BigInteger(2), true }, Assert.IsType<List<object?>>(sync.ReturnValue));

        var asyncResult = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(script, new MockLythonHost(), options);
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(new List<object?> { new BigInteger(2), true }, Assert.IsType<List<object?>>(asyncResult.ReturnValue));
    }

    [Fact]
    public void StagedPayloadAdmissionFailsBeforePublication()
    {
        const string source = "import zipfile\nz=zipfile.ZipFile('/out.zip','w')\nz.writestr('a',bytes(60000))\nz.close()";
        var host = new MockLythonHost();
        var writes = 0;
        host.OnFileWrite = () => writes++;
        var budget = new LythonMemoryBudget(100000);
        using var script = new LythonEngine().Compile(source);
        using (var result = script.Run(host, new LythonRunOptions { MemoryBudget = budget }))
        {
            Assert.False(result.Success);
            Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
            Assert.Equal(0, writes);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task StoredReadRespectsMemoryBudget()
    {
        var seed = new MockLythonHost();
        var built = new LythonEngine(Utf8RegexProvider.Instance).Run("import zipfile\nwith zipfile.ZipFile(\"/t.zip\", \"w\") as archive:\n    archive.writestr(\"x\", bytes(32768), zipfile.ZIP_STORED)\nreturn 1\n", seed);
        Assert.True(built.Success, built.Failure?.Message);
        var archive = seed.ReadBytes("/t.zip");

        const string script = "import zipfile\nwith zipfile.ZipFile(\"/t.zip\") as archive:\n    return len(archive.read(\"x\"))\n";
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(2048) };
        var syncHost = new MockLythonHost();
        syncHost.SeedBytes("/t.zip", archive);
        using var compiledAdmission1 = new LythonEngine(Utf8RegexProvider.Instance).Compile(script);
using         var sync = compiledAdmission1.Run(syncHost,options);
        Assert.False(sync.Success);
        Assert.Equal("MemoryError", sync.Failure?.ExceptionType);

        var asyncHost = new MockLythonHost();
        asyncHost.SeedBytes("/t.zip", archive);
        using var compiledAdmission2 = new LythonEngine(Utf8RegexProvider.Instance).Compile(script);
using         var asyncResult = await compiledAdmission2.RunAsync(asyncHost,options);
        Assert.False(asyncResult.Success);
        Assert.Equal("MemoryError", asyncResult.Failure?.ExceptionType);
    }

    [Fact]
    public async Task DeflatedReadRespectsMemoryBudget()
    {
        var seed = new MockLythonHost();
        var built = new LythonEngine(Utf8RegexProvider.Instance).Run("import zipfile\nwith zipfile.ZipFile(\"/t.zip\", \"w\") as archive:\n    archive.writestr(\"x\", bytes(32768), zipfile.ZIP_DEFLATED)\nreturn 1\n", seed);
        Assert.True(built.Success, built.Failure?.Message);
        var archive = seed.ReadBytes("/t.zip");

        const string script = "import zipfile\nwith zipfile.ZipFile(\"/t.zip\") as archive:\n    return len(archive.read(\"x\"))\n";
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(2048) };
        var syncHost = new MockLythonHost();
        syncHost.SeedBytes("/t.zip", archive);
        using var compiledAdmission3 = new LythonEngine(Utf8RegexProvider.Instance).Compile(script);
using         var sync = compiledAdmission3.Run(syncHost,options);
        Assert.False(sync.Success);
        Assert.Equal("MemoryError", sync.Failure?.ExceptionType);

        var asyncHost = new MockLythonHost();
        asyncHost.SeedBytes("/t.zip", archive);
        using var compiledAdmission4 = new LythonEngine(Utf8RegexProvider.Instance).Compile(script);
using         var asyncResult = await compiledAdmission4.RunAsync(asyncHost,options);
        Assert.False(asyncResult.Success);
        Assert.Equal("MemoryError", asyncResult.Failure?.ExceptionType);
    }

    private static byte[] ManyMemberArchive(int members)
    {
        var seed = new MockLythonHost();
        var built = new LythonEngine(Utf8RegexProvider.Instance).Run("import zipfile\nwith zipfile.ZipFile(\"/t.zip\", \"w\") as archive:\n    for i in range(" + members + "):\n        archive.writestr(\"f\" + str(i), b\"\")\nreturn 1\n", seed);
        Assert.True(built.Success, built.Failure?.Message);
        return seed.ReadBytes("/t.zip");
    }

    private static int FindEndRecord(byte[] archive)
    {
        for (var i = archive.Length - 22; i >= 0; i--)
        {
            if (archive[i] == 0x50 && archive[i + 1] == 0x4B && archive[i + 2] == 0x05 && archive[i + 3] == 0x06)
            {
                return i;
            }
        }

        throw new InvalidOperationException("End record not found.");
    }

    private static LythonRuntime.ExecutionContext NewContext(MockLythonHost host)
    {
        return new LythonRuntime.ExecutionContext(host, new LythonRunOptions(),regexProvider:Utf8RegexProvider.Instance);
    }

    [Fact]
    public void FailedDirectoryParseReleasesMetadataCharges()
    {
        var archive = ManyMemberArchive(200);
        var end = FindEndRecord(archive);
        archive[end + 12]++;
        var host = new MockLythonHost();
        var context = NewContext(host);
        var beforeCommitted = context.MemoryGovernor.CurrentCommittedBytes;
        var beforeReserved = context.MemoryGovernor.CurrentReservedBytes;
        Assert.Throws<InvalidDataException>(() => ZipDirectoryReader.Read(archive, false, context, new LythonSourceSpan(0, 0, 0, 0)));
        Assert.Equal(beforeCommitted, context.MemoryGovernor.CurrentCommittedBytes);
        Assert.Equal(beforeReserved, context.MemoryGovernor.CurrentReservedBytes);
    }

    [Fact]
    public void ParsedDirectoryRetainsExactlyItsCharge()
    {
        var archive = ManyMemberArchive(200);
        var host = new MockLythonHost();
        var context = NewContext(host);
        var beforeCommitted = context.MemoryGovernor.CurrentCommittedBytes;
        var directory = ZipDirectoryReader.Read(archive, false, context, new LythonSourceSpan(0, 0, 0, 0));
        Assert.Equal(200, directory.Entries.Count);
        Assert.True(directory.MetadataCharge > 0, "expected a positive metadata charge");
        Assert.Equal(beforeCommitted + directory.MetadataCharge, context.MemoryGovernor.CurrentCommittedBytes);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        context.MemoryGovernor.Release(directory.MetadataCharge);
        Assert.Equal(beforeCommitted, context.MemoryGovernor.CurrentCommittedBytes);
    }

    [Fact]
    public async Task RepeatedRecognitionStaysCharged()
    {
        const string script = "import zipfile\nreturn [zipfile.is_zipfile(\"/t.zip\") for _ in range(30)]\n";
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(131072) };
        var syncHost = new MockLythonHost();
        syncHost.SeedBytes("/t.zip", ManyMemberArchive(200));
        var sync = new LythonEngine(Utf8RegexProvider.Instance).Run(script, syncHost, options);
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(30, Assert.IsType<List<object?>>(sync.ReturnValue).Count);

        var asyncHost = new DelayedLythonHost("/");
        asyncHost.SeedBytes("/t.zip", ManyMemberArchive(200));
        var asyncResult = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(script, asyncHost, options);
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(30, Assert.IsType<List<object?>>(asyncResult.ReturnValue).Count);
    }

    [Fact]
    public async Task FailedOpenThenRecognize()
    {
        var archive = ManyMemberArchive(200);
        var end = FindEndRecord(archive);
        archive[end + 12]++;
        const string script = "import zipfile\ndef probe():\n    try:\n        archive = zipfile.ZipFile(\"/t.zip\")\n        archive.close()\n    except zipfile.BadZipFile:\n        return True\n    return False\nbad = 0\nfor _ in range(10):\n    if probe():\n        bad = bad + 1\nreturn [bad, zipfile.is_zipfile(\"/t.zip\")]\n";
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(153600) };
        var syncHost = new MockLythonHost();
        syncHost.SeedBytes("/t.zip", archive);
        var sync = new LythonEngine(Utf8RegexProvider.Instance).Run(script, syncHost, options);
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(new List<object?> { new BigInteger(10), false }, Assert.IsType<List<object?>>(sync.ReturnValue));

        var asyncHost = new DelayedLythonHost("/");
        asyncHost.SeedBytes("/t.zip", archive);
        var asyncResult = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(script, asyncHost, options);
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(new List<object?> { new BigInteger(10), false }, Assert.IsType<List<object?>>(asyncResult.ReturnValue));
    }

    [Fact]
    public async Task RetainedClosedWritersStayCharged()
    {
        // R36 public repro: 20 closed DEFLATED writers holding 32KiB each
        // cannot hide 640KiB of staged storage inside a 512KiB budget.
        const string script = "import zipfile\npayload = bytes(32768)\nhandles = []\nwith zipfile.ZipFile(\"/out.zip\", \"w\", compression=zipfile.ZIP_DEFLATED) as archive:\n    for i in range(20):\n        handle = archive.open(\"x\" + str(i), \"w\")\n        handle.write(payload)\n        handle.close()\n        handles.append(handle)\nreturn len(handles)\n";
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(524288) };
        var sync = new LythonEngine(Utf8RegexProvider.Instance).Run(script, new MockLythonHost(), options);
        Assert.False(sync.Success);
        Assert.Equal("MemoryError", sync.Failure?.ExceptionType);

        var asyncResult = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(script, new MockLythonHost(), options);
        Assert.False(asyncResult.Success);
        Assert.Equal("MemoryError", asyncResult.Failure?.ExceptionType);
    }


    [Fact]
    public async Task ManyTinyMembersEnforceMemoryBudget()
    {
        // R36: thousands of individually tiny members still accumulate
        // staged storage against the memory budget.
        const string script = "import zipfile\nwith zipfile.ZipFile(\"/t.zip\", \"w\") as archive:\n    for i in range(2000):\n        archive.writestr(\"f\" + str(i), b\"\")\nreturn 1\n";
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) };
        var sync = new LythonEngine(Utf8RegexProvider.Instance).Run(script, new MockLythonHost(), options);
        Assert.False(sync.Success);
        Assert.Equal("MemoryError", sync.Failure?.ExceptionType);

        var asyncResult = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(script, new MockLythonHost(), options);
        Assert.False(asyncResult.Success);
        Assert.Equal("MemoryError", asyncResult.Failure?.ExceptionType);
    }


    [Fact]
    public async Task CancelledStagedWriteFailsExplicitly()
    {
        // R36: a cancelled staged write honors cancellation instead of
        // running to completion or failing with an unrelated error.
        const string script = "import zipfile\nwith zipfile.ZipFile(\"/out.zip\", \"w\") as archive:\n    archive.writestr(\"a\", bytes(1000))\nreturn 1\n";
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var options = new LythonRunOptions { CancellationToken = cancellation.Token };
        var sync = new LythonEngine(Utf8RegexProvider.Instance).Run(script, new MockLythonHost(), options);
        Assert.False(sync.Success);
        Assert.Equal("RuntimeError", sync.Failure?.ExceptionType);
        Assert.Contains("execution canceled", sync.Failure?.Message ?? string.Empty, StringComparison.Ordinal);

        var asyncResult = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(script, new MockLythonHost(), options);
        Assert.False(asyncResult.Success);
        Assert.Equal("RuntimeError", asyncResult.Failure?.ExceptionType);
        Assert.Contains("execution canceled", asyncResult.Failure?.Message ?? string.Empty, StringComparison.Ordinal);
    }


    [Fact]
    public void DeflatedSerializeTransientsStayCharged()
    {
        // R36: one incompressible DEFLATED entry holds staged, compressed and
        // builder copies at once; the serializer transients stay charged, so a
        // budget between one and two payloads fails instead of succeeding.
        // Measured old peak is about 600KB accounted for a 200KB payload.
        var data = new byte[200000];
        new Random(42).NextBytes(data);
        var host = new MockLythonHost();
        var budget = new LythonMemoryBudget(700000);
        using var owner = budget.CreateScope();
        var context = new LythonRuntime.ExecutionContext(host, new LythonRunOptions { MemoryBudget = owner },regexProvider:Utf8RegexProvider.Instance);
        var entry = new ZipRecordWriter.StagedEntry("a", [(byte)'a'], 0, 0, 0, 8, 6, [], [], 0, 0, data, null, false);
        var failure = Assert.Throws<LythonRuntimeException>(() => ZipRecordWriter.SerializeArchive([entry], [], true, context, null));
        Assert.Contains("memory budget exceeded", failure.Message, StringComparison.Ordinal);
        Assert.True(budget.ReservedBytes > 0);
        owner.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
    }


}
