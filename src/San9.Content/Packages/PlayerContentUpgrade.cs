using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Content.Packages;

/// <summary>Moves legacy edits into the player library and upgrades them before publication.</summary>
public static class PlayerContentUpgrade
{
    public static async Task<int> ApplyAsync(PlayerContentPaths player, CancellationToken token = default)
    {
        var marker = await PlayerDefinitionFiles.ReadOptionalAsync(player.MigrationMarker, token);
        if (marker is not null && JsonSerializer.Deserialize<JsonElement>(PackageFiles.JsonPayload(marker).Span).GetProperty("schemaVersion").GetInt32() >= 3) return 0;
        string root = player.ContentRoot;
        var catalog = await ContentCatalogFiles.LoadBaseAsync(root, token);
        var inputs = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase)
        {
            [player.MigrationMarker] = marker
        };
        var changes = new Dictionary<string, ScenarioDataFiles.PlayerDocument>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        async Task<byte[]?> Read(string path)
        {
            if (!inputs.TryGetValue(path, out var bytes))
                inputs[path] = bytes = await PlayerDefinitionFiles.ReadOptionalAsync(path, token);
            return bytes;
        }

        async Task Stage(string path, object value, bool upgradingCopy = false)
        {
            var expected = await Read(path);
            if (expected is not null)
            {
                if (JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(PackageFiles.JsonPayload(expected).Span),
                    JsonSerializer.SerializeToElement(value, value.GetType(), ScenarioContentFiles.DataJsonOptions))) return;
                if (path != player.Officers && !upgradingCopy)
                    throw new InvalidDataException($"旧资料与玩家目录中的文件冲突：{path}");
            }
            changes[path] = new(path, value, expected);
        }

        var legacyIndex = marker is null ? await Read(ContentCatalogFiles.PlayerScenariosPath(root)) : null;
        var index = legacyIndex ?? await Read(player.ScenarioIndex);
        var combined = ContentCatalogFiles.WithPlayerScenarios(root, catalog, index);
        if (legacyIndex is not null) await Stage(player.ScenarioIndex, JsonSerializer.Deserialize<JsonElement>(PackageFiles.JsonPayload(legacyIndex).Span));
        await Definitions(root, catalog.Definitions);
        if (catalog.SharedMap is { } sharedMap)
        {
            await Overlay(root, sharedMap.Definition);
            await Geography(root, sharedMap.Geography);
            await Overlay(root, sharedMap.Locations);
        }
        foreach (var entry in combined.Scenarios)
        {
            string package = PackageFiles.Resolve(root, entry.Package);
            string path = Path.Combine(package, "content.json");
            bool custom = !catalog.Scenarios.Contains(entry);
            if (custom && player.OwnedPath(path) == path)
                throw new InvalidDataException($"自制剧本目录无效：{entry.Package}");
            var baseline = custom ? await Manifest(path, player.OwnedPath(path)) :
                await ScenarioContentFiles.ReadManifestAsync(package, token, usePlayerManifest: false);
            if (baseline is null) throw new InvalidDataException($"缺少剧本入口：{path}");
            if (custom)
            {
                string resources = Resources(package, baseline);
                string world = PackageFiles.Resolve(resources, baseline.Scenario);
                if (player.OwnedPath(world) != world)
                    await Migrate(world, player.OwnedPath(world), ConvertWorld);
            }
            var edited = await Manifest(PlayerDefinitionFiles.PlayerPath(path), player.PlayerPath(path));
            var effective = edited is null ? baseline : edited with { Locations = edited.Locations ?? baseline.Locations };
            string active = Resources(package, effective);
            await Definitions(active, effective.Definitions);
            await Geography(active, effective.Geography);
            if (effective.Locations is { } locations) await Overlay(active, locations);
            var map = await PackageFiles.ReadAsync<ScenarioMapManifest>(PackageFiles.Resolve(active, effective.Map), token);
            await Overlay(active, map.Definition);
            string activeWorld = PackageFiles.Resolve(active, effective.Scenario);
            await Migrate(PlayerDefinitionFiles.PlayerPath(activeWorld), player.PlayerPath(activeWorld), ConvertWorld);
        }

        string officersPath = PackageFiles.Resolve(root, catalog.OfficerDefaults);
        if (marker is null && await Read(PlayerDefinitionFiles.PlayerPath(officersPath)) is { } legacyBytes)
        {
            var baseline = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(officersPath, token);
            var edits = PlayerOfficerFiles.Merge(baseline, PlayerOfficerFiles.Read(legacyBytes));
            // The independently saved player file takes precedence over the older full catalog.
            if (await Read(player.Officers) is { } personalBytes)
            {
                var personal = PlayerOfficerFiles.Read(personalBytes);
                edits = PlayerOfficerFiles.Merge(edits, personal with
                {
                    ContentSetId = personal.ContentSetId == baseline.ContentSetId ? edits.ContentSetId : personal.ContentSetId
                });
            }
            await Stage(player.Officers, PlayerOfficerFiles.Describe(baseline, edits));
        }

        int migrated = changes.Count;
        await Stage(player.MigrationMarker, new { schemaVersion = 3 }, upgradingCopy: true);
        await ScenarioDataFiles.WritePlayerDocumentsAsync(changes.Values.ToArray(), token, inputs,
            migrated == 0 ? null : Validate, player);
        return migrated;

        async Task Validate(IReadOnlyDictionary<string, string> temporary, CancellationToken cancellation)
        {
            var staged = player.WithStaged(temporary);
            foreach (var entry in combined.Scenarios)
            {
                string package = PackageFiles.Resolve(root, entry.Package);
                try
                {
                    var manifest = await ScenarioContentFiles.ReadManifestAsync(package, cancellation, player: staged);
                    var scenario = await ScenarioDataFiles.LoadScenarioAsync(Resources(package, manifest), manifest, cancellation, player: staged);
                    scenario.Validate();
                    if (scenario.ScenarioId != entry.Id || manifest.Preview is { } preview && preview.Id != entry.Id)
                        throw new InvalidDataException("剧本身份与目录不符。");
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    throw new InvalidDataException($"剧本 {entry.Id} 的玩家资料无法升级：{error.Message}", error);
                }
            }
        }

        string Resources(string package, ScenarioContentManifest manifest)
        {
            string resources = ScenarioContentFiles.ResolveResourceRoot(package, manifest.ResourceRoot);
            string relative = Path.GetRelativePath(root, resources);
            if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar)[0] == "..")
                throw new InvalidDataException($"剧本资源超出资料目录：{package}");
            return resources;
        }

        async Task Migrate(string source, string target, Func<JsonObject, Task>? convert = null)
        {
            if (!visited.Add(target)) return;
            var legacy = marker is null ? await Read(source) : null;
            var bytes = legacy ?? (convert is null ? null : await Read(target));
            if (bytes is null) return;
            if (convert is null)
            {
                await Stage(target, JsonSerializer.Deserialize<JsonElement>(PackageFiles.JsonPayload(bytes).Span));
                return;
            }
            var data = JsonNode.Parse(PackageFiles.JsonPayload(bytes).Span) as JsonObject ?? throw new InvalidDataException($"预期资料对象：{source}");
            await convert(data);
            await Stage(target, JsonSerializer.SerializeToElement(data), upgradingCopy: legacy is null);
        }

        async Task<ScenarioContentManifest?> Manifest(string source, string target)
        {
            await Migrate(source, target, async data =>
            {
                int version = Version(data, source);
                if (version == ScenarioContent.CurrentSchemaVersion) return;
                if (version is not (264 or 265)) throw Unsupported(source, version);
                // Custom copies retain the source package's text reference even when their ID changes.
                foreach (var entry in catalog.Scenarios)
                {
                    var original = await ScenarioContentFiles.ReadManifestAsync(PackageFiles.Resolve(root, entry.Package), token, usePlayerManifest: false);
                    if (original.Text != data["text"]?.GetValue<string>() || original.Map != data["map"]?.GetValue<string>()) continue;
                    data["presentation"] = original.Presentation;
                    data["illustrations"] = original.Illustrations;
                    data["sharedText"] = original.SharedText;
                    data["openingMovie"] = original.OpeningMovie;
                    data["schemaVersion"] = ScenarioContent.CurrentSchemaVersion;
                    return;
                }
                throw new InvalidDataException($"找不到旧剧本引用的基础表现资料：{source}");
            });
            if (changes.TryGetValue(target, out var document))
                return ((JsonElement)document.Value).Deserialize<ScenarioContentManifest>(PackageFiles.JsonOptions);
            return await Read(target) is { } bytes ? JsonSerializer.Deserialize<ScenarioContentManifest>(PackageFiles.JsonPayload(bytes).Span, PackageFiles.JsonOptions) : null;
        }

        Task Geography(string resources, string relative)
        {
            string path = PackageFiles.Resolve(resources, relative);
            return Migrate(PlayerDefinitionFiles.PlayerPath(path), player.PlayerPath(path), data =>
            {
                int version = Version(data, path);
                if (version == 3)
                {
                    data.Remove("militaryCityConnections");
                    data["schemaVersion"] = ScenarioGeography.CurrentSchemaVersion;
                }
                else if (version != ScenarioGeography.CurrentSchemaVersion) throw Unsupported(path, version);
                return Task.CompletedTask;
            });
        }

        Task Overlay(string resources, string relative)
        {
            string path = PackageFiles.Resolve(resources, relative);
            return Migrate(PlayerDefinitionFiles.PlayerPath(path), player.PlayerPath(path));
        }

        async Task Definitions(string resources, string relative)
        {
            if (marker is not null) return;
            string path = PackageFiles.Resolve(resources, relative);
            string source = PlayerDefinitionFiles.PlayerPath(path);
            if (await Read(source) is not { } bytes || !visited.Add(player.PlayerPath(path))) return;
            var data = JsonNode.Parse(PackageFiles.JsonPayload(bytes).Span)!.AsObject();
            int version = Version(data, source);
            var current = await PackageFiles.ReadAsync<ScenarioDefinitions>(path, token);
            var comparison = current;
            if (version == 12)
            {
                var landTactics = current.Military?.Tactics.Where(t => t.TargetTerrain == TacticTargetTerrain.Land)
                    .Select(t => t.Id).ToHashSet() ?? [];
                ConvertTactics(data["military"], source, landTactics);
            }
            if (version is 12 or 13 or 14)
            {
                data["schemaVersion"] = ScenarioDefinitions.CurrentSchemaVersion;
                data["trainees"] = JsonSerializer.SerializeToNode(current.Trainees, ScenarioContentFiles.DataJsonOptions);
            }
            else if (version != ScenarioDefinitions.CurrentSchemaVersion) throw Unsupported(source, version);
            if (version is 12 or 13)
            {
                // Full legacy copies have no baseline of their own. Compare against the former area defaults.
                if (current.Military is { } military)
                    comparison = current with { Military = military with { Tactics = [.. military.Tactics.Select(t =>
                        t.EffectArea.Mode == TacticAreaMode.FootprintDistance ? t :
                            t with { EffectArea = new(TacticAreaMode.FootprintDistance, 3) })] } };
            }
            var edited = data.Deserialize<ScenarioDefinitions>(ScenarioContentFiles.DataJsonOptions)
                ?? throw new InvalidDataException($"玩家规则资料为空：{source}");
            await Stage(player.PlayerPath(path), PlayerRuleFiles.Describe(comparison, edited));
        }

        static Task ConvertWorld(JsonObject data)
        {
            int version = Version(data, "scenario");
            if (version == 10)
            {
                // The previous document stored complete values without recording which were intentional.
                // Preserve every value (including null) instead of guessing inheritance from today's rules.
                foreach (var place in data["militaryPlaces"]?.AsArray() ?? throw new InvalidDataException("旧剧本缺少军事据点。"))
                foreach (string field in new[] { "footprint", "canDemolish", "woundedRecovery", "combat", "attack", "destroyedAtZeroDurability" })
                {
                    if (place is not JsonObject row || !row.TryGetPropertyValue(field, out var value))
                        throw new InvalidDataException($"旧剧本据点缺少 {field}。");
                    row[field] = new JsonObject { ["value"] = value?.DeepClone() };
                }
                data["schemaVersion"] = ScenarioDocument.CurrentSchemaVersion;
            }
            else if (version != ScenarioDocument.CurrentSchemaVersion) throw Unsupported("scenario", version);
            ConvertTactics(data["definitionOverrides"]?["military"]?["value"], "scenario");
            return Task.CompletedTask;
        }
    }

    private static int Version(JsonObject data, string path) => data["schemaVersion"] is JsonValue value && value.TryGetValue<int>(out int version)
        ? version : throw new InvalidDataException($"无效的资料版本：{path}");

    private static InvalidDataException Unsupported(string path, int version) => new($"无法升级玩家资料版本 {version}：{path}");

    private static void ConvertTactics(JsonNode? military, string path, IReadOnlySet<int>? landTactics = null)
    {
        if (military is null) return;
        if (military["tactics"] is not JsonArray tactics) throw new InvalidDataException($"缺少兵法目录：{path}");
        foreach (var node in tactics)
        {
            var tactic = node?.AsObject() ?? throw new InvalidDataException($"兵法记录为空：{path}");
            if (landTactics is null && !tactic.ContainsKey("requiresWaterTarget") && tactic.ContainsKey("targetTerrain")) continue;
            if (tactic["requiresWaterTarget"] is not JsonValue value || !value.TryGetValue<bool>(out bool water) || tactic.ContainsKey("targetTerrain"))
                throw new InvalidDataException($"兵法目标地形字段无效：{path}");
            tactic.Remove("requiresWaterTarget");
            var terrain = TacticTargetTerrain.Any;
            if (water) terrain = TacticTargetTerrain.Water;
            else if (landTactics?.Contains(tactic["id"]!.GetValue<int>()) == true) terrain = TacticTargetTerrain.Land;
            tactic["targetTerrain"] = (int)terrain;
        }
    }
}
