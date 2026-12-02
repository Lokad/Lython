using System.Threading;
using System.Threading.Tasks;
using Lokad.Lython.Frontend;
using Lokad.Lython.Runtime;

namespace Lokad.Lython;

/// <summary>Compiles and executes Python source using Lython's host-mediated runtime.</summary>
public sealed class LythonEngine
{
    private readonly ILythonRegexProvider? _regexProvider;

    /// <summary>Creates an engine using a borrowed Python regex provider, when supplied.</summary>
    /// <remarks>The provider must outlive scripts and executions. No implicit regex dialect is installed.</remarks>
    public LythonEngine(ILythonRegexProvider? regexProvider) => _regexProvider = regexProvider;

    /// <summary>Creates an engine without an implicit regex provider.</summary>
    public LythonEngine() : this(null) { }

    /// <summary>The maximum delimiter nesting accepted by the contained frontend.</summary>
    public const int MaxSyntaxNesting = 512;

    /// <summary>The maximum number of recursively nested unary operators accepted by the contained frontend.</summary>
    public const int MaxUnaryOperatorNesting = 256;

    /// <summary>Compiles source and returns both the reusable script and all frontend diagnostics.</summary>
    public LythonCompiledScript Compile(string source)
        => Compile(source, null);

    /// <summary>
    /// Compiles under a borrowed budget. The script owns its estimate until
    /// disposed, including its bounded host-diagnostic cache. Refused admission
    /// returns an invalid script with a compilation diagnostic.
    /// </summary>
    public LythonCompiledScript Compile(string source, ILythonMemoryBudget? memoryBudget)
        => Compile(source, memoryBudget, default);

    /// <summary>Compiles cooperatively using the current token. Cancellation returns an invalid script whose run reports cancellation.</summary>
    public LythonCompiledScript Compile(string source, ILythonMemoryBudget? memoryBudget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var owner = (memoryBudget ?? new LythonMemoryBudget()).CreateScope();
        CompiledRegexPrograms? regexPrograms = null;
        // Rough AST/lowered-code capacity plus the four-entry diagnostic cache.
        // Borrowed source is not copied; this deliberately overestimates.
        var estimate = RuntimeMemoryEstimates.EstimateCompilationBytes(source.Length);
        try
        {
            if (cancellationToken.IsCancellationRequested) return Cancelled();
            if (!owner.TryReserve(estimate, out _))
                return Denied(new(LythonFailureReason.SharedMemoryAllowance, Requested: estimate));
            var governor = new MemoryGovernor(owner);
            if (_regexProvider is not null)
                regexPrograms = new(governor);
            var compiled = CompileCore(source, governor, _regexProvider, cancellationToken, regexPrograms);
            if (regexPrograms is not null && (!compiled.IsValid || !regexPrograms.HasPrograms))
            {
                regexPrograms.Dispose();
                regexPrograms = null;
            }
            return compiled.OwnMemoryScope(owner, memoryBudget, regexPrograms);
        }
        catch (LythonRuntimeException error) when (error.Attribution?.Reason == LythonFailureReason.SharedMemoryAllowance)
        {
            regexPrograms?.Dispose();
            return Denied(error.Attribution, error.Span, error.Message);
        }
        catch (LythonRuntimeException error) when (error.Attribution?.Reason == LythonFailureReason.Cancelled)
        {
            regexPrograms?.Dispose();
            return Cancelled();
        }
        catch { regexPrograms?.Dispose(); owner.Dispose(); throw; }

        LythonCompiledScript Cancelled()
        {
            IReadOnlyList<LythonDiagnostic> diagnostics = [new("LA2011", "Compilation was cancelled.", LythonDiagnosticSeverity.Error, null)];
            return new LythonCompiledScript(source, diagnostics, new(LythonFailureReason.Cancelled))
                .OwnMemoryScope(owner, memoryBudget);
        }

        LythonCompiledScript Denied(LythonFailureAttribution? attribution = null, LythonSourceSpan? span = null,
            string message = "Shared memory budget refused compilation storage.")
        {
            IReadOnlyList<LythonDiagnostic> denied = [new("LA0008",
                message, LythonDiagnosticSeverity.Error, span)];
            return new LythonCompiledScript(source, denied, attribution ?? new(LythonFailureReason.SharedMemoryAllowance))
                .OwnMemoryScope(owner, memoryBudget);
        }

    }

