using System.Text.Json;
using San9.Content.Images;

namespace San9.Content.Packages;

/// <summary>One read-only content root. Its logical paths are independent of the source format.</summary>
public sealed class ContentMount : IDisposable
{
    private readonly PackageOverlay? _mount;
    public string Root { get; }

    private ContentMount(string directory, PackageOverlay? mount)
    {
        Root = mount?.Root ?? Path.GetFullPath(directory);
        _mount = mount;
    }

    public static ContentMount Package(string directory) => new(directory, null);

    public static ContentMount Mount(string directory, ContentIndex index) =>
        new(directory, new PackageOverlay(Path.GetFullPath(directory), index.Files, index.Documents, index));

    public void Dispose() => _mount?.Dispose();
}

/// <summary>Media has a real path. Images and documents are resolved only when consumed.</summary>
public sealed class ContentIndex
{
    internal Dictionary<string, string> Files { get; } = new(PackageOverlay.PathComparer);
    internal Dictionary<string, Lazy<byte[]>> Documents { get; } = new(PackageOverlay.PathComparer);
    internal Dictionary<string, Func<PngImage>> Images { get; } = new(PackageOverlay.PathComparer);
    internal Dictionary<string, ScenarioReaders> Scenarios { get; } = new(PackageOverlay.PathComparer);
    internal Dictionary<string, Func<object>> Models { get; } = new(PackageOverlay.PathComparer);

    internal sealed record ScenarioReaders(Func<CancellationToken, ScenarioContent> Read, Func<CancellationToken, OpeningDraft> Draft);

    public void Scenario(string package, Func<CancellationToken, ScenarioContent> read, Func<CancellationToken, OpeningDraft> draft) =>
        Scenarios.Add(package, new(read, draft));
    public void Media(string path, string file) => Files.Add(path, Path.GetFullPath(file));
    public void Image(string path, Func<PngImage> read) => Images.Add(path, read);
    public void Document(string path, Func<byte[]> read) => Documents.Add(path, new(read));

    public void Model<T>(string path, T value) where T : notnull => DeferredModel(path, () => value);

    public Lazy<T> DeferredModel<T>(string path, Func<T> read) where T : notnull
    {
        var model = new Lazy<T>(read);
        Models.Add(path, () => model.Value);
        Document(path, () => JsonSerializer.SerializeToUtf8Bytes(model.Value, PackageFiles.JsonOptions));
        return model;
    }
}
