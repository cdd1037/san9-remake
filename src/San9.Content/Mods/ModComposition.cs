using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Content.Mods;

/// <summary>Keep the composition alive while reading its logical content root.</summary>
public sealed record ModComposition(string ContentRoot, string[] Conflicts) : IDisposable
{
    internal PackageOverlay? Overlay { get; init; }
    public void Dispose() => Overlay?.Dispose();
}

public sealed partial class ModLibrary
{
    private static readonly HashSet<string> AssetTypes = new(StringComparer.OrdinalIgnoreCase)
        { ".json", ".png", ".jpg", ".jpeg", ".webp", ".wav", ".ogg", ".mp3", ".ogv", ".wma", ".avi", ".mpg" };

    internal static JsonNode Document(string path)
    {
        using var stream = PackageFiles.OpenRead(path);
        try { return JsonNode.Parse(stream) ?? throw new InvalidDataException($"空数据文件：{path}"); }
        catch (JsonException error) { throw new InvalidDataException($"无法解析 {path}：{error.Message}", error); }
    }

    internal static string JsonPath(string path) => Relative(path).EndsWith(".json", StringComparison.Ordinal)
        ? path : throw new InvalidDataException($"补丁路径必须以 .json 结尾：{path}");

    private static bool CheckAssetPath(string id, string path)
    {
        const string root = "shared/textures/mod-assets/";
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
        if (!path.StartsWith($"{root}{id}/", StringComparison.Ordinal))
            throw new InvalidDataException($"{id} 不能写入其他模组的资源目录。");
        return true;
    }

    private static IEnumerable<(string Target, string Source, JsonArray Operations)> ReadPatches(string id, string file)
    {
        if (Document(file) is not JsonObject documents)
            throw new InvalidDataException($"{id} 的 patches.json 必须以文件路径为键。");

        // Defer only variants so each reads the result of all ordinary edits in this mod.
        List<(string, string, JsonArray)> variants = [];
        foreach (var (path, entry) in documents)
        {
            JsonPath(path);
            CheckAssetPath(id, path);
            if (entry is JsonArray operations)
            {
                yield return (path, path, operations);
                continue;
            }
            if (entry is not JsonObject { Count: 2 } variant || variant["from"] is not JsonValue value ||
                !value.TryGetValue<string>(out var from) || variant["operations"] is not JsonArray edits)
                throw new InvalidDataException($"{id} 的补丁声明无效：{path}");
            if (documents[from] is JsonObject)
                throw new InvalidDataException($"{id} 不能从同包派生文件创建 {path}：{from}");
            variants.Add((path, JsonPath(from), edits));
        }
        foreach (var variant in variants) yield return variant;
    }

    private enum CompositionMode { Startup, Check, Publish }

    public Task<ModComposition> ComposeAsync(string contentRoot, ModPlan plan, CancellationToken token = default,
        bool validate = true) => ComposeAsync(contentRoot, plan, validate ? CompositionMode.Check : CompositionMode.Startup, token);

    private async Task<ModComposition> ComposeAsync(string contentRoot, ModPlan plan, CompositionMode mode, CancellationToken token)
    {
        string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(contentRoot));
        if (!plan.HasContent()) return new(source, []);

