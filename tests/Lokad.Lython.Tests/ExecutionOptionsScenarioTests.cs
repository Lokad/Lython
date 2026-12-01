using System.Threading;
using System.Threading.Tasks;
using Lokad.Lython.Runtime;
using Lokad.Lython.Runtime.Text;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class ExecutionOptionsScenarioTests
{
    [Fact]
    public void CancelledRun_FailsDeterministically()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
value = "hello"
""",
            new MockLythonHost(),
            new LythonRunOptions
            {
                CancellationToken = cts.Token
            });

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal("RuntimeError", result.Failure.RequireNotNull().ExceptionType);
        Assert.Contains("execution canceled", result.Failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ActiveCancellation_DuringPureInterpreterLoop_FailsDeterministically()
    {
        using var cts = new CancellationTokenSource();

        var runTask = Task.Run(() => new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
while True:
    pass
""",
            new MockLythonHost(),
            new LythonRunOptions
            {
                CancellationToken = cts.Token
            }));

        await Task.Delay(25);
        cts.Cancel();

        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal("RuntimeError", result.Failure.RequireNotNull().ExceptionType);
        Assert.Contains("execution canceled", result.Failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_UsesCancellationTokenAndPreservesResultContract()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(
            """
value = "hello"
""",
            new MockLythonHost(),
            cancellationToken: cts.Token);

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal("RuntimeError", result.Failure.RequireNotNull().ExceptionType);
        Assert.Contains("execution canceled", result.Failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_SucceedsForNormalExecution()
    {
        var result = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(
            """
value = 40 + 2
return_value = value
""",
            new MockLythonHost(),
            new LythonRunOptions());

        Assert.True(result.Success);
        Assert.Null(result.Failure);
    }

    [Fact]
    public async Task RunAsync_ActiveCancellation_FailsDeterministically()
    {
        using var cts = new CancellationTokenSource();

        var runTask = new LythonEngine(Utf8RegexProvider.Instance).RunAsync(
            """
while True:
    pass
""",
            new MockLythonHost(),
            new LythonRunOptions(),
            cts.Token);

        await Task.Delay(25);
        cts.Cancel();

        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal("RuntimeError", result.Failure.RequireNotNull().ExceptionType);
        Assert.Contains("execution canceled", result.Failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("value = open('/input.txt').read()")]
    [InlineData("class Reader:\n    with open('/input.txt') as source:\n        value = source.read()")]
    public async Task RunAsync_HostCancellationToken_CancelsAsyncHostOperation(string source)
    {
        using var cts = new CancellationTokenSource();
        var host = new BlockingReadHost();
        var budget = new LythonMemoryBudget(1024 * 1024);

        var runTask = new LythonEngine(Utf8RegexProvider.Instance).RunAsync(
            source,
            host,
            new LythonRunOptions { MemoryBudget = budget },
            cts.Token);

        await host.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(runTask.IsCompleted);
        cts.Cancel();

        using (var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5)))
        {
            Assert.False(result.Success);
            Assert.NotNull(result.Failure);
            Assert.Equal("RuntimeError", result.Failure.RequireNotNull().ExceptionType);
            Assert.Contains("execution canceled", result.Failure.Message, StringComparison.Ordinal);
            Assert.Equal(1, host.CloseCalls);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void RecursionLimit_IsEnforced()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
def loop():
    loop()

loop()
""",
            new MockLythonHost(),
            new LythonRunOptions
            {
                MaxRecursionDepth = 5
            });

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal("RecursionError", result.Failure.RequireNotNull().ExceptionType);
        Assert.Contains("maximum recursion depth exceeded", result.Failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("recursion")]
    public void NegativeLimits_AreRejectedExplicitly(string limit)
    {
        var options = limit switch
        {
            "recursion" => new LythonRunOptions { MaxRecursionDepth = -1 },
            _ => throw new InvalidOperationException($"unknown test limit: {limit}")
        };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new LythonEngine(Utf8RegexProvider.Instance).Run("return 1", new MockLythonHost(), options));
    }

    [Fact]
    public void HostGlobals_RejectArbitraryClrObjectsWithoutInvokingCallbacks()
    {
        var value = new CallbackGlobalValue();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            "text = str(value)",
            new MockLythonHost(),
            new LythonRunOptions
            {
                Globals = new Dictionary<string, object?> { ["value"] = value }
            });

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal("TypeError", result.Failure.RequireNotNull().ExceptionType);
        Assert.Contains("initial global values", result.Failure.Message, StringComparison.Ordinal);
        Assert.Equal(0, value.ToStringCallCount);
        Assert.Equal(0, value.GetEnumeratorCallCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HostGlobals_RejectReferenceCycles(bool tuple)
    {
        IList<object?> cycle = tuple ? new object?[1] : new List<object?> { null };
        cycle[0] = cycle;

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            "value = payload",
            new MockLythonHost(),
            new LythonRunOptions
            {
                Globals = new Dictionary<string, object?> { ["payload"] = cycle }
            });

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal("TypeError", result.Failure.RequireNotNull().ExceptionType);
        Assert.Contains("reference cycles", result.Failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GlobalPayloadAdmissionDenialDoesNotAllocateTheCopy(bool text)
    {
        _ = MeasureDeniedGlobal(1);
        const int length = 128 * 1024;
        var allocated = MeasureDeniedGlobal(length);
        Assert.True(allocated < length / 2, $"Refused {length}-byte input allocated {allocated} bytes.");

        long MeasureDeniedGlobal(int length)
        {
            object source = text ? PyString.FromString(new string('x', length)) : new byte[length];
            var requested = text ? PyString.EstimateApproximateBytes(length) : PyBytes.EstimateApproximateBytes(length);
            var budget = new LythonMemoryBudget(0);
            using var scope = budget.CreateScope();
            var options = new LythonRunOptions
            {
                MemoryBudget = scope,
                Globals = new Dictionary<string, object?> { ["payload"] = source }
            };
            var host = new MockLythonHost();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var error = Assert.Throws<LythonRuntimeException>(() => new LythonRuntime.ExecutionContext(host, options));
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(LythonFailureReason.SharedMemoryAllowance, error.Attribution?.Reason);
            Assert.Equal(requested, error.Attribution?.Requested);
            Assert.Equal(0, budget.ReservedBytes);
            return allocated;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationDuringGlobalPayloadAdmissionRefundsTheReservation(bool text)
    {
        const int length = 128;
        object source = text ? PyString.FromString(new string('x', length)) : new byte[length];
        var bytes = text ? PyString.EstimateApproximateBytes(length) : PyBytes.EstimateApproximateBytes(length);
        using var cancellation = new CancellationTokenSource();
        var budget = new LythonMemoryBudget(bytes);
        using var scope = budget.CreateScope();
        var admission = new AdmissionHookMemoryBudget(scope) { AfterGrowth = amount =>
        {
            if (amount == bytes) cancellation.Cancel();
        } };
        var options = new LythonRunOptions
        {
            MemoryBudget = admission,
            Globals = new Dictionary<string, object?> { ["payload"] = source },
            CancellationToken = cancellation.Token
        };
        var error = Assert.Throws<LythonRuntimeException>(() => new LythonRuntime.ExecutionContext(new MockLythonHost(), options));
        Assert.Equal(LythonFailureReason.Cancelled, error.Attribution?.Reason);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ByteGlobalCopyIsIndependentAndFundedByItsDestination(bool governedSource)
    {
        var source = "payload"u8.ToArray();
        var bytes = PyBytes.EstimateApproximateBytes(source.Length);
        var sourceBudget = new LythonMemoryBudget(bytes);
        using var sourceScope = sourceBudget.CreateScope();
        object input = governedSource ? new PyBytes(source, new MemoryGovernor(sourceScope)) : source;
        var priorSourceBytes = sourceBudget.ReservedBytes;
        var targetBudget = new LythonMemoryBudget(bytes);
        using (var targetScope = targetBudget.CreateScope())
        {
            var options = new LythonRunOptions
            {
                MemoryBudget = targetScope,
                Globals = new Dictionary<string, object?> { ["payload"] = input }
            };
            var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), options);
            try
            {
                var copy = Assert.IsType<PyBytes>(context.Variables["payload"]);
                Assert.Same(context.MemoryGovernor, copy.OwnerMemoryGovernor);
                if (input is PyBytes original) Assert.NotEqual(original.Memory, copy.Memory);
                else source[0] = 0;
                Assert.Equal("payload"u8.ToArray(), copy.Bytes.ToArray());
                Assert.Equal(bytes, targetBudget.ReservedBytes);
                Assert.Equal(priorSourceBytes, sourceBudget.ReservedBytes);
            }
            finally { context.State.CloseResources(); }
        }
        Assert.Equal(0, targetBudget.ReservedBytes);
    }

    [Theory]
    [InlineData("é", false)]
    [InlineData("é€😀tail", true)]
    public void TextGlobalCopyKeepsUtf8ContentAndIndependentFunding(string value, bool window)
    {
        var sourceBudget = new LythonMemoryBudget();
        using var sourceScope = sourceBudget.CreateScope();
        var sourceGovernor = new MemoryGovernor(sourceScope);
        var length = System.Text.Encoding.UTF8.GetByteCount(value);
        var source = window
            ? PyString.FromString("prefix:" + value + ":suffix", sourceGovernor)
                .CopyOrBorrowUtf8Range(7, length, sourceGovernor, null)
            : PyString.FromString(value, sourceGovernor);
        var sourceCharge = sourceBudget.ReservedBytes;
        var bytes = PyString.EstimateApproximateBytes(length);
        var targetBudget = new LythonMemoryBudget(bytes);
        using (var scope = targetBudget.CreateScope())
        {
            var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions
            {
                MemoryBudget = scope,
                Globals = new Dictionary<string, object?> { ["payload"] = source }
            });
            try
            {
                var copy = Assert.IsType<PyString>(context.Variables["payload"]);
                Assert.NotSame(source, copy);
                Assert.Same(context.MemoryGovernor, copy.OwnerMemoryGovernor);
                Assert.True(source.Utf8Span.SequenceEqual(copy.Utf8Span));
                if (window) Assert.NotEqual(source.Utf8Bytes, copy.Utf8Bytes);
                Assert.Equal(bytes, targetBudget.ReservedBytes);
                Assert.Equal(sourceCharge, sourceBudget.ReservedBytes);
                sourceScope.Dispose();
                Assert.Equal(0, sourceBudget.ReservedBytes);
                Assert.Equal(value, copy.AsString());
                Assert.Equal(bytes, targetBudget.ReservedBytes);
            }
            finally { context.State.CloseResources(); }
        }
        Assert.Equal(0, targetBudget.ReservedBytes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SequenceGlobalUsesOneBackingAndPreservesAliases(bool tuple, bool runtimeSource)
    {
        var values = Enumerable.Range(0, 16).Select(value => (object)value).ToArray();
        var sharedChild = new List<object?>();
        values[^2] = values[^1] = sharedChild;
        object source = (tuple, runtimeSource) switch
        {
            (true, true) => new PyTuple(values.AsSpan()),
            (true, false) => values,
            (false, true) => new PyList(values),
            _ => new List<object?>(values)
        };
        var retainedBytes = (tuple ? PyTuple.EstimateStorageBytes(values) : PyList.EstimateCapacityBytes(values.Length))
            + PyList.EstimateCapacityBytes(0);
        // Headroom covers memo storage. A simultaneous second backing would
        // exceed it because this sequence's scratch charge is 256 bytes.
        var budget = new LythonMemoryBudget(retainedBytes + 128);
        using (var scope = budget.CreateScope())
        {
            var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions
            {
                MemoryBudget = scope,
                Globals = new Dictionary<string, object?> { ["payload"] = source, ["alias"] = source }
            });
            try
            {
                var normalized = Assert.IsAssignableFrom<IPySequenceValue>(context.Variables["payload"]);
                Assert.Equal(tuple, normalized is PyTuple);
                Assert.Same(normalized, context.Variables["alias"]);
                Assert.NotSame(source, normalized);
                Assert.Equal(values[..^2], normalized.Take(values.Length - 2).ToArray());
                var child = Assert.IsType<PyList>(normalized[values.Length - 2]);
                Assert.Same(child, normalized[values.Length - 1]);
                Assert.NotSame(sharedChild, child);
                Assert.Empty(child);
                if (source is IList<object?> clrSource) clrSource[0] = 99;
                if (source is PyList runtimeList) runtimeList[0] = 99;
                Assert.Equal(0, normalized[0]);
                Assert.Equal(retainedBytes, budget.ReservedBytes);
            }
            finally { context.State.CloseResources(); }
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SequenceGlobalValidatesChildrenBeforeRetainedAdmission(bool tuple, bool invalidChild)
    {
        object?[] items = [1, invalidChild ? new object() : 2];
        object source = tuple ? items : new List<object?>(items);
        var budget = new LythonMemoryBudget(96); // Memo and two backing slots only.
        using var scope = budget.CreateScope();
        var options = new LythonRunOptions
        {
            MemoryBudget = scope,
            Globals = new Dictionary<string, object?> { ["payload"] = source }
        };
        var error = Assert.Throws<LythonRuntimeException>(() => new LythonRuntime.ExecutionContext(new MockLythonHost(), options));
        Assert.Equal(invalidChild ? "TypeError" : "MemoryError", error.ExceptionType);
        if (invalidChild) Assert.Contains("supported scalar and collection values", error.Message);
        else Assert.Equal(LythonFailureReason.SharedMemoryAllowance, error.Attribution?.Reason);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SequenceGlobalRejectsLengthChangeDuringAdmission(bool finalAdmission)
    {
        var source = Enumerable.Repeat<object?>(null, 16).ToList();
        var backingBytes = 16L * source.Count;
        var retainedBytes = PyList.EstimateCapacityBytes(source.Count);
        var growth = finalAdmission ? retainedBytes - backingBytes : backingBytes;
        var budget = new LythonMemoryBudget(retainedBytes + 128);
        using var scope = budget.CreateScope();
        var admission = new AdmissionHookMemoryBudget(scope) { AfterGrowth = amount =>
        {
            if (amount == growth) source.RemoveAt(0);
        } };
        var options = new LythonRunOptions
        {
            MemoryBudget = admission,
            Globals = new Dictionary<string, object?> { ["payload"] = source }
        };
        var error = Assert.Throws<LythonRuntimeException>(() => new LythonRuntime.ExecutionContext(new MockLythonHost(), options));
        Assert.Equal("TypeError", error.ExceptionType);
        Assert.Contains("changed length", error.Message);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void CancellationDuringSequenceGlobalFinalAdmissionRefundsUnpublishedStorage()
    {
        var source = new object?[16];
        var retainedBytes = PyTuple.EstimateApproximateBytes(source.Length);
        var growth = retainedBytes - 16L * source.Length;
        using var cancellation = new CancellationTokenSource();
        var budget = new LythonMemoryBudget(retainedBytes + 128);
        using var scope = budget.CreateScope();
        var admission = new AdmissionHookMemoryBudget(scope) { AfterGrowth = amount =>
        {
            if (amount == growth) cancellation.Cancel();
        } };
        var options = new LythonRunOptions
        {
            MemoryBudget = admission,
            Globals = new Dictionary<string, object?> { ["payload"] = source },
            CancellationToken = cancellation.Token
        };
        var error = Assert.Throws<LythonRuntimeException>(() => new LythonRuntime.ExecutionContext(new MockLythonHost(), options));
        Assert.Equal(LythonFailureReason.Cancelled, error.Attribution?.Reason);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task RunAsync_AwaitsAsynchronousHostReadsWithoutThreadPoolWrapper()
    {
        var host = new DelayedReadHost();
        host.SeedFile("/input.txt", "hello");

        var result = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(
            """
return open("/input.txt").read()
""",
            host,
            new LythonRunOptions());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("hello", result.ReturnValue);
        Assert.True(host.CompletedAsynchronously);
    }

    [Fact]
    public async Task RunAsync_AwaitsAsynchronousHostReadsInsideBoundMethods()
    {
        var host = new DelayedReadHost();
        host.SeedFile("/input.txt", "hello");

        var result = await new LythonEngine(Utf8RegexProvider.Instance).RunAsync(
            """
class Reader:
    def read(self):
        return open("/input.txt").read()

reader = Reader()
return reader.read()
""",
            host,
            new LythonRunOptions());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("hello", result.ReturnValue);
        Assert.True(host.CompletedAsynchronously);
    }

    [Fact]
    public void Run_WithAsynchronousHostRead_FailsFastWithRunAsyncGuidance()
    {
        var host = new DelayedReadHost();
        host.SeedFile("/input.txt", "hello");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
return open("/input.txt").read()
""",
            host,
            new LythonRunOptions());

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal("RuntimeError", result.Failure.RequireNotNull().ExceptionType);
        Assert.Contains("use RunAsync", result.Failure.Message, StringComparison.Ordinal);
        Assert.False(host.CompletedAsynchronously);
    }

    [Fact]
    public void ExecutionMemoryBudget_RangeSliceDoesNotMaterializeAList()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
values = range(1000000000)
tail = values[1:]
""",
            new MockLythonHost(),
            new LythonRunOptions
            {
                MemoryBudget = new LythonMemoryBudget(65536)
            });

        Assert.True(result.Success, result.Failure?.Message);
    }

    [Fact]
    public void SuppliedResultOwnerRejectsUnfundedProjection()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
return ["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "cccccccccccccccccccccccccccccccc"]
""",
            new MockLythonHost(),
            new LythonRunOptions
            {
                MemoryBudget = new LythonMemoryBudget(65536),
                ResultMemoryBudget = new LythonMemoryBudget(128)
            });

        Assert.False(result.Success);
        Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
        Assert.Null(result.ReturnValue);
        Assert.NotEqual(0, result.ExitCode);
    }

    [Fact]
    public void ProjectionBudget_CountsAstralResultsAtUtf16Width()
    {
        // 100 astral runes project to 200 UTF-16 code units (432 bytes with
        // the object header); the old rune-based estimate charged only 232.
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
return chr(128512) * 100
""",
            new MockLythonHost(),
            new LythonRunOptions
            {
                ResultMemoryBudget = new LythonMemoryBudget(300)
            });

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal("ProjectionError", result.Failure.RequireNotNull().ExceptionType);
        Assert.Contains("shared memory budget exceeded during projection", result.Failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(16, true)]
    [InlineData(700, false)]
    public void DeeplyNestedGlobalRendering_IsStackSafe(int depth, bool succeeds)
    {
        var nested = CreateDeeplyNestedList(depth);

        using var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
text = str(data)
""",
            new MockLythonHost(),
            new LythonRunOptions
            {
                Globals = new Dictionary<string, object?>
                {
                    ["data"] = nested
                }
            });

        Assert.Equal(succeeds, result.Success);
        if (succeeds) Assert.Null(result.Failure);
        else
        {
            Assert.Equal("RuntimeError", result.Failure?.ExceptionType);
            Assert.Equal(LythonFailureReason.InterpreterStackLimit, result.FailureAttribution?.Reason);
            Assert.Equal("maximum interpreter stack depth exceeded", result.Failure?.Message);
        }
    }

    [Fact]
    public void RecursionCounterDoesNotWrapAtIntMaxValue()
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), options: null, regexProvider: Utf8RegexProvider.Instance);
        context.State.CurrentRecursionDepth = int.MaxValue;
        var failure = Assert.Throws<LythonRuntimeException>(() => context.EnterFunctionCall(null));
        Assert.Equal("RecursionError", failure.ExceptionType);
        Assert.Contains("maximum recursion depth exceeded", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InterpreterCounterDoesNotWrapAtIntMaxValue()
    {
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), options: null, regexProvider: Utf8RegexProvider.Instance);
        context.State.CurrentInterpreterDepth = int.MaxValue;
        var failure = Assert.Throws<LythonRuntimeException>(() => context.EnterInterpreterFrame(null));
        Assert.Equal("RuntimeError", failure.ExceptionType);
        Assert.Contains("maximum interpreter stack depth exceeded", failure.Message, StringComparison.Ordinal);
    }

    private static List<object?> CreateDeeplyNestedList(int depth)
    {
        object? current = "leaf";
        for (var i = 0; i < depth; i++)
        {
            current = new List<object?> { current };
        }

        return (List<object?>)current;
    }

    [Fact]
    public void LinkedCancellation_PreservesEveryOption()
    {
        using var cancellation = new CancellationTokenSource();
        var options = new LythonRunOptions
        {
            Globals = new Dictionary<string, object?> { ["greeting"] = "hello" },
            Args = new[] { "first", "second" },
            Environment = new Dictionary<string, string> { ["MODE"] = "test" },
            SourcePath = "/entry.py",
            CancellationToken = cancellation.Token,
            DisableLocalModuleImports = true,
            AllowedLocalModules = new HashSet<string> { "helper" },
            AllowedBuiltinModules = new HashSet<string> { "math" },
            MaxRecursionDepth = 12,
            MemoryBudget = new LythonMemoryBudget(100),
            ResultMemoryBudget = new LythonMemoryBudget(200),
        };
        var properties = typeof(LythonRunOptions).GetProperties();
        foreach (var property in properties)
        {
            var configured = property.GetValue(options);
            var blank = property.PropertyType.IsValueType ? Activator.CreateInstance(property.PropertyType) : null;
            Assert.False(Equals(configured, blank), $"option {property.Name} must be non-default in this fixture.");
        }

        var merged = options.WithCancellation(CancellationToken.None);
        Assert.Equal(CancellationToken.None, merged.CancellationToken);
        foreach (var property in properties)
        {
            if (property.Name == nameof(LythonRunOptions.CancellationToken))
            {
                continue;
            }

            var expected = property.GetValue(options);
            var actual = property.GetValue(merged);
            if (property.PropertyType.IsInterface)
            {
                Assert.Same(expected, actual);
            }
            else
            {
                Assert.Equal(expected, actual);
            }
        }
    }

    private sealed class CallbackGlobalValue : IEnumerable<object>
    {
        public int ToStringCallCount { get; private set; }

        public int GetEnumeratorCallCount { get; private set; }

        public override string ToString()
        {
            ToStringCallCount++;
            return Environment.MachineName;
        }

        public IEnumerator<object> GetEnumerator()
        {
            GetEnumeratorCallCount++;
            return Array.Empty<object>().AsEnumerable().GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class BlockingReadHost : ILythonHost
    {
        private readonly MockLythonHost _inner = new();
        public BlockingReadHost() => _inner.SeedFile("/input.txt", "input");
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CloseCalls { get; private set; }

        public string Cwd => _inner.Cwd;

        public DateTimeOffset LocalNow => _inner.LocalNow;

        public DateTimeOffset UtcNow => _inner.UtcNow;

        public ILythonTextInput? StandardInput => _inner.StandardInput;

        public ILythonTextOutput? StandardOutput => _inner.StandardOutput;

        public ILythonTextOutput? StandardError => _inner.StandardError;

        public ILythonSubprocessRunner? SubprocessRunner => _inner.SubprocessRunner;

        public async ValueTask<ILythonByteFile> OpenFileAsync(LythonPathRequest path, LythonFileOpenOptions options,
            ILythonMemoryBudget budget, CancellationToken token)
        {
            var file = await _inner.OpenFileAsync(path, options, budget, token);
            return new TestByteFile(file)
            {
                CompletesSynchronously = false,
                Read = async (_, current) =>
                {
                    ReadStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, current);
                    return 0;
                },
                Close = async () =>
                {
                    await file.DisposeAsync();
                    CloseCalls++;
                },
            };
        }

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

    private sealed class DelayedReadHost : ILythonHost
    {
        private readonly MockLythonHost _inner = new();

        public bool CompletedAsynchronously { get; private set; }

        public string Cwd => _inner.Cwd;

        public DateTimeOffset LocalNow => _inner.LocalNow;

        public DateTimeOffset UtcNow => _inner.UtcNow;

        public ILythonTextInput? StandardInput => _inner.StandardInput;

        public ILythonTextOutput? StandardOutput => _inner.StandardOutput;

        public ILythonTextOutput? StandardError => _inner.StandardError;

        public ILythonSubprocessRunner? SubprocessRunner => _inner.SubprocessRunner;

        public void SeedFile(string path, string text) => _inner.SeedFile(path, text);

        public async ValueTask<ILythonByteFile> OpenFileAsync(LythonPathRequest path, LythonFileOpenOptions options,
            ILythonMemoryBudget budget, CancellationToken token)
        {
            var file = await _inner.OpenFileAsync(path, options, budget, token);
            return new TestByteFile(file)
            {
                CompletesSynchronously = false,
                Read = async (buffer, current) =>
            {
                await Task.Yield(); current.ThrowIfCancellationRequested(); CompletedAsynchronously = true;
                return await file.ReadAsync(buffer, current);
            }
            };
        }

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
