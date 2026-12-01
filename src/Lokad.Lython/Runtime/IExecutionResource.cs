namespace Lokad.Lython.Runtime;

// Execution-owned streams, archives and iterators close after actual users.
// Writers also publish staged content unless admission/cancellation is terminal.
internal interface IExecutionResource
{
    ValueTask CloseForExecutionAsync(LythonRuntime.ExecutionContext context, bool asynchronous);
}
