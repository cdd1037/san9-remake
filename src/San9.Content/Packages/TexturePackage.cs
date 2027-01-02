using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Images;
using San9.Content.Interface;
using San9.Content.Maps;
using San9.Content.Mods;

namespace San9.Content.Packages;

public sealed record TextureSourceStamp(string Name, long Length, string Sha256);

public sealed record CloudPlacement(int Side, int A, int B, int C);

public sealed record MapResources(MapSeason[] Seasons, ImageAsset[] Assets, MapMask[] Masks,
    MapComposition[] Compositions, MapAnimationClip[] Clips, int[] MaskPositions,
    int[] MaskHeightAdjustments, CloudPlacement[] CloudPlacements, byte[] MinimapColors)
{
    [System.Text.Json.Serialization.JsonRequired] public MapUnitCatalog Units { get; init; } = MapUnitCatalog.Empty;
    [System.Text.Json.Serialization.JsonRequired] public TerrainStyle[] TerrainStyles { get; init; } = [];
}

/// <summary>Source-version resources. No scenario state or scenario identifier belongs here.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(TexturePackageJsonConverter))]
public sealed record TexturePackage(int SchemaVersion, int ConversionVersion, string SourceBuild, TextureSourceStamp[] Sources,
    MapResources Map, InterfaceSkin Skin, TextureLibrary Library, PortraitDefinition[] Portraits)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, string> ImageSources { get; init; } = new Dictionary<string, string>();
    [System.Text.Json.Serialization.JsonIgnore]
    public SharedIllustrationCatalog SharedIllustrations { get; init; } = SharedIllustrationCatalog.Empty;
    public const int CurrentSchemaVersion = 10;
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<ImageAsset> Assets => Map.Assets.Concat(Map.Seasons.SelectMany(s => s.Textures))
        .Concat(Skin.Assets).Concat(Library.WithImages(SharedIllustrations)).Concat(Portraits.Select(p => p.Image));

    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion || Map.MinimapColors.Length != 32 || Map.MaskPositions.Length != 288 ||
            Map.MaskHeightAdjustments.Length != 16) throw new InvalidDataException("Invalid texture package.");
        if (Map.TerrainStyles.Select(s => s.Id).Distinct().Count() != Map.TerrainStyles.Length ||
            Map.TerrainStyles.Any(s => s.Id < 0 || s.VariantCount == 0 || s.Levels.Length == 0 ||
                s.Levels.Select(l => l.Elevation).Distinct().Count() != s.Levels.Length ||
                s.Levels.Any(l => l.Elevation < 0 || l.Resources.Length != 16 * s.VariantCount)))
            throw new InvalidDataException("Invalid terrain styles.");
        if (Sources.Any(s => string.IsNullOrWhiteSpace(s.Name) || s.Name.IndexOfAny(['/', '\\', ':']) >= 0 ||
            s.Length < 0 || s.Sha256 is null || s.Sha256.Length != 64 || s.Sha256.Any(c => !Uri.IsHexDigit(c))))
            throw new InvalidDataException("Invalid texture source fingerprint.");
        if (Portraits.Select(p => p.Id).Distinct().Count() != Portraits.Length) throw new InvalidDataException("Duplicate portrait ID.");
        foreach (var portrait in Portraits) portrait.Validate();
        if (Map.Units.Formations.Length > 0 && Skin.Flags is null) throw new InvalidDataException("Missing flag pattern.");
        Map.Units.Validate(Map.Clips.ToDictionary(c => c.Id), Map.Assets.Select(a => a.Id).ToHashSet());
        MapPackageFiles.ValidateBuildingSmoke(Map.Compositions, Map.Clips.ToDictionary(c => c.Id));
        Skin.Validate(); Library.Validate(); ImageAssetFiles.ValidateCatalog(Assets);
        MapPackageFiles.ValidateAnimations(new(Map.Clips, []), Map.Assets.ToDictionary(a => a.Id), new HashSet<int>());
    }
}

