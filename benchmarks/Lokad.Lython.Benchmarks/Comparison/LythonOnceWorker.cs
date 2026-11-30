using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Lokad.Lython.Benchmarks.Comparison;

internal static class LythonOnceWorker
{
    public static async Task RunAsync(ComparisonManifest manifest, Stream output, CancellationToken cancellationToken = default,
        ILythonHost? host = null)
    {
        if (manifest.Cases.Count != 1) throw new InvalidDataException("A fresh-process payload must contain exactly one case.");
        var workload = manifest.Cases.Values.Single();
        var files = workload.Files is { } fixture ? new ComparisonFileHost(fixture, Environment.CurrentDirectory) : null;
        var executionHost = host ?? (ILythonHost?)files ?? new ComparisonHost();
        files?.Reset();
        var started = Stopwatch.GetTimestamp();
        var (status, actual, reason, outputs) = Execute(workload, executionHost, files);
        long? firstCallElapsedTicks = status == "Equivalent" ? Stopwatch.GetTimestamp() - started : null;
        await ComparisonProtocol.WriteAsync(output, new
        {
            identity = LythonComparisonWorker.CreateIdentity(manifest, includeFileDigests: false),
            firstCallElapsedTicks,
            response = new WorkerResponse(ComparisonProtocol.Version, 1, workload.Id, status, status == "Equivalent" ? 1 : 0, null,
                Stopwatch.Frequency, workload.SourceSha256, workload.FixtureSha256, workload.ExpectedOutputSha256,
                actual is null ? null : ComparisonProtocol.Digest(actual), reason,
                outputs is null ? null : ComparisonFileFixture.Digest(outputs)),
        }, cancellationToken).ConfigureAwait(false);
    }

    // Keep first-use compilation of this entry point on the timed side.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (string Status, string? Actual, string? Reason, IReadOnlyDictionary<string, byte[]>? Outputs) Execute(
        ComparisonWorkload workload, ILythonHost host, ComparisonFileHost? files)
    {
        using var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(workload.Source);
        if (!script.IsValid)
            return ("Unsupported", null, string.Join(" | ", script.Diagnostics.Select(d => d.Message)), null);

        using var result = script.Run(host);
        var actual = result.StandardOutput;
        if (!result.Success)
        {
            var status = result.DeniedReservationBytes > 0 || result.Failure?.ExceptionType == "MemoryError" ? "BudgetDenied" : "Failure";
            return (status, actual, result.Failure?.Message ?? "Lython execution failed.", null);
        }
        if (result.ExitCode is not null || result.ReturnValue is not null || result.StandardError.Length != 0
            || !string.Equals(actual, workload.ExpectedOutput, StringComparison.Ordinal))
            return ("Mismatch", actual, "Complete public result differs from the independent golden.", null);

        try
        {
            return ("Equivalent", actual, null, files?.ReadOutputs());
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            return ("Mismatch", actual, error.Message, null);
        }
    }
}
