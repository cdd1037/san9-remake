using System.Text.Json;
using System.Text.Json.Serialization;
using San9.Core.Domain;
using San9.Content.Scenarios;
using San9.Content.Packages;

namespace San9.Content.Images;

public sealed record AuthoredPortrait(string Id, string Name, ImageFile Image, PortraitAnchor BustAnchor, PortraitAnchor FaceAnchor)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public PortraitGender Gender { get; init; }
}
public sealed record PortraitOverride(string Target, PortraitAnchor BustAnchor, PortraitAnchor FaceAnchor)
{
    public ImageFile? Image { get; init; }
    // Null inherits the underlying assignment. Unspecified explicitly clears it.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PortraitGender? Gender { get; init; }
}

/// <summary>User-owned images and explicit crop overrides; independent of source-version packages.</summary>
public sealed record PortraitPack(int SchemaVersion, string Id, AuthoredPortrait[] Portraits, PortraitOverride[] Overrides)
{
    public const int CurrentSchemaVersion = 2;
    private const string DefaultId = "my-portraits";
    public const string DirectoryName = "portrait-packs/" + DefaultId;
    public const string Manifest = "portraits.json";
    public static PortraitPack Empty => new(CurrentSchemaVersion, DefaultId, [], []);
    public string Key(string id) => $"user/{Id}/{id}";

    public IEnumerable<ImageFile> ImageFiles() => Portraits.Select(p => p.Image)
        .Concat(Overrides.Where(p => p.Image is not null).Select(p => p.Image!));

    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion || !ValidId(Id) || Portraits.Select(p => p.Id).Distinct().Count() != Portraits.Length ||
            Overrides.Select(p => p.Target).Distinct().Count() != Overrides.Length)
            throw new InvalidDataException("Invalid portrait pack version or duplicate identity.");
        foreach (var portrait in Portraits)
        {
            if (!Enum.IsDefined(portrait.Gender) || !ValidId(portrait.Id) || string.IsNullOrWhiteSpace(portrait.Name) || portrait.Image.Channels != 3)
                throw new InvalidDataException("Invalid authored portrait.");
            _ = PackageFiles.Resolve(".", portrait.Image.Path);
            new PortraitDefinition(0, new(Key(portrait.Id), portrait.Image, 0, 0, portrait.Image.Width, portrait.Image.Height),
                portrait.BustAnchor, portrait.FaceAnchor).Validate();
        }
        foreach (var entry in Overrides)
        {
            if (string.IsNullOrWhiteSpace(entry.Target) || entry.Gender is { } gender && !Enum.IsDefined(gender))
                throw new InvalidDataException("Invalid portrait override.");
            var image = entry.Image ?? new ImageFile("check.png", 240, 240, 3);
            if (image.Channels != 3) throw new InvalidDataException("Invalid replacement portrait image.");
            _ = PackageFiles.Resolve(".", image.Path);
            new PortraitDefinition(0, new(entry.Target, image, 0, 0, image.Width, image.Height), entry.BustAnchor, entry.FaceAnchor).Validate();
        }
    }

    private static bool ValidId(string value) => !string.IsNullOrEmpty(value) &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    public PortraitCatalog Resolve(IEnumerable<PortraitDefinition> basis, string root) =>
        Resolve(basis, root, $"portrait-packs/{Id}/");

    internal PortraitCatalog Resolve(IEnumerable<PortraitDefinition> basis, string root, string prefix, string? sourceMod = null)
    {
        Validate();
        var entries = basis.ToDictionary(p => p.Image.Id);
        var baseKeys = entries.Keys.ToHashSet();
        var sources = new Dictionary<string, string>();
        // The numeric field is a runtime display ordinal. Persisted user identity is the namespaced key.
        int ordinal = entries.Values.Select(p => p.Id).DefaultIfEmpty(-1).Max();
        foreach (var entry in Portraits)
        {
            string path = prefix + entry.Image.Path.Replace('\\', '/');
            var file = entry.Image with { Path = path };
            var image = new ImageAsset(Key(entry.Id), file, 0, 0, file.Width, file.Height);
            if (!entries.TryAdd(image.Id, new(checked(++ordinal), image, entry.BustAnchor, entry.FaceAnchor) { SourceMod = sourceMod, DisplayName = entry.Name, Gender = entry.Gender }))
                throw new InvalidDataException($"头像身份重复，请通过 overrides 替换已有头像 {image.Id}。");
            sources[path] = PackageFiles.ResolveRead(root, entry.Image.Path);
        }
        foreach (var entry in Overrides)
        {
            if (!baseKeys.Contains(entry.Target) || !entries.TryGetValue(entry.Target, out var portrait))
                throw new InvalidDataException($"找不到要替换的头像 {entry.Target}。");
            if (entry.Image is { } replacement)
            {
                string path = prefix + replacement.Path.Replace('\\', '/');
                var file = replacement with { Path = path };
                portrait = portrait with { Image = new(entry.Target, file, 0, 0, file.Width, file.Height) };
                sources[path] = PackageFiles.ResolveRead(root, replacement.Path);
            }
            entries[entry.Target] = portrait with { BustAnchor = entry.BustAnchor, FaceAnchor = entry.FaceAnchor, Gender = entry.Gender ?? portrait.Gender };
        }
        return new(entries.Values.ToArray(), sources);
    }
}

public sealed record PortraitCatalog(PortraitDefinition[] Portraits, IReadOnlyDictionary<string, string> ImageSources)
{
    public static PortraitDefinition[] WithDefaults(PortraitDefinition[] portraits, TraineeCatalog? training)
    {
        if (training is null) return portraits;
        var defaults = training.Portraits.ToDictionary(p => p.Key, p => p.Gender);
        return portraits.Select(p => p.Gender is null && defaults.TryGetValue(p.Image.Id, out var gender)
            ? p with { Gender = gender } : p).ToArray();
    }

    // Keep image files and framing out of simulation rules. Pack order must not change a seeded draw.
    public static ScenarioInitialState ApplyTo(ScenarioInitialState scenario, IEnumerable<PortraitDefinition> portraits)
    {
        if (scenario.Trainees is not { } training) return scenario;
        var byKey = training.Portraits.ToDictionary(p => p.Key, StringComparer.Ordinal);
        foreach (var p in portraits)
            if (p.Gender is { } gender) byKey[p.Image.Id] = new(p.Image.Id, gender);
        return scenario with { Trainees = training with { Portraits = [.. byKey.Values.OrderBy(p => p.Key, StringComparer.Ordinal)] } };
    }
}

public static class PortraitPackFiles
{
    public static async Task<PortraitPack> LoadAsync(string root, CancellationToken token = default) =>
        (await ReadSnapshotAsync(root, token)).Pack;

    public static async Task<(PortraitPack Pack, byte[]? Snapshot)> ReadSnapshotAsync(string root, CancellationToken token)
    {
        var bytes = await PlayerDefinitionFiles.ReadOptionalAsync(Path.Combine(root, PortraitPack.Manifest), token);
        if (bytes is null) return (PortraitPack.Empty, null);
        var pack = JsonSerializer.Deserialize<PortraitPack>(PackageFiles.JsonPayload(bytes).Span, PackageFiles.JsonOptions)
            ?? throw new InvalidDataException("头像目录为空。");
        ContentStructure.Validate(pack);
        pack.Validate();
        foreach (var image in pack.ImageFiles())
            if (!File.Exists(PackageFiles.Resolve(root, image.Path)))
                throw new InvalidDataException($"Missing portrait image: {image.Path}");
        return (pack, bytes);
    }
}
