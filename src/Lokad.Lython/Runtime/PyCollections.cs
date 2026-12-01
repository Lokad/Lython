using System.Collections;
using System.Linq;
using System.Numerics;
using Lokad.Lython.Runtime.Numbers;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed class PyDefaultDict : IEnumerable<KeyValuePair<object, object>>, IPyTruthyValue, IPyIterableValue, IPyRenderableValue, IPyMutableDynamicAttributes, IPySizedValue, IChainMapSource
{
    private readonly PyDict _items;

    public PyDefaultDict(object defaultFactory) : this(defaultFactory, null, null, null) { }

    public PyDefaultDict(object defaultFactory, MemoryGovernor governor) : this(defaultFactory, governor, null) { }

    public PyDefaultDict(object defaultFactory, MemoryGovernor governor, LythonSourceSpan? allocationSpan)
        : this(defaultFactory, null, governor, allocationSpan) { }

    public PyDefaultDict(object defaultFactory, PyDict items)
        : this(defaultFactory, items, items.OwnerMemoryGovernor, items.AllocationSpan) { }

    public PyDefaultDict(object defaultFactory, PyDict? source, MemoryGovernor? governor, LythonSourceSpan? allocationSpan)
    {
        DefaultFactory = ValidateDefaultFactory(defaultFactory);
        governor?.Reserve(64L, allocationSpan);
        try
        {
            _items = source is null
                ? governor is null ? new PyDict() : new PyDict(governor, allocationSpan)
                : new PyDict(source, governor, allocationSpan);
        }
        catch
        {
            governor?.ReleaseReserved(64L);
            throw;
        }
        governor?.Commit(64L);
    }

    public object DefaultFactory { get; private set; }

    public int Count => _items.Count;

    public int Length => Count;

    public MemoryGovernor? OwnerMemoryGovernor => _items.OwnerMemoryGovernor;

    public LythonSourceSpan? AllocationSpan => _items.AllocationSpan;

    public IEnumerable<object> Keys => _items.Keys;

    public IEnumerable<object> Values => _items.Values;

    public IEnumerable<KeyValuePair<object, object>> Items => _items;

    internal PyDict InnerDict => _items;

    public bool TryGetValue(object key, [MaybeNullWhen(false)] out object value) => _items.TryGetValue(key, out value);

    public bool TryGetValue(object key, [MaybeNullWhen(false)] out object value, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
        => _items.TryGetValue(key, out value, context, span);

    public object GetOrCreate(object key, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        using var _ambientScope = PyStructuralGuard.PushAmbient(context, span);
        AttachMemoryGovernor(context.MemoryGovernor, span);
        if (_items.TryGetValue(key, out var value))
        {
            return value;
        }

        return PublishFactoryValue(key, RequireFactory(key, span).Invoke([], span, context), context, span);
    }

    internal async ValueTask<object> GetOrCreateAsync(object key, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        context.CheckExecution(span);
        AttachMemoryGovernor(context.MemoryGovernor, span);
        var (found, value) = await _items.TryGetKeyAsync(key, context, span).ConfigureAwait(false);
        if (found) return value;

        var created = await RequireFactory(key, span).InvokeAsync([], span, context).ConfigureAwait(false);
        using var ambient = PyStructuralGuard.PushAmbient(context, span);
        return PublishFactoryValue(key, created, context, span);
    }

    private LythonRuntime.ICallable RequireFactory(object key, LythonSourceSpan span)
        => DefaultFactory switch
        {
            PyNone => throw RuntimeErrors.MissingKey(key, span),
            LythonRuntime.ICallable callable => callable,
            _ => throw new LythonRuntimeException("TypeError", "defaultdict default_factory must be callable or None.", span),
        };

    private object PublishFactoryValue(object key, object value, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        context.CheckExecution(span);
        var created = LythonRuntime.RuntimeValue(value);
        _items.SetItem(key, created);
        context.CheckExecution(span);
        return created;
    }

    // The inner dictionary refreshes this single snapshot on every storage change
    // and keeps the wrapper alive for escaped views and iterators.
    internal long CommittedStorageBytes => OwnerMemoryGovernor is null ? 0 : 64L + _items.CommittedStorageBytes;

    public void SetItem(object key, object value) => _items.SetItem(key, value);

    public void AttachMemoryGovernor(MemoryGovernor governor)
        => AttachMemoryGovernor(governor, null);

    public void AttachMemoryGovernor(MemoryGovernor governor, LythonSourceSpan? allocationSpan)
    {
        if (OwnerMemoryGovernor is null)
        {
            governor.Reserve(64L, allocationSpan);
            governor.Commit(64L);
            try { _items.AttachMemoryGovernor(governor, allocationSpan); }
            catch
            {
                governor.Release(64L);
                throw;
            }
            return;
        }

        _items.AttachMemoryGovernor(governor, allocationSpan);
    }

    public bool Remove(object key) => _items.Remove(key);

    public bool TryRemove(object key, [MaybeNullWhen(false)] out object value) => _items.TryRemove(key, out value);

    public bool TryRemoveLast([MaybeNullWhen(false)] out object key, [MaybeNullWhen(false)] out object value)
        => _items.TryRemoveLast(out key, out value);

    public object UpdateFrom(CallArgumentValue[] arguments, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
        => LythonRuntime.UpdateDictionary(_items, arguments, span, context);

    public async ValueTask<object> UpdateFromAsync(CallArgumentValue[] arguments, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
        => await LythonRuntime.UpdateDictionaryAsync(_items, arguments, span, context).ConfigureAwait(false);

    public void Clear() => _items.Clear();

    public bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
    {
        if (name == "default_factory")
        {
            value = DefaultFactory;
            return true;
        }

        value = PyNone.Instance;
        return false;
    }

    public bool TrySetMember(string name, object value)
    {
        if (name != "default_factory")
        {
            return false;
        }

        DefaultFactory = ValidateDefaultFactory(value);
        return true;
    }

    public bool IsTruthy() => Count != 0;

    public IEnumerable<object> Iterate() => Keys;

    public PyString RenderPython(PyRenderingContext context)
    {
        var factory = DefaultFactory switch
        {
            PyNone => PyStringOps.NoneLiteral,
            _ => PyRendering.ToPythonPyString(DefaultFactory, context)
        };
        return PyRendering.JoinRenderedSequence(
            "defaultdict(",
            [factory, PyRendering.JoinRenderedDictionary(_items, context, interpolated: false)],
            ")", context);
    }

    public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);

    public IEnumerator<KeyValuePair<object, object>> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static object ValidateDefaultFactory(object value)
        => value switch
        {
            PyNone => value,
            LythonRuntime.ICallable => value,
            _ => throw new LythonRuntimeException("TypeError", "defaultdict default_factory must be callable or None.", null)
        };
}
internal sealed class PyCounter : IEnumerable<KeyValuePair<object, object>>, IPyTruthyValue, IPyIterableValue, IPyRenderableValue, IPySizedValue, IChainMapSource
{
    private readonly PyDict _items;

    public PyCounter() : this((PyDict?)null, null, null) { }

    public PyCounter(MemoryGovernor governor) : this(governor, null) { }

    public PyCounter(MemoryGovernor governor, LythonSourceSpan? allocationSpan)
        : this((PyDict?)null, governor, allocationSpan) { }

    public PyCounter(PyCounter other)
        : this(other._items, other.OwnerMemoryGovernor, other.AllocationSpan) { }

    public PyCounter(PyCounter other, MemoryGovernor governor) : this(other, governor, null) { }

    public PyCounter(PyCounter other, MemoryGovernor governor, LythonSourceSpan? allocationSpan)
        : this(other._items, governor, allocationSpan) { }

    private PyCounter(PyDict? source, MemoryGovernor? governor, LythonSourceSpan? allocationSpan)
    {
        governor?.Reserve(64L, allocationSpan);
        try
        {
            _items = source is null
                ? governor is null ? new PyDict() : new PyDict(governor, allocationSpan)
                : new PyDict(source, governor, allocationSpan);
        }
        catch
        {
            governor?.ReleaseReserved(64L);
            throw;
        }
        governor?.Commit(64L);
    }

    public int Count => _items.Count;

    public int Length => Count;

    public MemoryGovernor? OwnerMemoryGovernor => _items.OwnerMemoryGovernor;

    public LythonSourceSpan? AllocationSpan => _items.AllocationSpan;

    public IEnumerable<object> Keys => _items.Keys;

    public IEnumerable<object> Values => _items.Values;

    public IEnumerable<KeyValuePair<object, object>> Items => _items;

    internal PyDict InnerDict => _items;

    public object GetCount(object key) => _items.TryGetValue(key, out var value) ? value : BigInteger.Zero;

    public bool TryGetValue(object key, [MaybeNullWhen(false)] out object value) => _items.TryGetValue(key, out value);

    public bool TryGetValue(object key, [MaybeNullWhen(false)] out object value, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
        => _items.TryGetValue(key, out value, context, span);

    // The inner dictionary refreshes this single snapshot on every storage change
    // and keeps the wrapper alive for escaped views and iterators.
    internal long CommittedStorageBytes => OwnerMemoryGovernor is null ? 0 : 64L + _items.CommittedStorageBytes;

    public void SetItem(object key, object value) => _items.SetItem(key, value);

    public void AttachMemoryGovernor(MemoryGovernor governor)
        => AttachMemoryGovernor(governor, null);

    public void AttachMemoryGovernor(MemoryGovernor governor, LythonSourceSpan? allocationSpan)
    {
        if (OwnerMemoryGovernor is null)
        {
            governor.Reserve(64L, allocationSpan);
            governor.Commit(64L);
            try { _items.AttachMemoryGovernor(governor, allocationSpan); }
            catch
            {
                governor.Release(64L);
                throw;
            }
            return;
        }

        _items.AttachMemoryGovernor(governor, allocationSpan);
    }

    public bool Remove(object key) => _items.Remove(key);

    public bool TryRemove(object key, [MaybeNullWhen(false)] out object value) => _items.TryRemove(key, out value);

    public void Clear() => _items.Clear();

    public bool IsTruthy() => Count != 0;

    public IEnumerable<object> Iterate() => Keys;

    public PyString RenderPython(PyRenderingContext context) => LythonRuntime.RenderCounter(this, context);

    public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);

    public IEnumerator<KeyValuePair<object, object>> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

// Typed deque state signals (N16): thrown where the deque itself reports empty/full
// (never for user-raised failures, even with identical text), so member bindings
// recognize them by type instead of comparing English message text. Deriving from
// InvalidOperationException keeps any unknown CLR-level catcher behaving as before.
// The public IndexError identity and message flow from these origins like any
// guest-visible failure.
internal sealed class PyDequeEmptyException : InvalidOperationException
{
    public PyDequeEmptyException(string message)
        : base(message)
    {
    }
}

internal sealed class PyDequeFullException : InvalidOperationException
{
    public PyDequeFullException(string message)
        : base(message)
    {
    }
}

internal sealed class PyDeque : IMutablePySequenceValue, IMutablePyIndexableValue, IPyTruthyValue, IPyIterableValue, IPyRenderableValue
{
    private readonly LinkedList<object> _items = [];

    // Each live node owns its links plus conservative small-value headroom.
    // Aliases and nonnumeric values pay the same charge; separately governed
    // payloads retain their owners. No scalar identity map is needed.
    // The wrapper plus its empty list object (~96 B measured) owns one shell charge
    // per live instance at the constructed-function shell rate, matching sets.
    // Clear releases nodes while the shell persists, and regrowth re-charges.
    private const long DequeNodeBytes = 128;
    private const long DequeShellBytes = 128;
    private bool _shellCharged;
    private MemoryGovernor? _memoryGovernor;
    private LythonSourceSpan? _allocationSpan;
    private long _committedNodeBytes;

    public PyDeque() : this((int?)null) { }

    public PyDeque(int? maxLength)
    {
        MaxLength = maxLength;
    }

    // Owns the shell once: construction and first-attach are the only paths
    // that introduce a governed deque, so the flag makes each distinct object
    // pay exactly once while aliases and re-attaches ride free.
    private void ChargeShell()
    {
        if (_shellCharged || _memoryGovernor is null)
        {
            return;
        }

        _memoryGovernor.Reserve(DequeShellBytes, _allocationSpan);
        _memoryGovernor.Commit(DequeShellBytes);
        _shellCharged = true;
    }

    // Shell and current node funding for unpublished rollback. Explicit node
    // removal can refund its storage; the shell remains charged to the batch.
    internal long CommittedStorageBytes => (_shellCharged ? DequeShellBytes : 0) + _committedNodeBytes;

    public PyDeque(int? maxLength, MemoryGovernor governor, LythonSourceSpan? allocationSpan)
    {
        MaxLength = maxLength;
        _memoryGovernor = governor;
        _allocationSpan = allocationSpan;
        ChargeShell();
    }

    public PyDeque(IEnumerable<object> items) : this(items, null) { }

    public PyDeque(IEnumerable<object> items, int? maxLength)
    {
        MaxLength = maxLength;
        foreach (var item in items)
        {
            Append(item);
        }
    }

    public PyDeque(IEnumerable<object> items, int? maxLength, MemoryGovernor governor, LythonSourceSpan? allocationSpan)
        : this(maxLength, governor, allocationSpan)
    {
        // A denied node strands nothing: Append rolls back its own node, and
        // the refund below releases earlier items plus the shell.
        try
        {
            foreach (var item in items)
            {
                Append(item);
            }
        }
        catch
        {
            DiscardUnpublishedStorage();
            throw;
        }
    }

    public int? MaxLength { get; }

    public MemoryGovernor? OwnerMemoryGovernor => _memoryGovernor;

    public LythonSourceSpan? AllocationSpan => _allocationSpan;

    public void AttachMemoryGovernor(MemoryGovernor governor)
        => AttachMemoryGovernor(governor, null);

    public void AttachMemoryGovernor(MemoryGovernor governor, LythonSourceSpan? allocationSpan)
    {
        if (_memoryGovernor is not null)
        {
            return;
        }

        // Refusal leaves the deque ungoverned and retryable. Fund every existing
        // node and its retained-value allowance before publishing the owner.
        var nodeBytes = checked((long)_items.Count * DequeNodeBytes);
        var span = _allocationSpan ?? allocationSpan;
        var bytes = checked(DequeShellBytes + nodeBytes);
        governor.Reserve(bytes, span);
        governor.Commit(bytes);
        _memoryGovernor = governor;
        _allocationSpan = span;
        _shellCharged = true;
        _committedNodeBytes = nodeBytes;
    }

    public int Count => _items.Count;

    public int Length => Count;

    public object this[int index] => GetItem(index);

    public void Append(object value, LythonRuntime.ExecutionContext? context = null, LythonSourceSpan? span = null)
        => AppendAtEnd(value, left: false, context, span);

    public void AppendLeft(object value, LythonRuntime.ExecutionContext? context = null, LythonSourceSpan? span = null)
        => AppendAtEnd(value, left: true, context, span);

    private void AppendAtEnd(object value, bool left, LythonRuntime.ExecutionContext? context, LythonSourceSpan? span)
    {
        if (MaxLength == 0 || TryReplaceFullEnd(value, left)) return;

        ReserveNode();
        try
        {
            context?.CheckExecution(span ?? _allocationSpan);
            // Admission may reenter and fill a bounded deque. Keep the
            // original node budget flat by returning the unused reservation.
            if (!TryReplaceFullEnd(value, left))
            {
                if (left) _items.AddFirst(value);
                else _items.AddLast(value);
                return;
            }
        }
        catch
        {
            ReleaseNode();
            throw;
        }
        ReleaseNode();
    }

    private bool TryReplaceFullEnd(object value, bool left)
    {
        if (MaxLength != _items.Count) return false;
        var evicted = (left ? _items.Last : _items.First).RequireNotNull();
        _items.Remove(evicted);
        evicted.Value = value;
        if (left) _items.AddFirst(evicted);
        else _items.AddLast(evicted);
        return true;
    }

    public object Pop()
    {
        if (_items.Count == 0)
        {
            throw new PyDequeEmptyException("pop from an empty deque");
        }

        var value = _items.Last.RequireNotNull().Value;
        _items.RemoveLast();
        ReleaseNode();
        return value;
    }

    public object PopLeft()
    {
        if (_items.Count == 0)
        {
            throw new PyDequeEmptyException("pop from an empty deque");
        }

        var value = _items.First.RequireNotNull().Value;
        _items.RemoveFirst();
        ReleaseNode();
        return value;
    }

    internal void ExtendFromSelf(bool left, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        context.CheckExecution(span);
        var count = Count;
        if (count == 0) return;
        // The snapshot must retain the original value identities when append
        // reuses a full deque's nodes. It owns headroom for those values.
        using var storage = context.MemoryGovernor.ReserveTemporary(
            checked(32L + (16L + RuntimeMemoryEstimates.ScalarStorageBytes) * count), span);
        context.CheckExecution(span);
        if (Count != count)
            throw RuntimeErrors.Runtime("deque mutated during iteration", span);

        var source = new object[count];
        var index = 0;
        foreach (var value in _items)
        {
            if ((index & 1023) == 0) context.CheckExecution(span);
            source[index++] = value;
        }

        foreach (var value in source)
        {
            context.CheckExecution(span);
            AppendAtEnd(value, left, context, span);
        }
    }

    private int RepeatedLength(BigInteger count, LythonSourceSpan span)
    {
        if (count < long.MinValue || count > long.MaxValue)
            throw new LythonRuntimeException("OverflowError", "Python int too large to convert to C ssize_t", span);
        if (count <= 0 || Count == 0) return 0;
        var length = count * Count;
        if (MaxLength is int maximum) length = BigInteger.Min(length, maximum);
        if (length > int.MaxValue)
            throw new LythonRuntimeException("RuntimeError", "Deque repetition is too large.", span);
        return (int)length;
    }

    // Only the retained suffix matters for a bounded deque. Existing nodes
    // rotate into that suffix; additional nodes are built before publication.
    public void RepeatInPlace(BigInteger count, LythonSourceSpan span, LythonRuntime.ExecutionContext? context = null)
    {
        context?.CheckExecution(span);
        _memoryGovernor?.ThrowIfAdmissionFailed();
        var length = RepeatedLength(count, span);
        if (length == 0) { Clear(); return; }
        if (length == Count) return;
        var additional = length - Count;
        var offset = (Count - length % Count) % Count;
        var bytes = (long)additional * DequeNodeBytes;
        using var storage = _memoryGovernor?.ReserveTemporary(bytes + 32L, span);
        var staged = new LinkedList<object>();
        FillRepeatedNodes(staged, additional, offset, context, span);
        context?.CheckExecution(span);
        var rotated = 0;
        var appended = 0;
        try
        {
            for (; rotated < offset; rotated++)
            {
                if ((rotated & 1023) == 0) context?.CheckExecution(span);
                var node = _items.First!;
                _items.RemoveFirst();
                _items.AddLast(node);
            }
            while (staged.First is { } node)
            {
                if ((appended & 1023) == 0) context?.CheckExecution(span);
                staged.RemoveFirst();
                _items.AddLast(node);
                appended++;
            }
        }
        catch
        {
            // Cleanup cannot consult a terminal token/admission failure.
            for (var i = 0; i < appended; i++) _items.RemoveLast();
            for (var i = 0; i < rotated; i++)
            {
                var node = _items.Last!;
                _items.RemoveLast();
                _items.AddFirst(node);
            }
            throw;
        }
        if (storage is not null)
        {
            storage.Commit(bytes);
            _committedNodeBytes += bytes;
        }
    }

    internal PyDeque Repeat(BigInteger count, MemoryGovernor governor, LythonSourceSpan span,
        LythonRuntime.ExecutionContext context)
    {
        context.CheckExecution(span);
        var length = RepeatedLength(count, span);
        var result = new PyDeque(MaxLength, governor, span);
        try
        {
            var bytes = (long)length * DequeNodeBytes;
            using var storage = governor.ReserveTemporary(bytes, span);
            var offset = Count == 0 ? 0 : (Count - length % Count) % Count;
            FillRepeatedNodes(result._items, length, offset, context, span);
            storage.Commit(bytes);
            result._committedNodeBytes = bytes;
            return result;
        }
        catch { result.DiscardUnpublishedStorage(); throw; }
    }

    private void FillRepeatedNodes(LinkedList<object> target, int length, int offset,
        LythonRuntime.ExecutionContext? context, LythonSourceSpan span)
    {
        var node = _items.First;
        for (var i = 0; i < offset; i++)
        {
            if ((i & 1023) == 0) context?.CheckExecution(span);
            node = node!.Next;
        }
        for (var i = 0; i < length; i++)
        {
            if ((i & 1023) == 0) context?.CheckExecution(span);
            target.AddLast(node!.Value);
            node = node.Next ?? _items.First;
        }
    }

    public int CountValue(object candidate, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        var count = 0;
        foreach (var item in _items)
        {
            if (LythonRuntime.MembershipEquals(item, candidate, context, span))
            {
                count++;
            }
        }

        return count;
    }

    public int IndexOf(object candidate, int start, int stop, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        var index = 0;
        foreach (var item in _items)
        {
            if (index >= start && index < stop && LythonRuntime.MembershipEquals(item, candidate, context, span))
            {
                return index;
            }

            index++;
        }

        return -1;
    }

    public async ValueTask<int> CountValueAsync(object candidate, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        var count = 0;
        foreach (var item in _items)
        {
            if (await LythonRuntime.MembershipEqualsAsync(item, candidate, context, span).ConfigureAwait(false))
            {
                count++;
            }
        }

        return count;
    }

    public async ValueTask<int> IndexOfAsync(object candidate, int start, int stop, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        var index = 0;
        foreach (var item in _items)
        {
            if (index >= start && index < stop && await LythonRuntime.MembershipEqualsAsync(item, candidate, context, span).ConfigureAwait(false))
            {
                return index;
            }

            index++;
        }

        return -1;
    }

    public ValueTask<bool> RemoveValueAsync(object candidate, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
        => RemoveValueCoreAsync(candidate, context, span, true);

    public void Insert(int index, object value, LythonRuntime.ExecutionContext? context = null, LythonSourceSpan? span = null)
    {
        if (MaxLength == _items.Count)
        {
            throw new PyDequeFullException("deque already at its maximum size");
        }

        ReserveNode();
        try
        {
            context?.CheckExecution(span ?? _allocationSpan);
            if (MaxLength == _items.Count)
                throw new PyDequeFullException("deque already at its maximum size");
            if (index < 0) index += _items.Count;
            if (index <= 0)
            {
                _items.AddFirst(value);
            }
            else if (index >= _items.Count)
            {
                _items.AddLast(value);
            }
            else
            {
                _items.AddBefore(GetNodeAt(index), value);
            }
        }
        catch (Exception)
        {
            ReleaseNode();
            throw;
        }
    }

    public bool RemoveValue(object candidate, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
        => RemoveValueCoreAsync(candidate, context, span, false).GetAwaiter().GetResult();

    private async ValueTask<bool> RemoveValueCoreAsync(object candidate, LythonRuntime.ExecutionContext context,
        LythonSourceSpan span, bool asynchronous)
    {
        using var traversal = _items.GetEnumerator();
        var hasItem = traversal.MoveNext();
        for (var index = 0; hasItem; index++)
        {
            var matches = asynchronous
                ? await LythonRuntime.MembershipEqualsAsync(traversal.Current, candidate, context, span).ConfigureAwait(false)
                : LythonRuntime.MembershipEquals(traversal.Current, candidate, context, span);
            context.CheckExecution(span);
            // Advancing the existing BCL enumerator validates mutation before
            // removing a live position. Guest errors above keep their priority.
            try { hasItem = traversal.MoveNext(); }
            catch (InvalidOperationException) { throw new LythonRuntimeException("IndexError", "deque mutated during iteration", span); }
            if (matches) { RemoveAt(index); return true; }
        }
        return false;
    }

    public void Reverse(LythonRuntime.ExecutionContext? context = null, LythonSourceSpan? span = null)
    {
        // Swap values in place: the node count never changes, so no charging
        // is needed and no snapshot array escapes ownership.
        if (_items.Count <= 1)
        {
            return;
        }

        var forward = _items.First.RequireNotNull();
        var backward = _items.Last.RequireNotNull();
        for (var i = 0; i < _items.Count / 2; i++)
        {
            if ((i & 1023) == 0) context?.CheckExecution(span);
            (forward.Value, backward.Value) = (backward.Value, forward.Value);
            forward = forward.Next.RequireNotNull();
            backward = backward.Previous.RequireNotNull();
        }
    }

    public void Rotate(BigInteger offset, LythonRuntime.ExecutionContext? context = null, LythonSourceSpan? span = null)
    {
        if (_items.Count == 0 || offset == 0)
        {
            return;
        }

        var steps = (int)(offset % _items.Count);
        if (steps > _items.Count / 2)
        {
            steps -= _items.Count;
        }
        else if (steps < -_items.Count / 2)
        {
            steps += _items.Count;
        }

        if (steps > 0)
        {
            // Rotate reuses nodes: pop and re-add balance exactly, so keep the
            // committed charge flat instead of releasing and re-reserving.
            for (var i = 0; i < steps; i++)
            {
                if ((i & 1023) == 0) context?.CheckExecution(span);
                var moved = _items.Last.RequireNotNull();
                _items.Remove(moved);
                _items.AddFirst(moved);
            }
        }
        else if (steps < 0)
        {
            for (var i = 0; i > steps; i--)
            {
                if ((i & 1023) == 0) context?.CheckExecution(span);
                var moved = _items.First.RequireNotNull();
                _items.Remove(moved);
                _items.AddLast(moved);
            }
        }
    }

    public void Clear()
    {
        _items.Clear();
        var bytes = _committedNodeBytes;
        _committedNodeBytes = 0;
        if (bytes > 0) _memoryGovernor!.Release(bytes);
    }

    public object GetItem(int index) => GetNodeAt(index).Value;

    public object GetIndex(int index) => GetItem(index);

    public object GetSlice(IEnumerable<int> indices)
        => throw new LythonRuntimeException("TypeError", "sequence index must be integer, not 'slice'", _allocationSpan);

    public object CreateSlice(IEnumerable<object> items)
        => throw new LythonRuntimeException("TypeError", "sequence index must be integer, not 'slice'", _allocationSpan);

    public void SetItem(int index, object value) => SetIndex(index, value);

    public void SetIndex(int index, object value)
    {
        var node = GetNodeAt(index);
        if (ReferenceEquals(node.Value, value))
        {
            return;
        }

        node.Value = value;
    }

    public void RemoveAt(int index)
    {
        var node = GetNodeAt(index);
        _items.Remove(node);
        ReleaseNode();
    }

    public bool IsTruthy() => Count != 0;

    public IEnumerable<object> Iterate() => _items;

    public PyString RenderPython(PyRenderingContext context)
    {
        var suffix = MaxLength is null ? "])" : $"], maxlen={MaxLength.Value})";
        return PyRendering.JoinRenderedReprValues("deque([", _items, suffix, context);
    }

    public PyString RenderInterpolated(PyRenderingContext context)
    {
        var suffix = MaxLength is null ? "])" : $"], maxlen={MaxLength.Value})";
        return PyRendering.JoinRenderedReprValues("deque([", _items, suffix, context);
    }

    public IEnumerator<object> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private void ReserveNode()
    {
        if (_memoryGovernor is null)
        {
            return;
        }

        _memoryGovernor.Reserve(DequeNodeBytes, _allocationSpan);
        _memoryGovernor.Commit(DequeNodeBytes);
        _committedNodeBytes += DequeNodeBytes;
    }

    private void ReleaseNode()
    {
        // Only release when a matching reservation is actually held: ungoverned
        // nodes and attach-time ownership both converge here.
        if (_memoryGovernor is null || _committedNodeBytes < DequeNodeBytes)
        {
            return;
        }

        _committedNodeBytes -= DequeNodeBytes;
        _memoryGovernor.Release(DequeNodeBytes);
    }

    // Releases every shell and node charge when construction
    // aborts: the orphaned deque publishes nothing.
    internal void DiscardUnpublishedStorage()
    {
        _items.Clear();
        var release = CommittedStorageBytes;
        _committedNodeBytes = 0;
        _shellCharged = false;
        if (release > 0) _memoryGovernor!.Release(release);
    }

    private LinkedListNode<object> GetNodeAt(int index)
    {
        if (index < _items.Count / 2)
        {
            var forward = _items.First.RequireNotNull();
            for (var i = 0; i < index; i++)
            {
                forward = forward.Next.RequireNotNull();
            }

            return forward;
        }

        var backward = _items.Last.RequireNotNull();
        for (var i = _items.Count - 1; i > index; i--)
        {
            backward = backward.Previous.RequireNotNull();
        }

        return backward;
    }

}
