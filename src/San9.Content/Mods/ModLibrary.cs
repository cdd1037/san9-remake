using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

public sealed record ModPlan(string Profile, InstalledMod[] Mods, Dictionary<string, string> Fingerprints,
    string[] Untrusted, string ContentHash)
{
    internal ModProfile Snapshot { get; init; } = new([]);
    public IReadOnlyDictionary<string, string> PluginFingerprints => Snapshot.Trusted;
    public IEnumerable<InstalledMod> Gameplay => Mods.Where(m => Fingerprints.ContainsKey(m.Manifest.Id));
    public void RequireTrust()
    {
        if (Untrusted.Length > 0) throw new InvalidDataException($"以下插件尚未受信任或文件已变化，请在模组管理中确认：{string.Join("、", Untrusted)}");
    }
}

public sealed partial class ModLibrary
{
    public string Root { get; }
    public string SharedRoot => Path.Combine(Root, "shared");
    public string ModsRoot => Path.Combine(Root, "mods");
    public string WorkspacesRoot => Path.Combine(Root, "workspaces");
    private string ProfilePath => Path.Combine(SharedRoot, "mod-profiles.json");
    public string Workspace(string profile) => Path.Combine(WorkspacesRoot, CheckId(profile));
    public ModLibrary(string root) => Root = Path.GetFullPath(root);

