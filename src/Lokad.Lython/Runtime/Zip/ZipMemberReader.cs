using System.Numerics;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime.Zip;

/// <summary>
/// Decodes and validates a ZIP member into its caller's admitted backing.
/// The archive validates the compressed range and supported format before
/// acquiring the payload. This reader verifies the decoded size and checksum.
/// </summary>
internal static class ZipMemberReader
{
    private const ushort StoredMethod = 0;
    private const ushort DeflatedMethod = 8;
    private const ushort EncryptedFlag = 0x0001;
    private const ushort PatchedDataFlag = 0x0020;
    private const ushort StrongEncryptionFlag = 0x0040;

    internal static void Decode(ReadOnlySpan<byte> payload, byte[] output, string name, ushort method, uint expectedCrc,
        LythonRuntime.ExecutionContext context, LythonSourceSpan? span)
    {
        if (method == DeflatedMethod)
        {
            StrictDeflateInflater.Inflate(payload, output, name, expectedCrc, context, span);
            return;
        }

        if (payload.Length != output.Length)
            throw BadZipFile($"Corrupt member '{name}': length mismatch.", span);
        for (var offset = 0; offset < payload.Length;)
        {
            context.CheckExecution(span);
            var count = Math.Min(4096, payload.Length - offset);
            payload.Slice(offset, count).CopyTo(output.AsSpan(offset, count));
            offset += count;
        }
        if (Crc32.Compute(output, context, span) != expectedCrc)
            throw BadZipFile($"Bad CRC-32 for file '{name}'.", span);
    }

    internal static void ValidateReadSupport(string name, ushort method, ushort flags, object? password, LythonSourceSpan? span)
    {
        if (method != StoredMethod && method != DeflatedMethod)
        {
            throw new LythonRuntimeException(
                "NotImplementedError",
                "That compression method is not supported",
                span);
        }

        if ((flags & PatchedDataFlag) != 0)
        {
            throw new LythonRuntimeException(
                "NotImplementedError",
                "compressed patched data (flag bit 5)",
                span);
        }

        if ((flags & StrongEncryptionFlag) != 0)
        {
            throw new LythonRuntimeException(
                "NotImplementedError",
                "strong encryption (flag bit 6)",
                span);
        }

        if ((flags & EncryptedFlag) != 0)
        {
            if (password is null or PyNone)
            {
                throw new LythonRuntimeException(
                    "RuntimeError",
                    $"File '{name}' is encrypted, password required for extraction",
                    span);
            }

            if (password is not PyBytes)
            {
                throw new LythonRuntimeException(
                    "TypeError",
                    $"pwd: expected bytes, got {PythonTypeName(password)}",
                    span);
            }

            throw new LythonRuntimeException(
                "RuntimeError",
                $"Bad password for file '{name}'",
                span);
        }

    }

    private static LythonRuntimeException BadZipFile(string message, LythonSourceSpan? span)
        => new(LythonRuntime.ModuleException("zipfile", "BadZipFile"), message, span);

    internal static string PythonTypeName(object? value)
        => value switch
        {
            BigInteger => "int",
            int => "int",
            bool => "bool",
            PyString => "str",
            PyBytes => "bytes",
            PyTuple => "tuple",
            PyList => "list",
            PyDict => "dict",
            PyNone => "NoneType",
            null => "NoneType",
            PyEnumerableIterator => nameof(PyEnumerableIterator),
            _ => value.GetType().Name,
        };
}
