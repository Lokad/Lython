using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed class PyStaticMethod : IPyRenderableValue, IPyBindableCallable, IClassOwnedMember, IPyDynamicAttributes
{
    private readonly LythonRuntime.ICallable _callable;

    public PyStaticMethod(LythonRuntime.ICallable callable)
    {
        _callable = callable;
    }

    public object Bind(object self) => _callable;

    public void BindOwner(PyType owner)
    {
        if (_callable is IClassOwnedMember owned)
        {
            owned.BindOwner(owner);
        }
    }

    public object Get(object? instance, PyType owner, LythonRuntime.ExecutionContext? context, LythonSourceSpan? span)
        => _callable;

    public object Invoke(CallArgumentValue[] arguments, LythonSourceSpan span, LythonRuntime.ExecutionContext context)
        => _callable.Invoke(arguments, span, context);

    public ValueTask<object> InvokeAsync(CallArgumentValue[] arguments, LythonSourceSpan span, LythonRuntime.ExecutionContext context)
        => _callable.InvokeAsync(arguments, span, context);

    public bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
    {
        value = name is "__func__" or "__wrapped__" ? _callable : null;
        return value is not null;
    }

    // Like CPython, the wrapper names its wrapped callable (partial renders the
    // same way); only the callable repr varies, never an address here.
    public PyString RenderPython(PyRenderingContext context) => PyString.FromString($"<staticmethod({PyRendering.ToPythonString(_callable, context)})>");

    public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);
}

internal sealed class PyClassMethod : IPyRenderableValue, IPyDescriptor, IClassOwnedMember, IPyDynamicAttributes
{
    private readonly LythonRuntime.ICallable _callable;

    public PyClassMethod(LythonRuntime.ICallable callable)
    {
        _callable = callable;
    }

    internal object Bind(object self) => new PyBoundMethod(self is PyInstance instance ? instance.Type : self, _callable);

    public void BindOwner(PyType owner)
    {
        if (_callable is IClassOwnedMember owned)
        {
            owned.BindOwner(owner);
        }
    }

    public object Get(object? instance, PyType owner, LythonRuntime.ExecutionContext? context, LythonSourceSpan? span)
    {
        return instance switch
        {
            null => new PyBoundMethod(owner, _callable),
            _ => Bind(instance)
        };
    }

    public bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
    {
        value = name is "__func__" or "__wrapped__" ? _callable : null;
        return value is not null;
    }

    // Like CPython, the wrapper names its wrapped callable (partial renders the
    // same way); only the callable repr varies, never an address here.
    public PyString RenderPython(PyRenderingContext context) => PyString.FromString($"<classmethod({PyRendering.ToPythonString(_callable, context)})>");

    public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);
}
