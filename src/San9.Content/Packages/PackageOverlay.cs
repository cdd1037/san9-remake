using System.Text.Json;

namespace San9.Content.Packages;

/// <summary>A logical package root for one running profile or an independent editor check.
/// No directory is created. Media keeps its physical path and patched JSON lives in memory.</summary>
internal sealed class PackageOverlay : IDisposable
{
    private static readonly StringComparison Comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly Lock Gate = new();
    private static volatile PackageOverlay[] _active = [];

    private readonly string _prefix;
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

    public PackageOverlay(string userRoot, Dictionary<string, string> files, Dictionary<string, Lazy<byte[]>> documents)
    {
        Root = Path.Combine(userRoot, ".content-" + Guid.NewGuid().ToString("N"));
        _prefix = Root + Path.DirectorySeparatorChar;
        var comparer = StringComparer.FromComparison(Comparison);
        _files = new(files, comparer);
        _documents = new(documents, comparer);
        lock (Gate) _active = [this, .. _active];
    }

    public void Dispose()
    {
        lock (Gate) _active = _active.Where(item => item != this).ToArray();
    }

    public static (string Path, Lazy<byte[]>? Data) Resolve(string path)
    {
        var active = _active;
        if (active.Length == 0) return (path, null);
        string full = Path.GetFullPath(path);
        foreach (var layer in active)
        {
            if (!full.StartsWith(layer._prefix, Comparison)) continue;
            string relative = full[layer._prefix.Length..].Replace('\\', '/');
            return (layer._files.GetValueOrDefault(relative, path), layer._documents.GetValueOrDefault(relative));
        }
        return (path, null);
    }

    public static IEnumerable<string> Files(string directory)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        foreach (var layer in _active)
        {
            if (!full.StartsWith(layer._prefix, Comparison)) continue;
            string prefix = full[layer._prefix.Length..].Replace('\\', '/');
            return layer._files.Keys.Union(layer._documents.Keys)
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
            var bytes = previous?.Value ?? File.ReadAllBytes(file!);
            using var document = JsonDocument.Parse(PackageFiles.JsonPayload(bytes));
            var manifest = ScenarioContentFiles.ReadManifest(document);
            var updated = transform(manifest);
            return ReferenceEquals(updated, manifest) ? bytes : JsonSerializer.SerializeToUtf8Bytes(updated, PackageFiles.JsonOptions);
        });
    }
}
