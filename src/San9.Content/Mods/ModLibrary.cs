using System.Text.Json;
using San9.Content.Packages;

namespace San9.Content.Mods;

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

    internal static IEnumerable<string> Files(string root) => Entries(root).Select(entry => entry.Path);

    // Keep directory enumeration metadata. Asking the OS again for each of the thousands
    // of package files is especially costly on Windows.
    private static IEnumerable<(string Path, FileInfo File)> Entries(string root)
    {
        if (!Directory.Exists(root)) yield break;
        var pending = new Stack<FileSystemInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out var entry))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException($"模组中不能包含链接：{entry.FullName}");
            if (entry is DirectoryInfo directory)
            {
                foreach (var child in directory.EnumerateFileSystemInfos().OrderByDescending(e => e.Name, StringComparer.Ordinal))
                    pending.Push(child);
            }
            else yield return (Relative(Path.GetRelativePath(root, entry.FullName).Replace('\\', '/')), (FileInfo)entry);
        }
    }

    private static T Read<T>(string path)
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

    private static void Write<T>(string path, T value) => WriteAtomically(path, temp =>
    {
        using var stream = File.Create(temp);
        JsonSerializer.Serialize(stream, value, PackageFiles.JsonOptions);
    }, overwrite: true);

    private static void WriteAtomically(string path, Action<string> write, bool overwrite)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            write(temp);
            File.Move(temp, path, overwrite);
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

    public void SaveProfile(ModSelection plan, bool trust = false)
    {
        if (plan.Profile == "safe") throw new InvalidDataException("恢复模式不保存为方案。");
        if (!trust) plan.RequireTrust();
        if (plan is ModPlan checkedPlan) VerifyInputs(checkedPlan);
        else if (trust) VerifyPlugins(plan);
        var config = LoadProfiles();
        config.Profiles[CheckId(plan.Profile)] = plan.Snapshot;
        Write(ProfilePath, config with { Active = plan.Profile });
    }
}
