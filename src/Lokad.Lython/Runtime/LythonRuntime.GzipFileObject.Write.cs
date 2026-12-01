using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Lokad.Lython.Runtime.Numbers;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    internal sealed partial class GzipFileObject
    {
        internal async ValueTask WriteHeaderAsync(object originalLevel, object mtime, ExecutionContext context, LythonSourceSpan span, bool asynchronous)
        {
            BeginOperation(context, span);
            try { await WriteHeaderCoreAsync(originalLevel, mtime, span, asynchronous).ConfigureAwait(false); }
            finally { _operationContext = null; }
        }

        private async ValueTask WriteHeaderCoreAsync(object originalLevel, object mtime, LythonSourceSpan span, bool asynchronous)
        {
            await WriteBytesAsync([31,139], span, asynchronous).ConfigureAwait(false);
            await WriteBytesAsync([8], span, asynchronous).ConfigureAwait(false);
            // Header names follow Lython's POSIX path convention, independently
            // of the normalized path used for contained host acquisition.
            var start = FindBytes(_name.Utf8Span, "/"u8, CurrentContext, span, reverse: true) + 1;
            using var nameStaging = _services.MemoryGovernor.ReserveTemporary(256L + 8L * (_name.ByteLength - start), span);
            _services.CheckExecution(span);
            var filename = Encoding.UTF8.GetString(_name.Utf8Span[start..]).AsMemory();
            for (var offset = 0; offset < filename.Length;)
            {
                _services.CheckExecution(span);
                var count = Math.Min(4096, filename.Length - offset);
                if (filename.Span.Slice(offset, count).IndexOfAnyExceptInRange('\0', '\u00ff') >= 0)
                {
                    filename = default;
                    break;
                }
                offset += count;
            }
            if (filename.Span.EndsWith(".gz", StringComparison.Ordinal)) filename = filename[..^3];
            await WriteBytesAsync([(byte)(filename.Length == 0 ? 0 : 8)], span, asynchronous).ConfigureAwait(false);
            var seconds = mtime is PyNone ? new BigInteger(_services.ReadHostUtcNow().ToUnixTimeSeconds())
                : await GzipTimeAsync(mtime, context: CurrentContext, span, asynchronous).ConfigureAwait(false);
            if (seconds < 0 || seconds > uint.MaxValue)
                throw new LythonRuntimeException(ModuleException("struct", "error"), "'I' format requires 0 <= number <= 4294967295", span);
            var time = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(time, (uint)seconds);
            await WriteBytesAsync(time, span, asynchronous).ConfigureAwait(false);
            var best = asynchronous ? await ElementEqualsAsync(originalLevel, new BigInteger(9), CurrentContext, span).ConfigureAwait(false)
                : ElementEquals(originalLevel, new BigInteger(9), CurrentContext, span);
            var fast = !best && (asynchronous ? await ElementEqualsAsync(originalLevel, BigInteger.One, CurrentContext, span).ConfigureAwait(false)
                : ElementEquals(originalLevel, BigInteger.One, CurrentContext, span));
            await WriteBytesAsync([(byte)(best ? 2 : fast ? 4 : 0)], span, asynchronous).ConfigureAwait(false);
            await WriteBytesAsync([255], span, asynchronous).ConfigureAwait(false);
            if (filename.Length > 0)
            {
                var length = checked(filename.Length + 1);
                var governor = _services.MemoryGovernor;
                using var staging = governor.ReserveTemporary(PyBytes.EstimateApproximateBytes(length), span);
                _services.CheckExecution(span);
                var terminated = new byte[length];
                for (var offset = 0; offset < filename.Length;)
                {
                    _services.CheckExecution(span);
                    var count = Math.Min(4096, filename.Length - offset);
                    Encoding.Latin1.GetBytes(filename.Span.Slice(offset, count), terminated.AsSpan(offset, count));
                    offset += count;
                }
                _services.CheckExecution(span);
                await WritePayloadAsync(new PyBytes(terminated, governor, span, staging), span, asynchronous).ConfigureAwait(false);
            }
        }

        private ValueTask WriteBytesAsync(byte[] bytes, LythonSourceSpan span, bool asynchronous)
            => WritePayloadAsync(CreateBytes(bytes, CurrentContext, span), span, asynchronous);

        private async ValueTask WritePayloadAsync(PyBytes value, LythonSourceSpan span, bool asynchronous)
        {
            await PyBinaryStream.CallAsync(_stream, "write", [CallArgumentValue.Positional(value)], span, CurrentContext, asynchronous).ConfigureAwait(false);
        }

        private ValueTask PublishNativeOutputAsync(LythonSourceSpan span, bool asynchronous)
            => WritePayloadAsync(_output.ToPyBytesAndRelease(), span, asynchronous);

        private async ValueTask CompressAsync(ReadOnlyMemory<byte> data, LythonSourceSpan span, bool asynchronous)
        {
            var crc = _crc;
            for (var offset = 0; offset < data.Length;)
            {
                _services.CheckExecution(span);
                var count = Math.Min(65536, data.Length - offset);
                _native!.Write(data.Span.Slice(offset, count));
                crc = Crc32.Update(crc, data.Span.Slice(offset, count));
                offset += count;
            }
            _nativeHasInput |= data.Length > 0;
            await PublishNativeOutputAsync(span, asynchronous).ConfigureAwait(false);
            _crc = crc;
            _memberSize = unchecked(_memberSize + (uint)data.Length);
        }

        private async ValueTask DrainPendingAsync(LythonSourceSpan span, bool asynchronous)
        {
            if (_pending.Length == 0) return;
            await CompressAsync(_pending.WrittenMemory, span, asynchronous).ConfigureAwait(false);
            _pending.Release();
        }

        private async ValueTask<BigInteger> WriteAsync(object value, LythonSourceSpan span, bool asynchronous)
        {
            EnsureWritable(span);
            if (value is not PyBytes bytes) throw RuntimeErrors.Type("a bytes-like object is required", span);
            return await WriteMemoryAsync(bytes.Memory, span, asynchronous).ConfigureAwait(false);
        }

        internal async ValueTask<BigInteger> WriteTextBytesAsync(ReadOnlyMemory<byte> data, ExecutionContext caller, LythonSourceSpan span, bool asynchronous)
        {
            BeginOperation(caller, span);
            try { EnsureWritable(span); return await WriteMemoryAsync(data, span, asynchronous).ConfigureAwait(false); }
            finally { _operationContext = null; }
        }

        private async ValueTask<BigInteger> WriteMemoryAsync(ReadOnlyMemory<byte> data, LythonSourceSpan span, bool asynchronous)
        {
            if (data.Length == 0) return BigInteger.Zero;
            if (_pending.Length == 0 && data.Length >= WriteBufferBytes)
            {
                await CompressAsync(data, span, asynchronous).ConfigureAwait(false);
                _position += data.Length;
                return new BigInteger(data.Length);
            }
            for (var offset = 0; offset < data.Length;)
            {
                _services.CheckExecution(span);
                var count = Math.Min(WriteBufferBytes - _pending.Length, data.Length - offset);
                _pending.Append(data.Span.Slice(offset, count));
                _position += count;
                offset += count;
                if (_pending.Length == WriteBufferBytes)
                    await DrainPendingAsync(span, asynchronous).ConfigureAwait(false);
            }
            return new BigInteger(data.Length);
        }

        private async ValueTask FlushAsync(LythonSourceSpan span, bool asynchronous)
        {
            EnsureOpen(span);
            if (_reading) return;
            await DrainPendingAsync(span, asynchronous).ConfigureAwait(false);
            _services.CheckExecution(span);
            if (_nativeHasInput) _native!.Flush();
            else if (!_emptySyncWritten)
            {
                _output.Append([0,0,0,255,255]);
                _emptySyncWritten = true;
            }
            await PublishNativeOutputAsync(span, asynchronous).ConfigureAwait(false);
            await PyBinaryStream.CallAsync(_stream, "flush", [], span, CurrentContext, asynchronous).ConfigureAwait(false);
        }

        private async ValueTask CloseAsync(LythonSourceSpan span, bool asynchronous)
        {
            if (_closed) return;
            var stream = _stream;
            try
            {
                if (!_reading && _services.MemoryGovernor.AdmissionFailure is null)
                {
                    await DrainPendingAsync(span, asynchronous).ConfigureAwait(false);
                    _services.CheckExecution(span);
                    if (!_nativeHasInput)
                    {
                        WriteEmptyDeflate(_sink!, _level);
                        // Empty framing is ours; discard any CLR-produced final block.
                        DiscardNative();
                    }
                    else
                    {
                        _native!.Dispose();
                        _native = null;
                    }
                    _services.MemoryGovernor.Release(_nativeCharge); _nativeCharge = 0;
                    await PublishNativeOutputAsync(span, asynchronous).ConfigureAwait(false);
                    var trailer = new byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(trailer, ~_crc);
                    await WriteBytesAsync(trailer, span, asynchronous).ConfigureAwait(false);
                    trailer = new byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(trailer, _memberSize);
                    await WriteBytesAsync(trailer, span, asynchronous).ConfigureAwait(false);
                }
            }
            finally
            {
                try { RetireLocalStorage(); }
                finally
                {
                    if (_ownsStream)
                        await PyBinaryStream.CallAsync(stream, "close", [], span, CurrentContext, asynchronous).ConfigureAwait(false);
                }
            }
        }
    }
}
