using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class CsvCompatibilityTests
{
    [Fact]
    public async Task ExpandedCsvOptionsUseTheBoundValues()
    {
        using var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
import csv
import io

reader_args = [['a,b'], 'excel']
print(list(csv.reader(*reader_args)))
options = {'delimiter': '§', 'quotechar': None, 'escapechar': None}
print(list(csv.reader(['x§y'], **options)))
output = io.StringIO()
writer_args = [output, ['x'], '', 'ignore', 'excel']
writer = csv.DictWriter(*writer_args)
print(writer.writerow({'x': 'hi', 'extra': 'ignored'}), repr(output.getvalue()))
""");
        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(diagnostic => diagnostic.Message)));

        foreach (var asynchronous in new[] { false, true })
        {
            var host = new MockLythonHost();
            using var result = asynchronous ? await compiled.RunAsync(host) : compiled.Run(host);
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("[['a', 'b']]\n[['x', 'y']]\n4 'hi\\r\\n'\n", result.StandardOutput);
        }
    }

    [Theory]
    [InlineData("options = {'delimiter': 1}\ncsv.reader(['a'], **options)", "LA3067")]
    [InlineData("options = {'delimiter': '::'}\ncsv.reader(['a'], **options)", "LA3068")]
    [InlineData("options = {'delimiter': '\\n'}\ncsv.reader(['a'], **options)", "LA3069")]
    [InlineData("args = [['a'], 'unsupported']\ncsv.reader(*args)", "LA3067")]
    public void ExpandedInvalidCsvOptionsKeepTheirDiagnostics(string body, string code)
    {
        using var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile($"import csv\n{body}\n");

        Assert.False(compiled.IsValid);
        Assert.Equal(code, Assert.Single(compiled.Diagnostics).Code);
    }

    [Theory]
    [InlineData("1,2", false, "extra", "{'a': '2'}")]
    [InlineData("\"1\",\"2\"", true, "extra", "{'a': '2'}")]
    [InlineData("1,2,3", false, "extra", "{'a': '2', 'extra': ['3']}")]
    [InlineData("\"1\",\"2\",\"3\"", true, "extra", "{'a': '2', 'extra': ['3']}")]
    [InlineData("1,2,3,4,5,6,7,8,9,10", false, "extra", "{'a': '2', 'extra': ['3', '4', '5', '6', '7', '8', '9', '10']}")]
    [InlineData("\"1\",\"2\",\"3\",\"4\",\"5\",\"6\",\"7\",\"8\",\"9\",\"10\"", true, "extra", "{'a': '2', 'extra': ['3', '4', '5', '6', '7', '8', '9', '10']}")]
    [InlineData("1,2,3,4,5,6,7,8,9,10,11", false, "extra", "{'a': '2', 'extra': ['3', '4', '5', '6', '7', '8', '9', '10', '11']}")]
    [InlineData("\"1\",\"2\",\"3\",\"4\",\"5\",\"6\",\"7\",\"8\",\"9\",\"10\",\"11\"", true, "extra", "{'a': '2', 'extra': ['3', '4', '5', '6', '7', '8', '9', '10', '11']}")]
    [InlineData("1,2,\"é,😀\",4", false, "extra", "{'a': '2', 'extra': ['é,😀', '4']}")]
    [InlineData("1,2,3", false, "a", "{'a': ['3']}")]
    [InlineData("1", false, "extra", "{'a': None}")]
    [InlineData("1,2", true, "extra", "{'a': 2.0}")]
    [InlineData("1,2,3", true, "extra", "{'a': 2.0, 'extra': [3.0]}")]
    [InlineData("1,2,3,4,5,6,7,8,9,10", true, "extra", "{'a': 2.0, 'extra': [3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 10.0]}")]
    [InlineData("1,2,3,4,5,6,7,8,9,10,11", true, "extra", "{'a': 2.0, 'extra': [3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 10.0, 11.0]}")]
    [InlineData("1,2,3", true, "a", "{'a': [3.0]}")]
    public async Task DictReaderExcessFieldsPreserveOrderQuotingAndRetainedAliases(
        string input, bool numeric, string restKey, string expected)
    {
        var literal = input.Replace("\\", "\\\\").Replace("'", "\\'");
        var source = "import csv\n" +
            $"reader=csv.DictReader(['{literal}'],fieldnames=['a','a'],restkey='{restKey}',quoting={(numeric ? "csv.QUOTE_NONNUMERIC" : "csv.QUOTE_MINIMAL")})\n" +
            "row=next(reader)\n" +
            $"alias=row.get('{restKey}')\n" +
            "print(row)\nnext(reader,None)\n" +
            "if isinstance(alias,list):\n alias.append('kept')\n print(alias is row['" + restKey + "'],alias[-1])\n" +
            "return row\n";
        var budget = new LythonMemoryBudget(512 * 1024);
        using var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(source, budget);
        Assert.True(script.IsValid, string.Join(";", script.Diagnostics.Select(d => d.Message)));
        var baseline = budget.ReservedBytes;
        var stdout = expected + "\n" + (expected.Contains('[') ? "True kept\n" : "");
        foreach (var asynchronous in new[] { false, true })
        {
            using var result = asynchronous
                ? await script.RunAsync(new MockLythonHost()) : script.Run(new MockLythonHost());
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal(stdout, result.StandardOutput);
            Assert.True(budget.ReservedBytes > baseline);
            result.Dispose();
            Assert.Equal(baseline, budget.ReservedBytes);
        }
        script.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void ModuleExceptionTypes_RetainQualifiedIdentityAndResolveAliasesInExceptClauses()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import copy
import csv as c
import shutil

values = [c.Error == copy.Error, c.Error == shutil.Error, shutil.Error == shutil.SameFileError]
try:
    raise c.Error("csv failure")
except c.Error as ex:
    values.append(ex.type == "Error")

__lython_file = open("/out.txt", "w")
__lython_file.write(str(values))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("[False, False, False, True]", host.ReadText("/out.txt"));
    }

    [Fact]
    public void CsvWriter_RejectsUndocumentedDelimiterShorthand()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run("import csv\ncsv.writer(';')", new MockLythonHost());

        Assert.False(result.Success);
        var failure = result.Failure;
        Assert.Equal("TypeError", failure?.ExceptionType);
        Assert.Contains("must have a 'write' method", failure?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CsvWriters_PropagateUnderlyingWriteCounts()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import csv

with open("/rows.csv", "w", newline="") as handle:
    row_count = csv.writer(handle, lineterminator="\n").writerow(["a"])

with open("/dict.csv", "w", newline="") as handle:
    header_count = csv.DictWriter(handle, fieldnames=["x"], lineterminator="\n").writeheader()

__lython_file = open("/out.txt", "w")
__lython_file.write(str(row_count) + "|" + str(header_count))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("2|2", host.ReadText("/out.txt"));
    }

    [Fact]
    public void CsvWriters_QuoteSingleEmptyFieldsAndReportExactCounts()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import csv

memory = csv.writer(lineterminator="\n")
memory_count = memory.writerow([""])
with open("/empty.csv", "w", newline="") as handle:
    file_count = csv.writer(handle, lineterminator="\n").writerow([""])

__lython_file = open("/out.txt", "w")
__lython_file.write(str(memory_count) + "|" + repr(memory.getvalue()) + "|" + str(file_count))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("3|'\"\"'|3", host.ReadText("/out.txt"));
        Assert.Equal("\"\"\n", host.ReadText("/empty.csv"));
    }

    [Theory]
    [InlineData("QUOTE_MINIMAL", true, "«", "««λ", "«§«§λ 🌚«§··§plain 🌚§«plain 🌙«λ🌙\n")]
    [InlineData("QUOTE_MINIMAL", false, "«", "·«λ", "«§«§λ 🌚«§··§plain 🌚§«plain 🌙«λ🌙\n")]
    [InlineData("QUOTE_NONE", false, "", "·«·λ", "§·§·λ 🌚§··§plain 🌚§plain ·🌙λ🌙\n")]
    public async Task CsvWriterPreservesUnicodeSpecialsAcrossSearchAndCopyWindows(string mode, bool doubleQuote,
        string openingQuote, string escapedTail, string rest)
    {
        var source = $$"""
import csv
with open("/rows.csv", "w", newline="") as output:
    writer = csv.writer(output, delimiter="§", quotechar="«", escapechar="·", lineterminator="λ🌙\n",
                        quoting=csv.{{mode}}, doublequote={{(doubleQuote ? "True" : "False")}})
    writer.writerow(["a" * 4095 + "🌚«λ" + "x" * 4100, "§λ 🌚", "·", "plain 🌚", "plain 🌙"])
""";
        var expected = openingQuote + new string('a', 4095) + "🌚" + escapedTail + new string('x', 4100) + rest;
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var script = new LythonEngine().Compile(source, budget);
        Assert.True(script.IsValid, string.Join(", ", script.Diagnostics.Select(diagnostic => diagnostic.Message)));
        var baseline = budget.ReservedBytes;
        foreach (var asynchronous in new[] { false, true })
        {
            var host = new MockLythonHost();
            using (var result = asynchronous ? await script.RunAsync(host) : script.Run(host))
                Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal(expected, host.ReadText("/rows.csv"));
            Assert.Equal(baseline, budget.ReservedBytes);
        }
    }

    [Fact]
    public void DictReader_HandlesHeadersExplicitFieldnamesRestValuesAndIteration()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import csv

derived = csv.DictReader(["name,qty", "alpha,2", "beta", "gamma,3,extra"], restkey="extra", restval="0")
vals = []
for row in derived:
    vals.append(row["name"] + ":" + row["qty"] + ":" + str(row.get("extra", [])))

explicit = csv.DictReader(["alpha,2", "beta"], fieldnames=["name", "qty"], restval="0")
vals.append(",".join(explicit.fieldnames))
for row in explicit:
    vals.append(row["name"] + ":" + row["qty"])

empty = csv.DictReader([])
vals.append(str(empty.fieldnames))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("alpha:2:[]|beta:0:[]|gamma:3:['extra']|name,qty|alpha:2|beta:0|None", host.ReadText("/out.txt"));
    }

    [Fact]
    public void Reader_HandlesFileHandlesAndMultilineQuotedRecords()
    {
        var host = new MockLythonHost();
        host.SeedFile("/input.csv", "name,note\nalpha,\"hello\nworld\"\nbeta,z\n");

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import csv

physical = []
with open("/input.csv", newline="") as handle:
    for line in handle:
        physical.append(line)

with open("/input.csv", newline="") as handle:
    rows = list(csv.reader(handle))

manual = list(csv.reader(["name,note\n", "alpha,\"hello\n", "world\"\n", "beta,z\n"]))
__lython_file = open("/out.txt", "w")
__lython_file.write(str(len(physical)) + "|" + rows[1][1] + "|" + manual[1][1] + "|" + str(rows[0]) + "|" + str(rows[2]))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("4|hello\nworld|hello\nworld|['name', 'note']|['beta', 'z']", host.ReadText("/out.txt"));
    }

    [Fact]
    public void Reader_TreatsNonBmpDelimiterAndQuoteAsSinglePythonCharacters()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import csv

delimited = list(csv.reader(["alpha💬beta💬gamma"], delimiter="💬"))
quoted = list(csv.reader(["💬alpha💬💬beta💬,gamma"], quotechar="💬"))
__lython_file = open("/out.txt", "w")
__lython_file.write(repr(delimited) + "|" + repr(quoted))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("[['alpha', 'beta', 'gamma']]|[['alpha💬beta', 'gamma']]", host.ReadText("/out.txt"));
    }

    [Fact]
    public void Writer_SupportsFileHandlesConstantsOptionsAndScalarConversion()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import csv

memory = csv.writer(lineterminator=chr(10), delimiter=";", quotechar="'", quoting=csv.QUOTE_ALL)
memory.writerow(["a;b", "c"])
memory.writerow([1, 2.5, True, None])

with open("/out.csv", "w", newline="") as handle:
    writer = csv.writer(handle, lineterminator=chr(10), delimiter="\t")
    writer.writerow(["name", "qty"])
    writer.writerow(["alpha", 2])

__lython_file = open("/memory.csv", "w")
__lython_file.write(memory.getvalue())
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("'a;b';'c'\n'1';'2.5';'True';''", host.ReadText("/memory.csv"));
        Assert.Equal("name\tqty\nalpha\t2\n", host.ReadText("/out.csv"));
    }

    [Fact]
    public void WriterMembers_AcceptPythonKeywordArgumentNames()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import csv

memory = csv.writer(lineterminator=chr(10))
memory.writerow(row=["name", "qty"])
memory.writerows(rows=[["alpha", 2], ["beta", 3]])

with open("/dict.csv", "w", newline="") as handle:
    writer = csv.DictWriter(handle, lineterminator=chr(10), fieldnames=["name", "qty"])
    writer.writeheader()
    writer.writerow(rowdict={"name": "gamma", "qty": 4})
    writer.writerows(rowdicts=[{"name": "delta", "qty": 5}])

__lython_file = open("/memory.csv", "w")
__lython_file.write(memory.getvalue())
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("name,qty\nalpha,2\nbeta,3", host.ReadText("/memory.csv"));
        Assert.Equal("name,qty\ngamma,4\ndelta,5\n", host.ReadText("/dict.csv"));
    }

    [Theory]
    [InlineData(
        """
import csv
writer = csv.writer(lineterminator=chr(10))
method = getattr(writer, "writerow")
method()
""",
        "Method 'csv.writerow' is missing argument 'row'.")]
    [InlineData(
        """
import csv
writer = csv.writer(lineterminator=chr(10))
method = getattr(writer, "writerow")
method(["a"], row=["b"])
""",
        "Method 'csv.writerow' got multiple values for argument 'row'.")]
    [InlineData(
        """
import csv
writer = csv.writer(lineterminator=chr(10))
method = getattr(writer, "writerows")
method(row=[["a"]])
""",
        "Method 'csv.writerows' got an unexpected keyword argument 'row'.")]
    [InlineData(
        """
import csv
writer = csv.DictWriter(open("/out.csv", "w"), ["name"])
method = getattr(writer, "writerow")
method()
""",
        "Method 'csv.DictWriter.writerow' is missing argument 'rowdict'.")]
    [InlineData(
        """
import csv
writer = csv.DictWriter(open("/out.csv", "w"), ["name"])
method = getattr(writer, "writerow")
method({"name": "a"}, rowdict={"name": "b"})
""",
        "Method 'csv.DictWriter.writerow' got multiple values for argument 'rowdict'.")]
    [InlineData(
        """
import csv
writer = csv.DictWriter(open("/out.csv", "w"), ["name"])
method = getattr(writer, "writerows")
method(rowdict=[{"name": "a"}])
""",
        "Method 'csv.DictWriter.writerows' got an unexpected keyword argument 'rowdict'.")]
    public void WriterMembers_ReportRuntimeCallShapeErrors(string source, string message)
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(source, new MockLythonHost());

        Assert.False(result.Success);
        Assert.Empty(result.Diagnostics);
        Assert.NotNull(result.Failure);
        Assert.Equal("TypeError", result.Failure.ExceptionType);
        Assert.Contains(message, result.Failure?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DictWriter_WritesHeadersMissingFieldsIgnoresOrRaisesExtras()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import csv

status = "missing"
with open("/out.csv", "w", newline="") as handle:
    writer = csv.DictWriter(handle, ["name", "qty"], lineterminator=chr(10), restval="0")
    writer.writeheader()
    writer.writerow({"name": "alpha"})
    try:
        writer.writerow({"name": "beta", "qty": 2, "extra": True})
    except ValueError as ex:
        status = "caught"

with open("/ignored.csv", "w", newline="") as handle:
    writer = csv.DictWriter(handle, ["name"], lineterminator=chr(10), extrasaction="ignore")
    writer.writerow({"name": "gamma", "extra": 1})

__lython_file = open("/status.txt", "w")
__lython_file.write(status)
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("caught", host.ReadText("/status.txt"));
        Assert.Equal("name,qty\nalpha,0\n", host.ReadText("/out.csv"));
        Assert.Equal("gamma\n", host.ReadText("/ignored.csv"));
    }

    [Fact]
    public void CsvError_IsCatchableForReaderFailures()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import csv

status = "missing"
try:
    list(csv.reader(["\"broken"], strict=True))
except csv.Error as ex:
    status = "caught:" + str(ex)
__lython_file = open("/out.txt", "w")
__lython_file.write(status)
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("caught:unexpected end of data", host.ReadText("/out.txt"));
    }

    [Fact]
    public void Csv_StaticDiagnosticsCoverExpandedSurface()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
import csv

csv.nope()
csv.reader(1)
csv.reader(["a"], delimiter=1)
csv.reader(["a"], quotechar="")
csv.reader(["a"], quoting=99)
csv.reader(["a"], dialect="excel-tab")
csv.DictReader(["a"], fieldnames=[1])
csv.DictWriter(1, ["name"])
csv.DictWriter(open("/repo/in.csv", "r"), ["name"])
csv.DictWriter(open("/repo/out.csv", "w"), [1])
csv.DictWriter(open("/repo/out.csv", "w"), ["name"], extrasaction="skip")
writer = csv.DictWriter(open("/repo/out.csv", "w"), ["name"])
writer.writerow(["not", "a", "dict"])
csv.register_dialect("x")
csv.Sniffer()
""");

        Assert.False(compiled.IsValid);
        Assert.Contains(compiled.Diagnostics, d => d.Message.Contains("module 'csv' has no member 'nope'", StringComparison.Ordinal));
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA3066");
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA3067");
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA3068");
        Assert.Contains(compiled.Diagnostics, d => d.Message.Contains("callable write method", StringComparison.Ordinal));
        Assert.Contains(compiled.Diagnostics, d => d.Message.Contains("file is not open for writing", StringComparison.Ordinal));
        Assert.Contains(compiled.Diagnostics, d => d.Message.Contains("register_dialect", StringComparison.Ordinal));
        Assert.Contains(compiled.Diagnostics, d => d.Message.Contains("Sniffer", StringComparison.Ordinal));
    }
}
