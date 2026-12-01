using Lokad.Lython.Runtime.Calls;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal partial class PyDict : IEnumerable<KeyValuePair<object, object>>, IPyDictStorage, IPyTruthyValue, IPyIterableValue, IPyRenderableValue, IPySizedValue, IChainMapSource, IPyOwnershipSnapshot
{
    private IPyDictStorage _items;
    private MemoryGovernor? _memoryGovernor;
    private LythonSourceSpan? _allocationSpan;
    private int _version;
    private readonly bool _keysOnly;
    internal static readonly LythonSourceSpan UnknownKeySpan = new(0, 0, 0, 0);
    internal void NotifyNamespaceMutation() => _version++;

    public PyDict() : this(0, null, null) { }
    public PyDict(MemoryGovernor governor) : this(governor, null) { }
    public PyDict(MemoryGovernor governor, LythonSourceSpan? allocationSpan) : this(0, governor, allocationSpan) { }
    internal PyDict(IPyDictStorage storage, MemoryGovernor governor, LythonSourceSpan allocationSpan)
    { _items = storage; _memoryGovernor = governor; _allocationSpan = allocationSpan; }
    internal PyDict(int capacity, MemoryGovernor? governor, LythonSourceSpan? allocationSpan, bool keysOnly = false)
    {
        _memoryGovernor = governor; _allocationSpan = allocationSpan;
        _keysOnly = keysOnly;
        InitializeNativeStorage(capacity, governor, allocationSpan);
        _items = this;
    }
    public PyDict(PyDict other) : this(other, other._memoryGovernor, other._allocationSpan) { }
    public PyDict(PyDict other, MemoryGovernor governor) : this(other, governor, null) { }
    public PyDict(PyDict other, MemoryGovernor? governor, LythonSourceSpan? allocationSpan)
        : this(other._nativeItems is null ? other.Count
            : other._recordKeys is null ? other._nativeItems.Length : other.RecordValueSlots.Length,
            governor, allocationSpan, other._keysOnly)
    {
        try
        {
            if (other._nativeItems is not null)
            {
                // Admission can reenter and grow the source. Keep both owners
                // funded and size the private copy before reading any entries.
                if (other._nativeCount > _nativeItems!.Length)
                {
                    EnsureNativeCapacity(other._nativeCount, governor, allocationSpan);
                    if (other._nativeCount > _nativeItems.Length)
                        throw RuntimeErrors.Runtime("dictionary changed size during copy", allocationSpan);
                }
                other.MaterializeNativeValues(allocationSpan);
                if (other._recordKeys is not null || other._nativeItems.Length != _nativeItems.Length)
                    other.CopyNativeStorage(_nativeItems, _nativeValues, allocationSpan);
                else
                {
                    // Equal capacities preserve bucket positions and links.
                    var context = PyStructuralGuard.AmbientContext;
                    for (var offset = 0; offset < other._nativeItems.Length;)
                    {
                        context?.CheckExecution(allocationSpan);
                        var count = Math.Min(4096, other._nativeItems.Length - offset);
                        Array.Copy(other._nativeItems, offset, _nativeItems, offset, count);
                        if (_nativeValues is not null)
                            Array.Copy(other._nativeValues!, offset, _nativeValues, offset, count);
                        offset += count;
                    }
                }
                _nativeCount = other._nativeCount;
                _nativeProtocolCount = other._nativeProtocolCount;
                _nativeSequence = other._nativeSequence;
            }
            else CopyNativeEntries(other._items.Entries, governor, allocationSpan);
        }
        catch { RefundAbortedConstruction(); throw; }
    }

    public int Count => _items.Count;
    object IChainMapSource.Underlying => this;
    internal long CommittedStorageBytes => _items.CommittedBytes;
    public int Length => Count;
    internal bool HasProtocolKeys => _nativeItems is null ? _items.HasProtocolKeys : _nativeProtocolCount != 0;

    internal PyDict? PrepareExpandedKeywords(FunctionBindingPlan plan, LythonRuntime.ExecutionContext context,
        LythonSourceSpan mappingSpan, LythonSourceSpan callSpan, bool freshMapping)
    {
        if (!SupportsNativeStringReads) return null;
        var version = _version;
        var layout = !freshMapping && _recordKeys is { } keys && keys.Count == _nativeCount &&
            ReferenceEquals(_memoryGovernor, context.MemoryGovernor) ? keys : null;
        var copy = freshMapping ? null : layout?.CreateRecord(context, mappingSpan, _nativeCount)
            ?? new PyDict(Count, context.MemoryGovernor, mappingSpan);
        var output = copy ?? this;
        var transferred = false;
        try
        {
            // Copy admission can reenter and change an exposed source. A fresh
            // display already owns its final capacity and has no other users.
            context.CheckExecution(mappingSpan);
            if (version != _version || !SupportsNativeStringReads ||
                layout is not null && !ReferenceEquals(layout, _recordKeys)) return null;
            // A shared layout already proves that all keys are strings.
            // Scan it only if a key can collide with a named parameter.
            if (layout is null || plan.PositionalOnlyCount < plan.NamedLayoutCount)
            {
                var conflicting = -1;
                for (var i = 0; i < NativeExtent; i++)
                {
                    if ((i & 1023) == 0) context.CheckExecution(mappingSpan);
                    if (!IsNativeLive(i)) continue;
                    var entry = _nativeItems![i];
                    if (entry.Key is not PyString key) throw RuntimeErrors.Type("keywords must be strings", mappingSpan);
                    if (conflicting < 0)
                        _ = plan.TryGetKeywordIndex(key, context, callSpan, out conflicting);
                    if (copy is not null && layout is null) copy.AppendNativeItem(key, ReadNativeValue(i), entry.Hash);
                }
                // Mapping errors precede binder errors even when a collision was
                // found in an earlier entry. Every bindable parameter is filled.
                if (conflicting >= 0)
                    throw CallErrors.MultipleValues(plan.CallableKind, plan.CallableName, plan.NameAt(conflicting), callSpan);
            }
            if (layout is not null)
            {
                // Keys and their order are funded by the existing execution
                // layout. The forwarded argument owns an independent value array.
                for (var offset = 0; offset < _nativeCount;)
                {
                    context.CheckExecution(mappingSpan);
                    var count = Math.Min(1024, _nativeCount - offset);
                    RecordValueSlots.Slice(offset, count).CopyTo(copy!._nativeValues.AsSpan(offset, count));
                    offset += count;
                }
                copy!._nativeCount = _nativeCount;
            }
            context.CheckExecution(callSpan);
            transferred = true;
            return output;
        }
        finally { if (!transferred) output.DiscardUnpublishedStorage(); }
    }
    // Check after argument evaluation: a guest callback may have inserted a
    // protocol key. This is the same native proof used by subscript execution.
    internal bool CanReadKeySynchronously(object key) => key is PyString && !HasProtocolKeys;

    // Defer lexical-context construction only while mutation cannot enter a
    // host admission hook or a guest key protocol. Growth uses the ordinary path.
    internal bool TryWriteKeyWithoutAdmission(object key, object value, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        var governor = context.MemoryGovernor;
        if (key is not PyString text || _nativeItems is null || HasProtocolKeys ||
            !ReferenceEquals(_memoryGovernor, governor)) return false;
        var hash = HashNativeString(text, context, span);
        var index = FindNativeIndex(key, hash, context, span);
        if (index < 0 && (_recordKeys is not null || _nativeCount == _nativeItems.Length)) return false;
        var before = _nativeCount;
        PublishNativeValue(index, key, value, hash, protocol: false, replaceExisting: true);
        if (_nativeCount != before) _version++;
        return true;
    }
    public MemoryGovernor? OwnerMemoryGovernor => _memoryGovernor;
    bool IPyOwnershipSnapshot.TrySnapshotOwnership(out long chargeBytes)
        => OwnershipSnapshot.Owned(OwnerMemoryGovernor, CommittedStorageBytes, out chargeBytes);
    public LythonSourceSpan? AllocationSpan => _allocationSpan;
    public IEnumerable<object> Keys => EnumerateKeys(_version);
    private IEnumerable<object> EnumerateKeys(int expectedVersion)
    {
        using var enumerator = _items.Keys.GetEnumerator();
        while (true)
        {
            EnsureUnmodified(expectedVersion);
            if (!enumerator.MoveNext()) yield break;
            yield return enumerator.Current;
        }
    }
    public IEnumerable<object> Values => EnumerateValues(_version);
    private IEnumerable<object> EnumerateValues(int expectedVersion)
    {
        using var enumerator = _items.Values.GetEnumerator();
        while (true)
        {
            EnsureUnmodified(expectedVersion);
            if (!enumerator.MoveNext()) yield break;
            yield return enumerator.Current;
        }
    }
    public IEnumerable<KeyValuePair<object, object>> Items => this;
    public object GetItem(object key) => _items.GetRequired(key);

    private LythonRuntime.ExecutionContext? ActiveProtocolContext()
        => PyStructuralGuard.GuestDispatchSuppressed ? null : PyStructuralGuard.AmbientContext;
    private LythonSourceSpan QuerySpan => PyStructuralGuard.AmbientSpan ?? _allocationSpan ?? UnknownKeySpan;

    public bool TryGetValue(object key, [MaybeNullWhen(false)] out object value)
    {
        if (_nativeItems is null) return TryGetBridgeValue(key, ActiveProtocolContext(), QuerySpan, out value);
        var context = ActiveProtocolContext();
        var span = QuerySpan;
        var (hash, protocol) = PrepareQueryKey(key, context, span);
        var index = ResolveNativeKey(key, hash, protocol, context, span);
        value = index < 0 ? PyNone.Instance : ReadNativeValue(index);
        return index >= 0;
    }
    public bool TryGetValue(object key, [MaybeNullWhen(false)] out object value,
        LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        if (_nativeItems is null) return TryGetBridgeValue(key, context, span, out value);
        int index;
        if (key is PyString text && !HasProtocolKeys)
            index = FindNativeIndex(text, HashNativeString(text, context, span), context, span);
        else
        {
            using var ambient = PyStructuralGuard.PushAmbient(context, span);
            var (hash, protocol) = PrepareQueryKey(key, context, span);
            index = ResolveNativeKey(key, hash, protocol, context, span);
        }
        value = index < 0 ? PyNone.Instance : ReadNativeValue(index);
        return index >= 0;
    }
    internal ValueTask<(bool Found, object Value)> TryGetKeyAsync(
        object key, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        if (!CanReadKeySynchronously(key)) return ReadProtocolKeyAsync(key, context, span);
        context.CheckExecution(span);
        var found = TryGetValue(key, out var value, context, span);
        return new((found, value ?? PyNone.Instance));
    }

    private async ValueTask<(bool Found, object Value)> ReadProtocolKeyAsync(
        object key, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        var prepared = await PyHashProtocols.PrepareKeyHashAsync(key, context, span).ConfigureAwait(false);
        context.CheckExecution(span);
        var hash = MixNativeHash(prepared.Hash);
        if (_nativeItems is not null && !HasProtocolKeys && !prepared.Protocol)
        {
            var nativeIndex = FindNativeIndex(key, hash, context, span);
            return nativeIndex < 0 ? (false, PyNone.Instance) : (true, ReadNativeValue(nativeIndex));
        }
        if (_nativeItems is null)
        {
            var stored = await ResolveBridgeKeyAsync(key, hash, prepared.Protocol, context, span, asynchronous: true).ConfigureAwait(false);
            context.CheckExecution(span);
            using var ambient = PyStructuralGuard.PushAmbient(context, span);
            return stored is not null && _items.TryGetValue(stored, out var found) ? (true, found) : (false, PyNone.Instance);
        }
        var index = await ResolveNativeKeyAsync(key, hash, prepared.Protocol, context, span).ConfigureAwait(false);
        context.CheckExecution(span);
        return index < 0 ? (false, PyNone.Instance) : (true, ReadNativeValue(index));
    }

    internal ValueTask<bool> ContainsKeyAsync(object key, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        var found = TryGetKeyAsync(key, context, span);
        return found.IsCompletedSuccessfully ? new(found.Result.Found) : AwaitFound(found);

        static async ValueTask<bool> AwaitFound(ValueTask<(bool Found, object Value)> pending)
            => (await pending.ConfigureAwait(false)).Found;
    }

    internal bool TryGetStringValue(string name, MemoryGovernor governor, LythonSourceSpan? span,
        LythonRuntime.ExecutionContext? context, [MaybeNullWhen(false)] out object value)
    {
        var key = PyString.FromString(name, governor, span);
        var mayEscape = HasProtocolKeys;
        try { return context is null ? TryGetValue(key, out value) : TryGetValue(key, out value, context, span ?? new(0, 0, 0, 0)); }
        finally { if (!mayEscape) governor.RefundUnpublishedValue(key); }
    }

    internal async ValueTask<(bool Found, object Value)> TryGetStringValueAsync(string name,
        LythonRuntime.ExecutionContext context, LythonSourceSpan span)
    {
        var governor = context.MemoryGovernor;
        var key = PyString.FromString(name, governor, span);
        var mayEscape = HasProtocolKeys;
        try { return await TryGetKeyAsync(key, context, span).ConfigureAwait(false); }
        finally { if (!mayEscape) governor.RefundUnpublishedValue(key); }
    }

    internal void SetStringItem(string name, object value, MemoryGovernor governor, LythonSourceSpan? span)
    {
        var key = PyString.FromString(name, governor, span);
        var mayEscape = HasProtocolKeys;
        var before = Count;
        try { SetItem(key, value); }
        finally { if (!mayEscape && Count == before) governor.RefundUnpublishedValue(key); }
    }

    internal bool TryAddNativeString(PyString key, object value, LythonRuntime.ExecutionContext context, LythonSourceSpan span)
        => WritePrivateNativeString(key, value, context, span, replaceExisting: false);

    // A builder owns its dictionary exclusively until publication. The input
    // key and every existing key are native strings. No guest comparison can
    // run, and admission cannot change this table during its own construction.
    private bool WritePrivateNativeString(PyString key, object value, LythonRuntime.ExecutionContext context,
        LythonSourceSpan span, bool replaceExisting)
    {
        var hash = HashNativeString(key, context, span);
        var index = FindNativeIndex(key, hash, context, span);
        if (index >= 0)
        {
            if (replaceExisting) StoreNativeValue(index, value);
            return false;
        }
        AppendNativeItem(key, value, hash, context: context);
        _version++;
        return true;
    }

    public bool ContainsKey(object key) => TryGetValue(key, out _);
    public void SetItem(object key, object value)
    {
        _memoryGovernor?.ThrowIfAdmissionFailed();
        var before = Count;
        try
        {
            if (_nativeItems is null)
            {
                var bridgeContext = ActiveProtocolContext();
                if (bridgeContext is null) { if (!_items.TrySetExisting(key, value)) _items.AddNew(key, value); return; }
                var (bridgeHash, bridgeProtocol) = PrepareQueryKey(key, bridgeContext, QuerySpan);
                var stored = ResolveBridgeKeyAsync(key, bridgeHash, bridgeProtocol, bridgeContext, QuerySpan, asynchronous: false).GetAwaiter().GetResult();
                if (stored is not null) _items.TrySetExisting(stored, value);
                else _items.AddNew(key, value, bridgeHash);
                return;
            }
            var context = ActiveProtocolContext();
            var span = QuerySpan;
            var (hash, protocol) = PrepareQueryKey(key, context, span);
            SetNativeValue(key, value, hash, protocol, context, span, replaceExisting: true);
        }
        finally { if (Count > before) _version++; }
    }
    internal void AddKeysFrom(PyDict source, LythonRuntime.ExecutionContext? context, LythonSourceSpan span)
    {
        var expectedVersion = source._version;
        using var retained = _memoryGovernor?.ReserveTemporary(source.CommittedStorageBytes, span);
        if (_nativeItems is not null && source._nativeItems is not null)
        {
            for (var i = 0; i < source.NativeExtent; i++)
            {
                context?.CheckExecution(span);
                source.EnsureUnmodified(expectedVersion);
                if (!source.IsNativeLive(i)) continue;
                var entry = source._nativeItems[i];
                var before = Count;
                try { SetNativeValue(entry.Key!, PyNone.Instance, entry.Hash, entry.Protocol, context, span, replaceExisting: false); }
                finally { if (Count > before) _version++; }
                source.EnsureUnmodified(expectedVersion);
            }
            return;
        }
        foreach (var pair in source)
        {
            context?.CheckExecution(span);
            if (context is null ? !TryGetValue(pair.Key, out _) : !TryGetValue(pair.Key, out _, context, span)) SetItem(pair.Key, PyNone.Instance);
        }
    }
    internal object SetDefault(object key, object value, MemoryGovernor governor, LythonSourceSpan span)
    {
        var context = ActiveProtocolContext();
        if (_nativeItems is null)
        {
            var (bridgeHash, bridgeProtocol) = PrepareQueryKey(key, context, span);
            var stored = ResolveBridgeKeyAsync(key, bridgeHash, bridgeProtocol, context, span, asynchronous: false).GetAwaiter().GetResult();
            if (stored is not null && _items.TryGetValue(stored, out var existing)) return existing;
            var before = Count;
            try { _items.AddNew(key, value, bridgeHash); }
            finally { if (Count > before) _version++; }
            return value;
        }
        var (hash, protocol) = PrepareQueryKey(key, context, span);
        PrepareNativeKeyMutation(key, hash, protocol);
        var index = ResolveNativeKey(key, hash, protocol, context, span);
        if (index >= 0) return ReadNativeValue(index);
        AttachMemoryGovernor(governor, span);
        AppendNativeItem(key, value, hash, protocol);
        _version++;
        return value;
    }
    public void AttachMemoryGovernor(MemoryGovernor governor) => AttachMemoryGovernor(governor, null);
    public void AttachMemoryGovernor(MemoryGovernor governor, LythonSourceSpan? allocationSpan)
    {
        if (_memoryGovernor is not null) { _allocationSpan ??= allocationSpan; return; }
        var span = _allocationSpan ?? allocationSpan;
        using var overlap = governor.ReserveTemporary(_nativeItems is null
            ? checked(16L * Count) : _nativeItems.Length == 0 ? 0 : checked((_keysOnly ? 32L : 64L) + (NativeKeyBytes + (_keysOnly ? 0 : 8L)) * _nativeItems.Length), span);
        var storage = new PyDict(this, governor, span);
        _nativeItems = storage._nativeItems;
        _nativeValues = storage._nativeValues;
        _nativeCount = storage._nativeCount;
        _nativeProtocolCount = storage._nativeProtocolCount;
        _nativeSequence = storage._nativeSequence;
        _nativeCommittedBytes = storage._nativeCommittedBytes;
        storage._nativeItems = null;
        storage._nativeValues = null;
        storage._nativeCount = 0;
        storage._nativeCommittedBytes = 0;
        _items = this;
        _memoryGovernor = governor;
        _allocationSpan = span;
    }

    // Native cleanup resolves the retained entry by identity without guest code.
    internal void RemoveStoredKey(object key)
    {
        if (_nativeItems is null) { if (_items.Remove(key)) _version++; return; }
        var index = FindNativeIdentity(key);
        if (index < 0 && !PyHashProtocols.NeedsProtocolKey(key)) index = FindNativeIndex(key);
        if (index >= 0) { RemoveNativeAt(index); _version++; }
    }
    public bool Remove(object key) => TryRemove(key, out _);
    public bool TryRemove(object key, [MaybeNullWhen(false)] out object value)
    {
        if (_nativeItems is null)
        {
            var bridgeContext = ActiveProtocolContext();
            var (bridgeHash, bridgeProtocol) = PrepareQueryKey(key, bridgeContext, QuerySpan);
            var stored = ResolveBridgeKeyAsync(key, bridgeHash, bridgeProtocol, bridgeContext, QuerySpan, asynchronous: false).GetAwaiter().GetResult();
            if (stored is null || !_items.TryGetValue(stored, out value)) { value = PyNone.Instance; return false; }
            if (_items.Remove(stored)) _version++;
            return true;
        }
        var context = ActiveProtocolContext();
        var span = QuerySpan;
        var (hash, protocol) = PrepareQueryKey(key, context, span);
        var index = ResolveNativeKey(key, hash, protocol, context, span);
        if (index < 0) { value = PyNone.Instance; return false; }
        value = ReadNativeValue(index);
        RemoveNativeAt(index); _version++;
        return true;
    }
    public bool TryRemoveLast([MaybeNullWhen(false)] out object key, [MaybeNullWhen(false)] out object value)
    {
        if (_nativeItems is not null)
        {
            if (_nativeCount == 0) { key = value = PyNone.Instance; return false; }
            var index = NativeExtent - 1;
            while (!IsNativeLive(index)) index--;
            key = _nativeItems[index].Key!; value = ReadNativeValue(index);
            RemoveNativeAt(index); _version++;
            return true;
        }
        key = value = PyNone.Instance;
        var found = false;
        foreach (var pair in this) { key = pair.Key; value = pair.Value; found = true; }
        if (found) RemoveStoredKey(key);
        return found;
    }
    public void Clear()
    {
        if (Count == 0) return;
        _items.Clear(); _version++;
    }

    public bool IsTruthy() => Count != 0;

    public IEnumerable<object> Iterate() => Keys;

    public PyIteratorBase CreateReversedKeysIterator(ExecutionState state, LythonSourceSpan span)
        => CreateReversedIterator(ReversedProjection.Keys, state, span);

    public PyIteratorBase CreateReversedItemsIterator(ExecutionState state, LythonSourceSpan span)
        => CreateReversedIterator(ReversedProjection.Items, state, span);

    public PyIteratorBase CreateReversedValuesIterator(ExecutionState state, LythonSourceSpan span)
        => CreateReversedIterator(ReversedProjection.Values, state, span);

    private enum ReversedProjection { Keys, Items, Values }

    private PyIteratorBase CreateReversedIterator(ReversedProjection projection, ExecutionState state, LythonSourceSpan span)
    {
        if (_nativeItems is not null) return new ReversedIterator(this, projection, state, span, null);

        // Namespace bridges have no reverse index. Retain the ordered key labels
        // only, and let each pull resolve its live value from the actual store.
        var version = _version;
        var count = Count;
        if (count == 0) return new ReversedIterator(this, projection, state, span, []);
        var bytes = checked(32L + 8L * count);
        using var funding = state.MemoryGovernor.ReserveTemporary(bytes, span);
        state.CheckExecution(span);
        EnsureUnmodified(version);

        var keys = new object[count];
        var index = 0;
        foreach (var key in Keys)
        {
            if ((index & 1023) == 0) state.CheckExecution(span);
            EnsureUnmodified(version);
            keys[index++] = key;
        }

        EnsureUnmodified(version);
        var iterator = new ReversedIterator(this, projection, state, span, keys);
        funding.Commit(bytes);
        return iterator;
    }

    private sealed class ReversedIterator(
        PyDict owner, ReversedProjection projection, ExecutionState state, LythonSourceSpan span, object[]? bridgeKeys)
        : PyIteratorBase
    {
        private PyDict? _owner = owner;
        private object[]? _bridgeKeys = bridgeKeys;
        private readonly int _version = owner._version;
        private int _next = (bridgeKeys?.Length ?? owner.NativeExtent) - 1;
        private int _remaining = owner.Count;
        private int _sharedExtent = owner._recordKeys is null ? 0 : owner.NativeExtent;

        public override PyIterationResult TryMoveNext()
        {
            var dictionary = _owner;
            if (dictionary is null) return PyIterationResult.End;
            dictionary.EnsureUnmodified(_version);

            if (_bridgeKeys is { } keys)
            {
                if (_next < 0) return Exhaust();
                var key = keys[_next--];
                if (projection == ReversedProjection.Keys) return PyIterationResult.Yield(key);

                var value = dictionary._items.GetRequired(key);
                dictionary.EnsureUnmodified(_version);
                return YieldValue(key, value);
            }

            if (_remaining == 0) return Exhaust();

            // Growth may compact a shared layout without changing the set of
            // live entries. Compare extents since the table can then be shared
            // again between two pulls.
            if (_sharedExtent != 0 && dictionary.NativeExtent != _sharedExtent)
            {
                _next = _remaining - 1;
                _sharedExtent = 0;
            }

            while (_next >= 0)
            {
                var index = _next--;
                if (dictionary.IsNativeLive(index))
                {
                    _remaining--;
                    var key = dictionary._nativeItems![index].Key!;
                    if (projection == ReversedProjection.Keys) return PyIterationResult.Yield(key);
                    return YieldValue(key, dictionary.ReadNativeValue(index));
                }
                if ((index & 1023) == 0) state.CheckExecution(span);
            }

            return Exhaust();
        }

        private PyIterationResult YieldValue(object key, object value)
            => PyIterationResult.Yield(projection == ReversedProjection.Values
                ? value : new PyTuple([key, value], state.MemoryGovernor, span));

        private PyIterationResult Exhaust()
        {
            _owner = null;
            _bridgeKeys = null;
            return PyIterationResult.End;
        }

        public override PyString RenderPython(PyRenderingContext context) => PyString.FromString("<reversed object>");
    }

    public PyString RenderPython(PyRenderingContext context) => PyRendering.ToReprPyString(this, context);

    public PyString RenderInterpolated(PyRenderingContext context) => PyRendering.ToReprPyString(this, context);

    public ItemEnumerator GetEnumerator() => new(this);

    public struct ItemEnumerator(PyDict dictionary) : IEnumerator<KeyValuePair<object, object>>
    {
        private ItemCursor _cursor = new(dictionary);
        private KeyValuePair<object, object> _current;

        public readonly KeyValuePair<object, object> Current => _current;
        readonly object System.Collections.IEnumerator.Current => _current;
        public bool MoveNext() => _cursor.MoveNext(out _current);
        public readonly void Dispose() => _cursor.Dispose();
        readonly void System.Collections.IEnumerator.Reset() => throw new NotSupportedException();
    }

    internal struct ItemCursor(PyDict dictionary)
    {
        private readonly PyDict _dictionary = dictionary;
        private readonly int _version = dictionary._version;
        private int _next;
        private IEnumerator<KeyValuePair<object, object>>? _bridge;

        internal bool MoveNext(out KeyValuePair<object, object> pair,
            LythonRuntime.ExecutionContext? context = null, LythonSourceSpan? span = null)
        {
            _dictionary.EnsureUnmodified(_version);
            if (_bridge is null && _dictionary._nativeItems is not null)
                return _dictionary.TryTakeNativeEntry(ref _next, out pair, context, span);

            _bridge ??= _dictionary._items.Entries.GetEnumerator();
            if (_bridge.MoveNext())
            {
                pair = _bridge.Current;
                return true;
            }
            pair = default;
            return false;
        }

        internal readonly void Dispose() => _bridge?.Dispose();
    }

    IEnumerator<KeyValuePair<object, object>> IEnumerable<KeyValuePair<object, object>>.GetEnumerator() => GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    internal void DiscardUnpublishedStorage()
    {
        RefundAbortedConstruction(); _items = null!; _nativeItems = null; _nativeValues = null;
    }
    private void RefundAbortedConstruction()
    {
        var release = ReleaseNativeStorage();
        if (release > 0) _memoryGovernor!.Release(release);
    }
    private void EnsureUnmodified(int expectedVersion)
    {
        if (_version != expectedVersion)
            throw new LythonRuntimeException("RuntimeError", "dictionary changed size during iteration", _allocationSpan);
    }
}
