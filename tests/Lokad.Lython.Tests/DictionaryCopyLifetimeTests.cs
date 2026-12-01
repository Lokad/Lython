using System.Globalization;
using System.Numerics;
using Lokad.Lython.Runtime;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class DictionaryCopyLifetimeTests
{
    private static readonly LythonSourceSpan Span = new(0, 1, 1, 1);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NamespaceCopyReturnsPrivateStorageAndKeepsSourceFunded(bool refuse)
    {
        var root = new LythonMemoryBudget(1024 * 1024);
        using var cancellation = new CancellationTokenSource();
        using (var sourceOwner = root.CreateScope())
        using (var copyOwner = root.CreateScope())
        {
            var sourceBudget = new AdmissionHookMemoryBudget(sourceOwner);
            var sourceGovernor = new MemoryGovernor(sourceBudget);
            var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions
            { MemoryBudget = copyOwner, CancellationToken = cancellation.Token });

            var attributes = new Dictionary<string, object>(StringComparer.Ordinal);
            for (var index = 0; index < 80; index++)
                attributes.Add("label_" + index.ToString(CultureInfo.InvariantCulture), new BigInteger(index));
            var source = new PyDict(new ObjectNamespaceStorage(attributes, null, sourceGovernor, Span), sourceGovernor, Span);
            var copyBaseline = context.MemoryGovernor.CurrentAccountedBytes;
            var sourceBaseline = sourceGovernor.CurrentAccountedBytes;
            var attempts = 0;
            if (refuse) sourceBudget.RefuseGrowth = _ => ++attempts == 4;
            else sourceBudget.AfterGrowth = _ => { if (++attempts == 4) cancellation.Cancel(); };

            using var ambient = PyStructuralGuard.PushAmbient(context, Span);
            var failure = Assert.Throws<LythonRuntimeException>(() => new PyDict(source, context.MemoryGovernor, Span));
            Assert.Equal(refuse ? LythonFailureReason.SharedMemoryAllowance : LythonFailureReason.Cancelled,
                failure.Attribution?.Reason);
            Assert.InRange(attempts, 4, attributes.Count - 1);
            Assert.Equal(80, source.Count);
            Assert.Equal(new BigInteger(0), attributes["label_0"]);
            Assert.True(sourceGovernor.CurrentAccountedBytes > sourceBaseline);
            Assert.Equal(copyBaseline, context.MemoryGovernor.CurrentAccountedBytes);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
            Assert.Equal(copyBaseline + sourceGovernor.CurrentAccountedBytes, root.ReservedBytes);
        }
        Assert.Equal(0, root.ReservedBytes);
    }
}
