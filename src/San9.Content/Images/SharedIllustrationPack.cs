using System.Text.Json;
using System.Text.Json.Serialization;
using San9.Content.Packages;

namespace San9.Content.Images;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SharedIllustration(string Id, string Name, ImageFile Image)
{
    public string ModKey(string modId) => $"mod/{modId}/{Id}";
}

public sealed record SharedIllustrationCatalog(ImageAsset[] Assets,
    IReadOnlyDictionary<string, string> ImageSources, IReadOnlyDictionary<string, string> Names)
{
    public static SharedIllustrationCatalog Empty { get; } =
        new([], new Dictionary<string, string>(), new Dictionary<string, string>());

    public static SharedIllustrationCatalog Combine(params IEnumerable<SharedIllustrationCatalog> layers)
    {
        var populated = layers.Where(layer => layer.Assets.Length != 0).ToArray();
        if (populated.Length == 0) return Empty;
        if (populated.Length == 1) return populated[0];

        var names = new Dictionary<string, string>();
        foreach (var (key, name) in populated.SelectMany(l => l.Names))
            if (!names.TryAdd(key, name)) throw new InvalidDataException($"共享图片身份重复 {key}。");
        return new(populated.SelectMany(l => l.Assets).ToArray(), populated.SelectMany(l => l.ImageSources).ToDictionary(), names);
    }
}

/// <summary>User-owned complete images. Keys are independent of the definitions referencing them.</summary>
public sealed record SharedIllustrationPack(int SchemaVersion, SharedIllustration[] Images)
{
    public const int CurrentSchemaVersion = 2;
    public const string LegacyDirectory = "treasure-illustrations";
    public const string DirectoryName = "gallery";
    public const string Manifest = "illustrations.json";

    public string PlayerKey(SharedIllustration entry) =>
        SchemaVersion == 1 ? $"user/{LegacyDirectory}/{entry.Id}" : $"user/{entry.Id}";

    public IEnumerable<ImageFile> Files() => Images.Select(i => i.Image).Distinct();

    public static SharedIllustrationPack Empty { get; } = new(CurrentSchemaVersion, []);

    public void Validate()
    {
        ContentStructure.Validate(this);
        if (SchemaVersion is not (1 or CurrentSchemaVersion) || Images.Select(i => i.Id).Distinct().Count() != Images.Length)
            throw new InvalidDataException("共享图片目录版本或身份无效。");
        foreach (var entry in Images)
        {
            if (string.IsNullOrEmpty(entry.Id) || entry.Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_') ||
                string.IsNullOrWhiteSpace(entry.Name) || entry.Image.Channels is not (1 or 3 or 4))
                throw new InvalidDataException("共享图片名称、身份或图片格式无效。");
            _ = PackageFiles.Resolve(".", entry.Image.Path);
            new ImageAsset(entry.Id, entry.Image, 0, 0, entry.Image.Width, entry.Image.Height).Validate();
        }
    }

    public SharedIllustrationCatalog Resolve(string root) => Resolve(root, DirectoryName + "/");

    internal SharedIllustrationCatalog Resolve(string root, string prefix, string? modId = null)
    {
        Validate();
        string Key(SharedIllustration entry) => modId is null ? PlayerKey(entry) : entry.ModKey(modId);
        var assets = Images.Select(entry => new ImageAsset(Key(entry),
            entry.Image with { Path = prefix + entry.Image.Path.Replace('\\', '/') },
            0, 0, entry.Image.Width, entry.Image.Height)).ToArray();
        var sources = Images.Select((entry, index) => KeyValuePair.Create(assets[index].Path, PackageFiles.ResolveRead(root, entry.Image.Path)))
            .Distinct().ToDictionary();
        ImageAssetFiles.ValidateCatalog(assets);
        return new(assets, sources, Images.ToDictionary(Key, entry => entry.Name));
    }
}

public static class SharedIllustrationPackFiles
{
    public static string WorkspaceRoot(string workspace)
    {
        string current = Path.Combine(workspace, SharedIllustrationPack.DirectoryName);
        string legacy = Path.Combine(workspace, SharedIllustrationPack.LegacyDirectory);
        return !File.Exists(Path.Combine(current, SharedIllustrationPack.Manifest)) &&
            File.Exists(Path.Combine(legacy, SharedIllustrationPack.Manifest)) ? legacy : current;
    }

    public static async Task<SharedIllustrationPack> LoadAsync(string root, CancellationToken token = default) =>
        (await ReadSnapshotAsync(root, token)).Pack;

    public static async Task<(SharedIllustrationPack Pack, byte[]? Snapshot)> ReadSnapshotAsync(string root, CancellationToken token)
    {
        var bytes = await PlayerDefinitionFiles.ReadOptionalAsync(Path.Combine(root, SharedIllustrationPack.Manifest), token);
        if (bytes is null) return (SharedIllustrationPack.Empty, null);
        var pack = JsonSerializer.Deserialize<SharedIllustrationPack>(PackageFiles.JsonPayload(bytes).Span, PackageFiles.JsonOptions)
            ?? throw new InvalidDataException("共享图片目录为空。");
        pack.Validate();
        foreach (var file in pack.Files())
            if (!File.Exists(PackageFiles.Resolve(root, file.Path))) throw new InvalidDataException($"找不到共享图片文件 {file.Path}。");
        return (pack, bytes);
    }
}
