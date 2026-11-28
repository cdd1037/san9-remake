using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Content.Packages;

/// <summary>Upgrades player-owned v0.5.0 authoring documents after the base packages have been prepared.</summary>
public static class PlayerContentUpgrade
{
    public static async Task<int> ApplyAsync(string root, string? createdOfficersPath = null, CancellationToken token = default)
    {
        root = Path.GetFullPath(root);
        var catalog = await ContentCatalogFiles.LoadBaseAsync(root, token);
        var inputs = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        var changes = new Dictionary<string, ScenarioDataFiles.PlayerDocument>(StringComparer.OrdinalIgnoreCase);
        var scenarios = new List<(string Id, string Resources, ScenarioContentManifest Manifest, string World, bool Changed)>();
        async Task<JsonObject?> Read(string path)
        {
            byte[]? bytes = await PlayerDefinitionFiles.ReadOptionalAsync(path, token);
            inputs[path] = bytes;
            if (bytes is null) return null;
            try { return JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException($"预期资料对象：{path}"); }
            catch (JsonException error) { throw new InvalidDataException($"无法解析玩家资料 {path}：{error.Message}", error); }
        }
        void Stage(string path, JsonObject data) =>
            changes[path] = new(path, JsonSerializer.SerializeToElement(data), inputs[path]);

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        async Task CheckDefinitions(string path)
        {
            if (!visited.Add(path)) return;
            var data = await Read(path);
            if (data is null) return;
            int version = Version(data, path);
            if (version == ScenarioDefinitions.CurrentSchemaVersion) return;
            if (version != 12) throw Unsupported(path, version);
            ConvertTactics(data["military"], path, requireLegacy: true);
            data["schemaVersion"] = 13;
            Stage(path, data);
        }
        async Task CheckWorld(string path)
        {
            if (!visited.Add(path)) return;
            var data = await Read(path);
            if (data is null) return;
            int version = Version(data, path);
            if (version != ScenarioDocument.CurrentSchemaVersion) throw Unsupported(path, version);
            if (ConvertTactics(data["definitionOverrides"]?["military"]?["value"], path, requireLegacy: false)) Stage(path, data);
        }

        string index = ContentCatalogFiles.PlayerScenariosPath(root);
        inputs[index] = await PlayerDefinitionFiles.ReadOptionalAsync(index, token);
        var combined = ContentCatalogFiles.WithPlayerScenarios(root, catalog, inputs[index]);
        await CheckDefinitions(PlayerDefinitionFiles.PlayerPath(PackageFiles.Resolve(root, catalog.Definitions)));
        foreach (var entry in combined.Scenarios)
        {
            string package = PackageFiles.Resolve(root, entry.Package);
            bool custom = !catalog.Scenarios.Contains(entry) &&
                Path.GetRelativePath(root, package).Replace('\\', '/').StartsWith("player-scenarios/", StringComparison.Ordinal);
            string baseline = Path.Combine(package, "content.json");
            var manifest = custom ? await PlayerManifest(baseline) : await ScenarioContentFiles.ReadManifestAsync(package, token, usePlayerManifest: false);
            string overlay = PlayerDefinitionFiles.PlayerPath(baseline);
            var playerManifest = await PlayerManifest(overlay);
            if (manifest is null) throw new InvalidDataException($"缺少剧本入口：{baseline}");
            var effective = playerManifest is null ? manifest : playerManifest with { Locations = playerManifest.Locations ?? manifest.Locations };
            if (custom)
            {
                // A saved copy owns its initial scenario.json even after later edits create an overlay.
                string resources = Resources(package, manifest);
                string world = PackageFiles.Resolve(resources, manifest.Scenario);
                if (world == Path.Combine(package, "scenario.json"))
                {
                    await CheckWorld(world);
                    if (changes.ContainsKey(world) || changes.ContainsKey(baseline))
                        scenarios.Add((entry.Id, resources, manifest, world, true));
                }
            }
            string activeResources = Resources(package, effective);
            await CheckDefinitions(PlayerDefinitionFiles.PlayerPath(PackageFiles.Resolve(activeResources, effective.Definitions)));
            string worldPath = PackageFiles.Resolve(activeResources, effective.Scenario);
            await CheckWorld(PlayerDefinitionFiles.PlayerPath(worldPath));
            var activeWorld = PlayerDefinitionFiles.ActivePath(worldPath);
            scenarios.Add((entry.Id, activeResources, effective, activeWorld, changes.ContainsKey(overlay) || changes.ContainsKey(baseline)));
        }
        if (changes.Count == 0) return 0;
        await ScenarioDataFiles.WritePlayerDocumentsAsync(changes.Values.ToArray(), token, inputs, ValidateStaged);
        return changes.Count;

        async Task ValidateStaged(IReadOnlyDictionary<string, string> temporary, CancellationToken cancellation)
        {
            foreach (var (id, resources, manifest, world, changed) in scenarios.Distinct())
            {
                string Staged(string path, string original) =>
                    temporary.TryGetValue(path, out var pending) ? Path.GetRelativePath(resources, pending) : original;
                var definitions = PlayerDefinitionFiles.ActivePath(PackageFiles.Resolve(resources, manifest.Definitions));
                var staged = manifest with { Scenario = Staged(world, manifest.Scenario), Definitions = Staged(definitions, manifest.Definitions) };
                if (!changed && staged == manifest) continue;
                try
                {
                    var scenario = await ScenarioDataFiles.LoadScenarioAsync(resources, staged, cancellation, createdOfficersPath);
                    scenario.Validate();
                    if (scenario.ScenarioId != id || manifest.Preview is { } preview && preview.Id != id)
                        throw new InvalidDataException("剧本身份与目录不符。");
                }
                catch (Exception error) when (error is not OperationCanceledException)
                { throw new InvalidDataException($"剧本 {id} 的玩家资料无法升级：{error.Message}", error); }
            }
        }

        string Resources(string package, ScenarioContentManifest manifest)
        {
            string resources = ScenarioContentFiles.ResolveResourceRoot(package, manifest.ResourceRoot);
            string relative = Path.GetRelativePath(root, resources);
            if (relative.Split(Path.DirectorySeparatorChar)[0] == ".." || Path.IsPathRooted(relative))
                throw new InvalidDataException($"剧本资源超出资料目录：{package}");
            return resources;
        }

        async Task<ScenarioContentManifest?> PlayerManifest(string path)
        {
            var data = await Read(path);
            if (data is null) return null;
            int version = Version(data, path);
            if (version == 264)
            {
                data["schemaVersion"] = 265;
                Stage(path, data);
            }
            else if (version != ScenarioContent.CurrentSchemaVersion) throw Unsupported(path, version);
            var value = data.Deserialize<ScenarioContentManifest>(PackageFiles.JsonOptions)!;
            ContentStructure.Validate(value);
            return value;
        }
    }

