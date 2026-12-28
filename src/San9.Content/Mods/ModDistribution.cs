using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Images;
using San9.Content.Packages;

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
        // A later mod reads its dependencies before selection previews are rebuilt.
        using var source = await ComposeCoreAsync(baseRoot, plan, token, validate: true, refreshPreviews: false);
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
            var player = new PlayerContentPaths(source.ContentRoot, Workspace(plan.Profile));
            using (player.LockEdits())
                await WriteWorkspaceAsync(player, stage, manifest.Id, token);

            var enabled = plan.Mods.Append(mod).ToArray();
            var ordered = Sort(enabled, enabled.Select(m => m.Manifest.Id).ToArray());
            using var check = await ComposeAsync(baseRoot, Describe(plan.Profile, plan.Snapshot, ordered), token);
            return Finish(mod);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    private static async Task WriteWorkspaceAsync(PlayerContentPaths player, string stage, string modId, CancellationToken token)
    {
        string baseline = player.ContentRoot;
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

        // Only files owned by the current catalog are publishable. A rule edit is a delta,
        // whereas map and scenario editors save complete documents.
        var rules = new HashSet<string>(StringComparer.Ordinal) { catalog.Definitions };
        var documents = new HashSet<string>(StringComparer.Ordinal);
        var sources = new Dictionary<string, (string Manifest, string Scenario)>(StringComparer.Ordinal);
        if (catalog.SharedMap is { } map) documents.UnionWith([map.Definition, map.Geography, map.Locations]);
        foreach (var entry in catalog.Scenarios)
        {
            var source = await ScenarioContentFiles.ReadManifestAsync(PackageFiles.Resolve(baseline, entry.Package), token);
            string manifest = entry.Package + "/content.json";
            sources.Add(entry.Id, (manifest, source.Scenario));
            rules.Add(source.Definitions);
            documents.Add(manifest);
            documents.Add(source.Scenario);
            if (source.Locations is { } sites) documents.Add(sites);
        }
        var saved = Files(player.Edits).ToHashSet(StringComparer.Ordinal);
        foreach (string path in rules.Union(documents).Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            string file = PlayerDefinitionFiles.PlayerPath(path);
            if (!saved.Contains(file)) continue;
            if (rules.Contains(path))
            {
                var value = await PlayerRuleFiles.LoadAsync(PackageFiles.Resolve(baseline, path), player, token);
                Edit(path, JsonSerializer.SerializeToNode(value, ScenarioContentFiles.DataJsonOptions)!);
            }
            else Edit(path, Document(PackageFiles.Resolve(player.Edits, file)));
        }

        var variants = new Dictionary<string, string>(StringComparer.Ordinal);
        if (await PlayerDefinitionFiles.ReadOptionalAsync(player.ScenarioIndex, token) is { } additions)
        {
            var combined = ContentCatalogFiles.WithPlayerScenarios(baseline, catalog, additions);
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
                if (entry.SourceScenarioId is { } id && sources.TryGetValue(id, out var source))
                {
                    variants.Add(to + "/content.json", source.Manifest);
                    variants.Add(to + "/scenario.json", source.Scenario);
                }
                index["scenarios"]!.AsArray().Add(new JsonObject { ["id"] = entry.Id, ["package"] = to });
            }
            Edit("catalog.json", index);
        }

        var changes = new JsonObject();
        string files = Path.Combine(stage, "files");
        var imageKeys = await PublishArtworkAsync(player, files, modId, token);
        var published = ModPatches.NamespaceNewIds(modId, before, after, imageKeys);
        foreach (var (path, original) in before)
        {
            if (ModPatches.Diff(original, published[path]) is { Count: > 0 } ops) changes.Add(path, ops);
        }

        var snapshots = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        JsonNode Snapshot(string path)
        {
            if (snapshots.TryGetValue(path, out var cached)) return cached;
            var source = before.GetValueOrDefault(path) ?? Document(PackageFiles.Resolve(baseline, path));
            // Variants read the source after this mod's regular patches have been applied.
            if (changes[path] is JsonArray ops) source = new ModPatches().Apply(modId, path, source, ops);
            return snapshots[path] = source;
        }

        foreach (var (path, value) in published)
        {
            if (before.ContainsKey(path)) continue;
            token.ThrowIfCancellationRequested();
            if (variants.TryGetValue(path, out string? from) && from.EndsWith(".json", StringComparison.Ordinal) &&
                TryAddVariant(changes, modId, path, from, Snapshot(from), value)) continue;
            Write(PackageFiles.Resolve(files, path), value);
        }
        if (changes.Count > 0) Write(Path.Combine(stage, "patches.json"), changes);
        if (changes.Count == 0 && !Directory.Exists(files)) throw new InvalidDataException("没有已保存的可发布修改。");
    }

    private static bool TryAddVariant(JsonObject changes, string modId, string path, string from, JsonNode source, JsonNode target)
    {
        var options = PackageFiles.JsonOptions;
        var variant = ModPatches.Variant(from, source, target);
        // Measure an indented member of patches.json, including the path. The catalog patch already
        // occupies the object, so a comma replaces the braces and one newline.
        var member = new JsonObject { [path] = variant };
        int bytes = JsonSerializer.SerializeToUtf8Bytes(member, options).Length - 1 - options.NewLine.Length;
        if (bytes >= JsonSerializer.SerializeToUtf8Bytes(target, options).Length) return false;
        try
        {
            var replay = new ModPatches().Apply(modId, path, source, variant["operations"]!.AsArray());
            if (!JsonNode.DeepEquals(replay, target)) return false;
        }
        catch (InvalidDataException) { return false; }
        member.Remove(path);
        changes.Add(path, variant);
        return true;
    }

    private static async Task<Dictionary<string, string>> PublishArtworkAsync(PlayerContentPaths player, string files,
        string modId, CancellationToken token)
    {
        string assets = PackageFiles.Resolve(files, $"shared/textures/mod-assets/{modId}");
        var portraits = await PortraitPackFiles.LoadAsync(player.Portraits, token);
        if (portraits.Portraits.Length > 0 || portraits.Overrides.Length > 0)
            PublishPack(player.Portraits, PortraitPack.DirectoryName, PortraitPack.Manifest, portraits, portraits.ImageFiles());

        var pictures = await SharedIllustrationPackFiles.LoadAsync(player.Gallery, token);
        if (pictures.Images.Length > 0)
            PublishPack(player.Gallery, SharedIllustrationPack.DirectoryName, SharedIllustrationPack.Manifest, pictures, pictures.Files());
        return pictures.Images.ToDictionary(pictures.PlayerKey, i => i.ModKey(modId));

        void PublishPack<T>(string source, string folder, string manifest, T pack, IEnumerable<ImageFile> images)
        {
            string destination = PackageFiles.Resolve(assets, folder);
            Write(Path.Combine(destination, manifest), pack);
            var available = Files(source).ToHashSet(StringComparer.Ordinal);
            foreach (string path in images.Select(image => image.Path).Distinct(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                if (!available.Contains(path) || !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"图片须为已登记的 PNG 文件，路径大小写须一致：{path}");
                string output = PackageFiles.Resolve(destination, path);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.Copy(PackageFiles.Resolve(source, path), output);
            }
        }
    }
}
