namespace San9.Rendering;

// Engine-independent ownership and byte-based eviction, shared by file textures and generated terrain.
public sealed class ResourceBudget<TKey, TValue>(long budget, Action<TValue> release) : IDisposable where TKey : notnull
{
    private sealed class Entry(TValue value, long bytes, long use)
    {
        public TValue Value = value;
        public long Bytes = bytes, Use = use;
        public int Pins;
    }
    private readonly Dictionary<TKey, Entry> _entries = [];
    private long _clock;
    public long Budget { get; } = budget;
    public long Bytes { get; private set; }
    public long PinnedBytes => _entries.Values.Where(e => e.Pins > 0).Sum(e => e.Bytes);
    public int Count => _entries.Count;
    public long Evictions { get; private set; }
    public IEnumerable<TKey> Keys => _entries.Keys;
    public bool Contains(TKey key) => _entries.ContainsKey(key);
    public TValue Get(TKey key) { var e = _entries[key]; e.Use = ++_clock; return e.Value; }
    public void Add(TKey key, TValue value, long bytes)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        var total = checked(Bytes + bytes);
        _entries.Add(key, new(value, bytes, ++_clock));
        Bytes = total;
    }
    public IDisposable Pin(TKey key)
    {
        var entry = _entries[key]; entry.Pins++; entry.Use = ++_clock;
        return new PinLease(() => { entry.Pins--; entry.Use = ++_clock; });
    }
    public void Trim()
    {
        if (Bytes <= Budget) return;
        foreach (var pair in _entries.Where(p => p.Value.Pins == 0).OrderBy(p => p.Value.Use).ToArray())
        {
            if (Bytes <= Budget) break;
            Evict(pair.Key);
        }
    }
    public void RemoveUnused(Func<TKey, bool> predicate)
    {
        foreach (var pair in _entries.Where(p => p.Value.Pins == 0 && predicate(p.Key)).ToArray())
            Evict(pair.Key);
    }
    private void Evict(TKey key)
    {
        if (!_entries.Remove(key, out var entry)) return;
        Bytes -= entry.Bytes;
        Evictions++;
        release(entry.Value);
    }
    public void Dispose() { foreach (var e in _entries.Values) release(e.Value); _entries.Clear(); Bytes = 0; }
    private sealed class PinLease(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
