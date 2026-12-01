using System.Text.Json;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

// I01: the probe exposes run options and accounted diagnostics through its
// options and reports, with documented exit codes. The CLI runs out of
// process through the built probe DLL like the other subprocess scenarios.
public sealed class LythonProbeCliTests
{
    private static readonly Lazy<string> ReferencePython = new(() => SubprocessProbeRunner.ResolveCpython().Python);

    private static SubprocessProbeRunner.RunResult RunProbe(params string[] arguments)
        => RunProbeWithInput(null, arguments);

    private static SubprocessProbeRunner.RunResult RunProbeWithInput(string? standardInput, params string[] arguments)
    {
        var probe = SubprocessProbeRunner.FindProbeDll();
        if (arguments.Contains("--compare-python") && !arguments.Contains("--python"))
            arguments = [.. arguments, "--python", ReferencePython.Value];
        return SubprocessProbeRunner.Run("dotnet", [probe, .. arguments], standardInput, TimeSpan.FromMinutes(2));
    }

    private static JsonElement RunProbeJson(params string[] arguments)
    {
        var run = RunProbe([.. arguments, "--json"]);
        return JsonDocument.Parse(run.StandardOutput).RootElement;
    }

    [Fact]
    public void HelpDocumentsOptionsAndExitCodes()
    {
        var run = RunProbe("--help");
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("--max-memory-bytes", run.StandardOutput);
        Assert.Contains("--async", run.StandardOutput);
        Assert.Contains("Exit codes", run.StandardOutput);
    }

    [Fact]
    public void UnknownOptionExitsTwo()
    {
        var run = RunProbe("--bogus");
        Assert.Equal(2, run.ExitCode);
        Assert.NotEmpty(run.StandardError);
    }

    [Fact]
    public void RepeatedCodeOptionRejectsBothSources()
    {
        var run = RunProbe("-c", "print(1)", "--code", "print(2)", "--json");
        Assert.Equal(2, run.ExitCode);
        Assert.Empty(run.StandardOutput);
        Assert.Contains("Only one -c/--code source", run.StandardError);
    }

    [Fact]
    public void BatchRejectsNullSourcesBeforeRunningAnySnippet()
    {
        var run = RunProbeWithInput("""["print(42)",null]""", "--batch-json");
        Assert.Equal(2, run.ExitCode);
        Assert.Empty(run.StandardOutput);
        Assert.Contains("Expected a JSON array of Python source strings.", run.StandardError);
    }

    [Theory]
    [InlineData("banana")]
    [InlineData("0")]
    [InlineData("-5")]
    public void InvalidBudgetExitsTwo(string budget)
    {
        var run = RunProbe("-c", "print(1)", "--max-memory-bytes", budget);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("max-memory-bytes", run.StandardError);
    }

    [Fact]
    public void BudgetDenialReportsDiagnostics()
    {
        var run = RunProbe("-c", "x = [0]*2000000", "--max-memory-bytes", "100000", "--json");
        Assert.Equal(1, run.ExitCode);
        var report = JsonDocument.Parse(run.StandardOutput).RootElement;
        Assert.False(report.GetProperty("Compared").GetBoolean());
        Assert.Equal(100000, report.GetProperty("Options").GetProperty("MaxMemoryBytes").GetInt64());
        Assert.False(report.GetProperty("Options").GetProperty("Async").GetBoolean());
        var lython = report.GetProperty("Lython");
        Assert.False(lython.GetProperty("Success").GetBoolean());
        Assert.Equal("MemoryError", lython.GetProperty("Failure").GetProperty("ExceptionType").GetString());
        Assert.True(lython.GetProperty("PeakExecutionMemoryBytes").GetInt64() > 0);
        Assert.True(lython.GetProperty("DeniedReservationBytes").GetInt64() > 0);
        Assert.Contains("line 1", lython.GetProperty("Failure").GetProperty("Span").GetString());
    }

    [Fact]
    public void AsyncFlagRunsSnippet()
    {
        var report = RunProbeJson("-c", "print(40 + 2)", "--async");
        Assert.True(report.GetProperty("Options").GetProperty("Async").GetBoolean());
        var lython = report.GetProperty("Lython");
        Assert.True(lython.GetProperty("Success").GetBoolean());
        Assert.Contains("42", lython.GetProperty("StandardOutput").GetString());
    }

    [Fact]
    public void PythonComparisonTransportsLiteralUnicodeAsUtf8()
    {
        var report = RunProbeJson("-c", "print('é☃')", "--compare-python");
        Assert.True(report.GetProperty("Matches").GetBoolean(), report.ToString());
        Assert.Equal("é☃\n", report.GetProperty("Lython").GetProperty("StandardOutput").GetString());
    }

    [Theory]
    [InlineData("raise ValueError('same')", 1)]
    [InlineData("1/0", 1)]
    [InlineData("raise SystemExit(3)", 3)]
    [InlineData("raise SystemExit()", 0)]
    public void PythonComparisonPreservesMatchingFailures(string source, int exitCode)
    {
        var run = RunProbe("--json", "--compare-python", "-c", source);
        using var document = JsonDocument.Parse(run.StandardOutput);
        var report = document.RootElement;
        Assert.True(report.GetProperty("Matches").GetBoolean(), report.ToString());
        Assert.Equal(exitCode, report.GetProperty("Lython").GetProperty("ExitCode").GetInt32());
        Assert.False(report.GetProperty("Lython").GetProperty("Success").GetBoolean());
        Assert.Equal(1, run.ExitCode);
    }

