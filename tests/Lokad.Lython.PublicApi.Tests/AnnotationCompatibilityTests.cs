using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class AnnotationCompatibilityTests
{
    [Fact]
    public void FutureAnnotationsAndModernAnnotationShapes_AreAcceptedAsStringMetadata()
    {
        var source =
            """
from __future__ import annotations

def choose(values: list[str], fallback: tuple[str, str] | None = None) -> dict[str, int]:
    result: dict[str, int] = {"count": len(values)}
    return result

__lython_file = open("/out.txt", "w")
__lython_file.write(str(choose(["a", "b"])))
__lython_file.close()
""";

        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);

        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
        Assert.Empty(compiled.Diagnostics);

        var host = new MockLythonHost();
        var result = compiled.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("{'count': 2}", host.ReadText("/out.txt"));
    }

    [Fact]
    public void FutureAnnotations_TolerateArgparseNamespaceAndPathTypes()
    {
        var source =
            """
from __future__ import annotations

import argparse
from pathlib import Path

def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument("--lang", required=True, choices=("fr", "de"))
    parser.add_argument("--repo-root", default=None)
    return parser.parse_args()

def build_root(raw: Path | None) -> Path:
    return Path(raw).resolve() if raw else Path(__file__).resolve().parent

args = parse_args()
root = build_root(args.repo_root)
__lython_file = open("/out.txt", "w")
__lython_file.write(root.as_posix())
__lython_file.close()
""";

        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);

        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
        Assert.Empty(compiled.Diagnostics);

        var host = new MockLythonHost("/repo");
        var result = compiled.Run(
            host,
            new LythonRunOptions
            {
                SourcePath = "/repo/tool.py",
                Args = ["tool.py", "--lang", "fr"]
            });

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("/repo", host.ReadText("/out.txt"));
    }

    [Fact]
    public void FutureAnnotations_TolerateRegexMatchGenericAnnotations()
    {
        var source =
            """
from __future__ import annotations
import re

def replacer(match: re.Match[str]) -> str:
    return match.group("label")

pat = re.compile(r"(?P<label>[a-z]+)")
__lython_file = open("/out.txt", "w")
__lython_file.write(pat.sub(replacer, "ab cd"))
__lython_file.close()
""";

        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);

        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
        Assert.Empty(compiled.Diagnostics);

        var host = new MockLythonHost();
        var result = compiled.Run(host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("ab cd", host.ReadText("/out.txt"));
    }

    [Fact]
    public async Task AnnotationDiagnosticsUseTheExceptionAliasInsideItsHandler()
    {
        var engine = new LythonEngine();
        using var valid = engine.Compile("""
            from dataclasses import dataclass

            @dataclass
            class Old:
                args: int

            alias = Old(7)
            try:
                raise ValueError('payload')
            except ValueError as alias:
                value: tuple = alias.args
                print(value)

            try:
                print(alias)
            except NameError:
                print('cleared')
            """);
        Assert.True(valid.IsValid, string.Join(" | ", valid.Diagnostics.Select(d => d.Message)));
        using var sync = valid.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal("('payload',)\ncleared\n", sync.StandardOutput);
        using var asyncResult = await valid.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(sync.StandardOutput, asyncResult.StandardOutput);

        using var invalid = engine.Compile("""
            try:
                raise ValueError()
            except ValueError as alias:
                value: tuple = 7
            """);
        Assert.False(invalid.IsValid);
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA1080");
    }

    [Fact]
    public void AnnotationDiagnosticsRemainBeforeOrdinaryStaticDiagnostics()
    {
        using var compiled = new LythonEngine().Compile("""
            len(1)
            first: int = "wrong"
            len(False)
            second: str = 1
            """);
        Assert.False(compiled.IsValid);
        Assert.Equal(new[]
        {
            ("LA1080", 2),
            ("LA1080", 4),
            ("LA3032", 1),
            ("LA3032", 3)
        }, compiled.Diagnostics.Select(d => (d.Code, d.Span?.Line ?? 0)));
    }

    [Fact]
    public async Task AnnotationDiagnosticsRetainUnknownUnionAlternatives()
    {
        var engine = new LythonEngine();
        using var valid = engine.Compile("""
            Word = str
            value: int | Word = "ok"

            def choose(default: int | Word = "default") -> int | Word:
                return "picked"

            print(value, choose())
            """);
        Assert.True(valid.IsValid);
        using var result = await valid.RunAsync(new MockLythonHost());
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("ok picked\n", result.StandardOutput);

        using var invalid = engine.Compile("value: int | str = []");
        Assert.False(invalid.IsValid);
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA1080");
    }

    [Fact]
    public async Task AnnotationDiagnosticsDoNotReuseValuesShadowedByMatchCaptures()
    {
        using var script = new LythonEngine().Compile("""
            value = 1
            match "ok":
                case value:
                    text: str = value
                    print(text)
            """);
        Assert.True(script.IsValid);
        using var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal("ok\n", sync.StandardOutput);

        using var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(sync.StandardOutput, asyncResult.StandardOutput);
    }

    [Fact]
    public void AnnotationDiagnostics_ReportHighConfidenceLiteralMismatches()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
