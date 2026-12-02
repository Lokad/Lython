using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;

namespace Lokad.Lython.Tests.Harness;

// Test-only consolidated subprocess runner (T01): both output streams drain
// concurrently under a single deadline, so a child that fills the pipe nobody
// reads cannot deadlock the test host. Launch failure, timeout and crash stay
// distinguishable: a missing executable throws InvalidOperationException, an
// expired deadline throws TimeoutException (after killing the owned child
// process tree), and any other completion returns its exit code with both
// captured streams for the caller to assert on.
internal static class SubprocessProbeRunner
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);

    public static string TargetFramework { get; } = "net" + new FrameworkName(
        typeof(SubprocessProbeRunner).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()!.FrameworkName)
        .Version.ToString(2);

    public static string WorkerFixturePath()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Lokad.Lython.WorkerFixture.dll");
        if (!File.Exists(path))
            throw new FileNotFoundException("Expected the worker fixture built with this test assembly.", path);
        return path;
    }

    public sealed record RunResult(int ExitCode, string StandardOutput, string StandardError);

    public static (RunResult Result, string Version) RunIsolatedCpython(string source)
    {
        var (python, version) = ResolveCpython();
        return (Run(python, ["-I", "-S", "-X", "utf8", "-c", source]), version);
    }

    public static (string Python, string Version) ResolveCpython()
    {
        var configured = Environment.GetEnvironmentVariable("LYTHON_DIFFTEST_PYTHON");
        string[] candidates = configured is null ? ["python", "python3"] : [configured];
        foreach (var candidate in candidates)
        {
            try
            {
                var run = Run(candidate, ["--version"], timeout: TimeSpan.FromSeconds(15));
                if (run.ExitCode == 0)
                    return (candidate, (run.StandardOutput + run.StandardError).Trim());
            }
            catch (Exception exception) when (exception is InvalidOperationException or TimeoutException)
            {
                // Try the next candidate.
            }
        }

        throw new InvalidOperationException(
            $"A CPython executable is required (tried '{string.Join("', '", candidates)}'). " +
            "Set LYTHON_DIFFTEST_PYTHON to its path.");
    }

    public static RunResult Run(
        string executable,
        IEnumerable<string> arguments,
        string? standardInput = null,
        TimeSpan? timeout = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = standardInput is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        if (standardInput is not null)
        {
            // The encoding property requires a redirected pipe.
            startInfo.StandardInputEncoding = new UTF8Encoding(false);
        }
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        if (environment is not null)
            foreach (var (name, value) in environment) startInfo.Environment[name] = value;

        Process process;
        try
        {
            process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Could not start '{executable}'.");
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException($"Could not start '{executable}': {exception.Message}", exception);
        }

        using (process)
        {
            // Start both drains and construct the deadline BEFORE delivering
            // stdin: a child that never reads a pipe-sized input must trip the
            // deadline instead of wedging a synchronous write issued first,
            // and a child that writes heavily before reading must find a
            // reader already draining. Write/close/wait/drain share the one
            // bounded operation below; expiry reaps the owned child tree.
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            var budget = timeout ?? DefaultTimeout;
            var deadline = DateTime.UtcNow + budget;
            var stdinTask = standardInput is not null
                ? WriteAndCloseStandardInputAsync(process, standardInput)
                : null;

            if (!process.WaitForExit(RemainingMs(deadline)))
            {
                // Failure-only evidence distinguishes an occupied CPU from a
                // stalled/unscheduled child without changing its deadline.
                string cpuSeconds = "unavailable";
                try { cpuSeconds = process.TotalProcessorTime.TotalSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
                KillProcessTree(process);
                throw new TimeoutException(
                    $"'{executable} {string.Join(" ", arguments)}' did not complete within {budget.TotalSeconds} seconds. Child CPU seconds: {cpuSeconds}.");
            }

            Task[] drainTasks = stdinTask is null
                ? [stdoutTask, stderrTask]
                : [stdoutTask, stderrTask, stdinTask];
            if (!Task.WaitAll(drainTasks, RemainingMs(deadline)))
            {
                KillProcessTree(process);
                throw new TimeoutException(
                    $"'{executable} {string.Join(" ", arguments)}' output drain did not complete within {budget.TotalSeconds} seconds.");
            }

            process.WaitForExit();
            return new RunResult(process.ExitCode, stdoutTask.Result, stderrTask.Result);
        }
    }

    // Both the framework and build configuration must match the test assembly.
    public static string FindProbeDll()
    {
        var configuration = typeof(SubprocessProbeRunner).Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Release";
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(
                directory.FullName, "tools", "LythonProbe", "bin", configuration, TargetFramework, "LythonProbe.dll");
            if (File.Exists(candidate))
                return candidate;
        }

        throw new InvalidOperationException(
            $"LythonProbe.dll was not found for {configuration} {TargetFramework}. " +
            $"Run `dotnet build tools/LythonProbe/LythonProbe.csproj -c {configuration} -f {TargetFramework}`.");
    }

    // Asynchronous stdin delivery under the caller's deadline. A child may
    // exit (or be reaped on timeout) without consuming all input, so a broken
    // pipe surfaces here as a quiet completion: the exit code and captured
    // streams carry the outcome instead. The task never faults, keeping the
    // bounded drain wait above a pure completion wait.
    private static async Task WriteAndCloseStandardInputAsync(Process process, string standardInput)
    {
        try
        {
            await process.StandardInput.WriteAsync(standardInput).ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or OperationCanceledException)
        {
        }
        finally
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException)
            {
            }
        }
    }

    private static int RemainingMs(DateTime deadline)
        => (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);

    private static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
        }

        process.WaitForExit(5000);
    }
}