    [Fact]
    public void OutOfRangePythonExitStatusDoesNotInterruptBatch()
    {
        var run = RunProbeWithInput("""["raise SystemExit(1<<40)","print(42)"]""", "--batch-json", "--compare-python");
        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StandardError);
        var rows = run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, rows.Length);
        using var first = JsonDocument.Parse(rows[0]);
        var mismatch = first.RootElement;
        Assert.False(mismatch.GetProperty("Matches").GetBoolean());
        Assert.Contains("outside the Int32 range", mismatch.GetProperty("Note").GetString());
        var python = mismatch.GetProperty("CPython");
        Assert.Equal(JsonValueKind.Null, python.GetProperty("ExitCode").ValueKind);
        Assert.Equal("1099511627776", python.GetProperty("Failure").GetProperty("Message").GetString());
        using var second = JsonDocument.Parse(rows[1]);
        Assert.True(second.RootElement.GetProperty("Matches").GetBoolean());
        Assert.Equal("42\n", second.RootElement.GetProperty("Lython").GetProperty("StandardOutput").GetString());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PlainSourceConsumesOneUtf8Bom(bool file, bool repeated)
    {
        var source = (repeated ? "\uFEFF\uFEFF" : "\uFEFF") + "print('λ')";
        var path = Path.Combine(Path.GetTempPath(), "lython-bom-" + Guid.NewGuid().ToString("N") + ".py");
        try
        {
            SubprocessProbeRunner.RunResult run;
            if (file)
            {
                File.WriteAllText(path, source, new System.Text.UTF8Encoding(false));
                run = RunProbe(path, "--json", "--compare-python");
            }
            else
            {
                run = RunProbeWithInput(source, "--json", "--compare-python");
            }
            Assert.Equal(repeated ? 1 : 0, run.ExitCode);
            Assert.Empty(run.StandardError);
            using var document = JsonDocument.Parse(run.StandardOutput);
            foreach (var engine in new[] { "Lython", "CPython" })
            {
                var result = document.RootElement.GetProperty(engine);
                Assert.Equal(!repeated, result.GetProperty("Success").GetBoolean());
                Assert.Equal(repeated ? "" : "λ\n", result.GetProperty("StandardOutput").GetString());
            }
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void StandardInputPreservesLiteralUnicode(bool batch, bool asynchronous)
    {
        const string source = "text = 'λ😀'\nprint(text, len(text), ord(text[0]), ord(text[1]))\n";
        // Keep Unicode literal in the JSON too: an ASCII-escaped envelope
        // would hide a console decoding bug while both interpreters agree.
        var input = batch ? "[\"" + source.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"]" : source;
        var arguments = new List<string> { "--json" };
        if (batch) arguments.Add("--batch-json");
        if (asynchronous) arguments.Add("--async");
        var run = RunProbeWithInput(input, arguments.ToArray());
        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StandardError);
        using var document = JsonDocument.Parse(run.StandardOutput);
        var report = document.RootElement;
        Assert.True(report.GetProperty("Lython").GetProperty("Success").GetBoolean());
        Assert.Equal("λ😀 2 955 128512\n", report.GetProperty("Lython").GetProperty("StandardOutput").GetString());
        Assert.Equal(asynchronous, report.GetProperty("Options").GetProperty("Async").GetBoolean());
    }

    [Fact]
    public void HumanOutputPreservesLiteralUnicode()
    {
        var run = RunProbe("-c", "print('λ😀')");
        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StandardError);
        Assert.Contains("λ😀", run.StandardOutput);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceFilesUseUtf8AndRejectInvalidBytes(bool invalid)
    {
        var path = Path.Combine(Path.GetTempPath(), "lython-probe-" + Guid.NewGuid().ToString("N") + ".py");
        try
        {
            if (invalid) File.WriteAllBytes(path, [0xff]);
            else File.WriteAllText(path, "print('λ😀')", new System.Text.UTF8Encoding(true));
            var run = RunProbe(path, "--json");
            Assert.Equal(invalid ? 2 : 0, run.ExitCode);
            if (invalid)
            {
                Assert.Empty(run.StandardOutput);
                Assert.Contains("Could not read probe input", run.StandardError);
            }
            else
            {
                using var document = JsonDocument.Parse(run.StandardOutput);
                Assert.Equal("λ😀\n", document.RootElement.GetProperty("Lython").GetProperty("StandardOutput").GetString());
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SyncCounterpartSucceeds()
    {
        var report = RunProbeJson("-c", "print(40 + 2)");
        Assert.False(report.GetProperty("Options").GetProperty("Async").GetBoolean());
        var lython = report.GetProperty("Lython");
        Assert.True(lython.GetProperty("Success").GetBoolean());
        Assert.Contains("42", lython.GetProperty("StandardOutput").GetString());
    }
}
