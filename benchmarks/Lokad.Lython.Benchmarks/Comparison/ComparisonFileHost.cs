namespace Lokad.Lython.Benchmarks.Comparison;

internal sealed class ComparisonFileHost : ILythonHost, ILythonSynchronousHostCapability
{
    private const FileAttributes MissingAttributes = (FileAttributes)(-1);
    private readonly string _root;
    public ComparisonFileFixture Fixture { get; }
    public ComparisonFileHost(ComparisonFileFixture fixture, string ownedDirectory)
    {
        OwnedWorkerProcess.ValidateFixtureDirectory(ownedDirectory);
        _root = Path.Combine(Path.GetFullPath(ownedDirectory), "job");
        Fixture = fixture;
    }
    public string Cwd => "/";
    public DateTimeOffset LocalNow => new(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);
    public DateTimeOffset UtcNow => LocalNow;
    public bool CompletesSynchronously => true;

    // Command-v2 resets every invocation but excludes staging from both clocks.
    public void Reset()
    {
        var owner = Path.GetDirectoryName(_root)!;
        OwnedWorkerProcess.ValidateFixtureDirectory(owner);
        if (Path.GetFullPath(_root) != Path.Combine(owner, "job")) throw new InvalidDataException("Fixture root changed.");
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        Directory.CreateDirectory(_root);
        foreach (var input in Fixture.Inputs)
        {
            var path = FixturePath("/" + input.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, input.Value);
        }
    }

