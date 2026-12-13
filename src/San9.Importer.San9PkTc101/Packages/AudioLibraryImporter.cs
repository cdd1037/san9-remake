using San9.Content.Packages;
using San9.Importer.San9PkTc101.Interface;

namespace San9.Importer.San9PkTc101.Packages;

public enum AudioLibraryGroup { Bgm, Effects, All }

public static class AudioLibraryImporter
{
    public static async Task ImportAsync(string gameDirectory, string output,
        AudioLibraryGroup group = AudioLibraryGroup.All, Action<string>? progress = null, CancellationToken token = default, string? ffmpegPath = null)
    {
        using var operation = ImportOperation.Acquire(output);
        await ImportCoreAsync(operation, gameDirectory, output, group, progress, token, ffmpegPath);
    }

    internal static async Task ImportCoreAsync(ImportOperation operation, string gameDirectory, string output,
        AudioLibraryGroup group = AudioLibraryGroup.All, Action<string>? progress = null, CancellationToken token = default, string? ffmpegPath = null)
    {
        operation.RequireOutput(output);
        if (!Enum.IsDefined(group)) throw new ArgumentOutOfRangeException(nameof(group));
        string[] directories = group switch
        {
            AudioLibraryGroup.Bgm => ["BGM"],
            AudioLibraryGroup.Effects => ["SE"],
            _ => ["BGM", "SE"]
        };
        var sources = AudioAssetCompiler.Discover(gameDirectory, directories).Values;
        if (group is AudioLibraryGroup.Bgm or AudioLibraryGroup.All)
        {
            var catalog = AudioCatalogFiles.Read(output, AudioCatalog.MusicPath, requireFiles: false);
            var installed = catalog.Files.ToHashSet(StringComparer.Ordinal);
            MediaConversion? conversion = ffmpegPath is null ? null : new(output, new FfmpegEncoder(Path.GetFullPath(ffmpegPath)));
            foreach (string source in sources.Where(p => p.StartsWith("BGM/", StringComparison.OrdinalIgnoreCase)))
            {
                string logical = AudioAssetCompiler.Path(source);
                string path = logical;
                bool wma = Path.GetExtension(source).Equals(".wma", StringComparison.OrdinalIgnoreCase);
                if (wma && conversion is not null)
                    await conversion.ConvertAsync(Path.Combine(gameDirectory, source), path, FfmpegEncoder.AudioOptions, progress, token);
                else
                {
                    if (wma) path = Path.ChangeExtension(logical, ".wma");
                    await MediaCopy.CopyAsync(Path.Combine(gameDirectory, source), output, path,
                        stream => AudioCatalogFiles.ValidateHeader(stream, path), token);
                    progress?.Invoke("Copied: " + path);
                }
                if (path != logical)
                {
                    installed.Remove(logical);
                    catalog.Bindings[logical] = path;
                }
                else
                {
                    // Older imports may already have dropped the binding but kept the WMA registered.
                    string? previous = catalog.Bindings.Remove(logical, out var bound) ? bound :
                        installed.Contains(logical) && Path.GetExtension(logical) == ".ogg" ? Path.ChangeExtension(logical, ".wma") : null;
                    if (previous is not null && !catalog.Bindings.ContainsValue(previous)) installed.Remove(previous);
                }
                installed.Add(path);
            }
            await AudioCatalogFiles.WriteAsync(output, AudioCatalog.MusicPath,
                catalog with { Files = installed.Order(StringComparer.Ordinal).ToArray() }, token);
        }
        if (group is AudioLibraryGroup.Effects or AudioLibraryGroup.All)
        {
            var installed = AudioCatalogFiles.Read(output, AudioCatalog.EffectsPath, requireFiles: false).Files.ToHashSet(StringComparer.Ordinal);
            foreach (string source in sources.Where(p => p.StartsWith("SE/", StringComparison.OrdinalIgnoreCase)))
            {
                string path = AudioAssetCompiler.Path(source);
                await MediaCopy.CopyAsync(Path.Combine(gameDirectory, source), output, path,
                    stream => AudioCatalogFiles.ValidateHeader(stream, path), token);
                installed.Add(path);
                progress?.Invoke("Copied: " + path);
            }
            await AudioCatalogFiles.WriteAsync(output, AudioCatalog.EffectsPath, new(AudioCatalog.CurrentSchemaVersion, installed.Order(StringComparer.Ordinal).ToArray()), token);
        }
    }
}