public static class TexturePackageFiles
{
    /// <summary>Materializes an already parsed manifest without reading or parsing its JSON again.</summary>
    public static TexturePackage Read(JsonElement manifest)
    {
        var package = TexturePackageJsonConverter.ReadManifest(manifest, PackageFiles.JsonOptions);
        package.Validate();
        return package;
    }

    private static ImageFileTable ReadFiles(JsonObject manifest)
    {
        var files = manifest["files"]?.Deserialize<ImageFile[]>(PackageFiles.JsonOptions)
            ?? throw new JsonException("Missing image file table.");
        ContentStructure.Validate(files);
        return new(files);
    }

    public static T ReadUnit<T>(JsonObject manifest, string unit)
    {
        return manifest[unit].Deserialize<T>(ReadFiles(manifest).Options(PackageFiles.JsonOptions))
            ?? throw new InvalidDataException($"Missing texture unit: {unit}");
    }

    /// <summary>Replaces a unit without interpreting its obsolete definitions. Retained file indices stay valid.</summary>
    public static TexturePackage ReplaceUnit<T>(JsonObject manifest, string unit, T replacement)
    {
        var table = ReadFiles(manifest);
        manifest[unit] = JsonSerializer.SerializeToNode(replacement, table.Options(PackageFiles.JsonOptions));
        manifest["files"] = JsonSerializer.SerializeToNode(table.Files, PackageFiles.JsonOptions);
        return manifest.Deserialize<TexturePackage>(PackageFiles.JsonOptions)
            ?? throw new InvalidDataException("Empty texture package.");
    }

    public static async Task<TexturePackage> LoadAsync(string root, CancellationToken token = default, string? portraitPackRoot = null,
        string? sharedIllustrationRoot = null)
    {
        var package = await ReadPackageAsync(Path.Combine(root, "textures.json"), token);
        var mods = await ModArtwork.OpenAsync(root, token);
        if (mods.Order.Length == 0 && portraitPackRoot is null && sharedIllustrationRoot is null) return package;

        var portraits = package.Portraits;
        var sources = new Dictionary<string, string>();
        void ApplyPortraits(PortraitCatalog layer)
        {
            portraits = layer.Portraits;
            foreach (var (key, file) in layer.ImageSources) sources.Add(key, file);
        }

        foreach (string id in mods.Order)
        {
            string prefix = $"mod-assets/{id}/{PortraitPack.DirectoryName}/";
            var pack = await mods.ReadAsync<PortraitPack>(prefix, PortraitPack.Manifest, p => p.ImageFiles(), token);
            if (pack is not null) ApplyPortraits(pack.Resolve(portraits, PackageFiles.Resolve(root, prefix), prefix, id));
        }
        if (portraitPackRoot is not null)
        {
            var pack = await PortraitPackFiles.LoadAsync(portraitPackRoot, token);
            if (pack.Portraits.Length != 0 || pack.Overrides.Length != 0)
                ApplyPortraits(pack.Resolve(portraits, portraitPackRoot));
        }
        var illustrations = await mods.IllustrationsAsync(token);
        if (sharedIllustrationRoot is not null)
        {
            var pack = await SharedIllustrationPackFiles.LoadAsync(sharedIllustrationRoot, token);
            illustrations = SharedIllustrationCatalog.Combine(illustrations, pack.Resolve(sharedIllustrationRoot));
        }
        if (portraits == package.Portraits && illustrations.Assets.Length == 0 && mods.Order.Length == 0) return package;
        if (mods.Order.Length > 0 || illustrations.Assets.Length > 0)
        {
            var keys = package.Skin.Assets.Concat(package.Library.Assets).Select(a => a.Id).ToHashSet();
            foreach (var asset in portraits.Select(p => p.Image).Concat(illustrations.Assets))
                if (!keys.Add(asset.Id)) throw new InvalidDataException($"图片身份重复 {asset.Id}。");
            var active = portraits.Select(p => p.Image.Path).ToHashSet();
            foreach (string key in sources.Keys.Where(key => !active.Contains(key)).ToArray()) sources.Remove(key);
        }
        foreach (var (key, file) in illustrations.ImageSources) sources.Add(key, file);
        package = package with { Portraits = portraits, SharedIllustrations = illustrations, ImageSources = sources };
        package.Validate();
        return package;
    }

