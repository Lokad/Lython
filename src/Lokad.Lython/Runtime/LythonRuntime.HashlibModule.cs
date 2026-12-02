using System.Numerics;
using System.Security.Cryptography;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    private enum HashlibAlgorithm
    {
        Md5,
        Sha1,
        Sha256,
        Sha384,
        Sha512,
    }

    private sealed class HashlibModule : PyModule
    {

        private static readonly string[] AlgorithmNames = ["md5", "sha1", "sha256", "sha384", "sha512"];
        private static readonly string[] Members =
        [
            "md5",
            "sha1",
            "sha256",
            "sha384",
            "sha512",
            "new",
            "algorithms_available",
            "algorithms_guaranteed",
            "file_digest",
        ];

        public HashlibModule() : base("hashlib")
        {
        }

        public override IReadOnlyList<string> ExportedNames => Members;

        public override IReadOnlyList<string> MemberNames => Members;

        public override bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            value = name switch
            {
                "md5" => new HashlibAlgorithmCallable("hashlib.md5", HashlibAlgorithm.Md5),
                "sha1" => new HashlibAlgorithmCallable("hashlib.sha1", HashlibAlgorithm.Sha1),
                "sha256" => new HashlibAlgorithmCallable("hashlib.sha256", HashlibAlgorithm.Sha256),
                "sha384" => new HashlibAlgorithmCallable("hashlib.sha384", HashlibAlgorithm.Sha384),
                "sha512" => new HashlibAlgorithmCallable("hashlib.sha512", HashlibAlgorithm.Sha512),
                "new" => new HashlibNewCallable(),
                "algorithms_available" => CreateAlgorithmSet(),
                "algorithms_guaranteed" => CreateAlgorithmSet(),
                "file_digest" => BuiltinCallable.Create(
                    LythonKnownCallableSignatures.Hashlib.FileDigest,
                    (_, span, _) => throw new LythonRuntimeException(
                        "NotImplementedError",
                        "hashlib.file_digest() is unsupported by Lython; read a mediated binary stream in chunks and use hash.update().",
                        span)),
                _ => MissingMemberValue.Instance,
            };

            return !ReferenceEquals(value, MissingMemberValue.Instance);
        }

        private static PySet CreateAlgorithmSet()
            => new(AlgorithmNames.Select(PyString.FromString));

        public static PyBytes RequireHashBytes(object value, string owner, LythonSourceSpan span)
        {
            if (value is not PyBytes bytes)
            {
                throw new LythonRuntimeException("TypeError", $"{owner}() requires a bytes-like object", span);
            }

            return bytes;
        }
    }

    private abstract class HashlibCallable : ICallable, INamedRuntimeCallable, IPyRenderableValue, IPyHashableValue
    {
        protected HashlibCallable(string name)
        {
            Name = name;
        }

        public string Name { get; }

        public object Invoke(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            context.CheckExecution(span);
            return InvokeCoreAsync(arguments, span, context, false).GetAwaiter().GetResult();
        }

        public ValueTask<object> InvokeAsync(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            context.CheckExecution(span);
            return InvokeCoreAsync(arguments, span, context, true);
        }

        /// <summary>Invokes the concrete hashlib constructor or helper after applying its Python call contract.</summary>
        protected abstract ValueTask<object> InvokeCoreAsync(
            CallArgumentValue[] arguments,
            LythonSourceSpan span,
            ExecutionContext context,
            bool asynchronous);

        public PyString RenderPython(PyRenderingContext context)
        {
            _ = context;
            return PyString.FromString(Name);
        }

        public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);

        public int GetPyHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
    }

    private sealed class HashlibAlgorithmCallable : HashlibCallable
    {
        private readonly HashlibAlgorithm _algorithm;

        public HashlibAlgorithmCallable(string name, HashlibAlgorithm algorithm)
            : base(name)
        {
            _algorithm = algorithm;
        }

        protected override async ValueTask<object> InvokeCoreAsync(
            CallArgumentValue[] arguments,
            LythonSourceSpan span,
            ExecutionContext context,
            bool asynchronous)
        {
            object? data = null;
            object? usedForSecurity = null;
            var dataAssigned = false;
            var usedForSecurityAssigned = false;
            var positionalCount = 0;
            foreach (var argument in arguments)
            {
                if (argument.IsPositional)
                {
                    if (positionalCount++ >= 1 || dataAssigned)
                    {
                        throw new LythonRuntimeException("TypeError", $"{Name}() accepts at most one positional argument", span);
                    }

                    data = argument.Value;
                    dataAssigned = true;
                    continue;
                }

                switch (argument.KeywordName)
                {
                    case "string" when !dataAssigned:
                        data = argument.Value;
                        dataAssigned = true;
                        break;
                    case "usedforsecurity" when !usedForSecurityAssigned:
                        usedForSecurityAssigned = true;
                        usedForSecurity = argument.Value;
                        break;
                    case "string":
                    case "usedforsecurity":
                        throw new LythonRuntimeException("TypeError", $"{Name}() got multiple values for argument '{argument.KeywordName}'", span);
                    default:
                        throw new LythonRuntimeException("TypeError", $"{Name}() got an unexpected keyword argument '{argument.KeywordName}'", span);
                }
            }

            await ValidateHashSecurityAsync(usedForSecurity, false, context, span, asynchronous).ConfigureAwait(false);
            if (dataAssigned)
            {
                var initial = HashlibModule.RequireHashBytes(data.RequireNotNull(), Name, span);
                return new HashlibHashObject(_algorithm, initial.Bytes, context, span);
            }

            return new HashlibHashObject(_algorithm, ReadOnlySpan<byte>.Empty, context, span);
        }
    }

    private sealed class HashlibNewCallable : HashlibCallable
    {
        public HashlibNewCallable()
            : base("hashlib.new")
        {
        }

        protected override async ValueTask<object> InvokeCoreAsync(
            CallArgumentValue[] arguments,
            LythonSourceSpan span,
            ExecutionContext context,
            bool asynchronous)
        {
            object? name = null;
            object? data = null;
            object? usedForSecurity = null;
            var nameAssigned = false;
            var dataAssigned = false;
            var usedForSecurityAssigned = false;
            var positionalCount = 0;
            foreach (var argument in arguments)
            {
                if (argument.IsPositional)
                {
                    switch (positionalCount++)
                    {
                        case 0 when !nameAssigned:
                            name = argument.Value;
                            nameAssigned = true;
                            break;
                        case 1 when !dataAssigned:
                            data = argument.Value;
                            dataAssigned = true;
                            break;
                        default:
                            throw new LythonRuntimeException("TypeError", "hashlib.new() accepts at most two positional arguments", span);
                    }

                    continue;
                }

                switch (argument.KeywordName)
                {
                    case "name" when !nameAssigned:
                        name = argument.Value;
                        nameAssigned = true;
                        break;
                    case "data" when !dataAssigned:
                        data = argument.Value;
                        dataAssigned = true;
                        break;
                    case "usedforsecurity" when !usedForSecurityAssigned:
                        usedForSecurityAssigned = true;
                        usedForSecurity = argument.Value;
                        break;
                    case "name":
                    case "data":
                    case "usedforsecurity":
                        throw new LythonRuntimeException("TypeError", $"hashlib.new() got multiple values for argument '{argument.KeywordName}'", span);
                    default:
                        throw new LythonRuntimeException("TypeError", $"hashlib.new() got an unexpected keyword argument '{argument.KeywordName}'", span);
                }
            }

            if (!nameAssigned)
            {
                throw new LythonRuntimeException("TypeError", "hashlib.new() missing required argument 'name'", span);
            }

            if (!PyStringOps.TryAsString(name.RequireNotNull(), out var nameText))
            {
                throw new LythonRuntimeException("TypeError", "hashlib.new(name[, data]) expects name to be a string.", span);
            }

            await ValidateHashSecurityAsync(usedForSecurity, true, context, span, asynchronous).ConfigureAwait(false);
            if (!TryParseHashAlgorithm(nameText.AsString(), out var algorithm))
            {
                throw new LythonRuntimeException("ValueError", $"unsupported hash type {nameText.AsString()}", span);
            }

            if (dataAssigned)
            {
                var initial = HashlibModule.RequireHashBytes(data.RequireNotNull(), "hashlib.new", span);
                return new HashlibHashObject(algorithm, initial.Bytes, context, span);
            }

            return new HashlibHashObject(algorithm, ReadOnlySpan<byte>.Empty, context, span);
        }
    }

    private static async ValueTask ValidateHashSecurityAsync(object? value, bool isNew, ExecutionContext context,
        LythonSourceSpan span, bool asynchronous)
    {
        if (value is null) return;
        try
        {
            _ = asynchronous ? await IsTruthyAsync(value, context, span).ConfigureAwait(false) : IsTruthy(value, context, span);
        }
        catch (LythonRuntimeException error) when (isNew && MatchesExceptionType(BuiltinException("ValueError"), error.Identity))
        {
            // CPython's new() accepts ValueError from its first constructor
            // attempt; the fallback ignores this flag. Preserve the observed
            // callback/error behavior without an alternate hashing backend.
        }
        context.CheckExecution(span);
    }

    private sealed class HashlibHashObject : IPyDynamicAttributes, IPyRenderableValue
    {
        // Wrapper, incremental state and amortized execution-registry capacity.
        private const long ObjectOverhead = 128;

        private readonly HashlibAlgorithm _algorithm;
        private readonly MemoryGovernor _governor;
        private readonly IncrementalHash _hash;

        public HashlibHashObject(
            HashlibAlgorithm algorithm,
            ReadOnlySpan<byte> input,
            ExecutionContext context,
            LythonSourceSpan? allocationSpan)
        {
            _algorithm = algorithm;
            _governor = context.MemoryGovernor;
            using var storage = _governor.ReserveTemporary(ObjectOverhead, allocationSpan);
            context.CheckExecution(allocationSpan);
            _hash = IncrementalHash.CreateHash(HashAlgorithmName);
            try
            {
                AppendData(input, context, allocationSpan);
                context.State.TrackHash(_hash);
                storage.Commit(ObjectOverhead);
            }
            catch { _hash.Dispose(); throw; }
        }

        private HashlibHashObject(
            HashlibAlgorithm algorithm,
            IncrementalHash hash,
            MemoryGovernor governor)
        {
            _algorithm = algorithm;
            _hash = hash;
            _governor = governor;
        }

        public bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            value = name switch
            {
                "update" => BoundCallable.Create(Update, $"{AlgorithmName}.update", ["data"]),
                "digest" => BoundCallable.Create(Digest, $"{AlgorithmName}.digest", []),
                "hexdigest" => BoundCallable.Create(HexDigest, $"{AlgorithmName}.hexdigest", []),
                "copy" => BoundCallable.Create(Copy, $"{AlgorithmName}.copy", []),
                "name" => PyString.FromString(AlgorithmName, _governor),
                "digest_size" => new BigInteger(DigestSize),
                "block_size" => new BigInteger(BlockSize),
                _ => MissingMemberValue.Instance,
            };

            return !ReferenceEquals(value, MissingMemberValue.Instance);
        }
        public PyString RenderPython(PyRenderingContext context)
        {
            _ = context;
            return PyString.FromString($"<{AlgorithmName} _hashlib.HASH object>");
        }

        public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);

        private object Update(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            if (arguments.Length != 1 || arguments[0] is not PyBytes bytes)
            {
                throw new LythonRuntimeException("TypeError", "hash.update(data) requires a bytes-like object", span);
            }

            AppendData(bytes.Bytes, context, span);
            return PyNone.Instance;
        }

        private void AppendData(ReadOnlySpan<byte> input, ExecutionContext context, LythonSourceSpan? span)
        {
            while (!input.IsEmpty)
            {
                context.CheckExecution(span);
                var count = Math.Min(65536, input.Length);
                _hash.AppendData(input[..count]);
                input = input[count..];
            }
            context.CheckExecution(span);
        }

        private object Digest(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            var size = DigestSize;
            var governor = context.MemoryGovernor;
            using var storage = governor.ReserveTemporary(PyBytes.EstimateApproximateBytes(size), span);
            context.CheckExecution(span);
            var bytes = new byte[size];
            WriteDigest(bytes);
            return new PyBytes(bytes, governor, span, storage);
        }

        private object HexDigest(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            var size = DigestSize;
            var length = 2 * size;
            var governor = context.MemoryGovernor;
            var bytes = PyString.EstimateApproximateBytes(length);
            using var storage = governor.ReserveTemporary(bytes, span);
            context.CheckExecution(span);
            Span<byte> digest = stackalloc byte[size];
            WriteDigest(digest);
            var result = PyString.CreateReservedUtf8(length, governor);
            if (!Convert.TryToHexStringLower(digest, result.UnpublishedUtf8, out var written) || written != length)
                throw new InvalidOperationException("Hash digest formatting did not fill its expected length.");
            storage.Commit(bytes);
            return result;
        }

        private object Copy(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            _ = arguments;
            using var storage = _governor.ReserveTemporary(ObjectOverhead, span);
            context.CheckExecution(span);
            var clone = _hash.Clone();
            try
            {
                var result = new HashlibHashObject(_algorithm, clone, _governor);
                context.State.TrackHash(clone);
                storage.Commit(ObjectOverhead);
                return result;
            }
            catch { clone.Dispose(); throw; }
        }

        private void WriteDigest(Span<byte> destination)
        {
            if (_hash.GetCurrentHash(destination) != destination.Length)
                throw new InvalidOperationException("Hash digest did not fill its expected length.");
        }

        private HashAlgorithmName HashAlgorithmName => _algorithm switch
        {
            HashlibAlgorithm.Md5 => System.Security.Cryptography.HashAlgorithmName.MD5,
            HashlibAlgorithm.Sha1 => System.Security.Cryptography.HashAlgorithmName.SHA1,
            HashlibAlgorithm.Sha256 => System.Security.Cryptography.HashAlgorithmName.SHA256,
            HashlibAlgorithm.Sha384 => System.Security.Cryptography.HashAlgorithmName.SHA384,
            HashlibAlgorithm.Sha512 => System.Security.Cryptography.HashAlgorithmName.SHA512,
            _ => throw new InvalidOperationException("Unknown hash algorithm."),
        };

        private string AlgorithmName => _algorithm switch
        {
            HashlibAlgorithm.Md5 => "md5",
            HashlibAlgorithm.Sha1 => "sha1",
            HashlibAlgorithm.Sha256 => "sha256",
            HashlibAlgorithm.Sha384 => "sha384",
            HashlibAlgorithm.Sha512 => "sha512",
            _ => throw new InvalidOperationException("Unknown hash algorithm."),
        };

        private int DigestSize => _hash.HashLengthInBytes;

        private int BlockSize => _algorithm is HashlibAlgorithm.Sha384 or HashlibAlgorithm.Sha512 ? 128 : 64;
    }

    private static bool TryParseHashAlgorithm(string name, out HashlibAlgorithm algorithm)
    {
        var normalized = name.ToLowerInvariant().Replace("-", string.Empty, StringComparison.Ordinal);
        algorithm = normalized switch
        {
            "md5" => HashlibAlgorithm.Md5,
            "sha1" => HashlibAlgorithm.Sha1,
            "sha256" => HashlibAlgorithm.Sha256,
            "sha384" => HashlibAlgorithm.Sha384,
            "sha512" => HashlibAlgorithm.Sha512,
            _ => default,
        };

        return normalized is
            "md5" or "sha1" or "sha256" or "sha384" or "sha512";
    }
}
