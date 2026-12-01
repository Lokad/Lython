using Lokad.Lython.Runtime;

namespace Lokad.Lython.Frontend;

internal static class StaticTypingContractFamily
{
    public static bool TryResolveKnownCallReturn(
        string targetName,
        ConcreteCallArguments arguments,
        AbstractState bindings,
        LythonSourceSpan span,
        out AbstractValue value)
    {
        if (string.Equals(targetName, LythonKnownCallableSignatures.Typing.Cast.Name, StringComparison.Ordinal) &&
            arguments.TryResolveValue(1, "val", bindings, out var resolved))
        {
            value = resolved.WithSpan(span);
            return true;
        }

        value = default;
        return false;
    }
}
