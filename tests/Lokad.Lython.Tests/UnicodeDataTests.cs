using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Lokad.Lython.Runtime;
using Lokad.Lython.Runtime.Text;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class UnicodeDataTests
{
    private static readonly LythonSourceSpan Span = new(0, 0, 0, 0);
    [Fact]
    public void CancellationOnExpandedBufferAdmissionReleasesWorkingStorage()
    {
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var owner = budget.CreateScope();
        using var cancellation = new CancellationTokenSource();
        var controlled = new CancelOnGrowth(owner, cancellation);
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions
            { MemoryBudget = controlled, CancellationToken = cancellation.Token });
        var input = PyString.FromString(new string('\ufdfa', 4096), context.MemoryGovernor, Span);
        var baseline = budget.ReservedBytes;
        controlled.Threshold = baseline + 65536;
        var error = Assert.Throws<LythonRuntimeException>(() =>
            UnicodeNormalization.Apply(NormalizationForm.FormKD, input, false, context, Span));
        Assert.Equal(LythonFailureReason.Cancelled, error.Attribution?.Reason);
        Assert.Equal(baseline, budget.ReservedBytes);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
    }

    // Digests from CPython 3.13, reproduced by tools/UnicodeData/generate.py.
    [Fact]
    public void CharacterQueriesMatchPython313ForEveryScalar()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> record = stackalloc byte[13];
        for (var cp = 0; cp <= 0x10ffff; cp++)
        {
            if (!Rune.TryCreate(cp, out var rune)) continue;
            LythonRuntime.UnicodeDataModule.Categories[(int)UnicodeData.Category(rune)].Utf8Span.CopyTo(record);
            record[2] = UnicodeData.Lookup(cp).Combining;
            record[3] = (byte)UnicodeData.Decimal(rune);
            record[4] = (byte)UnicodeData.Digit(rune);
            BinaryPrimitives.WriteDoubleLittleEndian(record[5..], UnicodeData.Numeric(rune));
            hash.AppendData(record);
        }
        Assert.Equal("2997D4539D11C2FEFDAACEFABD1782804128DBF6E5F8896395F733D041516533", Convert.ToHexString(hash.GetHashAndReset()));
    }

    [Theory]
    [InlineData(NormalizationForm.FormC, "6E0AAA17A82BE5B6F410942F1F99AE77832FB630E98780C6EAF6779AB278235D")]
    [InlineData(NormalizationForm.FormD, "E47F86D7E3D5F5990095FDB2C04515348D94089EE40333D9C45F403BFE89014B")]
    [InlineData(NormalizationForm.FormKC, "44308DC11EAED4C167C9C68F9DAD7518EFAC200B740CBDCB2875118C02B7C040")]
    [InlineData(NormalizationForm.FormKD, "BBE53F3922AA0961D8455768D98F220989D9848875A32135546FE3393692079F")]
    public void SingleScalarNormalizationMatchesPython313(NormalizationForm form, string expected)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), null);
        Span<byte> encoded = stackalloc byte[4];
        for (var cp = 0; cp <= 0x10ffff; cp++)
        {
            if (!Rune.TryCreate(cp, out var rune)) continue;
            var input = PyString.CopyFromUtf8(encoded[..rune.EncodeToUtf8(encoded)], null, null);
            var result = (PyString)UnicodeNormalization.Apply(form, input, false, context, Span);
            hash.AppendData(result.Utf8Span);
            hash.AppendData("\0"u8);
            var normalized = (bool)UnicodeNormalization.Apply(form, input, true, context, Span);
            if (normalized != input.Equals(result)) Assert.Fail($"Unexpected is_normalized for {form} U+{cp:X}.");
            if (!ReferenceEquals(input, result)) context.MemoryGovernor.RefundUnpublishedValue(result);
        }
        Assert.Equal(expected, Convert.ToHexString(hash.GetHashAndReset()));
    }

    [Fact]
    public void Unicode151ConformanceVectors()
    {
        using var stream = typeof(UnicodeDataTests).Assembly.GetManifestResourceStream("NormalizationTest-15.1.z")!;
        using var reader = new StreamReader(new ZLibStream(stream, CompressionMode.Decompress), Encoding.UTF8, false);
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), null);
        var rows = 0;
        while (reader.ReadLine() is { } line)
        {
            rows++;
            var columns = line.Split('\t').Select(static s => PyString.FromString(s)).ToArray();
            Assert.Equal(5, columns.Length);
            for (var column = 0; column < 5; column++)
            {
                var input = columns[column];
                Check(NormalizationForm.FormC, columns[column < 3 ? 1 : 3]);
                Check(NormalizationForm.FormD, columns[column < 3 ? 2 : 4]);
                Check(NormalizationForm.FormKC, columns[3]);
                Check(NormalizationForm.FormKD, columns[4]);

                void Check(NormalizationForm form, PyString expected)
                {
                    var result = (PyString)UnicodeNormalization.Apply(form, input, false, context, Span);
                    var normalized = (bool)UnicodeNormalization.Apply(form, input, true, context, Span);
                    if (!result.Equals(expected) || normalized != input.Equals(expected))
                        Assert.Fail($"Vector {rows}, column {column}, {form}: {Convert.ToHexString(input.Utf8Span)}.");
                    if (!ReferenceEquals(input, result)) context.MemoryGovernor.RefundUnpublishedValue(result);
                }
            }
        }
        Assert.Equal(19074, rows);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
    }
}
