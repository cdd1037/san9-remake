using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Packages;

namespace San9.Content.Mods;

public sealed record ModProfile(string[] Enabled)
{
    public Dictionary<string, string> Trusted { get; init; } = [];
    public Dictionary<string, Dictionary<string, JsonElement>> Settings { get; init; } = [];

    public Dictionary<string, Dictionary<string, JsonElement>> CopySettings() =>
        Settings.ToDictionary(p => p.Key, p => new Dictionary<string, JsonElement>(p.Value));
}

public sealed record ModProfiles(string Active, Dictionary<string, ModProfile> Profiles)
{
    public const string DefaultId = "default";
    public static ModProfiles Empty => new(DefaultId, new() { [DefaultId] = new([]) });
}

public record ModSelection(string Profile, InstalledMod[] Mods, string[] Untrusted)
{
    internal ModProfile Snapshot { get; init; } = new([]);
    public IReadOnlyDictionary<string, string> PluginFingerprints => Snapshot.Trusted;

    public void RequireTrust()
    {
        if (Untrusted.Length > 0) throw new InvalidDataException($"以下插件尚未受信任或文件已变化，请在模组管理中确认：{string.Join("、", Untrusted)}");
    }
}

public sealed record ModPlan(string Profile, InstalledMod[] Mods, Dictionary<string, string> Fingerprints,
    string[] Untrusted, string ContentHash) : ModSelection(Profile, Mods, Untrusted)
{
    public IEnumerable<InstalledMod> Gameplay => Mods.Where(m => Fingerprints.ContainsKey(m.Manifest.Id));
    public bool HasContent() => Mods.Any(m => File.Exists(Path.Combine(m.Directory, "patches.json")) ||
        Directory.Exists(Path.Combine(m.Directory, "files")));
}

public sealed partial class ModLibrary
{
    public static InstalledMod[] Sort(IEnumerable<InstalledMod> installed, IReadOnlyList<string> enabled)
    {
        // Collect required packages first. Optional ordering edges never enable a package.
        var groups = installed.ToLookup(m => m.Manifest.Id, StringComparer.Ordinal);
        var active = new Dictionary<string, InstalledMod>(StringComparer.Ordinal);
        if (enabled.Distinct().Count() != enabled.Count) throw new InvalidDataException("方案中存在重复模组。");
        var pending = new Queue<string>(enabled);
        while (pending.TryDequeue(out string? id))
        {
            if (active.ContainsKey(id)) continue;
            var mod = groups[id].Count() switch
            {
                1 => groups[id].Single(),
                0 => throw new InvalidDataException($"未安装模组 {id}。"),
                _ => throw new InvalidDataException($"存在同名模组 {id}，请移除重复版本。")
            };
            active.Add(id, mod);
            foreach (string dependency in mod.Manifest.Dependencies) pending.Enqueue(dependency);
        }

        var totals = active.Values.Where(m => m.Manifest.Type == "total").ToArray();
        if (totals.Length > 1) throw new InvalidDataException("每套方案只能启用一个整合包。");
        var order = new List<InstalledMod>(active.Count);
        var visiting = new HashSet<string>();
        var done = new HashSet<string>();
        void Visit(string id)
        {
            if (done.Contains(id)) return;
            if (!visiting.Add(id)) throw new InvalidDataException($"模组加载顺序存在循环：{id}");
            var mod = active[id];
            var manifest = mod.Manifest;
            if (manifest.Conflicts.FirstOrDefault(active.ContainsKey) is { } conflict)
                throw new InvalidDataException($"模组 {id} 与 {conflict} 冲突。");
            if (manifest.Type != "total" && totals.Length == 1) Visit(totals[0].Manifest.Id);
            foreach (string dependency in manifest.Dependencies) Visit(dependency);
            foreach (string other in manifest.LoadAfter)
                if (active.ContainsKey(other)) Visit(other);
            visiting.Remove(id);
            done.Add(id);
            order.Add(mod);
        }
        foreach (string id in enabled) Visit(id);
        return [.. order];
    }

