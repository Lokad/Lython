using System.Text.Json;
using static Lokad.Lython.Benchmarks.Comparison.ComparisonVerifyCommand;

namespace Lokad.Lython.Benchmarks.Comparison;

// Short diagnostic feedback, deliberately separate from milestone qualification.
internal static class ComparisonMicroCommand
{
    internal const int CollectionSeconds = 28;
    internal const int ExternalDeadlineSeconds = 45;
    internal const int Rounds = 7;
    internal const double WarmupSeconds = 2;
    internal const double BatchSeconds = .100;
    internal const double StabilityTolerance = .15;
    internal const int StableCalibrationBatches = 3;
    internal const int WarmupBatchLimit = 40;
    internal const int CalibrationBatchLimit = 16;
    internal sealed record Attempt(string Engine, string Phase, int RequestedIterations, WorkerResponse Response);
    internal sealed record Summary(string Engine, double MedianMicroseconds, double IqrFraction);

    public static int Run(string[] arguments)
    {
        var required = new[] { "--catalog", "--dotnet", "--baseline-worker", "--python", "--python-worker", "--out" };
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < arguments.Length; i += 2)
            if (i + 1 == arguments.Length || (!required.Contains(arguments[i]) && arguments[i] is not ("--case" or "--lane"))
                || !options.TryAdd(arguments[i], arguments[i + 1])) return Usage();
        if (required.Any(name => !options.ContainsKey(name))) return Usage();
        if (options.GetValueOrDefault("--lane", "warm") is not ("warm" or "warm-async" or "compile-run" or "compile")) return Usage();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(CollectionSeconds));
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; deadline.Cancel(); };
        Console.CancelKeyPress += cancel;
        try { return RunAsync(options, deadline.Token).GetAwaiter().GetResult(); }
        catch (Exception failure)
        {
            Console.Error.WriteLine("Microbenchmark failed: " + failure.GetType().Name + ": " + failure.Message);
            return 1;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("Usage: --compare micro --catalog <catalog.json> --dotnet <absolute executable> " +
            "--baseline-worker <old benchmark.dll> --python <absolute executable> --python-worker <cpython-worker.py> " +
            "--out <new receipt.json> [--case <id; default loops.integer.large>] [--lane warm|warm-async|compile-run|compile]. " +
            $"Diagnostic only; run in a {ExternalDeadlineSeconds}-second owned service.");
        return 2;
    }

    private static async Task<int> RunAsync(Dictionary<string, string> options, CancellationToken token)
    {
        var catalog = Path.GetFullPath(options["--catalog"]);
        var output = Path.GetFullPath(options["--out"]);
        var oldAdapter = Path.GetFullPath(options["--baseline-worker"]);
        var newAdapter = typeof(ComparisonMicroCommand).Assembly.Location;
        var oldLibrary = Path.Combine(Path.GetDirectoryName(oldAdapter)!, "Lokad.Lython.dll");
        var newLibrary = typeof(LythonEngine).Assembly.Location;
        var pythonWorker = Path.GetFullPath(options["--python-worker"]);
        var dotnet = options["--dotnet"];
        var python = options["--python"];
        var lane = options.GetValueOrDefault("--lane", "warm");
        if (!Path.IsPathFullyQualified(dotnet) || !Path.IsPathFullyQualified(python))
            throw new ArgumentException("Use explicit absolute executable paths.");
        if (File.Exists(output)) throw new IOException("Preserve existing microbenchmark receipts; choose a new output.");
        var inputPaths = new[] { catalog, oldAdapter, newAdapter, oldLibrary, newLibrary, dotnet, python, pythonWorker, typeof(object).Assembly.Location,
            Path.ChangeExtension(oldAdapter, ".deps.json"), Path.ChangeExtension(oldAdapter, ".runtimeconfig.json"),
            Path.ChangeExtension(newAdapter, ".deps.json"), Path.ChangeExtension(newAdapter, ".runtimeconfig.json") };
        var files = CaptureInputs(inputPaths, [oldAdapter, newAdapter]);
        if (files.ContainsKey(output))
            throw new ArgumentException("Receipt must differ from every input.");
        // A worker can target a different runtime outside both worker images.
        BinaryIdentity ReadyFile(string path) => RecordLoadedInput(files, path);
        var manifest = ComparisonManifest.Load(catalog);
        var id = options.GetValueOrDefault("--case", "loops.integer.large");
        if (!manifest.Cases.TryGetValue(id, out var workload)) throw new ArgumentException("Case is absent from the manifest: " + id);
        var attempts = new List<Attempt>();
        var identities = new Dictionary<string, JsonElement>();
        var started = DateTimeOffset.UtcNow;
        var state = "Running";
        string? error = null;
        Summary[] summaries = [];
        void Save() => WriteAtomic(output, new
        {
            schemaVersion = 2, protocolVersion = ComparisonProtocol.Version, performanceQualified = false,
            purpose = "short old/new Lython microbenchmark with CPython context and stability checks; no milestone qualification",
            lane,
            state, started, updated = DateTimeOffset.UtcNow, collectionSeconds = CollectionSeconds,
            requiredExternalHardDeadlineSeconds = ExternalDeadlineSeconds, rounds = Rounds, warmupSeconds = WarmupSeconds, batchSeconds = BatchSeconds,
            stableCalibrationBatches = StableCalibrationBatches, stabilityTolerance = StabilityTolerance,
            warmupBatchLimit = WarmupBatchLimit, calibrationBatchLimit = CalibrationBatchLimit,
            catalogSha256 = manifest.Sha256, workload, files = files.Values, identities, attempts, summaries, error,
        });
        Save();
        try
        {
            var removeOverride = OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") == "0";
            await using var baseline = await ComparisonWorkerClient.StartAsync(new WorkerLaunch(dotnet,
                [oldAdapter, "--compare", "worker", "--catalog", catalog], Environment.CurrentDirectory, removeOverride),
                "Lython", manifest.Sha256, token, fileFixtures: manifest.HasFileFixtures).ConfigureAwait(false);
            identities.Add("baseline", baseline.Identity);
            ValidateLythonFiles(baseline.Identity, files[oldAdapter], files[oldLibrary], ReadyFile);
            await using var candidate = await ComparisonWorkerClient.StartAsync(new WorkerLaunch(dotnet,
                [newAdapter, "--compare", "worker", "--catalog", catalog], Environment.CurrentDirectory, removeOverride),
                "Lython", manifest.Sha256, token, fileFixtures: manifest.HasFileFixtures).ConfigureAwait(false);
            identities.Add("candidate", candidate.Identity);
            ValidateLythonFiles(candidate.Identity, files[newAdapter], files[newLibrary], ReadyFile);
            await using var reference = await ComparisonWorkerClient.StartAsync(new WorkerLaunch(python,
                ["-I", "-S", .. (manifest.HasFileFixtures ? new[] { "-X", "utf8" } : Array.Empty<string>()), pythonWorker, "--catalog", catalog], Environment.CurrentDirectory, removeOverride),
                "CPython", manifest.Sha256, token, fileFixtures: manifest.HasFileFixtures).ConfigureAwait(false);
            identities.Add("CPython", reference.Identity);
            if (reference.Identity.GetProperty("executableSha256").GetString() != files[Path.GetFullPath(python)].Sha256
                || reference.Identity.GetProperty("adapterSha256").GetString() != files[pythonWorker].Sha256
                || !reference.Identity.GetProperty("gcEnabled").GetBoolean()
                || !reference.Identity.GetProperty("gilEnabled").GetBoolean()
                || reference.Identity.GetProperty("freeThreaded").GetBoolean()
                || reference.Identity.GetProperty("debug").GetBoolean())
                throw new InvalidDataException("CPython input identity differs.");
            var clients = new[] { baseline, candidate, reference };
            var exclusion = await SampleAsync(workload, async (engine, operation, count, ct) => operation == "verify"
                ? await clients[engine].VerifyAsync(workload, ct).ConfigureAwait(false)
                : await clients[engine].BatchAsync(workload, lane, count, ct).ConfigureAwait(false), attempts, Save, token,
                compilationOnly: lane == "compile").ConfigureAwait(false);
            foreach (var client in clients) await client.CloseAsync(token).ConfigureAwait(false);
            VerifyInputs(files.Values);
            if (exclusion is null)
            {
                var measured = Summarize(attempts);
                exclusion = MeasuredExclusion(attempts, measured);
                if (exclusion is null) summaries = measured;
            }
            if (exclusion is not null)
            {
                state = "Inconclusive";
                error = exclusion;
                Save();
                Console.WriteLine("Inconclusive microbenchmark: " + error + " Receipt: " + output);
                return 3;
            }
            state = "Completed";
            Save();
            foreach (var row in summaries)
                Console.WriteLine($"{row.Engine}: {row.MedianMicroseconds:F3} us/job, IQR/median {row.IqrFraction:P1}");
            Console.WriteLine("Diagnostic microbenchmark completed; no qualified multiplier or confidence interval. Receipt: " + output);
            return 0;
        }
        catch (Exception failure)
        {
            state = token.IsCancellationRequested ? "Interrupted" : "Failed";
            error = failure.GetType().Name + ": " + failure.Message;
            Save();
            throw;
        }
    }

    internal static Dictionary<string, BinaryIdentity> CaptureInputs(IEnumerable<string> inputs, IReadOnlyList<string> workerAdapters)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var imageDlls = workerAdapters.Select(path => Path.GetDirectoryName(path)!).Distinct(comparer)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.dll", SearchOption.AllDirectories));
        return inputs.Concat(imageDlls).Select(Path.GetFullPath).Distinct(comparer).Order(comparer)
            .ToDictionary(path => path, FileIdentity, comparer);
    }

    internal static void VerifyInputs(IEnumerable<BinaryIdentity> files)
    {
        foreach (var file in files)
            if (FileIdentity(file.Path) != file)
                throw new InvalidDataException("An input changed during the microbenchmark: " + file.Path);
    }

    internal static BinaryIdentity RecordLoadedInput(Dictionary<string, BinaryIdentity> files, string path)
    {
        path = Path.GetFullPath(path);
        if (files.TryGetValue(path, out var identity)) return identity;
        identity = FileIdentity(path);
        files.Add(path, identity);
        return identity;
    }

    internal static readonly string[] Engines = ["baseline", "candidate", "CPython"];

    internal static async Task<string?> SampleAsync(ComparisonWorkload workload,
        Func<int, string, int, CancellationToken, Task<WorkerResponse>> request,
        List<Attempt> attempts, Action save, CancellationToken token, bool compilationOnly = false)
    {
        async Task<double> Record(int engine, string phase, int count)
        {
            token.ThrowIfCancellationRequested();
            var response = await request(engine, phase == "verify" ? "verify" : "batch", count, token).ConfigureAwait(false);
            attempts.Add(new(Engines[engine], phase, count, response));
            save();
            // Compilation batches do not execute the script. Verification still
            // executes it and must match all stdout and output-file goldens.
            var executed = phase == "verify" || !compilationOnly;
            if (response.Status != (phase == "verify" ? "Equivalent" : "Completed")
                || response.CompletedInvocations != count
                || response.ActualOutputSha256 != (executed ? workload.ExpectedOutputSha256 : null)
                || response.SourceSha256 != workload.SourceSha256 || response.FixtureSha256 != workload.FixtureSha256
                || response.ExpectedOutputSha256 != workload.ExpectedOutputSha256 || response.ClockFrequency <= 0
                || response.ActualFilesSha256 != (executed ? workload.ExpectedFilesSha256 : null)
                || (phase == "verify" ? response.ElapsedTicks is not null : response.ElapsedTicks is null or <= 0))
                throw new InvalidDataException("Unsuccessful, incomplete or mismatched microbenchmark response.");
            return response.ElapsedTicks is { } ticks ? (double)ticks / response.ClockFrequency : 0;
        }
        int[] counts = [1, 1, 1];
        var warmed = new double[Engines.Length];
        for (var batch = 0; batch < WarmupBatchLimit; batch++)
        {
            for (var offset = 0; offset < Engines.Length; offset++)
            {
                var engine = RoundEngine(batch, offset);
                if (warmed[engine] >= WarmupSeconds) continue;
                if (batch == 0) await Record(engine, "verify", 2).ConfigureAwait(false);
                var seconds = await Record(engine, "warmup", counts[engine]).ConfigureAwait(false);
                warmed[engine] += seconds;
                counts[engine] = PairedSampler.NextCount(counts[engine], seconds, BatchSeconds, allowClampedWarmup: true);
            }
            if (warmed.All(seconds => seconds >= WarmupSeconds)) break;
        }
        if (warmed.Any(seconds => seconds < WarmupSeconds)) return "Warmup reached its finite batch ceiling.";

        counts[0] = counts[1] = Math.Max(counts[0], counts[1]);
        var calibrated = false;
        for (var batch = 0; batch < CalibrationBatchLimit; batch++)
        {
            // Hold the Lython count equal throughout a round, including after a
            // worker becomes faster. Recalibrate both using the larger estimate.
            var nextLythonCount = counts[0];
            for (var offset = 0; offset < Engines.Length; offset++)
            {
                var engine = RoundEngine(batch, offset);
                var count = counts[engine];
                var seconds = await Record(engine, "calibrate", count).ConfigureAwait(false);
                if (seconds >= BatchSeconds) continue;
                if (count == ComparisonProtocol.MaximumBatchIterations)
                    return Engines[engine] + " reached the batch iteration ceiling below the target duration.";
                var next = PairedSampler.NextCount(count, seconds, BatchSeconds, allowClampedWarmup: true);
                if (engine == 2) counts[engine] = next;
                else nextLythonCount = Math.Max(nextLythonCount, next);
            }
            counts[0] = counts[1] = nextLythonCount;
            calibrated = Enumerable.Range(0, Engines.Length).All(engine => Settled(attempts, engine, counts[engine]));
            if (calibrated) break;
        }
        if (!calibrated) return "Calibration did not stabilize within its finite batch ceiling.";

        for (var round = 0; round < Rounds; round++)
            for (var offset = 0; offset < Engines.Length; offset++)
            {
                var engine = RoundEngine(round, offset);
                await Record(engine, "measure", counts[engine]).ConfigureAwait(false);
            }
        for (var engine = 0; engine < Engines.Length; engine++) await Record(engine, "verify", 2).ConfigureAwait(false);
        return null;
    }

    private static int RoundEngine(int round, int offset)
        => (round + (round % 2 == 0 ? offset : Engines.Length - offset)) % Engines.Length;

    private static bool Settled(IReadOnlyList<Attempt> attempts, int engine, int count)
    {
        var last = attempts.Where(a => a.Phase == "calibrate" && a.Engine == Engines[engine])
            .TakeLast(StableCalibrationBatches).ToArray();
        if (last.Length != StableCalibrationBatches || last.Any(a => a.RequestedIterations != count)) return false;
        var min = last.Min(ElapsedSeconds);
        return min >= BatchSeconds && last.Max(ElapsedSeconds) <= min * (1 + StabilityTolerance);
    }

    internal static string? MeasuredExclusion(IReadOnlyList<Attempt> attempts, Summary[] summaries)
    {
        foreach (var summary in summaries)
        {
            if (summary.IqrFraction > StabilityTolerance) return summary.Engine + " measured batches remained noisy.";
            var seconds = attempts.Where(a => a.Phase == "measure" && a.Engine == summary.Engine)
                .Select(PerInvocationSeconds).ToArray();
            var first = seconds.Take(StableCalibrationBatches).Order().ElementAt(1);
            var last = seconds.TakeLast(StableCalibrationBatches).Order().ElementAt(1);
            if (Math.Max(first, last) > Math.Min(first, last) * (1 + StabilityTolerance))
                return summary.Engine + " measured rates drifted across rounds.";
        }
        return null;
    }

    private static double ElapsedSeconds(Attempt attempt)
        => (double)attempt.Response.ElapsedTicks!.Value / attempt.Response.ClockFrequency;

    private static double PerInvocationSeconds(Attempt attempt)
        => ElapsedSeconds(attempt) / attempt.RequestedIterations;

    internal static Summary[] Summarize(IReadOnlyList<Attempt> attempts)
        => Engines.Select(engine =>
        {
            var rows = attempts.Where(a => a.Engine == engine && a.Phase == "measure").ToArray();
            if (rows.Length != Rounds || rows.Any(a => a.Response.Status != "Completed"
                || a.RequestedIterations <= 0
                || a.Response.CompletedInvocations != a.RequestedIterations || a.Response.ElapsedTicks is null or <= 0
                || a.Response.ClockFrequency <= 0)) throw new InvalidDataException("Incomplete microbenchmark series.");
            var seconds = rows.Select(PerInvocationSeconds).Order().ToArray();
            var median = seconds[3];
            return new Summary(engine, median * 1_000_000, (seconds[4] + seconds[5] - seconds[1] - seconds[2]) / (2 * median));
        }).ToArray();
}