x: int = "bad"

def sample(flag: bool = "oops") -> int:
    return "bad"
""");

        Assert.False(compiled.IsValid);
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA1080");
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA1081");
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA1082");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatedEagerAnnotationsSnapshotTheDefinitionValue(bool asynchronous)
    {
        const string source = """
            Alias = {}
            def factory():
                def f(left: Alias, right: Alias) -> Alias: return left
                return f
            first = factory()
            before = Alias
            Alias = {"changed": True}
            second = factory()
            saved = first.__annotations__
            assert list(saved) == ["left", "right", "return"]
            assert all(value is before for value in saved.values())
            assert all(value is Alias for value in second.__annotations__.values())
            assert saved is first.__annotations__
            first.__annotations__ = {}
            assert len(saved) == 3 and len(first.__annotations__) == 0
            """;
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var compiled = new LythonEngine().Compile(source, budget);
        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
        var baseline = budget.ReservedBytes;
        var host = new MockLythonHost();
        using (var result = asynchronous ? await compiled.RunAsync(host) : compiled.Run(host))
            Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(baseline, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EagerRegexAnnotationsCreateGenericAliasesWithoutAProvider(bool asynchronous)
    {
        using var compiled = new LythonEngine().Compile("""
            import re
            from typing import get_origin, get_args

            def replace(match: re.Match[str]) -> re.Pattern[str] | None:
                return None

            match = replace.__annotations__['match']
            pattern = get_args(replace.__annotations__['return'])[0]
            assert type(match) is type(list[str])
            assert type(pattern) is type(list[str])
            assert get_origin(match) is re.Match
            assert get_origin(pattern) is re.Pattern
            assert get_args(match) == (str,) and get_args(pattern) == (str,)
            assert re.Match[str] == match and re.Pattern[str] == pattern
            assert repr(match) == 're.Match[str]'
            assert repr(pattern) == 're.Pattern[str]'
            """);
        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
        var host = new MockLythonHost();
        using var result = asynchronous ? await compiled.RunAsync(host) : compiled.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
    }

    [Fact]
    public void AnnotationDiagnostics_UseAbstractValueFlowForProvableMismatches()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
from pathlib import Path

text = Path("/repo/input.txt").read_text()
lines = text.splitlines()

bad_text: int = text
bad_lines: str = lines

def sample(default: int = text) -> list:
    return text
""");

        Assert.False(compiled.IsValid);
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA1080" && d.Message.Contains("int", StringComparison.Ordinal));
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA1080" && d.Message.Contains("list", StringComparison.Ordinal));
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA1081");
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA1082");
    }

    [Fact]
    public void AnnotationDiagnostics_WidenUnknownBranchValuesInsteadOfGuessing()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
from pathlib import Path

if flag:
    value = Path("/repo/input.txt").read_text()
else:
    value = 1

accepted: str = value
""");

        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(d => d.Code + ":" + d.Message)));
    }
}