        var relativeUserRoot = Path.GetRelativePath(source, Root);
        if (!Path.IsPathRooted(relativeUserRoot) && relativeUserRoot.Split(Path.DirectorySeparatorChar)[0] != "..")
            throw new InvalidDataException("模组库必须位于基础内容目录之外。");
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in PackageOverlay.Files(source))
        {
            token.ThrowIfCancellationRequested();
            if (AssetTypes.Contains(Path.GetExtension(path)) && !path.EndsWith(".player.json", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith("player-scenarios/", StringComparison.Ordinal) && path != "player-scenarios.json")
                files.Add(path, PackageFiles.Resolve(source, path));
        }
        if (!files.ContainsKey("catalog.json")) throw new InvalidDataException("模组需要可读的基础内容目录。");

        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        var patched = new Dictionary<string, Lazy<JsonNode>>(StringComparer.Ordinal);
        var conflicts = new List<string>();
        var patches = new ModPatches();
        var fullFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var packs = new List<string>();
        foreach (var mod in plan.Mods)
        {
            string id = mod.Manifest.Id;
            string folder = Path.Combine(mod.Directory, "files");
            foreach (string path in Files(folder))
            {
                token.ThrowIfCancellationRequested();
                if (!AssetTypes.Contains(Path.GetExtension(path))) throw new InvalidDataException($"{id} 包含不支持的文件：{path}");
                if (CheckAssetPath(id, path) && !packs.Contains(id)) packs.Add(id);
                if (owners.TryGetValue(path, out var previous)) conflicts.Add($"{path}：{id} 覆盖了 {previous} 的文件。");
                owners[path] = id;
                patched.Remove(path);
                fullFiles[path] = id;
                files[path] = PackageFiles.Resolve(folder, path);
            }
            string changes = Path.Combine(mod.Directory, "patches.json");
            if (!File.Exists(changes)) continue;
            foreach (var (path, from, batch) in ReadPatches(id, changes))
            {
                if (path != from && (files.ContainsKey(path) || patched.ContainsKey(path)))
                    throw new InvalidDataException($"{id} 的派生目标已存在：{path}");
                var previous = patched.GetValueOrDefault(from);
                if (!files.TryGetValue(from, out var baseline) && previous is null)
                    throw new InvalidDataException($"{id} 的补丁来源不存在：{from}");
                if (previous is null && owners.TryGetValue(path, out var owner) && owner != id)
                    conflicts.Add($"{path}：{id} 修改了 {owner} 提供的文件。");
                patched[path] = new(() =>
                {
                    var input = previous?.Value ?? Document(baseline!);
                    // Parallel readers share the identity and conflict checks across files.
                    lock (patches) return patches.Apply(id, path, input, batch, mod.Settings);
                });
                if (mode != CompositionMode.Startup) _ = patched[path].Value;
                owners[path] = id;
            }
        }

        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in files.Keys.Concat(patched.Keys.Where(path => !files.ContainsKey(path))))
            if (!destinations.Add(path)) throw new InvalidDataException($"模组路径大小写冲突：{path}");
        var data = patched.ToDictionary(p => p.Key, p => new Lazy<byte[]>(() =>
            JsonSerializer.SerializeToUtf8Bytes(p.Value.Value, ScenarioContentFiles.DataJsonOptions)));
        if (packs.Count > 0)
            data["shared/textures/mod-assets/order.json"] = new(() => JsonSerializer.SerializeToUtf8Bytes(packs));
        var baseScenarioIds = owners.ContainsKey("catalog.json")
            ? (await ContentCatalogFiles.LoadBaseAsync(source, token)).Scenarios.Select(s => s.Id).ToHashSet()
            : null;
        var overlay = new PackageOverlay(Root, files, data)
        {
            BaseScenarioIds = baseScenarioIds,
            FindMod = (path, kind, number) => patches.Origin(path, kind, number) ?? fullFiles.GetValueOrDefault(path)
        };
        try
        {
            var catalog = await ContentCatalogFiles.LoadBaseAsync(overlay.Root, token);
            foreach (var entry in catalog.Scenarios)
                overlay.TransformManifest(entry.Package, manifest =>
                {
                    CheckManifest(overlay.Root, catalog, entry, manifest);
                    if (mode == CompositionMode.Publish ||
                        !owners.ContainsKey(manifest.Scenario) && !owners.ContainsKey(entry.Package + "/content.json"))
                        return manifest;
                    var scenario = patched.TryGetValue(manifest.Scenario, out var document)
                        ? document.Value : Document(PackageFiles.ResolveRead(overlay.Root, manifest.Scenario));
                    return UpdatePreview(manifest, scenario);
                });
            if (mode != CompositionMode.Startup)
                await Task.WhenAll(Task.Run(() => VerifyInputs(plan), token),
                    CheckScenariosAsync(overlay.Root, catalog, token));
            conflicts.AddRange(patches.Conflicts);
            return new(overlay.Root, [.. conflicts]) { Overlay = overlay };
        }
        catch
        {
            overlay.Dispose();
            throw;
        }
    }

    // Selection needs only the date and the owners and colors of visible cities.
    private sealed record PreviewForce(int Id, int ColorCode);
    private sealed record PreviewSite(int Id, SettlementKind Kind, bool IsDormant, int? OwnerId);
    private sealed record PreviewData(int Year, int Month, PreviewForce[] Forces, PreviewSite[] Settlements);

    // A lazy patched scenario is already a JSON tree. Keep the officers, rules and
    // other large sections out of the byte stream until the scenario is opened.
    private static ScenarioContentManifest UpdatePreview(ScenarioContentManifest manifest, JsonNode scenario)
    {
        var options = PackageFiles.JsonOptions;
        var state = new PreviewData(scenario["year"].Deserialize<int>(options), scenario["month"].Deserialize<int>(options),
            scenario["forces"].Deserialize<PreviewForce[]>(options)!, scenario["settlements"].Deserialize<PreviewSite[]>(options)!);
        ContentStructure.Validate(state);
        var colors = state.Forces.ToDictionary(f => f.Id, f => $"color-{f.ColorCode}");
        var cities = state.Settlements.Where(s => s.Kind == SettlementKind.City && !s.IsDormant && s.OwnerId != null)
            .ToDictionary(s => s.Id, s => colors[s.OwnerId!.Value]);
        var updated = manifest.Preview! with { Year = state.Year, Month = state.Month, CityColors = cities };
        return manifest with { Preview = updated };
    }

    private static void CheckManifest(string root, ContentCatalog catalog, ScenarioCatalogEntry entry, ScenarioContentManifest manifest)
    {
        string package = PackageFiles.Resolve(root, entry.Package);
        if (ScenarioContentFiles.ResolveResourceRoot(package, manifest.ResourceRoot) != root ||
            Path.GetFullPath(Path.Combine(package, manifest.Textures.Path)) != PackageFiles.Resolve(root, catalog.Textures))
            throw new InvalidDataException("剧本必须使用当前内容根目录和共享纹理。");
        if (manifest.Preview?.Id != entry.Id) throw new InvalidDataException("剧本身份或预览不符。");
    }

    private static async Task CheckScenariosAsync(string root, ContentCatalog catalog, CancellationToken token)
    {
        string textures = PackageFiles.Resolve(root, catalog.Textures);
        var reader = new ScenarioDataFiles.ScenarioReader(root);
        await Task.WhenAll(Task.Run(CheckAssetsAsync, token), CheckBatchAsync());

        async Task CheckAssetsAsync()
        {
            if (!PackageFiles.Exists(Path.Combine(textures, "textures.json")) &&
                !PackageFiles.Exists(Path.Combine(textures, "mod-assets", "order.json"))) return;
            var assets = await TexturePackageFiles.LoadAsync(textures, token);
            if (PackageFiles.Exists(PackageFiles.Resolve(root, catalog.Opening)))
            {
                var opening = await ContentCatalogFiles.LoadOpeningAsync(root, catalog, token);
                opening.Menu.Validate(assets.Assets);
                opening.Selection.Validate(assets.Assets);
            }
        }

        async Task CheckBatchAsync()
        {
            // Bound in-flight maps and keep mutable validation state private to each worker.
            int count = Math.Min(Math.Clamp(Environment.ProcessorCount, 1, 4), catalog.Scenarios.Length);
            var contexts = Enumerable.Range(0, count).Select(_ => new ScenarioValidationContext()).ToArray();
            foreach (var batch in Enumerable.Range(0, catalog.Scenarios.Length).Chunk(count))
            {
                await Task.WhenAll(batch.Select((i, slot) =>
                    Task.Run(() => PrepareAsync(catalog.Scenarios[i], contexts[slot]), token)));
            }
        }

        async Task PrepareAsync(ScenarioCatalogEntry entry, ScenarioValidationContext validation)
        {
            token.ThrowIfCancellationRequested();
            string package = PackageFiles.Resolve(root, entry.Package);
            try
            {
                var manifest = await ScenarioContentFiles.ReadManifestAsync(package, token);
                var scenario = (await reader.ReadAsync(manifest, token, validation: validation)).Scenario;
                if (entry.Id != scenario.ScenarioId) throw new InvalidDataException("剧本身份不符。");
                var tactics = scenario.Information.Tactics.Select(t => t.Id).ToHashSet();
                if (scenario.Forces.Any(f => f.ProvidedTactics.Any(t => !tactics.Contains(t))))
                    throw new InvalidDataException("势力兵法引用无效。");
            }
            catch (Exception error) when (error is not OperationCanceledException)
            { throw new InvalidDataException($"模组组合后的剧本 {entry.Id} 无效：{error.Message}", error); }
        }
    }
}
