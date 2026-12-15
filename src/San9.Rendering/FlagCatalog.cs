using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace San9.Rendering;

/// <summary>Enumerate the finite package catalog. Resolve extra flag keys on demand without expanding the palette.</summary>
public sealed class FlagCatalog<T>(IReadOnlyDictionary<string, T> source, Func<string, T?> resolve)
    : IReadOnlyDictionary<string, T> where T : class
{
    public int Count => source.Count;
    public IEnumerable<string> Keys => source.Keys;
    public IEnumerable<T> Values => source.Values;
    public IEnumerator<KeyValuePair<string, T>> GetEnumerator() => source.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public T this[string key] => Resolve(key) ?? source[key];
    public bool ContainsKey(string key) => source.ContainsKey(key) || Resolve(key) is not null;
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out T value)
    {
        value = Resolve(key);
        return value is not null || source.TryGetValue(key, out value);
    }

    private T? Resolve(string key) => FlagVisuals.IsFlag(key) ? resolve(key) : null;
}