    public static string CheckId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 96 || !char.IsAsciiLetterOrDigit(id[0]) ||
            id.EndsWith('.') || id.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_' or '.')))
            throw new InvalidDataException($"无效标识「{id}」，请用小写英文字母、数字、点、下划线或短横线。");
        return id;
    }

    internal static string Relative(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\\') || path.Contains(':') ||
            path.Split('/').Any(part => part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.') || part.Any(char.IsControl)))
            throw new InvalidDataException($"无效模组路径：{path}");
        return path;
    }

    internal static IEnumerable<string> Files(string root)
    {
        if (!Directory.Exists(root)) yield break;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? path))
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException($"模组中不能包含链接：{path}");
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(path).OrderDescending(StringComparer.Ordinal)) pending.Push(child);
            }
            else yield return Relative(Path.GetRelativePath(root, path).Replace('\\', '/'));
        }
    }

    internal static T Read<T>(string path)
    {
        try
        {
            var result = JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), PackageFiles.JsonOptions)
                ?? throw new InvalidDataException($"文件为空：{path}");
            ContentStructure.Validate(result);
            return result;
        }
        catch (JsonException e) { throw new InvalidDataException($"{path}：{e.Message}", e); }
    }

    internal static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value, PackageFiles.JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public ModProfiles LoadProfiles()
    {
        if (!File.Exists(ProfilePath)) return ModProfiles.Empty;
        var result = Read<ModProfiles>(ProfilePath);
        if (!result.Profiles.ContainsKey(result.Active)) throw new InvalidDataException("当前模组方案不存在。");
        foreach (var (id, profile) in result.Profiles)
        {
            if (CheckId(id) == "safe") throw new InvalidDataException("safe 为无模组恢复模式保留。");
            foreach (string mod in profile.Enabled) CheckId(mod);
        }
        return result;
    }

    public string BackupInvalidProfiles()
    {
        try { LoadProfiles(); }
        catch (InvalidDataException)
        {
            string backup = ProfilePath + "." + Guid.NewGuid().ToString("N") + ".bak";
            File.Move(ProfilePath, backup);
            return backup;
        }
        throw new InvalidOperationException("方案文件有效，无需重置。");
    }

    public static InstalledMod Inspect(string directory)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            string name = Path.GetFileName(entry);
            string lower = name.ToLowerInvariant();
            if (name != lower && lower is "mod.json" or "patches.json" or "files" or ModSettings.FileName)
                throw new InvalidDataException($"模组保留名称必须使用小写：{name}");
            if (File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"模组中不能包含链接：{entry}");
        }
        string path = Path.Combine(directory, "mod.json");
        var m = Read<ModManifest>(path);
        CheckId(m.Id);
        if (m.FormatVersion != 1 || m.Type is not ("extension" or "total") ||
            string.IsNullOrWhiteSpace(m.Name) || string.IsNullOrWhiteSpace(m.Version) ||
            m.UseHarmony && m.Assembly is null)
            throw new InvalidDataException($"模组清单版本、类型、名称或插件设置无效：{path}");
        if (m.Assembly is { } dll && (!Relative(dll).EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(PackageFiles.Resolve(directory, dll)))) throw new InvalidDataException($"{m.Id} 缺少入口程序集 {dll}。");
        foreach (string id in m.Dependencies.Concat(m.LoadAfter).Concat(m.Conflicts)) CheckId(id);
        return new(directory, m) { Schema = ModSettings.Load(directory) };
    }

    public InstalledMod[] Discover(ICollection<string>? errors = null)
    {
        if (!Directory.Exists(ModsRoot)) return [];
        var mods = new List<InstalledMod>();
        foreach (string folder in Directory.EnumerateDirectories(ModsRoot).Order(StringComparer.Ordinal))
        {
            if (Path.GetFileName(folder).StartsWith('.')) continue;
            try
            {
                if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException($"模组目录不能是链接：{folder}");
                mods.Add(Inspect(folder));
            }
            catch (Exception ex) when (errors is not null && ex is IOException or InvalidDataException or UnauthorizedAccessException)
            { errors.Add($"{Path.GetFileName(folder)}：{ex.Message}"); }
        }
        return [.. mods];
    }

    public static InstalledMod[] Sort(IEnumerable<InstalledMod> installed, IReadOnlyList<string> enabled)
    {
        var groups = installed.ToLookup(m => m.Manifest.Id, StringComparer.Ordinal);
        var order = new List<InstalledMod>();
        var visiting = new HashSet<string>();
        var done = new HashSet<string>();
        var active = enabled.ToHashSet(StringComparer.Ordinal);
        if (active.Count != enabled.Count) throw new InvalidDataException("方案中存在重复模组。");
        InstalledMod Find(string id) => groups[id].Count() switch
        {
            1 => groups[id].Single(),
            0 => throw new InvalidDataException($"未安装模组 {id}。"),
            _ => throw new InvalidDataException($"存在同名模组 {id}，请移除重复版本。")
        };
        void Include(string id)
        {
            if (done.Contains(id)) return;
            if (!visiting.Add(id)) throw new InvalidDataException($"模组加载顺序存在循环：{id}");
            foreach (var next in Find(id).Manifest.Dependencies) { active.Add(next); Include(next); }
            visiting.Remove(id);
            done.Add(id);
        }
        foreach (var id in enabled) Include(id);
        var totals = active.Where(id => Find(id).Manifest.Type == "total").ToArray();
        if (totals.Length > 1) throw new InvalidDataException("每套方案只能启用一个整合包。");
        done.Clear();
        void Visit(string id)
        {
            if (done.Contains(id)) return;
            if (!visiting.Add(id)) throw new InvalidDataException($"模组加载顺序存在循环：{id}");
            var mod = Find(id);
            var manifest = mod.Manifest;
            if (manifest.Conflicts.FirstOrDefault(active.Contains) is { } conflict)
                throw new InvalidDataException($"模组 {id} 与 {conflict} 冲突。");
            if (manifest.Type != "total" && totals.Length == 1) Visit(totals[0]);
            foreach (string dependency in manifest.Dependencies.Concat(manifest.LoadAfter.Where(active.Contains))) Visit(dependency);
            order.Add(mod);
            done.Add(id);
            visiting.Remove(id);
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

    public ModPlan Plan(string name, ModProfile profile)
    {
        CheckId(name);
        if (name == "safe") throw new InvalidDataException("safe 为无模组恢复模式保留。");
        var errors = new List<string>();
        if (profile.Enabled.Length == 0) return Describe(name, profile, []);
        var installed = Discover(errors);
        try { return Describe(name, profile, Sort(installed, profile.Enabled)); }
        catch (InvalidDataException ex) when (errors.Count > 0)
        {
            throw new InvalidDataException(ex.Message + Environment.NewLine + string.Join(Environment.NewLine, errors), ex);
        }
    }

    internal static ModPlan Describe(string name, ModProfile profile, InstalledMod[] mods)
    {
        var fingerprints = new Dictionary<string, string>();
        var snapshot = new ModProfile([.. mods.Select(m => m.Manifest.Id)]) { Settings = profile.CopySettings() };
        var resolved = new InstalledMod[mods.Length];
        var untrusted = new List<string>();
        using var content = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int i = 0; i < mods.Length; i++)
        {
            var mod = mods[i];
            var m = mod.Manifest;
            var values = ModSettings.Resolve(mod, snapshot.Settings.GetValueOrDefault(m.Id));
            resolved[i] = mod with { Settings = values.AsReadOnly() };
            foreach (var (key, value) in values) ModSettings.SetOverride(snapshot.Settings, mod, key, value);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            bool code = m.Assembly is not null;
            bool includeAllData = m.AffectsGameplay ?? code;
            bool gameplay = includeAllData;
            content.AppendData(Encoding.UTF8.GetBytes(m.Id + "\0"));
            foreach (string path in Files(mod.Directory))
            {
                bool data = path == "patches.json" || path.StartsWith("files/", StringComparison.Ordinal);
                bool metadata = path is "mod.json" or ModSettings.FileName;
                if (!data && !code && !metadata) continue;
                string file = PackageFiles.Resolve(mod.Directory, path);
                // Code already covers every file for trust. Only inspect its data when it opts out.
                bool affectsRules = data && (includeAllData || IsGameplayData(path, file, m.AffectsGameplay));
                if (affectsRules && m.AffectsGameplay == false)
                    throw new InvalidDataException($"{m.Id} 声明 affectsGameplay=false，但 {path} 包含玩法数据。请移除该声明或拆分模组。");
                gameplay |= affectsRules;
                using var stream = File.OpenRead(file);
                byte[] bytes = SHA256.HashData(stream);
                var key = Encoding.UTF8.GetBytes(path + "\0");
                if (data || metadata) { content.AppendData(key); content.AppendData(bytes); }
                if (code || affectsRules || metadata) { hash.AppendData(key); hash.AppendData(bytes); }
            }
            // Trust covers package bytes only. Sessions also depend on player choices.
            if (code)
            {
                string fingerprint = Convert.ToHexString(hash.GetCurrentHash());
                snapshot.Trusted[m.Id] = fingerprint;
                if (profile.Trusted.GetValueOrDefault(m.Id) != fingerprint) untrusted.Add(m.Id);
            }
            if (values.Count > 0)
            {
                byte[] settings = JsonSerializer.SerializeToUtf8Bytes(values);
                content.AppendData(settings);
                hash.AppendData(settings);
            }
            if (gameplay) fingerprints[m.Id] = Convert.ToHexString(hash.GetHashAndReset());
        }
        return new(name, resolved, fingerprints, [.. untrusted], Convert.ToHexString(content.GetHashAndReset()))
            { Snapshot = snapshot };
    }

    private static bool IsGameplayData(string path, string file, bool? declaration)
    {
        if (path != "patches.json")
            return path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith("files/shared/textures/", StringComparison.Ordinal);
        if (Document(file) is not System.Text.Json.Nodes.JsonObject targets) return true;
        // Undeclared packages historically count even an empty patch document.
        return targets.Count == 0 ? declaration is null :
            targets.Any(t => !t.Key.StartsWith("shared/textures/", StringComparison.Ordinal));
    }

    public static void VerifyInputs(ModPlan plan)
    {
        if (plan.Mods.Length == 0) return;
        var current = Describe(plan.Profile, plan.Snapshot, plan.Mods);
        if (current.ContentHash != plan.ContentHash || !current.Fingerprints.SequenceEqual(plan.Fingerprints) ||
            !current.PluginFingerprints.SequenceEqual(plan.PluginFingerprints))
            throw new InvalidDataException("模组文件已更改，请重新检查方案。");
    }

    public void SaveProfile(ModPlan plan, bool trust = false)
    {
        if (plan.Profile == "safe") throw new InvalidDataException("恢复模式不保存为方案。");
        if (!trust) plan.RequireTrust();
        VerifyInputs(plan);
        var config = LoadProfiles();
        config.Profiles[CheckId(plan.Profile)] = plan.Snapshot;
        Write(ProfilePath, config with { Active = plan.Profile });
    }
}
