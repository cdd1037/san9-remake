using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Scenarios;

namespace San9.Content.Packages;

/// <summary>Upgrades staged player documents from 0.5.2 before mod publication.</summary>
public static class PlayerContentUpgrade
{
    public static async Task<int> ApplyAsync(PlayerContentPaths player, CancellationToken token = default)
    {
        string root = player.ContentRoot;
        var catalog = await ContentCatalogFiles.LoadBaseAsync(root, token);
        var inputs = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        var changes = new Dictionary<string, ScenarioDataFiles.PlayerDocument>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        async Task<byte[]?> Read(string path)
        {
            if (!inputs.TryGetValue(path, out var bytes))
                inputs[path] = bytes = await PlayerDefinitionFiles.ReadOptionalAsync(path, token);
            return bytes;
        }

        var combined = ContentCatalogFiles.WithPlayerScenarios(root, catalog, await Read(player.ScenarioIndex));
        if (catalog.SharedMap is { } sharedMap) await Geography(root, sharedMap.Geography);
        foreach (var entry in combined.Scenarios)
        {
            string package = PackageFiles.Resolve(root, entry.Package);
            string path = Path.Combine(package, "content.json");
            bool custom = !catalog.Scenarios.Contains(entry);
            if (custom && player.OwnedPath(path) == path)
                throw new InvalidDataException($"自制剧本目录无效：{entry.Package}");
            var baseline = custom ? await Manifest(player.OwnedPath(path)) :
                await ScenarioContentFiles.ReadManifestAsync(package, token, usePlayerManifest: false);
            if (baseline is null) throw new InvalidDataException($"缺少剧本入口：{path}");
            if (custom)
            {
                string resources = Resources(package, baseline);
                string world = PackageFiles.Resolve(resources, baseline.Scenario);
                if (player.OwnedPath(world) != world)
                    await World(player.OwnedPath(world));
            }
            var edited = await Manifest(player.PlayerPath(path));
            var effective = edited ?? baseline;
            string active = Resources(package, effective);
            await Geography(active, effective.Geography);
            await World(player.PlayerPath(PackageFiles.Resolve(active, effective.Scenario)));
        }

        if (changes.Count == 0) return 0;
        await ScenarioDataFiles.WritePlayerDocumentsAsync(changes.Values.ToArray(), token, inputs, Validate, player);
        return changes.Count;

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

        async Task Migrate(string path, int previous, int current, Func<JsonObject, Task> convert)
        {
            if (!visited.Add(path) || await Read(path) is not { } bytes) return;
            var data = JsonNode.Parse(PackageFiles.JsonPayload(bytes).Span) as JsonObject
                ?? throw new InvalidDataException($"预期资料对象：{path}");
            int version = Version(data, path);
            if (version == current) return;
            if (version != previous) throw Unsupported(path, version);
            await convert(data);
            data["schemaVersion"] = current;
            changes[path] = new(path, JsonSerializer.SerializeToElement(data), bytes);
        }

        async Task<ScenarioContentManifest?> Manifest(string path)
        {
            await Migrate(path, 265, ScenarioContent.CurrentSchemaVersion, async data =>
            {
                // Custom copies retain the source package's text reference even when their ID changes.
                foreach (var entry in catalog.Scenarios)
                {
                    var original = await ScenarioContentFiles.ReadManifestAsync(PackageFiles.Resolve(root, entry.Package), token, usePlayerManifest: false);
                    if (original.Text != data["text"]?.GetValue<string>() || original.Map != data["map"]?.GetValue<string>()) continue;
                    data["presentation"] = original.Presentation;
                    data["illustrations"] = original.Illustrations;
                    data["sharedText"] = original.SharedText;
                    data["openingMovie"] = original.OpeningMovie;
                    return;
                }
                throw new InvalidDataException($"找不到旧剧本引用的基础表现资料：{path}");
            });
            if (changes.TryGetValue(path, out var document))
                return ((JsonElement)document.Value).Deserialize<ScenarioContentManifest>(PackageFiles.JsonOptions);
            return await Read(path) is { } bytes ? JsonSerializer.Deserialize<ScenarioContentManifest>(PackageFiles.JsonPayload(bytes).Span, PackageFiles.JsonOptions) : null;
        }

        Task Geography(string resources, string relative) =>
            Migrate(player.PlayerPath(PackageFiles.Resolve(resources, relative)), 3, ScenarioGeography.CurrentSchemaVersion, data =>
            {
                data.Remove("militaryCityConnections");
                return Task.CompletedTask;
            });

        Task World(string path) =>
            Migrate(path, 10, ScenarioDocument.CurrentSchemaVersion, data =>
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
                return Task.CompletedTask;
            });
    }

    private static int Version(JsonObject data, string path) => data["schemaVersion"] is JsonValue value && value.TryGetValue<int>(out int version)
        ? version : throw new InvalidDataException($"无效的资料版本：{path}");

    private static InvalidDataException Unsupported(string path, int version) => new($"无法升级玩家资料版本 {version}：{path}");
}
