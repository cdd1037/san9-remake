using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Images;
using San9.Content.Packages;

namespace San9.Content.Mods;

public sealed partial class ModLibrary
{
    // All documents belong to one publication. Resolve identities across the entire batch
    // before diffing any file, including scenarios derived from another edited document.
    private sealed class WorkspacePublisher(PlayerContentPaths player, string stage, string modId, CancellationToken token)
    {
        private readonly string _baseline = player.ContentRoot;
        private readonly string _files = Path.Combine(stage, "files");
        private readonly Dictionary<string, JsonNode> _before = new(StringComparer.Ordinal);
        private readonly Dictionary<string, JsonNode> _after = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _variants = new(StringComparer.Ordinal);

        public async Task WriteAsync()
        {
            var catalog = await ContentCatalogFiles.LoadBaseAsync(_baseline, token);
            await ReadEditsAsync(catalog);
            var imageKeys = await PublishArtworkAsync();
            ModPatches.RemapNewIds(modId, _before, _after, imageKeys);
            WriteDocuments();
        }

        private async Task ReadEditsAsync(ContentCatalog catalog)
        {
            void Edit(string path, JsonNode value)
            {
                if (!_before.ContainsKey(path)) _before[path] = Document(PackageFiles.Resolve(_baseline, path));
                _after[path] = value;
            }

            if (File.Exists(player.Officers))
            {
                var shared = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(PackageFiles.Resolve(_baseline, catalog.OfficerDefaults), token);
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
                var source = await ScenarioContentFiles.ReadManifestAsync(PackageFiles.Resolve(_baseline, entry.Package), token);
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
                    var value = await PlayerRuleFiles.LoadAsync(PackageFiles.Resolve(_baseline, path), player, token);
                    Edit(path, JsonSerializer.SerializeToNode(value, ScenarioContentFiles.DataJsonOptions)!);
                }
                else Edit(path, Document(PackageFiles.Resolve(player.Edits, file)));
            }

            if (await PlayerDefinitionFiles.ReadOptionalAsync(player.ScenarioIndex, token) is not { } additions) return;
            var combined = ContentCatalogFiles.WithPlayerScenarios(_baseline, catalog, additions);
            AddScenarios(combined.Scenarios.Skip(catalog.Scenarios.Length), sources);
        }

        private void AddScenarios(IEnumerable<ScenarioCatalogEntry> additions,
            Dictionary<string, (string Manifest, string Scenario)> sources)
        {
            var original = Document(PackageFiles.Resolve(_baseline, "catalog.json"));
            var index = original.DeepClone();
            foreach (var entry in additions)
            {
                string from = Relative(entry.Package);
                if (!from.StartsWith("player-scenarios/", StringComparison.Ordinal) || from.Count(c => c == '/') != 1)
                    throw new InvalidDataException($"自制剧本路径无效：{from}");
                string to = "mod-scenarios/" + from["player-scenarios/".Length..];
                string manifest = to + "/content.json", scenario = to + "/scenario.json";
                _after[manifest] = Document(player.ActivePath(PackageFiles.Resolve(_baseline, from + "/content.json")));
                _after[scenario] = Document(player.ActivePath(PackageFiles.Resolve(_baseline, from + "/scenario.json")));
                _after[manifest]["scenario"] = scenario;
                if (entry.SourceScenarioId is { } id && sources.TryGetValue(id, out var source))
                {
                    _variants.Add(manifest, source.Manifest);
                    _variants.Add(scenario, source.Scenario);
                }
                index["scenarios"]!.AsArray().Add(new JsonObject { ["id"] = entry.Id, ["package"] = to });
            }
            _before.Add("catalog.json", original);
            _after.Add("catalog.json", index);
        }

        private void WriteDocuments()
        {
            var changes = new JsonObject();
            foreach (var (path, original) in _before)
            {
                if (ModPatches.Diff(original, _after[path]) is { Count: > 0 } ops) changes.Add(path, ops);
            }

            var snapshots = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
            JsonNode Snapshot(string path)
            {
                if (snapshots.TryGetValue(path, out var cached)) return cached;
                var source = _before.GetValueOrDefault(path) ?? Document(PackageFiles.Resolve(_baseline, path));
                // Variants read the source after this mod's regular patches have been applied.
                if (changes[path] is JsonArray ops) source = new ModPatches().Apply(modId, path, source, ops);
                return snapshots[path] = source;
            }

            foreach (var (path, value) in _after)
            {
                if (_before.ContainsKey(path)) continue;
                token.ThrowIfCancellationRequested();
                if (_variants.TryGetValue(path, out string? from) && from.EndsWith(".json", StringComparison.Ordinal) &&
                    TryAddVariant(changes, path, from, Snapshot(from), value)) continue;
                Write(PackageFiles.Resolve(_files, path), value);
            }
            if (changes.Count > 0) Write(Path.Combine(stage, "patches.json"), changes);
            if (changes.Count == 0 && !Directory.Exists(_files)) throw new InvalidDataException("没有已保存的可发布修改。");
        }

        private bool TryAddVariant(JsonObject changes, string path, string from, JsonNode source, JsonNode target)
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

        private async Task<Dictionary<string, string>> PublishArtworkAsync()
        {
            string assets = PackageFiles.Resolve(_files, $"shared/textures/mod-assets/{modId}");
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
}
