using System.IO.Compression;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class OwnedByteFileTests
{
    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task TextDirectionAndClosedContextEntryUsePythonErrors(bool asynchronous)
    {
        var host = new MockLythonHost(); host.SeedFile("/input", "x");
        using var script = new LythonEngine().Compile("""
            for mode in ('r','w'):
                f=open('input',mode)
                try:
                    if mode=='r':f.write('x')
                    else:f.read()
                except Exception as error:print(type(error).__name__,isinstance(error,OSError),isinstance(error,ValueError))
                f.close()
                try:
                    with f:print('body')
                except Exception as error:print(type(error).__name__)
            """);
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("UnsupportedOperation True True\nValueError\nUnsupportedOperation True True\nValueError\n", result.StandardOutput);
        Assert.Equal(2, host.OpenFileCount); Assert.Equal(host.OpenFileCount, host.ClosedFileCount);
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task InterleavedAppendUsesActualPublicationPosition(bool asynchronous)
    {
        var host = new MockLythonHost(); host.SeedBytes("/target", "s"u8.ToArray());
        using var script = new LythonEngine().Compile("""
            with open('target','ab') as first, open('target','ab') as second:
                first.write(b'A'); second.write(b'B')
                second.flush(); first.flush()
                print(first.tell(),second.tell())
            """);
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("3 2\n", result.StandardOutput);
        Assert.Equal("sBA"u8.ToArray(), host.ReadBytes("/target"));
        Assert.Equal(host.OpenFileCount, host.ClosedFileCount);
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task TextAppendTellPublishesPendingBytesBeforeReadingTheCursor(bool asynchronous)
    {
        var host = new MockLythonHost();
        host.SeedFile("/target", "base");
        using var script = new LythonEngine().Compile("""
            with open('target','a',encoding='utf-8') as first, open('target','a',encoding='utf-8') as second:
                first.write('A')
                first.flush()
                print(second.tell())
                second.write('B')
                print(second.tell())
                with open('target',encoding='utf-8') as current:
                    print(current.read())
                second.flush()
                print(second.tell())
            """);
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("4\n6\nbaseAB\n6\n", result.StandardOutput);
        Assert.Equal("baseAB", host.ReadText("/target"));
        Assert.Equal(host.OpenFileCount, host.ClosedFileCount);
    }

    [Theory]
    [InlineData("complete"), InlineData("cancel"), InlineData("refuse")]
    public async Task TextTellJoinsPendingPublicationAndDisposal(string outcome)
    {
        var entered = Signal(); var release = Signal(); var closing = Signal(); var closeRelease = Signal();
        var host = new FileHost { CompletesSynchronously = false };
        host.Inner.SeedFile("/target", "base");
        using var cancellation = new CancellationTokenSource();
        host.Write = async (file, buffer, token) =>
        {
            Assert.Equal(cancellation.Token, token);
            entered.TrySetResult();
            await release.Task;
            Assert.Equal("pending"u8.ToArray(), buffer.ToArray());
            if (outcome == "refuse")
                return new(0, new LythonHostException(LythonHostFailureKind.MemoryAdmission,
                    "tell publication refused", requestedBytes: 12345));
            token.ThrowIfCancellationRequested();
            return await file.WriteAsync(buffer, token);
        };
        host.Dispose = async file =>
        {
            closing.TrySetResult();
            await closeRelease.Task;
            await file.DisposeAsync();
        };
        var budget = new LythonMemoryBudget(256 * 1024);
        using var script = new LythonEngine().Compile("""
            with open('target','a',encoding='utf-8') as target:
                target.write('pending')
                print(target.tell())
            """, budget);
        var baseline = budget.ReservedBytes;
        var run = script.RunAsync(host, new LythonRunOptions { CancellationToken = cancellation.Token });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("base", host.Inner.ReadText("/target"));
            Assert.True(budget.ReservedBytes > baseline);
            if (outcome == "cancel") cancellation.Cancel();
            Assert.False(run.IsCompleted);
            release.TrySetResult();
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(run.IsCompleted);
            Assert.True(budget.ReservedBytes > baseline);
            closeRelease.TrySetResult();
            using (var result = await run.WaitAsync(TimeSpan.FromSeconds(10)))
            {
                if (outcome == "complete")
                {
                    Assert.True(result.Success, result.Failure?.Message);
                    Assert.Equal("11\n", result.StandardOutput);
                }
                else
                {
                    Assert.False(result.Success);
                    Assert.Empty(result.StandardOutput);
                    Assert.Equal(outcome == "cancel" ? LythonFailureReason.Cancelled : LythonFailureReason.SharedMemoryAllowance,
                        result.FailureAttribution?.Reason);
                    if (outcome == "refuse") Assert.Contains("tell publication refused", result.Failure?.Message);
                }
            }
            Assert.Equal(outcome == "complete" ? "basepending" : "base", host.Inner.ReadText("/target"));
            Assert.Equal(1, host.WriteCalls);
            Assert.Equal(1, host.Inner.ClosedFileCount);
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        finally { release.TrySetResult(); closeRelease.TrySetResult(); using var drained = await run; }
    }

    [Theory]
    [InlineData("readline", "complete"), InlineData("readline", "cancel"), InlineData("readline", "refuse")]
    [InlineData("iterate", "complete"), InlineData("iterate", "cancel"), InlineData("iterate", "refuse")]
    [InlineData("csv", "complete"), InlineData("csv", "cancel"), InlineData("csv", "refuse")]
    [InlineData("json", "complete"), InlineData("json", "cancel"), InlineData("json", "refuse")]
    public async Task PartialLinesKeepStorageThroughPendingRefillAndClose(string mode, string outcome)
    {
        var entered = Signal(); var readRelease = Signal(); var closing = Signal(); var closeRelease = Signal();
        using var cancellation = new CancellationTokenSource();
        var budget = new LythonMemoryBudget(1024 * 1024);
        var host = new FileHost { CompletesSynchronously = false };
        // Two bytes form a complete decoded window without a line terminator.
        // The next short read suspends after partial line storage already exists.
        var prefix = mode == "json" ? "\"a"u8.ToArray() : "ab"u8.ToArray();
        var suffix = mode == "json" ? "\"\n"u8.ToArray() : "\n"u8.ToArray();
        host.Inner.SeedBytes("/source", [.. prefix, .. suffix]);
        var reads = 0;
        host.Read = async (sourceFile, buffer, token) =>
        {
            Assert.Equal(cancellation.Token, token);
            if (++reads == 1) { prefix.CopyTo(buffer); return prefix.Length; }
            if (reads > 2) return 0;
            entered.TrySetResult();
            await readRelease.Task;
            if (outcome == "refuse")
            {
                using var admission = budget.CreateScope();
                Assert.False(admission.TryReserve(2 * 1024 * 1024, out _));
                throw new LythonHostException(LythonHostFailureKind.MemoryAdmission,
                    "line refill refused", requestedBytes: 2 * 1024 * 1024);
            }
            suffix.CopyTo(buffer); // Finish the original borrow even after cancellation.
            return suffix.Length;
        };
        host.Dispose = async file =>
        {
            closing.TrySetResult(); await closeRelease.Task; await file.DisposeAsync();
            if (outcome == "refuse") throw new LythonHostException(LythonHostFailureKind.Transport, "secondary close failure");
        };
        var expression = mode switch
        {
            "readline" => "len(source.readline())",
            "iterate" => "len(next(source))",
            "csv" => "len(next(csv.reader(source))[0])",
            _ => "len(json.loads(next(source)))",
        };
        var imports = mode is "csv" or "json" ? $"import {mode}\n" : "";
        using var script = new LythonEngine().Compile(imports +
            $"try:\n with open('source') as source:\n  print({expression})\nexcept MemoryError:\n print('suppressed')\nfinally:\n return 7\n", budget);
        Assert.True(script.IsValid, string.Join("|", script.Diagnostics));
        var baseline = budget.ReservedBytes;
        var run = script.RunAsync(host, new LythonRunOptions { CancellationToken = cancellation.Token });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var pendingBalance = budget.ReservedBytes;
            Assert.True(pendingBalance > baseline + 256);
            if (outcome == "cancel") cancellation.Cancel();
            Assert.False(run.IsCompleted);
            Assert.True(budget.ReservedBytes >= pendingBalance);
            readRelease.TrySetResult();
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(run.IsCompleted);
            Assert.True(budget.ReservedBytes > baseline + 256);
            Assert.Equal(0, host.Inner.ClosedFileCount);
            closeRelease.TrySetResult();
            using (var result = await run.WaitAsync(TimeSpan.FromSeconds(10)))
            {
                Assert.Equal(outcome == "complete", result.Success);
                if (outcome == "complete")
                    Assert.Equal(mode == "csv" ? "2\n" : mode == "json" ? "1\n" : "3\n", result.StandardOutput);
                else
                {
                    Assert.Empty(result.StandardOutput);
                    Assert.Equal(outcome == "cancel" ? LythonFailureReason.Cancelled : LythonFailureReason.SharedMemoryAllowance,
                        result.FailureAttribution?.Reason);
                    if (outcome == "refuse")
                    {
                        Assert.Equal(2 * 1024 * 1024, result.FailureAttribution?.Requested);
                        Assert.Contains("line refill refused", result.Failure?.Message);
                    }
                }
            }
            Assert.Equal(2, reads);
            Assert.Equal(1, host.Inner.ClosedFileCount);
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        finally
        {
            readRelease.TrySetResult(); closeRelease.TrySetResult();
            using var drained = await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Theory]
    [InlineData(false, false), InlineData(true, false)]
    [InlineData(false, true), InlineData(true, true)]
    public async Task OpenedIdentitiesAndIndependentCursorsSurvivePathReplacement(bool asynchronous, bool text)
    {
        var host = new MockLythonHost();
        host.SeedBytes("/source", "abcdef"u8.ToArray());
        host.SeedBytes("/target", "old"u8.ToArray());
        var changed = false;
        host.OnStandardOutputWrite = () =>
        {
            if (changed) return;
            changed = true;
            host.Move("/source", "/moved-source"); host.SeedBytes("/source", "replacement"u8.ToArray());
            host.Move("/target", "/moved-target"); host.SeedBytes("/target", "replacement"u8.ToArray());
        };
        var source = """
            with open('source','rb') as a, open('source','rb') as b, open('target','wb') as out:
                print('ready',end='')
                print(a.read(2).decode(),b.read().decode(),a.read().decode())
                out.write(b'kept')
            """;
        if (text) source = source.Replace("'rb'", "'r'").Replace("'wb'", "'w'").Replace(".decode()", "").Replace("b'kept'", "'kept'");
        using var script = new LythonEngine().Compile(source);
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("readyab abcdef cdef\n", result.StandardOutput);
        Assert.Equal("kept"u8.ToArray(), host.ReadBytes("/moved-target"));
        Assert.Equal("replacement"u8.ToArray(), host.ReadBytes("/target"));
        Assert.Equal(3, host.OpenFileCount); Assert.Equal(host.OpenFileCount, host.ClosedFileCount);
    }

    [Theory]
    [InlineData("source/../other", "NotADirectoryError")]
    [InlineData("source/", "NotADirectoryError")]
    [InlineData("missing/../source", "FileNotFoundError")]
    [InlineData("", "FileNotFoundError")]
    public async Task HostSeesUnresolvedPathIntent(string path, string error)
    {
        var host = new FileHost(); host.Inner.SeedBytes("/source", [1]);
        using var result = await new LythonEngine().RunAsync("open('" + path + "','rb')", host);
        Assert.False(result.Success); Assert.Equal(error, result.Failure?.ExceptionType);
        Assert.Equal(new LythonPathRequest(path, "/"), host.LastRequest);
        Assert.Equal(0, host.Inner.OpenFileCount);
    }

    [Theory]
    [InlineData(false, "zero"), InlineData(true, "zero")]
    [InlineData(false, "partial"), InlineData(true, "partial")]
    [InlineData(false, "partial-zero"), InlineData(true, "partial-zero")]
    [InlineData(false, "unknown"), InlineData(true, "unknown")]
    [InlineData(false, "short"), InlineData(true, "short")]
    [InlineData(false, "flush"), InlineData(true, "flush")]
    public async Task AcceptedPrefixesNeverReplayAndKnownZeroCanRetry(bool asynchronous, string failureMode)
    {
        var host = new FileHost();
        host.Write = async (file, buffer, token) =>
        {
            if (failureMode == "short") return await file.WriteAsync(buffer[..Math.Min(2, buffer.Length)], token);
            if (failureMode == "partial-zero")
                return host.WriteCalls == 1 ? await file.WriteAsync(buffer[..3], token)
                    : new LythonFileWriteResult(0, new LythonHostException(LythonHostFailureKind.Transport, "later write failed"));
            if (host.WriteCalls != 1 || failureMode == "flush") return await file.WriteAsync(buffer, token);
            var prefix = failureMode == "partial" ? 3 : failureMode == "unknown" ? 2 : 0;
            if (prefix != 0) await file.WriteAsync(buffer[..prefix], token);
            return new LythonFileWriteResult(failureMode == "unknown" ? null : prefix,
                new LythonHostException(LythonHostFailureKind.Transport, "publication failed"));
        };
        host.Flush = (file, token) => failureMode == "flush" && host.FlushCalls == 1
            ? ValueTask.FromException(new LythonHostException(LythonHostFailureKind.Transport, "flush failed")) : file.FlushAsync(token);
        var budget = new LythonMemoryBudget(1024 * 1024);
        using (var script = new LythonEngine().Compile("""
            f=open('target','wb')
            f.write(b'abcdef')
            try:f.flush()
            except OSError:print(f.closed)
            if not f.closed:f.flush()
            f.close()
            """, budget))
        {
            var baseline = budget.ReservedBytes;
            using (var result = asynchronous ? await script.RunAsync(host) : script.Run(host))
            {
                Assert.True(result.Success, result.Failure?.Message);
                Assert.Equal(failureMode is "partial" or "partial-zero" or "unknown" ? "True\n" : failureMode == "short" ? "" : "False\n", result.StandardOutput);
                Assert.Equal(failureMode is "partial" or "partial-zero" ? "abc"u8.ToArray() : failureMode == "unknown" ? "ab"u8.ToArray() : "abcdef"u8.ToArray(), host.Inner.ReadBytes("/target"));
                Assert.Equal(failureMode is "zero" or "partial-zero" ? 2 : failureMode == "short" ? 3 : 1, host.WriteCalls);
                Assert.Equal(1, host.Inner.ClosedFileCount);
            }
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task RefusedAcquisitionPrecedesTruncationAndGuestContinuation(bool asynchronous)
    {
        var budget = new AdmissionGateBudget();
        var host = new FileHost { BeforeOpen = () => budget.Gate(0) };
        host.Inner.SeedBytes("/target", "before"u8.ToArray());
        using var script = new LythonEngine().Compile("try:open('target','wb')\nexcept Exception:print('continued')");
        using (var result = asynchronous ? await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget })
            : script.Run(host, new LythonRunOptions { MemoryBudget = budget }))
        {
            Assert.False(result.Success); Assert.Empty(result.StandardOutput);
            Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
            Assert.Equal("before"u8.ToArray(), host.Inner.ReadBytes("/target"));
            Assert.Equal(0, host.Inner.OpenFileCount);
        }
        Assert.Equal(0, budget.Root.ReservedBytes);
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task RefusedWriteAdmissionIsTerminalAndCleanupCannotMaskIt(bool asynchronous)
    {
        var host = new FileHost();
        host.Write = (_, _, _) => ValueTask.FromResult(new LythonFileWriteResult(0,
            new LythonHostException(LythonHostFailureKind.MemoryAdmission, "first file refusal", requestedBytes: 12345)));
        host.Dispose = async file =>
        {
            await file.DisposeAsync();
            throw new LythonHostException(LythonHostFailureKind.Transport, "secondary close failure");
        };
        var budget = new LythonMemoryBudget(1024 * 1024);
        using (var script = new LythonEngine().Compile("""
            try:
                f=open('target','wb')
                f.write(b'never')
                try:f.flush()
                except Exception:print('continued')
            finally:return 7
            """, budget))
        {
            var baseline = budget.ReservedBytes;
            using (var result = asynchronous ? await script.RunAsync(host) : script.Run(host))
            {
                Assert.False(result.Success); Assert.Empty(result.StandardOutput);
                Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
                Assert.Contains("first file refusal", result.Failure?.Message);
                Assert.Empty(host.Inner.ReadBytes("/target"));
                Assert.Equal(1, host.WriteCalls); Assert.Equal(1, host.Inner.ClosedFileCount);
            }
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false, false), InlineData(true, false), InlineData(true, true)]
    public async Task CancellationWaitsForActualReadAndUncancelledCloseBeforeRefund(bool text, bool loop)
    {
        var entered = Signal(); var readRelease = Signal(); var closing = Signal(); var closeRelease = Signal();
        using var cancellation = new CancellationTokenSource();
        var host = new FileHost { CompletesSynchronously = false };
        host.Inner.SeedBytes("/source", [1]);
        host.Read = async (_, buffer, token) =>
        {
            Assert.Equal(cancellation.Token, token); entered.TrySetResult();
            await readRelease.Task;
            Assert.True(token.IsCancellationRequested);
            buffer.Span[0] = 42; // Deliberately finish the original borrow after cancellation.
            return 1;
        };
        host.Dispose = async file =>
        {
            closing.TrySetResult(); await closeRelease.Task; await file.DisposeAsync();
        };
        var budget = new LythonMemoryBudget(1024 * 1024);
        var source = loop ? "with open('source') as f:\n for line in f:\n  return line"
            : "f=open('source','" + (text ? "r" : "rb") + "'); return f.read(1)";
        using var script = new LythonEngine().Compile(source, budget);
        var baseline = budget.ReservedBytes;
        var run = script.RunAsync(host, new LythonRunOptions { CancellationToken = cancellation.Token });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            Assert.False(run.IsCompleted); Assert.True(budget.ReservedBytes > baseline + 256);
            readRelease.TrySetResult(); await closing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(run.IsCompleted); Assert.True(budget.ReservedBytes > baseline + 256);
            Assert.Equal(0, host.Inner.ClosedFileCount);
            closeRelease.TrySetResult();
            using (var result = await run) { Assert.False(result.Success); Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason); }
            Assert.Equal(1, host.Inner.ClosedFileCount); Assert.Equal(baseline, budget.ReservedBytes);
        }
        finally { readRelease.TrySetResult(); closeRelease.TrySetResult(); using var drained = await run; }
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task AmbientHostReadStateStaysLocalToEachRead(bool asynchronous)
    {
        var host = new FileHost();
        host.Inner.SeedBytes("/source", [42]);
        var marker = new AsyncLocal<bool>();
        var reads = 0;
        host.Read = (file, buffer, token) =>
        {
            Assert.False(marker.Value);
            marker.Value = true;
            reads++;
            return file.ReadAsync(buffer, token);
        };
        using var script = new LythonEngine().Compile("from pathlib import Path\nreturn Path('source').read_bytes()");
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(new byte[] { 42 }, Assert.IsType<byte[]>(result.ReturnValue));
        Assert.True(reads >= 2);
        Assert.Equal(1, host.Inner.ClosedFileCount);
    }

    [Theory]
    [InlineData(false, false), InlineData(true, false)]
    [InlineData(false, true), InlineData(true, true)]
    public async Task UnpublishedOpenIsClosedAfterItsActualCompletion(bool falseSynchronousPromise, bool text)
    {
        var entered = Signal(); var release = Signal(); var closing = Signal(); var closeRelease = Signal();
        using var cancellation = new CancellationTokenSource();
        var host = new FileHost { CompletesSynchronously = falseSynchronousPromise };
        var observedPending = Signal();
        if (falseSynchronousPromise) host.OpenStatusObserved = observedPending;
        host.Inner.SeedBytes("/source", [1]);
        host.AfterOpen = async () => { entered.TrySetResult(); await release.Task; };
        host.Dispose = async file => { closing.TrySetResult(); await closeRelease.Task; await file.DisposeAsync(); };
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var script = new LythonEngine().Compile("return open('source','" + (text ? "r" : "rb") + "').read()", budget);
        var baseline = budget.ReservedBytes;
        var options = new LythonRunOptions { CancellationToken = cancellation.Token };
        var run = falseSynchronousPromise ? Task.Run(() => script.Run(host, options)) : script.RunAsync(host, options);
        try
        {
            await (falseSynchronousPromise ? observedPending.Task : entered.Task).WaitAsync(TimeSpan.FromSeconds(10));
            if (!falseSynchronousPromise) cancellation.Cancel();
            Assert.False(run.IsCompleted); Assert.True(budget.ReservedBytes > baseline);
            release.TrySetResult(); await closing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(run.IsCompleted); Assert.True(budget.ReservedBytes > baseline);
            closeRelease.TrySetResult();
            using (var result = await run)
            {
                Assert.False(result.Success);
                Assert.Equal(falseSynchronousPromise ? LythonFailureReason.HostOperationFailed : LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
            }
            Assert.Equal(1, host.Inner.ClosedFileCount); Assert.Equal(baseline, budget.ReservedBytes);
        }
        finally { release.TrySetResult(); closeRelease.TrySetResult(); using var drained = await run; }
    }

    [Theory]
    [InlineData(false, "utf-8", false), InlineData(true, "utf-8", false)]
    [InlineData(false, "utf-8-sig", false), InlineData(true, "utf-8-sig", false)]
    [InlineData(false, "utf-16", false), InlineData(true, "utf-16", false)]
    [InlineData(false, "utf-8", true), InlineData(true, "utf-8", true)]
    [InlineData(false, "utf-8-sig", true), InlineData(true, "utf-8-sig", true)]
    [InlineData(false, "utf-16", true), InlineData(true, "utf-16", true)]
    public async Task EncodedPrefixesDoNotReplayAndZeroAcceptancePreservesBomRetry(bool asynchronous, string encoding, bool zero)
    {
        var expected = Convert.FromHexString(encoding switch
        {
            "utf-8" => "f09f988078",
            "utf-8-sig" => "efbbbff09f988078",
            _ => "fffe3dd800de7800",
        });
        var host = new FileHost();
        host.Write = async (file, buffer, token) =>
        {
            if (host.WriteCalls != 1) return await file.WriteAsync(buffer, token);
            if (!zero) await file.WriteAsync(buffer[..2], token);
            return new LythonFileWriteResult(zero ? 0 : 2, new LythonHostException(LythonHostFailureKind.Transport, "encoded write failed"));
        };
        var budget = new LythonMemoryBudget(1024 * 1024);
        using (var script = new LythonEngine().Compile("f=open('target','w',encoding='" + encoding + "')\nf.write('😀x')\ntry:f.flush()\nexcept OSError:print(f.closed)\nif not f.closed:f.flush()\nf.close()", budget))
        {
            var baseline = budget.ReservedBytes;
            using (var result = asynchronous ? await script.RunAsync(host) : script.Run(host))
            {
                Assert.True(result.Success, result.Failure?.Message);
                Assert.Equal(zero ? "False\n" : "True\n", result.StandardOutput);
                Assert.Equal(zero ? expected : expected[..2], host.Inner.ReadBytes("/target"));
                Assert.Equal(zero ? (encoding == "utf-8" ? 2 : 3) : 1, host.WriteCalls); Assert.Equal(1, host.Inner.ClosedFileCount);
            }
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false, "utf-8-sig"), InlineData(true, "utf-8-sig")]
    [InlineData(false, "utf-16"), InlineData(true, "utf-16")]
    public async Task PayloadFailureAfterAcceptedBomRetiresTheWholePublication(bool asynchronous, string encoding)
    {
        var host = new FileHost();
        host.Write = (file, buffer, token) => host.WriteCalls == 2
            ? ValueTask.FromResult(new LythonFileWriteResult(0, new LythonHostException(LythonHostFailureKind.Transport, "payload refused")))
            : file.WriteAsync(buffer, token);
        var budget = new LythonMemoryBudget(1024 * 1024);
        using (var script = new LythonEngine().Compile("f=open('target','w',encoding='" + encoding + "')\nf.write('x')\ntry:f.flush()\nexcept OSError:print(f.closed)\nf.close()", budget))
        {
            var baseline = budget.ReservedBytes;
            using (var result = asynchronous ? await script.RunAsync(host) : script.Run(host))
            {
                Assert.True(result.Success, result.Failure?.Message);
                Assert.Equal("True\n", result.StandardOutput);
                Assert.Equal(Convert.FromHexString(encoding == "utf-16" ? "fffe" : "efbbbf"), host.Inner.ReadBytes("/target"));
                Assert.Equal(2, host.WriteCalls);
                Assert.Equal(1, host.Inner.ClosedFileCount);
            }
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData("utf-8-sig"), InlineData("utf-16")]
    public async Task EncodedPayloadRemainsFundedAfterBomUntilPendingWriteAndCloseFinish(string encoding)
    {
        var entered = Signal(); var release = Signal(); var closing = Signal(); var closeRelease = Signal();
        var host = new FileHost { CompletesSynchronously = false };
        using var cancellation = new CancellationTokenSource();
        var payload = Convert.FromHexString(encoding == "utf-16" ? "3dd800de" : "f09f9880");
        host.Write = async (file, buffer, token) =>
        {
            if (host.WriteCalls == 1) return await file.WriteAsync(buffer, token);
            Assert.Equal(cancellation.Token, token);
            Assert.Equal(payload, buffer.ToArray());
            entered.TrySetResult();
            await release.Task;
            Assert.Equal(payload, buffer.ToArray());
            throw new OperationCanceledException(token);
        };
        host.Dispose = async file => { closing.TrySetResult(); await closeRelease.Task; await file.DisposeAsync(); };
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var script = new LythonEngine().Compile("with open('target','w',encoding='" + encoding + "') as f:f.write('😀')", budget);
        var baseline = budget.ReservedBytes;
        var run = script.RunAsync(host, new LythonRunOptions { CancellationToken = cancellation.Token });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var held = budget.ReservedBytes;
            Assert.True(held > baseline);
            cancellation.Cancel();
            Assert.False(run.IsCompleted);
            release.TrySetResult();
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(run.IsCompleted);
            Assert.True(budget.ReservedBytes >= held);
            closeRelease.TrySetResult();
            using (var result = await run.WaitAsync(TimeSpan.FromSeconds(10)))
                Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
            Assert.Equal(Convert.FromHexString(encoding == "utf-16" ? "fffe" : "efbbbf"), host.Inner.ReadBytes("/target"));
            Assert.Equal(1, host.Inner.ClosedFileCount);
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        finally { release.TrySetResult(); closeRelease.TrySetResult(); using var drained = await run; }
    }

    [Theory]
    [InlineData("write"), InlineData("exposed"), InlineData("writelines"), InlineData("csv"), InlineData("json")]
    public async Task ImplicitTextBatchesAwaitTheRealProducerBorrowAndCleanup(string producer)
    {
        var entered = Signal(); var release = Signal(); var closing = Signal(); var closeRelease = Signal();
        using var cancellation = new CancellationTokenSource();
        var host = new FileHost { CompletesSynchronously = false };
        host.Write = async (_, buffer, token) =>
        {
            Assert.Equal(cancellation.Token, token);
            var expected = buffer.ToArray();
            Assert.InRange(expected.Length, 1, 64 * 1024);
            entered.TrySetResult();
            await release.Task;
            Assert.Equal(expected, buffer.ToArray());
            throw new OperationCanceledException(token);
        };
        host.Dispose = async file => { closing.TrySetResult(); await closeRelease.Task; await file.DisposeAsync(); };
        var statement = producer switch
        {
            "write" => "target.write(value)",
            "exposed" => "method=target.write\n method(value)",
            "writelines" => "target.writelines([value])",
            "csv" => "csv.writer(target).writerow([value])",
            _ => "json.dump({value:{1}},target,default=lambda value:print('unexpected callback'))",
        };
        var source = "import csv,json\nvalue='x'*70000\nwith open('target','w',newline='') as target:\n " + statement + "\nprint('after')";
        var budget = new LythonMemoryBudget(2 * 1024 * 1024);
        using var script = new LythonEngine().Compile(source, budget);
        Assert.True(script.IsValid, string.Join("; ", script.Diagnostics.Select(d => d.Message)));
        var baseline = budget.ReservedBytes;
        var run = script.RunAsync(host, new LythonRunOptions { CancellationToken = cancellation.Token });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var held = budget.ReservedBytes;
            Assert.True(held > baseline + 70000);
            cancellation.Cancel();
            Assert.False(run.IsCompleted);
            release.TrySetResult();
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(run.IsCompleted);
            Assert.True(budget.ReservedBytes >= held);
            closeRelease.TrySetResult();
            using (var result = await run.WaitAsync(TimeSpan.FromSeconds(10)))
            {
                Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
                Assert.Empty(result.StandardOutput);
            }
            Assert.Equal(baseline, budget.ReservedBytes);
            Assert.Equal(1, host.Inner.ClosedFileCount);
        }
        finally { release.TrySetResult(); closeRelease.TrySetResult(); using var drained = await run; }
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Theory]
    [InlineData(false, "utf-8"), InlineData(true, "utf-8")]
    [InlineData(false, "utf-16"), InlineData(true, "utf-16")]
    public async Task BackendFlushFailureCannotReplayAcceptedTextOrBom(bool asynchronous, string encoding)
    {
        var host = new FileHost();
        host.Flush = (file, token) => host.FlushCalls == 1
            ? ValueTask.FromException(new LythonHostException(LythonHostFailureKind.Transport, "flush failed")) : file.FlushAsync(token);
        using var script = new LythonEngine().Compile("f=open('target','w',encoding='" + encoding + "')\nf.write('x')\ntry:f.flush()\nexcept OSError:pass\nf.write('y');f.close()");
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(Convert.FromHexString(encoding == "utf-8" ? "7879" : "fffe78007900"), host.Inner.ReadBytes("/target"));
        Assert.Equal(encoding == "utf-8" ? 2 : 3, host.WriteCalls); Assert.Equal(1, host.Inner.ClosedFileCount);
    }

    [Theory]
    [InlineData(false, false), InlineData(false, true)]
    [InlineData(true, false), InlineData(true, true)]
    public async Task CancelledWriterCloseWaitsForDisposalAndPreservesCancellation(bool asynchronous, bool binary)
    {
        using var cancellation = new CancellationTokenSource();
        var host = new FileHost { CompletesSynchronously = !asynchronous };
        var closing = Signal(); var release = Signal();
        var closeCalls = 0;
        host.Flush = (_, token) =>
        {
            Assert.Equal(cancellation.Token, token);
            cancellation.Cancel();
            return ValueTask.FromCanceled(token);
        };
        host.Dispose = async file =>
        {
            closeCalls++;
            closing.TrySetResult();
            await release.Task;
            await file.DisposeAsync();
            throw new LythonHostException(LythonHostFailureKind.PermissionDenied, "secondary disposal failure");
        };
        var budget = new LythonMemoryBudget(256 * 1024);
        using var script = new LythonEngine().Compile(binary
            ? "f=open('target','wb')\nf.write(b'x')\nf.close()"
            : "f=open('target','w')\nf.write('x')\nf.close()", budget);
        var baseline = budget.ReservedBytes;
        var options = new LythonRunOptions { CancellationToken = cancellation.Token };
        var run = asynchronous ? script.RunAsync(host, options) : Task.Run(() => script.Run(host, options));
        try
        {
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(run.IsCompleted);
            Assert.True(budget.ReservedBytes > baseline);
            Assert.Equal(0, host.Inner.ClosedFileCount);
            release.TrySetResult();
            using (var result = await run.WaitAsync(TimeSpan.FromSeconds(10)))
            {
                Assert.False(result.Success);
                Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
                Assert.Equal("execution canceled", result.Failure?.Message);
            }
            Assert.Equal(1, host.WriteCalls);
            Assert.Equal(1, host.FlushCalls);
            Assert.Equal(1, closeCalls);
            Assert.Equal(1, host.Inner.ClosedFileCount);
            Assert.Equal("x"u8.ToArray(), host.Inner.ReadBytes("/target"));
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        finally { release.TrySetResult(); using var drained = await run; }
    }

    [Theory]
    [InlineData(false, "w"), InlineData(true, "w")]
    [InlineData(false, "a"), InlineData(true, "a")]
    public async Task ZipTargetsBindAtConstructionAndSurvivePathReplacement(bool asynchronous, string mode)
    {
        var host = new FileHost();
        host.Inner.SeedBytes("/target", SeedZip());
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var script = new LythonEngine().Compile("""
            import zipfile,os
            from pathlib import Path
            archive=zipfile.ZipFile('target',MODE)
            print(Path('target').exists(),Path('target').stat().st_size==0)
            os.rename('target','moved')
            Path('target').write_bytes(b'replacement')
            archive.writestr('new.txt',b'new')
            archive.close()
            with zipfile.ZipFile('moved') as check:print(check.read('new.txt'))
            print(Path('target').read_bytes())
            """.Replace("MODE", "'" + mode + "'"));
        using (var result = asynchronous ? await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget })
            : script.Run(host, new LythonRunOptions { MemoryBudget = budget }))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("True " + (mode == "w" ? "True" : "False") + "\nb'new'\nb'replacement'\n", result.StandardOutput);
            Assert.Equal(("target", mode == "a" ? LythonFileAccess.ReadWrite : LythonFileAccess.Write), host.Opens[0]);
            Assert.Equal(mode == "a" ? 1 : 2, host.Opens.Count(x => x.Path == "target" && x.Access == (mode == "a" ? LythonFileAccess.ReadWrite : LythonFileAccess.Write)));
            Assert.Equal(mode == "a" ? 1 : 0, host.RewriteCalls);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false, false), InlineData(true, false)]
    [InlineData(false, true), InlineData(true, true)]
    public async Task ZipAppendRequiresOwnedRewriteOnlyWhenModified(bool asynchronous, bool modified)
    {
        var host = new FileHost { WrapFile = file => new SequentialByteFile(file) };
        var original = SeedPrefixedZip();
        host.Inner.SeedBytes("/target", original);
        var budget = new LythonMemoryBudget(262144);
        using var script = new LythonEngine().Compile("import zipfile\nz=zipfile.ZipFile('target','a')\n" +
            (modified ? "z.writestr('new',b'value')\n" : "") + "z.close()");
        using (var result = asynchronous ? await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget })
            : script.Run(host, new LythonRunOptions { MemoryBudget = budget }))
        {
            Assert.Equal(!modified, result.Success);
            if (modified)
            {
                Assert.Equal(LythonFailureReason.HostCapabilityUnavailable, result.FailureAttribution?.Reason);
                Assert.Contains("owned file rewriting", result.Failure?.Message);
            }
            Assert.Equal(original, host.Inner.ReadBytes("/target"));
            Assert.Equal(0, host.WriteCalls);
            Assert.Equal(1, host.Inner.ClosedFileCount);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false, false), InlineData(true, false)]
    [InlineData(false, true), InlineData(true, true)]
    public async Task ZipAppendPreservesLeadingBytesAndOffsets(bool asynchronous, bool empty)
    {
        var host = new FileHost();
        host.Inner.SeedBytes("/target", SeedPrefixedZip(empty));
        var budget = new LythonMemoryBudget(262144);
        using var script = new LythonEngine().Compile("""
            import zipfile
            with zipfile.ZipFile('target','a') as archive:
                with archive.open('new','w',force_zip64=True) as entry:
                    entry.write(b'new')
            with zipfile.ZipFile('target') as archive:
                print(archive.namelist(), archive.read('new'))
            """);
        var options = new LythonRunOptions { MemoryBudget = budget };
        using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal(empty ? "['new'] b'new'\n" : "['old', 'new'] b'new'\n", result.StandardOutput);
        }
        Assert.Equal(1, host.RewriteCalls);
        Assert.Equal(1, host.WriteCalls);
        Assert.Equal(0, budget.ReservedBytes);

        var rewritten = host.Inner.ReadBytes("/target");
        Assert.True(rewritten.AsSpan().StartsWith(ZipPrefix));
        using var archive = new ZipArchive(new MemoryStream(rewritten), ZipArchiveMode.Read);
        if (!empty)
        {
            using var old = new StreamReader(archive.GetEntry("old")!.Open());
            Assert.Equal("old", old.ReadToEnd());
        }
        using var added = new StreamReader(archive.GetEntry("new")!.Open());
        Assert.Equal("new", added.ReadToEnd());
    }

    [Theory]
    [InlineData(false, false), InlineData(true, false)]
    [InlineData(false, true), InlineData(true, true)]
    public async Task FailedZipPartialPublicationIsNeverReplayed(bool asynchronous, bool unknownPrefix)
    {
        var host = new FileHost();
        host.Inner.SeedBytes("/target", SeedZip());
        host.Write = async (file, buffer, token) =>
        {
            await file.WriteAsync(buffer[..3], token);
            return new LythonFileWriteResult(unknownPrefix ? null : 3,
                new LythonHostException(LythonHostFailureKind.Transport, "partial archive write failed"));
        };
        var budget = new LythonMemoryBudget(262144);
        using var script = new LythonEngine().Compile("""
            import zipfile
            z=zipfile.ZipFile('target','a')
            z.writestr('new',b'value')
            try:z.close()
            except OSError:pass
            z.close()
            print('finished',z.comment)
            """);
        using (var result = asynchronous ? await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget })
            : script.Run(host, new LythonRunOptions { MemoryBudget = budget }))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("finished b''\n", result.StandardOutput);
            Assert.Equal(new byte[] { 0x50, 0x4b, 0x03 }, host.Inner.ReadBytes("/target"));
            Assert.Equal(1, host.RewriteCalls);
            Assert.Equal(1, host.WriteCalls);
            Assert.Equal(1, host.Inner.ClosedFileCount);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task UnclosedZipTargetsPublishAtExecutionEndAndReleaseTheirOwner(bool asynchronous)
    {
        var host = new FileHost();
        var budget = new LythonMemoryBudget(262144);
        using var script = new LythonEngine().Compile("import zipfile\nz=zipfile.ZipFile('target','w')\nz.writestr('x',b'payload')");
        using (var result = asynchronous ? await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget })
            : script.Run(host, new LythonRunOptions { MemoryBudget = budget }))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal(1, host.Inner.ClosedFileCount);
            Assert.NotEmpty(host.Inner.ReadBytes("/target"));
        }
        Assert.Equal(0, budget.ReservedBytes);
        using var check = new LythonEngine().Compile("import zipfile\nwith zipfile.ZipFile('target') as z:print(z.read('x'))");
        using (var result = asynchronous ? await check.RunAsync(host, new LythonRunOptions { MemoryBudget = budget })
            : check.Run(host, new LythonRunOptions { MemoryBudget = budget }))
        { Assert.True(result.Success, result.Failure?.Message); Assert.Equal("b'payload'\n", result.StandardOutput); }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task ZipOutputAdmissionPrecedesRewriteAndCannotBeSuppressed(bool asynchronous)
    {
        var host = new FileHost();
        var original = SeedPrefixedZip(padding: 64 * 1024);
        host.Inner.SeedBytes("/target", original);
        var budget = new AdmissionGateBudget();
        // The small member layout fits after this gate. A destination that
        // also preserves the admitted prefix needs more headroom.
        host.Inner.OnStandardOutputWrite = () => budget.Gate(8 * 1024);
        using var script = new LythonEngine().Compile("""
            import zipfile
            z=zipfile.ZipFile('target','a')
            z.writestr('new',b'value')
            print('ready')
            try:z.close()
            except MemoryError:print('continued')
            finally:return 7
            """);
        using (var result = asynchronous ? await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget })
            : script.Run(host, new LythonRunOptions { MemoryBudget = budget }))
        {
            Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
            Assert.Equal("ready\n", result.StandardOutput);
            Assert.Equal(0, host.RewriteCalls);
            Assert.Equal(0, host.WriteCalls);
            Assert.Equal(original, host.Inner.ReadBytes("/target"));
            Assert.Equal(1, host.Inner.ClosedFileCount);
        }
        Assert.Equal(0, budget.Root.ReservedBytes);
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task RefusedZipRewriteKeepsItsFirstOriginAndOriginalData(bool asynchronous)
    {
        var host = new FileHost();
        var original = SeedPrefixedZip();
        host.Inner.SeedBytes("/target", original);
        host.Rewrite = (_, _) => throw new LythonHostException(LythonHostFailureKind.MemoryAdmission,
            "first archive rewrite refusal", requestedBytes: 4096);
        host.Dispose = async file =>
        {
            await file.DisposeAsync();
            throw new LythonHostException(LythonHostFailureKind.Transport, "secondary close failure");
        };
        var budget = new LythonMemoryBudget(1048576);
        using var script = new LythonEngine().Compile("""
            import zipfile
            z=zipfile.ZipFile('target','a')
            z.writestr('new',b'value')
            try:z.close()
            except MemoryError:print('continued')
            finally:return 7
            """);
        using (var result = asynchronous ? await script.RunAsync(host, new LythonRunOptions { MemoryBudget = budget })
            : script.Run(host, new LythonRunOptions { MemoryBudget = budget }))
        {
            Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
            Assert.Contains("first archive rewrite refusal", result.Failure?.Message);
            Assert.Equal("", result.StandardOutput);
            Assert.Equal(1, host.RewriteCalls);
            Assert.Equal(0, host.WriteCalls);
            Assert.Equal(original, host.Inner.ReadBytes("/target"));
            Assert.Equal(1, host.Inner.ClosedFileCount);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task ZipPublicationKeepsOutputFundedThroughLateCancellationAndClose()
    {
        var entered = Signal(); var release = Signal(); var closing = Signal(); var closeRelease = Signal();
        var host = new FileHost { CompletesSynchronously = false };
        using var cancellation = new CancellationTokenSource();
        host.Write = async (_, buffer, token) =>
        {
            Assert.Equal(cancellation.Token, token);
            entered.TrySetResult();
            await release.Task;
            Assert.True(token.IsCancellationRequested);
            Assert.True(buffer.Length > 20);
            throw new OperationCanceledException(token);
        };
        host.Dispose = async file => { closing.TrySetResult(); await closeRelease.Task; await file.DisposeAsync(); };
        var budget = new LythonMemoryBudget(1048576);
        using var script = new LythonEngine().Compile("import zipfile\nwith zipfile.ZipFile('target','w') as z:z.writestr('x',b'payload')", budget);
        var baseline = budget.ReservedBytes;
        var run = script.RunAsync(host, new LythonRunOptions { CancellationToken = cancellation.Token });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var held = budget.ReservedBytes;
            Assert.True(held > baseline);
            cancellation.Cancel();
            Assert.False(run.IsCompleted);
            release.TrySetResult();
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(run.IsCompleted);
            Assert.True(budget.ReservedBytes >= held);
            closeRelease.TrySetResult();
            using (var result = await run.WaitAsync(TimeSpan.FromSeconds(10)))
                Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
            Assert.Equal(1, host.Inner.ClosedFileCount);
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        finally { release.TrySetResult(); closeRelease.TrySetResult(); using var drained = await run; }
    }

    private static byte[] SeedZip()
    {
        var host = new MockLythonHost();
        using var result = new LythonEngine().Run("import zipfile\nwith zipfile.ZipFile('/seed','w') as z:z.writestr('old',b'old')", host);
        Assert.True(result.Success, result.Failure?.Message);
        return host.ReadBytes("/seed");
    }

    private static ReadOnlySpan<byte> ZipPrefix => "stub\0PK\x03\x04"u8;

    private static byte[] SeedPrefixedZip(bool empty = false, int padding = 0)
    {
        using var stream = new MemoryStream();
        stream.Write(ZipPrefix);
        if (padding != 0) stream.Write(new byte[padding]);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (!empty)
            {
                using var entry = archive.CreateEntry("old", CompressionLevel.NoCompression).Open();
                entry.Write("old"u8);
            }
        }
        return stream.ToArray();
    }

    // Intentionally omits the optional rewrite member to exercise the actual
    // default capability rejection, rather than a stand-in transport failure.
    private sealed class SequentialByteFile(ILythonByteFile file) : ILythonByteFile, ILythonSynchronousHostCapability
    {
        public bool CompletesSynchronously => file is ILythonSynchronousHostCapability { CompletesSynchronously: true };
        public long Position => file.Position;
        public long? LengthHint => file.LengthHint;
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token) => file.ReadAsync(buffer, token);
        public ValueTask<LythonFileWriteResult> WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token) => file.WriteAsync(buffer, token);
        public ValueTask FlushAsync(CancellationToken token) => file.FlushAsync(token);
        public ValueTask DisposeAsync() => file.DisposeAsync();
    }

    private sealed class FileHost : ILythonHost, ILythonSynchronousHostCapability
    {
        public MockLythonHost Inner { get; } = new();
        public bool CompletesSynchronously { get; init; } = true;
        public string Cwd => Inner.Cwd;
        public DateTimeOffset LocalNow => Inner.LocalNow;
        public DateTimeOffset UtcNow => Inner.UtcNow;
        public LythonPathRequest? LastRequest;
        public int WriteCalls, FlushCalls, RewriteCalls;
        public List<(string Path, LythonFileAccess Access)> Opens { get; } = [];
        public ILythonTextOutput? StandardOutput => Inner.StandardOutput;
        public Func<ILythonByteFile, Memory<byte>, CancellationToken, ValueTask<int>>? Read;
        public Func<ILythonByteFile, ReadOnlyMemory<byte>, CancellationToken, ValueTask<LythonFileWriteResult>>? Write;
        public Func<ILythonByteFile, CancellationToken, ValueTask>? Flush;
        public Func<ILythonByteFile, CancellationToken, ValueTask>? Rewrite;
        public Func<ILythonByteFile, ValueTask>? Dispose;
        public Func<ILythonByteFile, ILythonByteFile>? WrapFile;
        public Func<Task>? AfterOpen;
        public TaskCompletionSource? OpenStatusObserved;
        public Action? BeforeOpen;
        public ValueTask<ILythonByteFile> OpenFileAsync(LythonPathRequest path, LythonFileOpenOptions options, ILythonMemoryBudget budget, CancellationToken token)
        {
            var open = OpenCoreAsync(path, options, budget, token);
            return OpenStatusObserved is { } observed
                ? new ObservedValueTask<ILythonByteFile>(open.AsTask(), observed).Value
                : open;
        }
        private async ValueTask<ILythonByteFile> OpenCoreAsync(LythonPathRequest path, LythonFileOpenOptions options, ILythonMemoryBudget budget, CancellationToken token)
        {
            LastRequest = path;
            Opens.Add((path.Path, options.Access));
            BeforeOpen?.Invoke();
            var file = new File(this, await Inner.OpenFileAsync(path, options, budget, token));
            if (AfterOpen is not null) await AfterOpen();
            return WrapFile?.Invoke(file) ?? file;
        }
        private sealed class File(FileHost host, ILythonByteFile file) : ILythonByteFile, ILythonSynchronousHostCapability
        {
            public bool CompletesSynchronously => host.CompletesSynchronously;
            public long Position => file.Position;
            public long? LengthHint => file.LengthHint;
            public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token) => host.Read?.Invoke(file, buffer, token) ?? file.ReadAsync(buffer, token);
            public ValueTask<LythonFileWriteResult> WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token)
            {
                host.WriteCalls++; return host.Write?.Invoke(file, buffer, token) ?? file.WriteAsync(buffer, token);
            }
            public ValueTask RewindAndTruncateAsync(CancellationToken token)
            { host.RewriteCalls++; return host.Rewrite?.Invoke(file, token) ?? file.RewindAndTruncateAsync(token); }
            public ValueTask FlushAsync(CancellationToken token) { host.FlushCalls++; return host.Flush?.Invoke(file, token) ?? file.FlushAsync(token); }
            public ValueTask DisposeAsync() => host.Dispose?.Invoke(file) ?? file.DisposeAsync();
        }
        public ValueTask<bool> ExistsAsync(LythonPathRequest path, CancellationToken token) => Inner.ExistsAsync(path, token);
        public ValueTask<IReadOnlyList<string>> ListDirAsync(LythonPathRequest path, CancellationToken token) => Inner.ListDirAsync(path, token);
        public ValueTask MkDirAsync(LythonPathRequest path, CancellationToken token) => Inner.MkDirAsync(path, token);
        public ValueTask RemoveAsync(LythonPathRequest path, CancellationToken token) => Inner.RemoveAsync(path, token);
        public ValueTask CopyAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken token) => Inner.CopyAsync(source, destination, token);
        public ValueTask MoveAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken token) => Inner.MoveAsync(source, destination, token);
        public ValueTask<LythonPathStat> StatAsync(LythonPathRequest path, CancellationToken token) => Inner.StatAsync(path, token);
    }
}
