using System.Text;
using System.Reflection;
using Lokad.Lython.Frontend;
using Lokad.Lython.Runtime;
using Lokad.Lython.Runtime.Text;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class JsonStringTokenStorageTests
{
    private delegate (PyString, int) ScanString(PyString input, bool strict, int position,
        LythonRuntime.ExecutionContext context, LythonSourceSpan span, out bool escaped,
        PyDict.RecordKeys? expected, int expectedPosition);
    private delegate LythonRuntimeException DescribeError(PyString input, string message, int position,
        LythonSourceSpan span, LythonRuntime.ExecutionContext context);

    [Fact]
    public void ErrorCoordinateScanObservesCancellationWithoutAdmittingPayloadStorage()
    {
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var cancellation = new CancellationTokenSource();
        using (var owner = budget.CreateScope())
        {
            var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions
                { MemoryBudget = owner, CancellationToken = cancellation.Token });
            var source = PyString.FromString(new string('é', 2048), context.MemoryGovernor, null);
            var before = budget.ReservedBytes;
            var span = new LythonSourceSpan(0, 0, 0, 0);
            var method = typeof(LythonRuntime).GetNestedType("JsonModule", BindingFlags.NonPublic)!
                .GetMethod("NewJsonDecodeFailure", BindingFlags.NonPublic | BindingFlags.Static)!;
            var describe = method.CreateDelegate<DescribeError>();
            cancellation.Cancel();
            var error = Assert.Throws<LythonRuntimeException>(() =>
                describe(source, "Expecting value", source.ByteLength, span, context));
            Assert.Equal(LythonFailureReason.Cancelled, error.Attribution?.Reason);
            Assert.Same(span, error.Span);
            Assert.Null(context.MemoryGovernor.AdmissionFailure);
            Assert.Equal(before, budget.ReservedBytes);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelledScanDoesNotAdmitDecodingStorage(bool escaped)
    {
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var cancellation = new CancellationTokenSource();
        using (var owner = budget.CreateScope())
        {
            var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions
                { MemoryBudget = owner, CancellationToken = cancellation.Token });
            var source = PyString.FromString("\"" + (escaped ? string.Concat(Enumerable.Repeat(@"\n", 1024)) : new string('a', 2048)) + "\"",
                context.MemoryGovernor, null);
            // Exercise the actual native scanner independently of its caller's
            // entry check. Escapes advance by two and can skip modulo checks.
            var method = typeof(LythonRuntime).GetNestedType("JsonModule", BindingFlags.NonPublic)!
                .GetMethod("ReadJsonString", BindingFlags.NonPublic | BindingFlags.Static)!;
            var scan = method.CreateDelegate<ScanString>();
            Assert.True(budget.TryReserve(1024 * 1024 - budget.ReservedBytes, out var blocker));
            using (blocker)
            {
                cancellation.Cancel();
                var failure = Assert.Throws<LythonRuntimeException>(() =>
                    scan(source, true, 0, context, new(0, 0, 0, 0), out _, null, 0));
                Assert.Equal(LythonFailureReason.Cancelled, failure.Attribution?.Reason);
                Assert.Null(context.MemoryGovernor.AdmissionFailure);
            }
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidUtf8StillRejectsBeforeProducingAString(bool asynchronous)
    {
        var (code, context) = Prepare("import json\nreturn json.loads(source)");
        context.Variables["source"] = PyString.FromOwnedUtf8([(byte)'"', 255, (byte)'"'], context.MemoryGovernor, null);
        var error = asynchronous
            ? await Assert.ThrowsAnyAsync<Exception>(async () => await LythonRuntime.ExecuteExecutableCodeObjectAsync(code.EntryPoint, context))
            : Assert.ThrowsAny<Exception>(() => LythonRuntime.ExecuteExecutableCodeObject(code.EntryPoint, context, default, null));
        Assert.Contains("UTF", error.Message, StringComparison.OrdinalIgnoreCase);
        AssertUnwound(context);
    }

    [Theory]
    [InlineData("\"alpha\"", "alpha", false)]
    [InlineData("\"alpha\"", "alpha", true)]
    [InlineData("\"café😀\"", "café😀", false)]
    [InlineData("\"café😀\"", "café😀", true)]
    [InlineData("\"\"", "", false)]
    [InlineData("\"\"", "", true)]
    [InlineData("\"a\\nb\"", "a\nb", false)]
    [InlineData("\"a\\nb\"", "a\nb", true)]
    public async Task DecodedStorageDoesNotBorrowUnownedInput(string source, string expected, bool asynchronous)
    {
        var (code, context) = Prepare("import json\nreturn json.loads(source)");
        var bytes = Encoding.UTF8.GetBytes(source);
        context.Variables["source"] = PyString.FromOwnedUtf8(bytes);
        var decoded = Assert.IsType<PyString>(asynchronous
            ? await LythonRuntime.ExecuteExecutableCodeObjectAsync(code.EntryPoint, context)
            : LythonRuntime.ExecuteExecutableCodeObject(code.EntryPoint, context, default, null));
        if (bytes.Length > 2) bytes[1] = (byte)'z';
        Assert.Equal(expected, decoded.AsString());
        if (expected.Length == 0) Assert.Same(PyString.Empty, decoded);
        AssertUnwound(context);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task FinalStringStorageRequiresAdmissionBeforePublication(bool asynchronous, bool deny, bool escaped)
    {
        const long limit = 1024 * 1024;
        const int length = 4096;
        var admission = new AdmissionHookMemoryBudget(new LythonMemoryBudget(limit));
        var (code, context) = Prepare("import json\nreturn json.loads(arm(source))", new LythonRunOptions { MemoryBudget = admission });
        var document = PyString.FromString("\"" + new string('a', length - (escaped ? 1 : 0))
            + (escaped ? @"\u0061" : "") + "\"", context.MemoryGovernor, null);
        context.Variables["source"] = document;
        using var arm = new AdmissionGate(admission, deny);
        context.Variables["arm"] = arm;
        try
        {
            if (deny)
            {
                var error = asynchronous
                    ? await Assert.ThrowsAsync<LythonRuntimeException>(async () => await LythonRuntime.ExecuteExecutableCodeObjectAsync(code.EntryPoint, context))
                    : Assert.Throws<LythonRuntimeException>(() => LythonRuntime.ExecuteExecutableCodeObject(code.EntryPoint, context, default, null));
                Assert.Equal("MemoryError", error.ExceptionType);
                Assert.Same(error, context.MemoryGovernor.AdmissionFailure);
                Assert.True(context.MemoryGovernor.LastDeniedReservationBytes > 0);
            }
            else
            {
                var result = asynchronous ? await LythonRuntime.ExecuteExecutableCodeObjectAsync(code.EntryPoint, context)
                    : LythonRuntime.ExecuteExecutableCodeObject(code.EntryPoint, context, default, null);
                Assert.Equal(new string('a', length), Assert.IsType<PyString>(result).AsString());
            }
            Assert.Equal(1, arm.Calls);
            Assert.True(context.MemoryGovernor.PeakAccountedBytes <= limit);
        }
        finally { arm.Dispose(); }
        AssertUnwound(context);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LargerEscapedTokensKeepAnIndependentFundedCopy(bool asynchronous)
    {
        var (code, context) = Prepare("import json\nreturn json.loads(source)");
        var source = "\"" + string.Concat(Enumerable.Repeat(@"\ud83d\ude00", 22)) + "\"";
        var bytes = Encoding.UTF8.GetBytes(source);
        context.Variables["source"] = PyString.FromOwnedUtf8(bytes, context.MemoryGovernor, null);
        var before = context.MemoryGovernor.CurrentAccountedBytes;
        var decoded = Assert.IsType<PyString>(asynchronous
            ? await LythonRuntime.ExecuteExecutableCodeObjectAsync(code.EntryPoint, context)
            : LythonRuntime.ExecuteExecutableCodeObject(code.EntryPoint, context, default, null));
        bytes[1] = (byte)'x';
        Assert.Equal(string.Concat(Enumerable.Repeat("😀", 22)), decoded.AsString());
        Assert.True(context.MemoryGovernor.CurrentAccountedBytes > before);
        AssertUnwound(context);
    }

    private static (ExecutableScript, LythonRuntime.ExecutionContext) Prepare(string source, LythonRunOptions? options = null)
        => (ExecutableScript.Compile(LythonFrontend.Compile(source,regexProvider:Utf8RegexProvider.Instance).Script!), new(new MockLythonHost(), options ?? new()));

    private static void AssertUnwound(LythonRuntime.ExecutionContext context)
    {
        Assert.Null(context.CurrentExecutableFrame);
        Assert.Equal(0, context.State.CurrentInterpreterDepth);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
    }

    private sealed class AdmissionGate(AdmissionHookMemoryBudget admission, bool deny) : LythonRuntime.ICallable, IDisposable
    {
        public int Calls { get; private set; }
        public object Invoke(CallArgumentValue[] arguments, LythonSourceSpan span, LythonRuntime.ExecutionContext context)
        {
            Calls++;
            if (deny)
            {
                admission.RefuseGrowth = _ => true;
            }
            return Assert.Single(arguments).Value;
        }
        public ValueTask<object> InvokeAsync(CallArgumentValue[] arguments, LythonSourceSpan span, LythonRuntime.ExecutionContext context)
            => ValueTask.FromResult(Invoke(arguments, span, context));
        public void Dispose() => admission.RefuseGrowth = null;
    }
}
