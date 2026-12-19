using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Images;
using San9.Content.Packages;
using San9.Content.Scenarios;

namespace San9.Content.Mods;

public sealed partial class ModLibrary
{
    public InstalledMod Install(string archive)
    {
        string stage = Stage();
        try
        {
            using var zip = ZipFile.OpenRead(archive);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long remaining = 2L << 30;
            if (zip.Entries.Count > 50000) throw new InvalidDataException("压缩包条目过多。");
            foreach (var entry in zip.Entries)
            {
                string path = Relative(entry.FullName.TrimEnd('/'));
                if (!paths.Add(path) || entry.Length > remaining)
                    throw new InvalidDataException($"压缩包重复路径或解压大小超过 2 GiB：{path}");
                remaining -= entry.Length;
                if (entry.FullName.EndsWith('/')) continue;
                string destination = PackageFiles.Resolve(stage, path);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination);
            }
            return Finish(Inspect(stage));
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    public void Export(InstalledMod mod, string archive)
    {
        string path = Path.GetFullPath(archive);
        var files = Files(mod.Directory).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                foreach (string file in files) zip.CreateEntryFromFile(PackageFiles.Resolve(mod.Directory, file), file);
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }

    private string Stage()
    {
        string stage = Path.Combine(ModsRoot, ".install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        return stage;
    }

    private InstalledMod Finish(InstalledMod staged)
    {
        string id = staged.Manifest.Id;
        string destination = Path.Combine(ModsRoot, id);
        if (Directory.Exists(destination) || Discover(new List<string>()).Any(m => m.Manifest.Id == id))
            throw new InvalidDataException($"模组 {id} 已安装。请先将原目录移出模组库。");
        Directory.Move(staged.Directory, destination);
        return staged with { Directory = destination };
    }

    public async Task<InstalledMod> PublishAsync(string baseRoot, ModPlan plan, ModManifest manifest,
        CancellationToken token = default)
    {
        using var source = await ComposeAsync(baseRoot, plan, token);
        return await PublishWorkspaceAsync(baseRoot, plan, source.ContentRoot, Workspace(plan.Profile), manifest, token);
    }

    private async Task<InstalledMod> PublishWorkspaceAsync(string baseRoot, ModPlan plan, string baseline,
        string workspace, ModManifest manifest, CancellationToken token)
    {
        string stage = Stage();
        try
        {
            if (manifest.Assembly is not null || manifest.UseHarmony)
                throw new InvalidDataException("编辑器导出只包含内容。代码插件请使用逻辑模组工程。");
            Write(Path.Combine(stage, "mod.json"), manifest with
            {
                Dependencies = [.. manifest.Dependencies.Union(plan.Mods.Select(m => m.Manifest.Id))]
            });
            var mod = Inspect(stage);
            if (plan.Mods.Any(m => m.Manifest.Id == manifest.Id))
                throw new InvalidDataException("不能以已启用的模组为导出目标。");
            var player = new PlayerContentPaths(baseline, workspace);
            var catalog = await ContentCatalogFiles.LoadBaseAsync(baseline, token);
            var before = new Dictionary<string, JsonNode>();
            var after = new Dictionary<string, JsonNode>();
            void Edit(string path, JsonNode value)
            {
                if (!before.ContainsKey(path)) before[path] = Document(PackageFiles.Resolve(baseline, path));
                after[path] = value;
            }

            if (File.Exists(player.Officers))
            {
                var shared = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(PackageFiles.Resolve(baseline, catalog.OfficerDefaults), token);
                var effective = await PlayerOfficerFiles.LoadAsync(shared, player.Officers, token);
                Edit(catalog.OfficerDefaults, JsonSerializer.SerializeToNode(effective, ScenarioContentFiles.DataJsonOptions)!);
            }

            string edits = Path.Combine(workspace, "content-edits");
            foreach (string file in Files(edits))
            {
                token.ThrowIfCancellationRequested();
                if (!file.EndsWith(".player.json", StringComparison.Ordinal) || file.StartsWith("player-scenarios/", StringComparison.Ordinal)) continue;
                string path = file[..^".player.json".Length] + ".json";
                var doc = Document(PackageFiles.Resolve(edits, file));
                if (doc is JsonObject obj && (obj.ContainsKey("baseline") && obj.ContainsKey("edited") ||
                    obj["target"]?.GetValueKind() == JsonValueKind.String && obj["target"]!.GetValue<string>() == PlayerDataEdit.Rules))
                {
                    var value = await PlayerRuleFiles.LoadAsync(PackageFiles.Resolve(baseline, path), player, token);
                    doc = JsonSerializer.SerializeToNode(value, ScenarioContentFiles.DataJsonOptions)!;
                }
                Edit(path, doc);
            }
            if (File.Exists(player.ScenarioIndex))
            {
                var combined = await ContentCatalogFiles.LoadAsync(baseline, token, player);
                var index = Document(PackageFiles.Resolve(baseline, "catalog.json"));
                foreach (var entry in combined.Scenarios.Skip(catalog.Scenarios.Length))
                {
                    string from = Relative(entry.Package);
                    if (!from.StartsWith("player-scenarios/", StringComparison.Ordinal) || from.Count(c => c == '/') != 1)
                        throw new InvalidDataException($"自制剧本路径无效：{from}");
                    string to = "mod-scenarios/" + from["player-scenarios/".Length..];
                    var manifestNode = Document(player.ActivePath(PackageFiles.Resolve(baseline, from + "/content.json")));
                    var scenario = Document(player.ActivePath(PackageFiles.Resolve(baseline, from + "/scenario.json")));
                    manifestNode["scenario"] = to + "/scenario.json";
                    after[to + "/content.json"] = manifestNode;
                    after[to + "/scenario.json"] = scenario;
                    index["scenarios"]!.AsArray().Add(new JsonObject { ["id"] = entry.Id, ["package"] = to });
                }
                Edit("catalog.json", index);
            }

            var changes = new JsonObject();
            string files = Path.Combine(stage, "files");
            var imageKeys = await PublishArtworkAsync(workspace, files, manifest.Id, token);
            foreach (var (path, value) in ModPatches.NamespaceNewIds(manifest.Id, before, after, imageKeys))
            {
                if (!before.TryGetValue(path, out var original)) Write(PackageFiles.Resolve(files, path), value);
                else if (ModPatches.Diff(original, value) is { Count: > 0 } ops) changes.Add(path, ops);
            }
            if (changes.Count > 0) Write(Path.Combine(stage, "patches.json"), changes);
            if (changes.Count == 0 && !Directory.Exists(files)) throw new InvalidDataException("没有已保存的可发布修改。");
            var enabled = plan.Mods.Append(mod).ToArray();
            var ordered = Sort(enabled, enabled.Select(m => m.Manifest.Id).ToArray());
            using var check = await ComposeAsync(baseRoot, Describe(plan.Profile, plan.Snapshot, ordered), token);
            return Finish(mod);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    private static async Task<Dictionary<string, string>> PublishArtworkAsync(string workspace, string files,
        string modId, CancellationToken token)
    {
        string assets = PackageFiles.Resolve(files, $"shared/textures/mod-assets/{modId}");
        const string portraits = "portrait-packs/my-portraits";
        string portraitRoot = Path.Combine(workspace, portraits);
        foreach (string file in Files(portraitRoot))
        {
            if (file == "display-numbers.json" || Path.GetExtension(file) is not (".json" or ".png")) continue;
            CopyAsset(portraitRoot, Path.Combine(assets, portraits), file);
        }
        string imageRoot = SharedIllustrationPackFiles.WorkspaceRoot(workspace);
        var pictures = await SharedIllustrationPackFiles.LoadAsync(imageRoot, token);
        if (pictures.Images.Length > 0)
        {
            string gallery = Path.Combine(assets, SharedIllustrationPack.DirectoryName);
            Write(Path.Combine(gallery, SharedIllustrationPack.Manifest),
                pictures with { SchemaVersion = SharedIllustrationPack.CurrentSchemaVersion });
            foreach (var file in pictures.Files()) CopyAsset(imageRoot, gallery, file.Path);
        }

        return pictures.Images.ToDictionary(pictures.PlayerKey, i => i.ModKey(modId));

        void CopyAsset(string source, string destination, string file)
        {
            token.ThrowIfCancellationRequested();
            string output = PackageFiles.Resolve(destination, file);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.Copy(PackageFiles.Resolve(source, file), output);
        }
    }

    public async Task<InstalledMod> UpgradeAsync(string contentRoot, string legacyRoot, string id, CancellationToken token = default)
    {
        CheckId(id);
        string stage = Path.Combine(Root, ".upgrade-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            string people = Path.Combine(legacyRoot, "player-officers.json");
            if (File.Exists(people)) File.Copy(people, Path.Combine(stage, "player-officers.json"));
            foreach (string section in new[] { "content-edits", "portrait-packs/my-portraits", SharedIllustrationPack.LegacyDirectory })
            {
                string source = Path.Combine(legacyRoot, section);
                foreach (string path in Files(source))
                {
                    var output = PackageFiles.Resolve(stage, section + "/" + path);
                    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                    File.Copy(PackageFiles.Resolve(source, path), output);
                }
            }
            await PlayerContentUpgrade.ApplyAsync(new(contentRoot, stage), token);
            return await PublishWorkspaceAsync(contentRoot, Resolve(disabled: true), contentRoot, stage,
                new(id, "原玩家资料", "1.0.0"), token);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }
}
