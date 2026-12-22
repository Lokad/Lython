using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class UnitTestCaseTests
{
    [Fact]
    public async Task AssertionsUseGuestProtocolsAndPreserveExceptionValues()
    {
        const string source = """
            import unittest
            from unittest import TestCase
            assert TestCase is unittest.TestCase
            case = TestCase()
            class Guest:
                def __eq__(self, other):
                    print('eq', other)
                    return [1]
                def __ne__(self, other):
                    print('ne', other)
                    return True
                def __bool__(self):
                    print('truth')
                    return False
                def __contains__(self, value):
                    print('contains', value)
                    return value == 4
            x = Guest()
            case.assertEqual(x, 1)
            case.assertNotEqual(x, 2)
            case.assertTrue([x])
            case.assertFalse(x)
            case.assertIs(x, x)
            case.assertIsNot(x, None)
            case.assertIsNone(None)
            case.assertIsNotNone(x)
            case.assertIn(4, x)
            case.assertNotIn(5, x)
            case.assertAlmostEqual(1, 1.00000001)
            case.assertAlmostEqual(1, 1.25, delta=0.25)
            case.assertNotAlmostEqual(1, 1.2, places=1)
            case.assertNotAlmostEqual(1, 1.2, delta=0.1)
            case.assertRaises(TypeError, case.assertAlmostEqual, 1, 2, places=2, delta=0.5)
            case.assertRaises(AssertionError, case.assertNotAlmostEqual, 2, 2)
            case.assertRaises(AssertionError, case.assertAlmostEqual, 1, 2)
            for fn, args in [(case.fail, ()), (case.assertEqual, (1, 2)),
                             (case.assertNotEqual, (2, 2)), (case.assertTrue, (False,)),
                             (case.assertFalse, (True,)), (case.assertIs, (1, None)),
                             (case.assertIsNot, (x, x)), (case.assertIsNone, (1,)),
                             (case.assertIsNotNone, (None,)), (case.assertIn, (2, [1])),
                             (case.assertNotIn, (1, [1]))]:
                with case.assertRaises(AssertionError) as caught:
                    fn(*args, msg="custom")
                assert "custom" in str(caught.exception)
            def reject(*, value):
                raise ValueError(value)
            assert case.assertRaises(ValueError, reject, value=42) is None
            with case.assertRaises((LookupError, ValueError)) as caught:
                reject(value="preserved")
            print(type(caught.exception).__name__, caught.exception.args)
            with case.assertRaises(TypeError):
                with case.assertRaises(ValueError):
                    raise TypeError("different")
            with case.assertRaises(AssertionError) as missing:
                with case.assertRaises(ValueError, msg="no error"):
                    pass
            print(str(missing.exception))
            case.assertRaises(TypeError, case.assertRaises, int)
            case.assertRaises(unittest.SkipTest, case.skipTest, 'later')
            @unittest.skip("later")
            def deferred():
                case.fail("should not run")
            case.assertRaises(unittest.SkipTest, deferred)
            """;
        var (python, _) = SubprocessProbeRunner.RunIsolatedCpython(source);
        Assert.True(python.ExitCode == 0, python.StandardError);
        using var script = new LythonEngine().Compile(source);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        foreach (var asynchronous in new[] { false, true })
        {
            var host = new MockLythonHost();
            var options = new LythonRunOptions { AllowedBuiltinModules = new HashSet<string> { "unittest" }, DisableLocalModuleImports = true };
            using var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options);
            Assert.True(result.Success, $"{result.Failure?.Message} at {result.Failure?.Span}\n{result.StandardOutput}");
            Assert.Equal(python.StandardOutput.ReplaceLineEndings("\n"), result.StandardOutput);
        }
    }

    [Fact]
    public void ImportRequiresGrantEvenWithoutLocalImports()
    {
        using var denied = new LythonEngine().Run("import unittest", new MockLythonHost(),
            new LythonRunOptions { AllowedBuiltinModules = new HashSet<string>(), DisableLocalModuleImports = true });
        Assert.Equal(LythonFailureReason.ModulePolicyDenied, denied.FailureAttribution?.Reason);
    }
}