    public IReadOnlyDictionary<string, byte[]> ReadOutputs()
    {
        var actual = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(_root, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!Fixture.Inputs.ContainsKey(relative) && !Fixture.Outputs.ContainsKey(relative))
                throw new InvalidDataException("Unexpected published file: " + relative);
        }
        foreach (var output in Fixture.Outputs)
        {
            var path = FixturePath("/" + output.Key);
            if (!File.Exists(path) || new FileInfo(path).Length != output.Value.Length)
                throw new InvalidDataException("Missing or wrong-length output file: " + output.Key);
            var payload = File.ReadAllBytes(path);
            if (!payload.AsSpan().SequenceEqual(output.Value))
                throw new InvalidDataException("Output bytes differ: " + output.Key);
            actual.Add(output.Key, payload);
        }
        return actual;
    }

    private (FileInfo Entry, FileAttributes Attributes) Resolve(
        LythonPathRequest request, CancellationToken token, bool creatingDirectory = false)
    {
        if (request.Path.Length == 0) throw new LythonHostException(LythonHostFailureKind.NotFound, "Empty path");
        var path = request.Path.StartsWith('/') ? request.Path : request.Cwd.TrimEnd('/') + "/" + request.Path;
        if (!path.StartsWith('/') || path.Contains('\\') || path.Contains('\0'))
            throw new LythonHostException(LythonHostFailureKind.PermissionDenied, "Invalid contained path");
        var current = _root;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            var parent = ReadAttributes(new FileInfo(current));
            if (parent == MissingAttributes || (parent & FileAttributes.Directory) == 0)
                throw new LythonHostException(parent == MissingAttributes
                    ? LythonHostFailureKind.NotFound : LythonHostFailureKind.NotDirectory, "Invalid intermediate directory");
            RejectReparsePoint(parent);
            if (part == ".") continue;
            if (part == "..") { if (current != _root) current = Path.GetDirectoryName(current)!; }
            else
            {
                ComparisonFileFixture.ValidatePath(part);
                current = Path.Combine(current, part);
            }
        }
        var entry = new FileInfo(current);
        var attributes = ReadAttributes(entry);
        if (request.Path.EndsWith('/') &&
            (attributes == MissingAttributes ? !creatingDirectory : (attributes & FileAttributes.Directory) == 0))
            throw new LythonHostException(attributes == MissingAttributes
                ? LythonHostFailureKind.NotFound : LythonHostFailureKind.NotDirectory, "Not a directory");
        RejectReparsePoint(attributes);
        return (entry, attributes);
    }

    private static FileAttributes ReadAttributes(FileInfo entry)
    {
        try { return entry.Attributes; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Preserve the existence checks' treatment of unavailable metadata
            // when a path cannot be observed. Native file operations still
            // report their own failure when attempting to use the final path.
            if (File.Exists(entry.FullName) || Directory.Exists(entry.FullName)) throw;
            return MissingAttributes;
        }
    }

    private static void RejectReparsePoint(FileAttributes attributes)
    {
        if (attributes != MissingAttributes && (attributes & FileAttributes.ReparsePoint) != 0)
            throw new LythonHostCapabilityUnavailableException("fixture symlinks");
    }

    private string FixturePath(string path)
    {
        if (path == "/") return _root;
        if (!path.StartsWith('/')) throw new InvalidDataException("Expected contained absolute path.");
        ComparisonFileFixture.ValidatePath(path[1..]);
        var result = Path.GetFullPath(Path.Combine(_root, path[1..].Replace('/', Path.DirectorySeparatorChar)));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!result.StartsWith(_root + Path.DirectorySeparatorChar, comparison)) throw new InvalidDataException("Path escaped fixture root.");
        return result;
    }
    public ValueTask<ILythonByteFile> OpenFileAsync(LythonPathRequest request, LythonFileOpenOptions options,
        ILythonMemoryBudget budget, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var owner = budget.CreateScope();
        FileStream? stream = null;
        try
        {
            var estimate = checked(1024L + 64L * (request.Path.Length + request.Cwd.Length + _root.Length));
            if (!owner.TryReserve(estimate, out _))
                throw new LythonHostException(LythonHostFailureKind.MemoryAdmission, "file acquisition refused", requestedBytes: estimate);
            var access = options.Access switch
            {
                LythonFileAccess.Read => FileAccess.Read,
                LythonFileAccess.Write => FileAccess.Write,
                _ => FileAccess.ReadWrite,
            };
            var mode = options.Exclusive ? FileMode.CreateNew
                : options.Truncate ? (options.Create ? FileMode.Create : FileMode.Truncate)
                : options.Create ? FileMode.OpenOrCreate : FileMode.Open;
            stream = new FileStream(Resolve(request, token).Entry.FullName, mode, access, FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 1, FileOptions.SequentialScan);
            if (options.Append) stream.Seek(0, SeekOrigin.End);
            return ValueTask.FromResult<ILythonByteFile>(options.Access == LythonFileAccess.Read
                ? new PositionalByteFile(stream, owner) : new ByteFile(stream, owner, options.Append));
        }
        catch
        {
            try { stream?.Dispose(); }
            finally { owner.Dispose(); }
            throw;
        }
    }

    private class ByteFile(FileStream stream, ILythonMemoryScope owner, bool append)
        : ILythonByteFile, ILythonSynchronousHostCapability
    {
        private bool _closed;
        public bool CompletesSynchronously => true;
        public long Position => stream.Position;
        public long? LengthHint => stream.Length;
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(stream.Read(buffer.Span));
        }
        public ValueTask<LythonFileWriteResult> WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                // This trusted benchmark host serializes fixture access.
                if (append) stream.Seek(0, SeekOrigin.End);
                stream.Write(buffer.Span);
                return ValueTask.FromResult(new LythonFileWriteResult(buffer.Length));
            }
            catch (IOException error)
            {
                return ValueTask.FromResult(new LythonFileWriteResult(null,
                    new LythonHostException(LythonHostFailureKind.Transport, "file write failed", error)));
            }
        }
        public ValueTask RewindAndTruncateAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(_closed, this);
            stream.SetLength(0);
            stream.Position = 0;
            return ValueTask.CompletedTask;
        }
        public ValueTask FlushAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); stream.Flush(); return ValueTask.CompletedTask;
        }
        public ValueTask DisposeAsync()
        {
            if (_closed) return ValueTask.CompletedTask;
            _closed = true;
            try { stream.Dispose(); }
            finally { owner.Dispose(); }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class PositionalByteFile : ByteFile, ILythonPositionalByteFile
    {
        // Acquire the managed handle before sequential reads can create lookahead.
        // RandomAccess uses this opened identity and never changes its cursor.
        private readonly Microsoft.Win32.SafeHandles.SafeFileHandle _handle;
        private readonly long _readableLength;

        internal PositionalByteFile(FileStream stream, ILythonMemoryScope owner) : base(stream, owner, false)
        {
            _handle = stream.SafeFileHandle;
            _readableLength = stream.Length;
        }

        public ValueTask<long?> GetReadableLengthAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
            return ValueTask.FromResult<long?>(_readableLength);
        }

        public ValueTask<int> ReadAtAsync(long offset, Memory<byte> buffer, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            var count = (int)Math.Min(buffer.Length, Math.Max(0, _readableLength - offset));
            var read = count == 0 ? 0 : RandomAccess.Read(_handle, buffer.Span[..count], offset);
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(read);
        }
    }
    public ValueTask<bool> ExistsAsync(LythonPathRequest path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { return ValueTask.FromResult(Resolve(path, token).Attributes != MissingAttributes); }
        catch (LythonHostException error) when (error.Kind is LythonHostFailureKind.NotFound or LythonHostFailureKind.NotDirectory)
        { return ValueTask.FromResult(false); }
    }
    public ValueTask<IReadOnlyList<string>> ListDirAsync(LythonPathRequest path, CancellationToken token) { token.ThrowIfCancellationRequested(); return ValueTask.FromResult<IReadOnlyList<string>>(Directory.EnumerateFileSystemEntries(Resolve(path, token).Entry.FullName).Select(p => Path.GetFileName(p)).ToArray()); }
    public ValueTask MkDirAsync(LythonPathRequest path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (entry, attributes) = Resolve(path, token, creatingDirectory: true);
        if (attributes != MissingAttributes) throw new LythonHostException(LythonHostFailureKind.AlreadyExists, "Path already exists");
        Directory.CreateDirectory(entry.FullName); return ValueTask.CompletedTask;
    }
    public ValueTask RemoveAsync(LythonPathRequest path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (entry, attributes) = Resolve(path, token);
        if (attributes != MissingAttributes && (attributes & FileAttributes.Directory) != 0)
            Directory.Delete(entry.FullName);
        else File.Delete(entry.FullName);
        return ValueTask.CompletedTask;
    }
    public ValueTask RemoveFileAsync(LythonPathRequest path, bool missingOk, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (entry, attributes) = Resolve(path, token);
        if (!missingOk && attributes == MissingAttributes) throw new FileNotFoundException(entry.FullName);
        File.Delete(entry.FullName); return ValueTask.CompletedTask;
    }
    public ValueTask RemoveDirectoryAsync(LythonPathRequest path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); Directory.Delete(Resolve(path, token).Entry.FullName); return ValueTask.CompletedTask;
    }
    public ValueTask ReplaceAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken token)
        => MoveFile(source, destination, overwrite: true, samePathSucceeds: true, token);

    public ValueTask RenameAsync(LythonPathRequest source, LythonPathRequest destination,
        LythonRenameDestination destinationPolicy, CancellationToken token)
        => MoveFile(source, destination, !OperatingSystem.IsWindows() || destinationPolicy == LythonRenameDestination.AllowFileReplacement,
            samePathSucceeds: true, token);

    public ValueTask MoveAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken token)
        => MoveFile(source, destination, overwrite: false, samePathSucceeds: false, token);

    private ValueTask MoveFile(LythonPathRequest source, LythonPathRequest destination,
        bool overwrite, bool samePathSucceeds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (from, sourceAttributes) = Resolve(source, token);
        var (to, destinationAttributes) = Resolve(destination, token);
        if (sourceAttributes == MissingAttributes)
            throw new LythonHostException(LythonHostFailureKind.NotFound, "Source file does not exist");
        if ((sourceAttributes & FileAttributes.Directory) != 0)
            throw new LythonHostCapabilityUnavailableException("fixture directory rename");
        if (samePathSucceeds && from.FullName == to.FullName) return ValueTask.CompletedTask;
        if (destinationAttributes != MissingAttributes)
        {
            if ((destinationAttributes & FileAttributes.Directory) != 0)
                throw new LythonHostException(LythonHostFailureKind.IsDirectory, "Destination is a directory");
            if (!overwrite && (!samePathSucceeds || !string.Equals(from.FullName, to.FullName, StringComparison.OrdinalIgnoreCase)))
                throw new LythonHostException(LythonHostFailureKind.AlreadyExists, "Destination file already exists");
        }
        File.Move(from.FullName, to.FullName, overwrite);
        return ValueTask.CompletedTask;
    }
    public ValueTask CopyAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (from, sourceAttributes) = Resolve(source, token);
        var (to, destinationAttributes) = Resolve(destination, token);
        if (sourceAttributes == MissingAttributes)
            throw new LythonHostException(LythonHostFailureKind.NotFound, "Source file does not exist");
        if ((sourceAttributes & FileAttributes.Directory) != 0 ||
            (destinationAttributes != MissingAttributes && (destinationAttributes & FileAttributes.Directory) != 0))
            throw new LythonHostException(LythonHostFailureKind.IsDirectory, "Copy expects regular files");
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(from.FullName, to.FullName, comparison))
            throw new LythonHostException(LythonHostFailureKind.SameFile, "Source and destination are the same file");
        File.Copy(from.FullName, to.FullName, overwrite: true);
        return ValueTask.CompletedTask;
    }
    public ValueTask<LythonPathStat> StatAsync(LythonPathRequest path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var (entry, attributes) = Resolve(path, token);
            return ValueTask.FromResult(attributes == MissingAttributes ? new LythonPathStat(LythonPathKind.Missing, 0, null)
                : (attributes & FileAttributes.Directory) != 0 ? new LythonPathStat(LythonPathKind.Directory, 0, null)
                : new LythonPathStat(LythonPathKind.File, entry.Length, null));
        }
        catch (LythonHostException error) when (error.Kind == LythonHostFailureKind.NotFound)
        { return ValueTask.FromResult(new LythonPathStat(LythonPathKind.Missing, 0, null)); }
    }
}
