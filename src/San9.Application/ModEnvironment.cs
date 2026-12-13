using System.Collections.Immutable;

namespace San9.Application;

public sealed record ModIdentity(string Id, string Version, string Fingerprint);

/// <summary>The host resolves gameplay inputs once. Sessions retain an immutable copy for all persistence paths.</summary>
public static class ModEnvironment
{
    private static readonly AsyncLocal<Scope?> Local = new();
    private static Scope? _process;
    public static ImmutableList<ModIdentity> Current => Local.Value?.Mods ?? Volatile.Read(ref _process)?.Mods ?? [];

    /// <summary>For one headless run and its asynchronous work.</summary>
    public static IDisposable Use(IReadOnlyList<ModIdentity> mods)
    {
        var scope = new Scope(Freeze(mods), Local.Value, false);
        Local.Value = scope;
        return scope;
    }

    /// <summary>For the native client whose callbacks do not share an execution context.</summary>
    public static IDisposable UseProcess(IReadOnlyList<ModIdentity> mods)
    {
        var scope = new Scope(Freeze(mods), null, true);
        if (Interlocked.CompareExchange(ref _process, scope, null) is not null)
            throw new InvalidOperationException("进程已启用模组环境。");
        return scope;
    }

    private sealed class Scope(ImmutableList<ModIdentity> mods, Scope? previous, bool process) : IDisposable
    {
        internal ImmutableList<ModIdentity> Mods { get; } = mods;

        public void Dispose()
        {
            if (process) Interlocked.CompareExchange(ref _process, null, this);
            else if (Local.Value == this) Local.Value = previous;
        }
    }

    private static ImmutableList<ModIdentity> Freeze(IReadOnlyList<ModIdentity> mods)
    {
        var snapshot = mods.ToImmutableList();
        if (Validate(snapshot) is { } error) throw new ArgumentException(error, nameof(mods));
        return snapshot;
    }

    private static string? Validate(ImmutableList<ModIdentity> mods)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mod in mods)
            if (mod is null || string.IsNullOrWhiteSpace(mod.Id) || string.IsNullOrWhiteSpace(mod.Version) ||
                string.IsNullOrWhiteSpace(mod.Fingerprint) || !ids.Add(mod.Id))
                return "模组 ID 重复或缺少身份、版本、指纹。";
        return null;
    }

    internal static string? Mismatch(ImmutableList<ModIdentity>? required, ImmutableList<ModIdentity> active)
    {
        required ??= [];
        if (required.SequenceEqual(active)) return null;
        if (Validate(required) is { } invalid) return invalid;
        var missing = required.Select(m => m.Id).Except(active.Select(m => m.Id)).ToArray();
        if (missing.Length > 0) return $"缺少模组 {string.Join("、", missing)}。";
        var extra = active.Select(m => m.Id).Except(required.Select(m => m.Id)).ToArray();
        if (extra.Length > 0) return $"当前额外启用了模组 {string.Join("、", extra)}。";
        foreach (var (saved, current) in required.Zip(active))
        {
            if (saved.Id != current.Id) return $"模组顺序不符，需要 {saved.Id}，当前为 {current.Id}。";
            if (saved.Version != current.Version) return $"模组 {saved.Id} 需要版本 {saved.Version}，当前为 {current.Version}。";
            if (saved.Fingerprint != current.Fingerprint) return $"模组 {saved.Id} 的内容指纹不符。";
        }
        return null;
    }
}
