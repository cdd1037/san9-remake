using System.Text.Json;

namespace San9.Content.Packages;

/// <summary>A logical package root for one running profile or an independent editor check.
/// No directory is created. Media keeps its physical path and patched JSON lives in memory.</summary>
internal sealed class PackageOverlay : IDisposable
{
    private static readonly StringComparison Comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    internal static readonly StringComparer PathComparer = StringComparer.FromComparison(Comparison);
    private static readonly Lock Gate = new();
    private static volatile PackageOverlay[] _active = [];

    private readonly string _prefix;
    private readonly ContentIndex? _index;
    private readonly Dictionary<string, string> _files;
    private readonly Dictionary<string, Lazy<byte[]>> _documents;
    public string Root { get; }
    internal IReadOnlySet<string>? BaseScenarioIds { get; init; }
    internal static IReadOnlySet<string>? FindBaseScenarioIds(string root) =>
        _active.FirstOrDefault(layer => string.Equals(layer.Root, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), Comparison))?.BaseScenarioIds;
    internal Func<string, string, int, string?>? FindMod { get; init; }

    public static string? SourceMod(string path, string kind, int id)
    {
        foreach (var layer in _active)
            if (path.StartsWith(layer._prefix, Comparison))
                return layer.FindMod?.Invoke(path[layer._prefix.Length..].Replace('\\', '/'), kind, id);
        return null;
    }

    public PackageOverlay(string userRoot, Dictionary<string, string> files, Dictionary<string, Lazy<byte[]>> documents, ContentIndex? index = null)
    {
        _index = index;
        Root = Path.Combine(userRoot, ".content-" + Guid.NewGuid().ToString("N"));
        _prefix = Root + Path.DirectorySeparatorChar;
        _files = new(files, PathComparer);
        _documents = new(documents, PathComparer);
        lock (Gate) _active = [this, .. _active];
    }

    public void Dispose()
    {
        lock (Gate) _active = _active.Where(item => item != this).ToArray();
    }

    internal static ContentIndex.ScenarioReaders? Scenario(string root, PlayerContentPaths? player)
    {
        // Composed profiles and player edits need the shared document view, including derived scenarios.
        string path = Path.GetFullPath(root);
        foreach (var layer in _active)
        {
            if (layer._index is null || !path.StartsWith(layer._prefix, Comparison)) continue;
            if (player is not null && (Directory.Exists(player.Edits) || File.Exists(player.Officers))) return null;
            return layer._index.Scenarios.GetValueOrDefault(path[layer._prefix.Length..].Replace('\\', '/'));
        }
        return null;
    }

    internal readonly record struct ResolvedFile(string Path, Lazy<byte[]>? Data = null, ContentIndex? Index = null, string Key = "")
    {
        internal object? Model => Index?.Models.GetValueOrDefault(Key)?.Invoke();
        internal Func<Images.PngImage>? Image => Index?.Images.GetValueOrDefault(Key);
        internal Stream OpenRead() => Data is null ? File.OpenRead(Path) : new MemoryStream(Data.Value, writable: false);
    }

    internal static ResolvedFile Resolve(string path)
    {
        var active = _active;
        if (active.Length == 0) return new(path);
        string full = Path.GetFullPath(path);
        foreach (var layer in active)
        {
            if (!full.StartsWith(layer._prefix, Comparison)) continue;
            string relative = full[layer._prefix.Length..].Replace('\\', '/');
            if (layer._documents.TryGetValue(relative, out var document))
                return new(full, document, layer._index, relative);
            if (!layer._files.TryGetValue(relative, out var file))
                return new(full, Index: layer._index, Key: relative);
            // Only mod layers forward logical paths. A mounted source binds media to physical files.
            return layer._index is null ? Resolve(file) : new(file);
        }
        return new(path);
    }

    public static IEnumerable<string> Files(string directory)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        foreach (var layer in _active)
        {
            if (!full.StartsWith(layer._prefix, Comparison)) continue;
            string prefix = full[layer._prefix.Length..].Replace('\\', '/');
            return layer._files.Keys.Union(layer._documents.Keys).Union(layer._index?.Images.Keys.AsEnumerable() ?? [])
                .Where(path => path.StartsWith(prefix, Comparison)).Select(path => path[prefix.Length..]);
        }
        return Mods.ModLibrary.Files(directory);
    }

    // Capture the original source before installing the lazy view. Readers, including
    // editors that snapshot raw bytes, see the same preview on first access.
    public void TransformManifest(string package, Func<ScenarioContentManifest, ScenarioContentManifest> transform)
    {
        string path = Path.GetRelativePath(Root, Path.Combine(PackageFiles.Resolve(Root, package), "content.json")).Replace('\\', '/');
        var previous = _documents.GetValueOrDefault(path);
        if (!_files.TryGetValue(path, out var file) && previous is null) return;
        _documents[path] = new(() =>
        {
            var bytes = previous?.Value ?? PackageFiles.ReadBytes(file!);
            using var document = JsonDocument.Parse(PackageFiles.JsonPayload(bytes));
            var manifest = ScenarioContentFiles.ReadManifest(document);
            var updated = transform(manifest);
            return ReferenceEquals(updated, manifest) ? bytes : JsonSerializer.SerializeToUtf8Bytes(updated, PackageFiles.JsonOptions);
        });
    }
}