    private static LythonCompiledScript CompileCore(string source, MemoryGovernor governor, ILythonRegexProvider? regexProvider,
        CancellationToken cancellationToken, CompiledRegexPrograms? regexPrograms)
    {
        var frontend = LythonFrontend.Compile(source, governor, regexProvider, cancellationToken, regexPrograms);
        governor.ThrowIfAdmissionFailed();
        PythonTokenization.CheckCancellation(cancellationToken, 0);
        var diagnostics = frontend.Diagnostics;
        var executable = diagnostics.Any(static d => d.Severity == LythonDiagnosticSeverity.Error)
            ? null : ExecutableScript.Compile(frontend.Script.RequireNotNull(), cancellationToken, governor);
        governor.ThrowIfAdmissionFailed();
        PythonTokenization.CheckCancellation(cancellationToken, 0);
        if (executable is null)
        {
            var reason = diagnostics.Any(static d => d.Code == "LA2010")
                ? LythonFailureReason.HostCapabilityUnavailable : LythonFailureReason.Compilation;
            return new LythonCompiledScript(source, diagnostics, new(reason));
        }
        // Only the code object's real lowered consumers survive compilation.
        return new LythonCompiledScript(source, diagnostics, executable, regexProvider,
            regexPrograms is { HasPrograms: true } ? regexPrograms : null);
    }

    /// <summary>Compiles and synchronously runs source with default options.</summary>
    public LythonExecutionResult Run(
        string source,
        ILythonHost host)
        => Run(source, host, new LythonRunOptions());

    /// <summary>Compiles and synchronously runs source with initial globals.</summary>
    public LythonExecutionResult Run(
        string source,
        ILythonHost host,
        IReadOnlyDictionary<string, object?> globals)
        => Run(source, host, new LythonRunOptions { Globals = globals });

    /// <summary>Compiles and synchronously runs source with explicit execution options.</summary>
    public LythonExecutionResult Run(
        string source,
        ILythonHost host,
        LythonRunOptions options)
    {
        LythonExecutionResult? result = null;
        try
        {
            using var compiled = Compile(source, options.MemoryBudget, options.CancellationToken);
            result = compiled.Run(host, options);
            return result;
        }
        catch
        {
            DiscardUnreturnedResult(result);
            throw;
        }
    }

    /// <summary>Compiles and asynchronously runs source with default options.</summary>
    public Task<LythonExecutionResult> RunAsync(
        string source,
        ILythonHost host)
        => RunAsync(source, host, new LythonRunOptions());

    /// <summary>Compiles and asynchronously runs source with an external cancellation token.</summary>
    public Task<LythonExecutionResult> RunAsync(
        string source,
        ILythonHost host,
        CancellationToken cancellationToken)
        => RunAsync(source, host, new LythonRunOptions { CancellationToken = cancellationToken });

    /// <summary>Compiles and asynchronously runs source with initial globals.</summary>
    public Task<LythonExecutionResult> RunAsync(
        string source,
        ILythonHost host,
        IReadOnlyDictionary<string, object?> globals)
        => RunAsync(source, host, new LythonRunOptions { Globals = globals });

    /// <summary>Compiles and asynchronously runs source with initial globals and cancellation.</summary>
    public Task<LythonExecutionResult> RunAsync(
        string source,
        ILythonHost host,
        IReadOnlyDictionary<string, object?> globals,
        CancellationToken cancellationToken)
        => RunAsync(source, host, new LythonRunOptions { Globals = globals, CancellationToken = cancellationToken });

    /// <summary>Compiles and asynchronously runs source with explicit execution options.</summary>
    public async Task<LythonExecutionResult> RunAsync(
        string source,
        ILythonHost host,
        LythonRunOptions options)
    {
        LythonExecutionResult? result = null;
        try
        {
            using var compiled = Compile(source, options.MemoryBudget, options.CancellationToken);
            result = await compiled.RunAsync(host, options).ConfigureAwait(false);
            return result;
        }
        catch
        {
            DiscardUnreturnedResult(result);
            throw;
        }
    }

    /// <summary>Compiles and asynchronously runs source with options and an additional cancellation token.</summary>
    public async Task<LythonExecutionResult> RunAsync(
        string source,
        ILythonHost host,
        LythonRunOptions options,
        CancellationToken cancellationToken)
    {
        var merged = LythonCompiledScript.MergeCancellation(options, cancellationToken, out var linked);
        using (linked)
            return await RunAsync(source, host, merged ?? new LythonRunOptions()).ConfigureAwait(false);
    }

    private static void DiscardUnreturnedResult(LythonExecutionResult? result)
    {
        // Compilation cleanup failed after the run. A second cleanup failure
        // must not replace the host failure that prevented publication.
        try { result?.Dispose(); }
        catch { }
    }
}