    private static int Version(JsonObject data, string path) => data["schemaVersion"] is JsonValue value && value.TryGetValue<int>(out int version)
        ? version : throw new InvalidDataException($"无效的资料版本：{path}");

    private static InvalidDataException Unsupported(string path, int version) => new($"无法升级玩家资料版本 {version}：{path}");

    private static bool ConvertTactics(JsonNode? military, string path, bool requireLegacy)
    {
        if (military is null) return false;
        if (military["tactics"] is not JsonArray tactics) throw new InvalidDataException($"缺少兵法目录：{path}");
        bool changed = false;
        foreach (var node in tactics)
        {
            var tactic = node?.AsObject() ?? throw new InvalidDataException($"兵法记录为空：{path}");
            if (!requireLegacy && !tactic.ContainsKey("requiresWaterTarget") && tactic.ContainsKey("targetTerrain")) continue;
            if (tactic["requiresWaterTarget"] is not JsonValue value || !value.TryGetValue<bool>(out bool water) || tactic.ContainsKey("targetTerrain"))
                throw new InvalidDataException($"兵法目标地形字段无效：{path}");
            tactic.Remove("requiresWaterTarget");
            tactic["targetTerrain"] = (int)(water ? TacticTargetTerrain.Water : TacticTargetTerrain.Any);
            changed = true;
        }
        return changed;
    }
}
