using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Content.Mods;

public sealed record ModComposition(string ContentRoot, string[] Conflicts);

public sealed partial class ModLibrary
{
    private static readonly HashSet<string> AssetTypes = new(StringComparer.OrdinalIgnoreCase)
        { ".json", ".png", ".jpg", ".jpeg", ".webp", ".wav", ".ogg", ".mp3", ".ogv", ".wma" };

    internal static JsonNode Document(string path)
    {
        try { return JsonNode.Parse(File.ReadAllBytes(path)) ?? throw new InvalidDataException($"空数据文件：{path}"); }
        catch (JsonException error) { throw new InvalidDataException($"无法解析 {path}：{error.Message}", error); }
    }

    public async Task<ModComposition> ComposeAsync(string contentRoot, ModPlan plan, CancellationToken token = default)
    {
        string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(contentRoot));
        if (plan.Mods.All(m => !File.Exists(Path.Combine(m.Directory, "patches.json")) &&
            !Directory.Exists(Path.Combine(m.Directory, "files")))) return new(source, []);

        var relativeUserRoot = Path.GetRelativePath(source, Root);
        if (!Path.IsPathRooted(relativeUserRoot) && relativeUserRoot.Split(Path.DirectorySeparatorChar)[0] != "..")
            throw new InvalidDataException("模组库必须位于基础内容目录之外。");
        var inputs = Files(source).Where(path => AssetTypes.Contains(Path.GetExtension(path)) &&
            !path.EndsWith(".player.json", StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith("player-scenarios/", StringComparison.Ordinal) && path != "player-scenarios.json").ToArray();
        if (!inputs.Contains("catalog.json")) throw new InvalidDataException("模组需要已转换的基础内容目录。");
        using var stamp = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        stamp.AppendData(Encoding.UTF8.GetBytes($"2\0{source}\0{plan.ContentHash}"));
        foreach (string path in inputs)
        {
            token.ThrowIfCancellationRequested();
            var file = new FileInfo(Path.Combine(source, path));
            stamp.AppendData(Encoding.UTF8.GetBytes($"{path}\0{file.Length}\0{file.LastWriteTimeUtc.Ticks}\0"));
        }
        string cache = Path.Combine(Root, "mod-cache");
        string target = Path.Combine(cache, Convert.ToHexString(stamp.GetHashAndReset()));
        string report = Path.Combine(target, "conflicts.json");
        if (File.Exists(report))
        {
            VerifyInputs(plan);
            return new(Path.Combine(target, "content"), Read<string[]>(report));
        }

        string staging = Path.Combine(cache, ".building-" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(staging, "content");
        Directory.CreateDirectory(root);
        try
        {
            var pending = inputs.ToDictionary(p => p, p => Path.Combine(source, p), StringComparer.Ordinal);
            var owners = new Dictionary<string, string>(StringComparer.Ordinal);
            var patched = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
            var conflicts = new List<string>();
            var patches = new ModPatches();
            var packs = new List<string>();
            foreach (var mod in plan.Mods)
            {
                string id = mod.Manifest.Id;
                string folder = Path.Combine(mod.Directory, "files");
                foreach (string path in Files(folder))
                {
                    token.ThrowIfCancellationRequested();
                    if (!AssetTypes.Contains(Path.GetExtension(path))) throw new InvalidDataException($"{id} 包含不支持的文件：{path}");
                    if (path.StartsWith("shared/textures/mod-assets/", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!path.StartsWith($"shared/textures/mod-assets/{id}/", StringComparison.Ordinal))
                            throw new InvalidDataException($"{id} 不能写入其他模组的资源目录。");
                        if (!packs.Contains(id)) packs.Add(id);
                    }
                    if (owners.TryGetValue(path, out var previous)) conflicts.Add($"{path}：{id} 覆盖了 {previous} 的文件。");
                    owners[path] = id;
                    patched.Remove(path);
                    pending[path] = PackageFiles.Resolve(folder, path);
                }
                string changes = Path.Combine(mod.Directory, "patches.json");
                if (!File.Exists(changes)) continue;
                if (Document(changes) is not JsonObject documents)
                    throw new InvalidDataException($"{id} 的 patches.json 必须以文件路径为键。");
                foreach (var (path, operations) in documents)
                {
                    if (!Relative(path).EndsWith(".json", StringComparison.Ordinal) || operations is not JsonArray batch ||
                        !pending.TryGetValue(path, out var baseline))
                        throw new InvalidDataException($"{id} 的修改目标或操作列表无效：{path}");
                    if (path.StartsWith("shared/textures/mod-assets/", StringComparison.OrdinalIgnoreCase) &&
                        !path.StartsWith($"shared/textures/mod-assets/{id}/", StringComparison.Ordinal))
                        throw new InvalidDataException($"{id} 不能修改其他模组的资源目录。");
                    if (!patched.ContainsKey(path) && owners.TryGetValue(path, out var owner) && owner != id)
                        conflicts.Add($"{path}：{id} 修改了 {owner} 提供的文件。");
                    patched[path] = patches.Apply(id, path, patched.GetValueOrDefault(path) ?? Document(baseline), batch);
                    owners[path] = id;
                }
            }

            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, original) in pending)
            {
                token.ThrowIfCancellationRequested();
                if (!destinations.Add(path)) throw new InvalidDataException($"模组路径大小写冲突：{path}");
                string output = PackageFiles.Resolve(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                if (patched.TryGetValue(path, out var doc)) Write(output, doc);
                else File.Copy(original, output);
            }
            if (packs.Count > 0) Write(Path.Combine(root, "shared", "textures", "mod-assets", "order.json"), packs);
            VerifyInputs(plan);
            await ValidateContentAsync(root, token);
            conflicts.AddRange(patches.Conflicts);
            Write(Path.Combine(staging, "conflicts.json"), conflicts);
            token.ThrowIfCancellationRequested();
            try { Directory.Move(staging, target); }
            catch (IOException) when (File.Exists(report)) { /* Another process completed this composition. */ }
            return new(Path.Combine(target, "content"), [.. conflicts]);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }

    private static async Task ValidateContentAsync(string root, CancellationToken token)
    {
        var catalog = await ContentCatalogFiles.LoadBaseAsync(root, token);
        string textures = PackageFiles.Resolve(root, catalog.Textures);
        if (File.Exists(Path.Combine(textures, "textures.json")) || File.Exists(Path.Combine(textures, "mod-assets", "order.json")))
        {
            var assets = await TexturePackageFiles.LoadAsync(textures, token);
            if (File.Exists(PackageFiles.Resolve(root, catalog.Opening)))
            {
                var opening = await ContentCatalogFiles.LoadOpeningAsync(root, catalog, token);
                opening.Menu.Validate(assets.Assets);
                opening.Selection.Validate(assets.Assets);
            }
        }
        var validation = new ScenarioValidationContext();
        foreach (var entry in catalog.Scenarios)
        {
            token.ThrowIfCancellationRequested();
            string package = PackageFiles.Resolve(root, entry.Package);
            try
            {
                var manifest = await ScenarioContentFiles.ReadManifestAsync(package, token);
                if (ScenarioContentFiles.ResolveResourceRoot(package, manifest.ResourceRoot) != root ||
                    Path.GetFullPath(Path.Combine(package, manifest.Textures.Path)) != PackageFiles.Resolve(root, catalog.Textures))
                    throw new InvalidDataException("剧本必须使用当前内容根目录和共享纹理。");
                var scenario = await ScenarioDataFiles.LoadScenarioAsync(root, manifest, token);
                scenario.Validate(validation);
                if (entry.Id != scenario.ScenarioId || manifest.Preview is not { } preview || preview.Id != entry.Id)
                    throw new InvalidDataException("剧本身份或预览不符。");
                var colors = scenario.Forces.ToDictionary(f => f.Id, f => $"color-{f.ColorCode}");
                var tactics = scenario.Information.Tactics.Select(t => t.Id).ToHashSet();
                if (scenario.Forces.Any(f => f.ProvidedTactics.Any(t => !tactics.Contains(t))))
                    throw new InvalidDataException("势力兵法引用无效。");
                var cities = scenario.Settlements.Where(s => s.Kind == SettlementKind.City && !s.IsDormant && s.OwnerId != null)
                    .ToDictionary(s => s.Id, s => colors[s.OwnerId!.Value]);
                var updated = preview with { Year = scenario.Year, Month = scenario.Month, CityColors = cities };
                Write(Path.Combine(package, "content.json"), manifest with { Preview = updated });
            }
            catch (Exception error) when (error is not OperationCanceledException)
            { throw new InvalidDataException($"模组组合后的剧本 {entry.Id} 无效：{error.Message}", error); }
        }
    }
}
