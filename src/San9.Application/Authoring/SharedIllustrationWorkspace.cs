using System.Collections.Immutable;
using San9.Content.Images;
using San9.Content.Packages;

namespace San9.Application.Authoring;

/// <summary>Imported images have independent keys and publish with the shared data draft.</summary>
public sealed class SharedIllustrationWorkspace
{
    private SharedIllustrationPack _saved;
    private byte[]? _expected;
    private ImmutableDictionary<string, byte[]> _pending = ImmutableDictionary<string, byte[]>.Empty;
    public string Root { get; }
    public string ManifestPath => Path.Combine(Root, SharedIllustrationPack.Manifest);
    public SharedIllustrationPack Pack { get; private set; }
    public bool HasChanges => !Pack.Images.SequenceEqual(_saved.Images);
    public bool IsLocal(string key) => Pack.Images.Any(i => Pack.PlayerKey(i) == key);
    internal bool IsPending(string key) => Pack.Images.Any(i => _pending.ContainsKey(i.Image.Path) && Pack.PlayerKey(i) == key);
    internal IEnumerable<(string Key, string Name)> Choices =>
        Pack.Images.Reverse().Select(i => (Pack.PlayerKey(i), i.Name)).Concat(Inherited.Names.Select(p => (p.Key, p.Value)));
    internal Action? Changing { get; set; }
    internal sealed record Draft(SharedIllustrationPack Pack, ImmutableDictionary<string, byte[]> Pending);
    internal Draft Capture() => new(Pack, _pending);
    internal void Restore(Draft draft) => (Pack, _pending) = draft;
    private SharedIllustrationCatalog Inherited { get; }
    public SharedIllustrationCatalog Catalog => SharedIllustrationCatalog.Combine(Inherited, Pack.Resolve(Root));

    private SharedIllustrationWorkspace(string root, SharedIllustrationPack pack, byte[]? expected, SharedIllustrationCatalog inherited)
    { Root = root; Pack = _saved = pack; _expected = expected; Inherited = inherited; }

    public static async Task<SharedIllustrationWorkspace> OpenAsync(string root, CancellationToken token = default, string? textureRoot = null)
    {
        root = Path.GetFullPath(root);
        var (pack, expected) = await SharedIllustrationPackFiles.ReadSnapshotAsync(root, token);
        var inherited = textureRoot is null ? SharedIllustrationCatalog.Empty
            : await TexturePackageFiles.LoadModIllustrationsAsync(textureRoot, token);
        var result = new SharedIllustrationWorkspace(root, pack, expected, inherited);
        _ = result.Catalog;
        return result;
    }

    public (string Key, ImageFile Image) Add(string name, PngImage image)
    {
        string id = Guid.NewGuid().ToString("N");
        var file = new ImageFile($"images/{id}.png", image.Width, image.Height, image.Channels);
        var entry = new SharedIllustration(id, name.Trim(), file);
        var next = Pack with { Images = [.. Pack.Images, entry] };
        next.Validate();
        byte[] bytes = image.Encode();
        Changing?.Invoke();
        _pending = _pending.Add(file.Path, bytes); Pack = next;
        return (Pack.PlayerKey(entry), file);
    }

    public PngImage ReadImage(string key)
    {
        if (Inherited.Assets.SingleOrDefault(a => a.Id == key) is { } asset)
            return Decode(asset.File, File.ReadAllBytes(Inherited.ImageSources[asset.Path]));
        return ReadImage(Pack.Images.Single(i => Pack.PlayerKey(i) == key).Image, _pending);
    }

    private PngImage ReadImage(ImageFile image, ImmutableDictionary<string, byte[]> pending) =>
        Decode(image, pending.TryGetValue(image.Path, out var bytes) ? bytes
            : File.ReadAllBytes(PackageFiles.Resolve(Root, image.Path)));

    private static PngImage Decode(ImageFile image, byte[] source)
    {
        var decoded = PngImage.Decode(source);
        if (decoded.Width != image.Width || decoded.Height != image.Height || decoded.Channels != image.Channels)
            throw new InvalidDataException("共享图片尺寸或像素格式与目录不符。");
        return decoded;
    }

    internal sealed record Publication(ScenarioDataFiles.PlayerDocument Document, SharedIllustrationPack Pack,
        ImmutableDictionary<string, byte[]> Pending);

    internal Publication CapturePublication() => new(new(ManifestPath, Pack, _expected), Pack, _pending);

    internal void PrepareImages(Publication publication, List<string> created, CancellationToken token)
    {
        foreach (var file in publication.Pack.Files())
        {
            token.ThrowIfCancellationRequested();
            string path = PackageFiles.Resolve(Root, file.Path);
            if (publication.Pending.TryGetValue(file.Path, out var bytes))
            {
                if (File.Exists(path))
                {
                    if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                        throw new InvalidDataException("共享图片文件已被其他操作修改。");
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