    public ModPlan Resolve(string? profile = null, bool disabled = false)
    {
        if (disabled) return new("safe", [], [], [], "");
        var config = LoadProfiles();
        string name = profile ?? config.Active;
        if (!config.Profiles.TryGetValue(name, out var choice)) throw new InvalidDataException($"无此方案：{name}");
        return Plan(name, choice);
    }

    public ModPlan Plan(string name, ModProfile profile) => Describe(name, profile, SelectMods(name, profile));

    // Saving preferences only needs package metadata, effective options and exact code trust.
    public ModSelection PrepareSave(string name, ModProfile profile)
    {
        var (mods, snapshot) = ResolveSettings(profile, SelectMods(name, profile));
        var plugins = PluginHashes(mods);
        return new(name, mods, Untrusted(profile, plugins)) { Snapshot = snapshot with { Trusted = plugins } };
    }

    private InstalledMod[] SelectMods(string name, ModProfile profile)
    {
        CheckId(name);
        if (name == "safe") throw new InvalidDataException("safe 为无模组恢复模式保留。");
        if (profile.Enabled.Length == 0) return [];
        var errors = new List<string>();
        var installed = Discover(errors);
        try { return Sort(installed, profile.Enabled); }
        catch (InvalidDataException ex) when (errors.Count > 0)
        {
            throw new InvalidDataException(ex.Message + Environment.NewLine + string.Join(Environment.NewLine, errors), ex);
        }
    }

    private static ModPlan Describe(string name, ModProfile profile, InstalledMod[] mods)
    {
        var (resolved, snapshot) = ResolveSettings(profile, mods);
        var (gameplay, plugins, content) = Fingerprint(resolved);
        return new(name, resolved, gameplay, Untrusted(profile, plugins), content)
            { Snapshot = snapshot with { Trusted = plugins } };
    }

    private static string[] Untrusted(ModProfile profile, Dictionary<string, string> plugins) =>
        [.. plugins.Where(p => profile.Trusted.GetValueOrDefault(p.Key) != p.Value).Select(p => p.Key)];

    private static (InstalledMod[] Mods, ModProfile Snapshot) ResolveSettings(ModProfile profile, InstalledMod[] mods)
    {
        var settings = profile.CopySettings();
        var resolved = new InstalledMod[mods.Length];
        for (int i = 0; i < mods.Length; i++)
        {
            var mod = mods[i];
            var values = ModSettings.Resolve(mod, settings.GetValueOrDefault(mod.Manifest.Id));
            foreach (var (key, value) in values) ModSettings.SetOverride(settings, mod, key, value);
            resolved[i] = mod with { Settings = values.AsReadOnly() };
        }
        return (resolved, new([.. resolved.Select(m => m.Manifest.Id)]) { Settings = settings });
    }

