using System.Numerics;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    private sealed class ShutilModule : PyModule
    {
        public static readonly ShutilModule Instance = new();
        private static readonly ExceptionTypeValue ShutilError = new(ModuleException("shutil", "Error"));
        private static readonly ExceptionTypeValue ShutilSameFileError = new(ModuleException("shutil", "SameFileError"));

        private ShutilModule() : base("shutil")
        {
        }

        public override IReadOnlyList<string> ExportedNames { get; } =
        [
            "Error",
            "SameFileError",
            "copyfile",
            "copy",
            "copy2",
            "move",
            "copyfileobj",
        ];

        public override bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            value = name switch
            {
                "Error" => ShutilError,
                "SameFileError" => ShutilSameFileError,
                "copyfile" => BuiltinCallable.Create(LythonKnownCallableSignatures.Shutil.CopyFile, ShutilCopyFile, ShutilCopyFileAsync),
                "copy" => BuiltinCallable.Create(LythonKnownCallableSignatures.Shutil.Copy, ShutilCopy, ShutilCopyAsync),
                "copy2" => BuiltinCallable.Create(LythonKnownCallableSignatures.Shutil.Copy2, ShutilCopy2),
                "move" => BuiltinCallable.Create(LythonKnownCallableSignatures.Shutil.Move, ShutilMove, ShutilMoveAsync),
                "copyfileobj" => BuiltinCallable.Create(LythonKnownCallableSignatures.Shutil.CopyFileObj, ShutilCopyFileObj, ShutilCopyFileObjAsync),
                _ => MissingMemberValue.Instance,
            };

            return !ReferenceEquals(value, MissingMemberValue.Instance);
        }
    }

    private static object ShutilCopyFile(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => ShutilCopyCoreAsync(arguments, false, span, context, false).GetAwaiter().GetResult();
    private static ValueTask<object> ShutilCopyFileAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => ShutilCopyCoreAsync(arguments, false, span, context, true);
    private static object ShutilCopy(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => ShutilCopyCoreAsync(arguments, true, span, context, false).GetAwaiter().GetResult();
    private static ValueTask<object> ShutilCopyAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => ShutilCopyCoreAsync(arguments, true, span, context, true);

    private static async ValueTask<object> ShutilCopyCoreAsync(object[] arguments, bool destinationMayBeDirectory,
        LythonSourceSpan span, ExecutionContext context, bool asynchronous)
    {
        var owner = destinationMayBeDirectory ? "shutil.copy" : "shutil.copyfile";
        if (!ParseFollowSymlinks(arguments, 2, owner, span))
            throw new LythonRuntimeException("NotImplementedError", $"{owner}(..., follow_symlinks=False) is not supported because Lython's host path model does not expose symlinks.", span);
        using var scratch = context.MemoryGovernor.ReserveTemporary(256L, span);
        var source = asynchronous ? await GetPathAsync(arguments[0], owner, span, context, scratch).ConfigureAwait(false)
            : GetPath(arguments[0], owner, span, context, scratch);
        var destination = asynchronous ? await GetPathAsync(arguments[1], owner, span, context, scratch).ConfigureAwait(false)
            : GetPath(arguments[1], owner, span, context, scratch);
        var sourceStat = RequireExistingPath(asynchronous ? await HostStatAsync(source, context, span).ConfigureAwait(false)
            : HostStat(source, context, span), span);
        if (!sourceStat.IsFile) throw new LythonRuntimeException("IsADirectoryError", $"{owner}() source is not a file: {source}", span);
        var destinationStat = asynchronous ? await HostStatAsync(destination, context, span).ConfigureAwait(false) : HostStat(destination, context, span);
        if (!destinationMayBeDirectory && destinationStat.IsDir)
            throw new LythonRuntimeException("IsADirectoryError", $"{owner}() destination is a directory: {destination}", span);
        var resolved = destinationStat.IsDir ? PathOps.Combine(destination, PathOps.BaseName(source)) : destination;
        // A file destination returns its already-funded original object. Only
        // a joined directory result needs new storage before the host effect.
        var result = destinationStat.IsDir ? PyString.FromString(resolved, context.MemoryGovernor, span) : arguments[1];
        context.CheckExecution(span);
        try
        {
            if (asynchronous) await context.HostCopyAsync(source, resolved, span).ConfigureAwait(false);
            else context.HostCopy(source, resolved, span);
        }
        catch (HostOperationException error) when (error.InnerException is LythonHostException { Kind: LythonHostFailureKind.SameFile })
        {
            throw new LythonRuntimeException(ModuleException("shutil", "SameFileError"), error.Message, span, error, null)
            { Attribution = error.Attribution };
        }
        context.CheckExecution(span);
        return result;
    }

    private static object ShutilCopy2(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => throw new LythonRuntimeException("NotImplementedError", "shutil.copy2() is not supported because Lython's host contract cannot preserve file metadata.", span);

    private static object ShutilMove(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => ShutilMoveCoreAsync(arguments, span, context, false).GetAwaiter().GetResult();
    private static ValueTask<object> ShutilMoveAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => ShutilMoveCoreAsync(arguments, span, context, true);

    private static async ValueTask<object> ShutilMoveCoreAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context, bool asynchronous)
    {
        RejectCustomCopyFunction(arguments, "shutil.move", span);
        using var scratch = context.MemoryGovernor.ReserveTemporary(256L, span);
        var source = asynchronous ? await GetPathAsync(arguments[0], "shutil.move", span, context, scratch).ConfigureAwait(false)
            : GetPath(arguments[0], "shutil.move", span, context, scratch);
        var destination = asynchronous ? await GetPathAsync(arguments[1], "shutil.move", span, context, scratch).ConfigureAwait(false)
            : GetPath(arguments[1], "shutil.move", span, context, scratch);
        RequireExistingPath(asynchronous ? await HostStatAsync(source, context, span).ConfigureAwait(false) : HostStat(source, context, span), span);
        var destinationStat = asynchronous ? await HostStatAsync(destination, context, span).ConfigureAwait(false) : HostStat(destination, context, span);
        var directoryDestination = destinationStat.IsDir;
        var resolved = directoryDestination ? PathOps.Combine(destination, PathOps.BaseName(source)) : destination;
        if (directoryDestination)
        {
            var child = asynchronous ? await HostStatAsync(resolved, context, span).ConfigureAwait(false) : HostStat(resolved, context, span);
            if (child.Exists) throw ShutilMoveDestinationExists(resolved, span);
        }
        var result = directoryDestination ? PyString.FromString(resolved, context.MemoryGovernor, span) : arguments[1];
        context.CheckExecution(span);
        if (!directoryDestination)
        {
            if (asynchronous) await context.HostRenameAsync(source, resolved, LythonRenameDestination.AllowFileReplacement, span).ConfigureAwait(false);
            else context.HostRename(source, resolved, LythonRenameDestination.AllowFileReplacement, span);
        }
        else
        {
            try
            {
                if (asynchronous) await context.HostMoveAsync(source, resolved, span).ConfigureAwait(false);
                else context.HostMove(source, resolved, span);
            }
            catch (HostOperationException error) when (error.InnerException is LythonHostException { Kind: LythonHostFailureKind.AlreadyExists })
            {
                // The destination may appear after the stat. The host move is
                // always no-overwrite on this route.
                throw ShutilMoveDestinationExists(resolved, span);
            }
        }
        context.CheckExecution(span);
        return result;
    }

    private static LythonRuntimeException ShutilMoveDestinationExists(string destination, LythonSourceSpan span)
        => new(ModuleException("shutil", "Error"), $"Destination path '{destination}' already exists", span);

    private static object ShutilCopyFileObj(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => ShutilCopyFileObjCoreAsync(arguments, span, context, false).GetAwaiter().GetResult();

    private static ValueTask<object> ShutilCopyFileObjAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => ShutilCopyFileObjCoreAsync(arguments, span, context, true);

    private static async ValueTask<object> ShutilCopyFileObjCoreAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context, bool asynchronous)
    {
        object length = arguments.Length > 2 ? arguments[2] : BigInteger.Zero;
        var hasLength = asynchronous ? await IsTruthyAsync(length, context, span).ConfigureAwait(false) : IsTruthy(length, context, span);
        if (!hasLength) length = new BigInteger(64 * 1024);
        var read = asynchronous ? await PyTextStream.ResolveMemberAsync(arguments[0], "read", span, context).ConfigureAwait(false)
            : PyTextStream.ResolveMember(arguments[0], "read", span, context);
        var write = asynchronous ? await PyTextStream.ResolveMemberAsync(arguments[1], "write", span, context).ConfigureAwait(false)
            : PyTextStream.ResolveMember(arguments[1], "write", span, context);
        // Native binary reads return a fresh value, and the native writer
        // copies it into its own buffer. A protocol callback can keep an alias.
        var ownsChunks = arguments[0] is ExecutionContext.BinaryFileHandle
            && arguments[1] is ExecutionContext.BinaryFileHandle;
        while (true)
        {
            context.CheckExecution(span);
            var chunk = asynchronous ? await CallableInvocation.InvokeUnaryAsync(read, length, span, context).ConfigureAwait(false)
                : CallableInvocation.InvokeUnary(read, length, span, context);
            try
            {
                var nonempty = asynchronous ? await IsTruthyAsync(chunk, context, span).ConfigureAwait(false) : IsTruthy(chunk, context, span);
                context.CheckExecution(span);
                if (!nonempty) return PyNone.Instance;
                if (asynchronous) await CallableInvocation.InvokeUnaryAsync(write, chunk, span, context).ConfigureAwait(false);
                else CallableInvocation.InvokeUnary(write, chunk, span, context);
            }
            finally
            {
                if (ownsChunks && chunk is PyBytes bytes && bytes.OwnerMemoryGovernor is { } governor)
                    governor.Release(bytes.CommittedStorageBytes);
            }
        }
    }

    private static bool ParseFollowSymlinks(object[] arguments, int index, string owner, LythonSourceSpan span)
    {
        if (arguments.Length <= index)
        {
            return true;
        }

        return arguments[index] switch
        {
            bool value => value,
            _ => throw new LythonRuntimeException("TypeError", $"{owner}(..., follow_symlinks=...) expects a bool.", span),
        };
    }

    private static void RejectCustomCopyFunction(object[] arguments, string owner, LythonSourceSpan span)
    {
        if (arguments.Length > 2)
        {
            throw new LythonRuntimeException("NotImplementedError", $"{owner}(..., copy_function=...) is not supported by Lython.", span);
        }
    }
}
