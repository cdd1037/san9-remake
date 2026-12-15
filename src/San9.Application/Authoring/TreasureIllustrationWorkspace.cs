using System.Collections.Immutable;
using System.Text.Json;
using San9.Content.Images;
using San9.Content.Packages;

namespace San9.Application.Authoring;

/// <summary>Imported images have independent keys and publish with the shared treasure draft.</summary>
public sealed class TreasureIllustrationWorkspace
{
    private TreasureIllustrationPack _saved;
    private byte[]? _expected;
    private ImmutableDictionary<string, byte[]> _pending = ImmutableDictionary<string, byte[]>.Empty;
    public string Root { get; }
    public string ManifestPath => Path.Combine(Root, "illustrations.json");
    public TreasureIllustrationPack Pack { get; private set; }
    public bool HasChanges => !Pack.Images.SequenceEqual(_saved.Images);
    internal Action? Changing { get; set; }
    internal sealed record Draft(TreasureIllustrationPack Pack, ImmutableDictionary<string, byte[]> Pending);
    internal Draft Capture() => new(Pack, _pending);
    internal void Restore(Draft draft) => (Pack, _pending) = draft;
    internal TreasureIllustrationCatalog Inherited { get; }
    public TreasureIllustrationCatalog Catalog => Inherited.Append(Pack.Resolve(Root));

    private TreasureIllustrationWorkspace(string root, TreasureIllustrationPack pack, byte[]? expected, TreasureIllustrationCatalog inherited)
    { Root = root; Pack = _saved = pack; _expected = expected; Inherited = inherited; }

    public static async Task<TreasureIllustrationWorkspace> OpenAsync(string root, CancellationToken token = default, string? textureRoot = null)
    {
        root = Path.GetFullPath(root);
        byte[]? expected = await PlayerDefinitionFiles.ReadOptionalAsync(Path.Combine(root, "illustrations.json"), token);
        var pack = expected is null ? TreasureIllustrationPack.Empty
            : JsonSerializer.Deserialize<TreasureIllustrationPack>(PackageFiles.JsonPayload(expected).Span, PackageFiles.JsonOptions)
                ?? throw new InvalidDataException("宝物插画目录为空。");
        pack.Validate();
        foreach (var image in pack.Images.Select(i => i.Image).Distinct())
            if (!File.Exists(PackageFiles.Resolve(root, image.Path))) throw new InvalidDataException($"找不到插画 {image.Path}。");
        var inherited = textureRoot is null ? TreasureIllustrationCatalog.Empty
            : await TexturePackageFiles.LoadModIllustrationsAsync(textureRoot, token);
        var result = new TreasureIllustrationWorkspace(root, pack, expected, inherited);
        _ = result.Catalog;
        return result;
    }

    public TreasureIllustration Add(string name, PngImage image)
    {
        string id = Guid.NewGuid().ToString("N");
        var file = new ImageFile($"images/{id}.png", image.Width, image.Height, image.Channels);
        var entry = new TreasureIllustration(id, name.Trim(), file);
        var next = Pack with { Images = [.. Pack.Images, entry] };
        next.Validate();
        byte[] bytes = image.Encode();
        Changing?.Invoke();
        _pending = _pending.Add(file.Path, bytes); Pack = next;
        return entry;
    }

    public PngImage ReadImage(string key)
    {
        if (Inherited.Assets.SingleOrDefault(a => a.Id == key) is { } asset)
            return Decode(asset.File, File.ReadAllBytes(Inherited.ImageSources[asset.Path]));
        return ReadImage(Pack.Images.Single(i => i.Key == key).Image, _pending);
    }

    private PngImage ReadImage(ImageFile image, ImmutableDictionary<string, byte[]> pending) =>
        Decode(image, pending.TryGetValue(image.Path, out var bytes) ? bytes
            : File.ReadAllBytes(PackageFiles.Resolve(Root, image.Path)));

    private static PngImage Decode(ImageFile image, byte[] source)
    {
        var decoded = PngImage.Decode(source);
        if (decoded.Width != image.Width || decoded.Height != image.Height || decoded.Channels != image.Channels)
            throw new InvalidDataException("宝物插画尺寸或像素格式与目录不符。");
        return decoded;
    }

    internal sealed record Publication(ScenarioDataFiles.PlayerDocument Document, TreasureIllustrationPack Pack,
        ImmutableDictionary<string, byte[]> Pending);

    internal Publication CapturePublication() => new(new(ManifestPath, Pack, _expected), Pack, _pending);

    internal void PrepareImages(Publication publication, List<string> created, CancellationToken token)
    {
        foreach (var file in publication.Pack.Images.Select(i => i.Image).Distinct())
        {
            token.ThrowIfCancellationRequested();
            string path = PackageFiles.Resolve(Root, file.Path);
            if (publication.Pending.TryGetValue(file.Path, out var bytes))
            {
                if (File.Exists(path))
                {
                    if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                        throw new InvalidDataException("宝物插画文件已被其他操作修改。");
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    created.Add(path); output.Write(bytes); output.Flush(true);
                }
            }
            _ = ReadImage(file, publication.Pending);
        }
    }

    internal void Saved(Publication publication, byte[] expected)
    { _expected = expected; _saved = publication.Pack; _pending = _pending.RemoveRange(publication.Pending.Keys); }
}
