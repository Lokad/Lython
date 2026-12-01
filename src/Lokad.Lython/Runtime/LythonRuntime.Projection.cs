namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    private static ProjectionBudget CreateProjectionBudget(LythonRunOptions? options, CancellationToken cancellationToken = default)
        => new(options?.ProjectionMemoryOwner, cancellationToken);
}
