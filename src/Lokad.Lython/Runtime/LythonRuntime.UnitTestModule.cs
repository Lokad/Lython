using System.Text;
using Lokad.Lython.Frontend;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    // Ordinary guest functions and classes give assertions the same rich
    // comparison, exception, suspension and cleanup paths as the tests.
    private sealed class UnitTestModule : PyModule
    {
        private static readonly LythonSourceSpan Definition = new(0, 0, 1, 1);
        internal static readonly ExceptionTypeValue SkipTest = new(ModuleException("unittest", "SkipTest"));
        private readonly ExecutionContext _scope;

        internal UnitTestModule(ExecutionContext context) : base("unittest")
        {
            var governor = context.MemoryGovernor;
            var token = context.State.CancellationToken;
            context.CheckExecution(Definition);
            using var stream = typeof(UnitTestModule).Assembly.GetManifestResourceStream("Lokad.Lython.unittest.py")
                ?? throw new InvalidOperationException("Missing unittest library.");
            var estimate = RuntimeMemoryEstimates.EstimateCompilationBytes(checked((int)stream.Length));
            using var code = governor.ReserveTemporary(estimate, Definition);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var parsed = LythonFrontend.Compile(reader.ReadToEnd(), governor, cancellationToken: token);
            if (parsed.Script is null || parsed.Diagnostics.Count != 0)
                throw RuntimeErrors.CannotImportModule(Name, string.Join(" | ", parsed.Diagnostics), Definition);
            var executable = ExecutableScript.Compile(parsed.Script, token, governor);
            code.Commit(estimate);

            _scope = ExecutionContext.CreateModule(context, null, Name);
            _scope.MirrorLocalStores = true;
            _scope.Variables["SkipTest"] = SkipTest;
            _scope.Variables["_argv"] = context.State.Argv;
            _scope.Variables["_stderr"] = context.State.Stderr;
            _scope.Variables["_main_namespace"] = BuiltinCallable.Create("unittest._main_namespace",
                static (_, span, caller) => BuildGlobalsDictionary(caller.State.MainContext.RequireNotNull(), span), []);
            // Top-level code only defines the library. Host and user callbacks
            // run later in the caller's synchronous or asynchronous execution.
            ExecuteExecutableCodeObject(executable.EntryPoint, _scope);
        }

        public override bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            value = null;
            return !name.StartsWith('_') && _scope.Variables.TryGetValue(name, out value);
        }
    }
}