    private static async Task<TexturePackage> ReadPackageAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (PackageFiles.Model<TexturePackage>(path) is { } textures) return textures;
        await using var stream = PackageFiles.OpenRead(path);
        try
        {
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            if (document.RootElement.ValueKind == JsonValueKind.Null) throw new InvalidDataException("Empty content file.");
            return Read(document.RootElement);
        }
        catch (JsonException error)
        {
            // Match the serializer's public exception contract for malformed input.
            throw new JsonException($"{path}: {error.Message}", error.Path, error.LineNumber, error.BytePositionInLine, error);
        }
    }

    /// <summary>Editors can list mod artwork without loading the full texture manifest.</summary>
    public static async Task<SharedIllustrationCatalog> LoadModIllustrationsAsync(string root, CancellationToken token = default) =>
        await (await ModArtwork.OpenAsync(root, token)).IllustrationsAsync(token);
}

/// <summary>Only exact package paths may bind images, even on a case-insensitive file system.</summary>
internal sealed class ModArtwork(string root, string[] order, HashSet<string> files)
{
    public string[] Order { get; } = order;

    public static async Task<ModArtwork> OpenAsync(string root, CancellationToken token)
    {
        string directory = Path.Combine(root, "mod-assets");
        string path = Path.Combine(directory, "order.json");
        if (!PackageFiles.Exists(path)) return new(root, [], []);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string relative in PackageOverlay.Files(directory))
        {
            token.ThrowIfCancellationRequested();
            if (!files.Add("mod-assets/" + relative))
                throw new InvalidDataException($"模组图片路径大小写冲突 {relative}。");
        }
        Require(files, "mod-assets/order.json");
        var ids = await PackageFiles.ReadAsync<string[]>(path, token);
        if (ids.Select(ModLibrary.CheckId).Distinct().Count() != ids.Length)
            throw new InvalidDataException("资源模组加载顺序中含重复项。");
        return new(root, ids, files);
    }

    private static void Require(HashSet<string> files, string path)
    {
        if (!files.TryGetValue(path, out var actual) || actual != path)
            throw new InvalidDataException($"模组资源路径不存在或大小写不符 {path}。");
    }

    public async Task<T?> ReadAsync<T>(string prefix, string manifest, Func<T, IEnumerable<ImageFile>> images,
        CancellationToken token) where T : class
    {
        string path = prefix + manifest;
        if (!files.Contains(path) && !Directory.Exists(PackageFiles.Resolve(root, prefix)) &&
            !files.Any(file => file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) return null;
        Require(files, path);
        var pack = await PackageFiles.ReadAsync<T>(PackageFiles.Resolve(root, path), token);
        foreach (var image in images(pack)) Require(files, prefix + image.Path);
        return pack;
    }

    public async Task<SharedIllustrationCatalog> IllustrationsAsync(CancellationToken token)
    {
        var layers = new List<SharedIllustrationCatalog>();
        foreach (string id in Order)
        {
            string prefix = $"mod-assets/{id}/{SharedIllustrationPack.DirectoryName}/";
            var pack = await ReadAsync<SharedIllustrationPack>(prefix, SharedIllustrationPack.Manifest, p => p.Files(), token);
            if (pack is null) continue;
            layers.Add(pack.Resolve(PackageFiles.Resolve(root, prefix), prefix, id));
        }
        return SharedIllustrationCatalog.Combine(layers);
    }
}