    private static Dictionary<string, string> PluginHashes(InstalledMod[] mods)
    {
        var plugins = new Dictionary<string, string>();
        foreach (var mod in mods.Where(m => m.Manifest.Assembly is not null))
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var file in ReadDigests(mod)) file.AppendTo(hash);
            plugins[mod.Manifest.Id] = Convert.ToHexString(hash.GetHashAndReset());
        }
        return plugins;
    }

    public static void VerifyPlugins(ModSelection selection)
    {
        if (!PluginHashes(selection.Mods).SequenceEqual(selection.PluginFingerprints))
            throw new InvalidDataException("插件文件已更改，请重新确认信任。");
    }

    private static (Dictionary<string, string> Gameplay, Dictionary<string, string> Plugins, string Content)
        Fingerprint(InstalledMod[] mods)
    {
        var fingerprints = new Dictionary<string, string>();
        var plugins = new Dictionary<string, string>();
        using var content = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var mod in mods)
        {
            var m = mod.Manifest;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            bool code = m.Assembly is not null;
            bool includeAllData = m.AffectsGameplay ?? code;
            bool gameplay = includeAllData;
            content.AppendData(Encoding.UTF8.GetBytes(m.Id + "\0"));
            foreach (var file in ReadDigests(mod))
            {
                string path = file.Path;
                bool data = path == "patches.json" || path.StartsWith("files/", StringComparison.Ordinal);
                bool metadata = path is "mod.json" or ModSettings.FileName;
                // Code already covers every file for trust. Only inspect its data when it opts out.
                bool affectsRules = data && (includeAllData || IsGameplayData(path, file.FullName, m.AffectsGameplay));
                if (affectsRules && m.AffectsGameplay == false)
                    throw new InvalidDataException($"{m.Id} 声明 affectsGameplay=false，但 {path} 包含玩法数据。请移除该声明或拆分模组。");
                gameplay |= affectsRules;
                if (data || metadata) file.AppendTo(content);
                if (code || affectsRules || metadata) file.AppendTo(hash);
            }
            // Trust covers package bytes only. Sessions also depend on player choices.
            if (code) plugins[m.Id] = Convert.ToHexString(hash.GetCurrentHash());
            if (mod.Settings.Count > 0)
            {
                byte[] settings = JsonSerializer.SerializeToUtf8Bytes(mod.Settings);
                content.AppendData(settings);
                hash.AppendData(settings);
            }
            if (gameplay) fingerprints[m.Id] = Convert.ToHexString(hash.GetHashAndReset());
        }
        return (fingerprints, plugins, Convert.ToHexString(content.GetHashAndReset()));
    }

    private readonly record struct FileDigest(string Path, string FullName, byte[] Key, byte[] Digest)
    {
        public void AppendTo(IncrementalHash hash)
        {
            hash.AppendData(Key);
            hash.AppendData(Digest);
        }
    }

    // Hash files independently, but fold the digests in the same path order for
    // save identity, content checks and plugin trust, regardless of completion order.
    private static FileDigest[] ReadDigests(InstalledMod mod)
    {
        var files = Entries(mod.Directory).Where(e => mod.Manifest.Assembly is not null ||
            e.Path is "mod.json" or ModSettings.FileName or "patches.json" || e.Path.StartsWith("files/", StringComparison.Ordinal)).ToArray();
        var digests = new FileDigest[files.Length];
        void Read(int index)
        {
            var (path, file) = files[index];
            using var stream = file.OpenRead();
            digests[index] = new(path, file.FullName, Encoding.UTF8.GetBytes(path + "\0"), SHA256.HashData(stream));
        }
        if (files.Length < 16)
        {
            for (int i = 0; i < files.Length; i++) Read(i);
        }
        else
        {
            try { Parallel.For(0, files.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, Read); }
            catch (AggregateException ex)
            {
                var error = ex.GetBaseException();
                throw new InvalidDataException($"读取模组 {mod.Manifest.Id} 失败：{error.Message}", error);
            }
        }
        return digests;
    }

    private static bool IsGameplayData(string path, string file, bool? declaration)
    {
        if (path != "patches.json")
            return path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith("files/shared/textures/", StringComparison.Ordinal);
        if (Document(file) is not JsonObject targets) return true;
        // Undeclared packages historically count even an empty patch document.
        return targets.Count == 0 ? declaration is null :
            targets.Any(t => !t.Key.StartsWith("shared/textures/", StringComparison.Ordinal));
    }

    public static void VerifyInputs(ModPlan plan)
    {
        if (plan.Mods.Length == 0) return;
        var current = Fingerprint(plan.Mods);
        if (current.Content != plan.ContentHash || !current.Gameplay.SequenceEqual(plan.Fingerprints) ||
            !current.Plugins.SequenceEqual(plan.PluginFingerprints))
            throw new InvalidDataException("模组文件已更改，请重新检查方案。");
    }
}
