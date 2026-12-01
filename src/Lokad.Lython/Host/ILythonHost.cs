namespace Lokad.Lython;

/// <summary>Specifies the destination policy for a contained rename.</summary>
public enum LythonRenameDestination
{
    /// <summary>Use the host's default rename behavior for an existing destination.</summary>
    HostDefault,
    /// <summary>Permit replacing an existing regular-file destination.</summary>
    AllowFileReplacement,
}

/// <summary>
/// Defines every ambient capability visible to a Lython execution.
/// </summary>
/// <remarks>
/// All filesystem operations receive an original path and explicit contained Cwd
/// through LythonPathRequest. Resolve actual intermediate entries before applying
/// dot segments, and preserve empty paths and trailing slashes. Lexical collapse
/// can change which entry an operation addresses. Paths exclude backslashes, NUL
/// characters and Windows drive prefixes. Map them beneath the contained root,
/// honor cancellation, avoid ambient process-wide state and report unsupported
/// operations explicitly.
/// Callbacks may run on reused runtime threads or async continuation threads;
/// implementations must not depend on thread identity or thread-local state
/// surviving between executions.
/// Operations may report <see cref="LythonHostException"/> with safe contained
/// diagnostic text and a Python-shaped failure category. A reported memory
/// admission refusal terminates the command after cleanup; cancellation uses
/// OperationCanceledException. Unknown CLR failures retain redacted diagnostics.
/// </remarks>
public interface ILythonHost
{
    /// <summary>Gets the absolute working directory used to resolve relative Lython paths.</summary>
    string Cwd { get; }

    /// <summary>Gets the host-mediated local wall-clock reading.</summary>
    DateTimeOffset LocalNow { get; }

    /// <summary>Gets the host-mediated UTC wall-clock reading.</summary>
    DateTimeOffset UtcNow { get; }

    /// <summary>Atomically opens one owned byte-file identity in the contained namespace.</summary>
    /// <remarks>Preserve request path intent until host resolution. Reserve acquisition
    /// scratch before allocation or create/truncate effects, using the borrowed allowance.
    /// Persistent host storage needs a host-owned lifetime. On failure the host retires
    /// unpublished resources. No whole-file or path-reopening fallback is provided.</remarks>
    ValueTask<ILythonByteFile> OpenFileAsync(LythonPathRequest path, LythonFileOpenOptions options,
        ILythonMemoryBudget memoryBudget, CancellationToken cancellationToken)
        => throw new LythonHostCapabilityUnavailableException("owned byte-file I/O");

    /// <summary>Determines whether a file-system entry exists at the contained path.</summary>
    /// <remarks>Missing paths and non-directory intermediate components return false.
    /// Other errors, cancellation and admission refusal propagate.</remarks>
    ValueTask<bool> ExistsAsync(LythonPathRequest path, CancellationToken cancellationToken);

    /// <summary>Lists direct child names without recursively traversing the contained directory.</summary>
    ValueTask<IReadOnlyList<string>> ListDirAsync(LythonPathRequest path, CancellationToken cancellationToken);

    /// <summary>Creates one contained directory and fails if its parent is unavailable.</summary>
    ValueTask MkDirAsync(LythonPathRequest path, CancellationToken cancellationToken);

    /// <summary>Removes one contained file or empty directory.</summary>
    ValueTask RemoveAsync(LythonPathRequest path, CancellationToken cancellationToken);

    /// <summary>Removes a regular file, never a directory.</summary>
    /// <remarks>The host must enforce the kind at mutation time. A missing entry
    /// succeeds only when missingOk is true. No stat/remove fallback is provided.</remarks>
    ValueTask RemoveFileAsync(LythonPathRequest path, bool missingOk, CancellationToken cancellationToken)
        => throw new LythonHostCapabilityUnavailableException("file removal");

    /// <summary>Removes an empty directory, never a regular file.</summary>
    /// <remarks>The host must enforce the kind at mutation time.</remarks>
    ValueTask RemoveDirectoryAsync(LythonPathRequest path, CancellationToken cancellationToken)
        => throw new LythonHostCapabilityUnavailableException("directory removal");

    /// <summary>Replaces a contained destination with the source as one host operation.</summary>
    /// <remarks>Self-replacement of an existing entry succeeds without removing it.
    /// Missing sources, incompatible kinds and rejected operations must preserve
    /// the destination. Hosts must implement their storage's replacement semantics;
    /// Lython never emulates replacement by deleting the old destination first.</remarks>
    ValueTask ReplaceAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken cancellationToken)
        => throw new LythonHostCapabilityUnavailableException("path replacement");

    /// <summary>Changes one contained name as a single host operation.</summary>
    /// <remarks>Python os.rename and Path.rename use the host's default collision
    /// policy. A direct shutil.move destination permits regular-file replacement.
    /// A valid existing entry renamed to itself succeeds without mutation. The host
    /// resolves actual paths and aliases and enforces kind, collision and permission
    /// checks before changing either entry. Unsupported cross-device operations may
    /// fail. The default retains the host's existing non-overwriting MoveAsync behavior.</remarks>
    ValueTask RenameAsync(LythonPathRequest source, LythonPathRequest destination,
        LythonRenameDestination destinationPolicy, CancellationToken cancellationToken)
        => MoveAsync(source, destination, cancellationToken);

    /// <summary>Copies one contained file, overwriting a regular-file destination.</summary>
    /// <remarks>Validate both actual paths and kinds, reject aliases to the same file,
    /// and admit replacement storage before effects. Report alias rejection as
    /// <see cref="LythonHostFailureKind.SameFile"/>. Refusal or rejected source must
    /// preserve existing destination content. Do not emulate this by deleting first.</remarks>
    ValueTask CopyAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken cancellationToken);

    /// <summary>Moves one contained file without overwriting an existing destination.</summary>
    /// <remarks>Report an existing destination as <see cref="LythonHostFailureKind.AlreadyExists"/> so Lython can
    /// expose the collision to a caller moving into a directory.</remarks>
    ValueTask MoveAsync(LythonPathRequest source, LythonPathRequest destination, CancellationToken cancellationToken);

    /// <summary>Returns precise metadata for a contained path, including missing paths.</summary>
    /// <remarks>Preserve request intent through resolution. Report non-directory
    /// intermediate components with a structured NotDirectory failure, not metadata
    /// for a lexically collapsed target.</remarks>
    ValueTask<LythonPathStat> StatAsync(LythonPathRequest path, CancellationToken cancellationToken);

    /// <summary>Gets optional host-mediated standard input.</summary>
    ILythonTextInput? StandardInput => null;

    /// <summary>Gets optional host-mediated standard output.</summary>
    ILythonTextOutput? StandardOutput => null;

    /// <summary>Gets optional host-mediated standard error.</summary>
    ILythonTextOutput? StandardError => null;

    /// <summary>Gets the optional contained subprocess capability.</summary>
    ILythonSubprocessRunner? SubprocessRunner => null;

    /// <summary>Gets the optional monotonic-clock and delay capability.</summary>
    ILythonTiming? Timing => null;

}
