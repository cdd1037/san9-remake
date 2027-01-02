using San9.Content.Media;
using San9.Content.Packages;
using San9.Importer.San9PkTc101;
using San9.Importer.San9PkTc101.Interface;
using San9.Importer.San9PkTc101.Packages;

namespace San9.Content.Original;

/// <summary>Reads an installation without creating a content directory or writing into the installation.</summary>
public static class OriginalContent
{
    public static string? FindSteamDirectory() => SteamGameLocator.Find();

    public static async Task<ContentMount> OpenAsync(string directory, bool originalTextEdits = true,
        Action<string>? progress = null, CancellationToken token = default, Action<string>? warning = null)
    {
        warning ??= message => System.Diagnostics.Trace.TraceWarning(message);
        var catalog = OriginalCatalog.Create(SharedPlaceImporter.Reference);
        var slots = catalog.Scenarios.ToDictionary(OriginalCatalog.FileName, OriginalCatalog.Slot, StringComparer.OrdinalIgnoreCase);
        var source = await San9ImportSource.OpenAsync(directory, token, originalTextEdits, slots, warning).ConfigureAwait(false);
        var index = new ContentIndex();
        string root = source.Directory.Root;
        progress?.Invoke("正在读取原版图片索引…");
        var images = new TextureImageSources(token);
        var textures = OriginalTextures.Build(source, images, null, token);
        textures = TexturePackagePacking.Pack(Path.Combine(root, OriginalCatalog.TexturesPath), textures, "images", token,
            decode: images.Decode, register: (name, read) => index.Image($"{OriginalCatalog.TexturesPath}/{name}", read));
        textures.Validate();
        index.Model($"{OriginalCatalog.TexturesPath}/textures.json", textures);
        AddMedia(source, index, warning);
        progress?.Invoke("正在读取菜单和剧本目录…");
        new OriginalScenarios(source, textures, index).Register(catalog);
        token.ThrowIfCancellationRequested();
        return ContentMount.Mount(root, index);
    }

    private static bool OptionalMediaError(Exception error) =>
        error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException;

    private static void AddMedia(San9ImportSource source, ContentIndex index, Action<string> warning)
    {
        string root = source.Directory.Root;
        List<string> music = [], effects = [];
        Dictionary<string, string> bindings = [];
        source.DiscoverAudio(file =>
        {
            try
            {
                using var stream = File.OpenRead(file);
                AudioCatalogFiles.ValidateHeader(stream, file);
                return true;
            }
            catch (Exception error) when (OptionalMediaError(error))
            {
                warning($"跳过音频 {Path.GetFileName(file)}。{error.Message}");
                return false;
            }
        });
        foreach (string name in source.Audio.Values)
        {
            string logical = AudioAssetCompiler.Path(name);
            string path = Path.GetExtension(name).Equals(".wma", StringComparison.OrdinalIgnoreCase)
                ? Path.ChangeExtension(logical, ".wma") : logical;
            if (path != logical) bindings.Add(logical, path);
            (name.StartsWith("BGM/", StringComparison.OrdinalIgnoreCase) ? music : effects).Add(path);
            index.Media(path, Path.Combine(root, name));
        }
        index.Model(AudioCatalog.MusicPath, new AudioCatalog(AudioCatalog.CurrentSchemaVersion, music.Order(StringComparer.Ordinal).ToArray()) { Bindings = bindings });
        index.Model(AudioCatalog.EffectsPath, new AudioCatalog(AudioCatalog.CurrentSchemaVersion, effects.Order(StringComparer.Ordinal).ToArray()));

        var movies = MovieCatalog.Empty;
        string folder = Path.Combine(root, "MOVIE");
        if (!Directory.Exists(folder)) return;
        foreach (var (role, name) in OriginalMovies.Sources(MovieLibraryGroup.All))
        {
            string file = OriginalMovies.Locate(folder, name);
            if (!File.Exists(file)) continue;
            bool mpeg;
            try
            {
                using var stream = File.OpenRead(file);
                mpeg = MpegMovie.IsMpeg(stream);
                if (mpeg) MpegMovie.ValidateHeader(stream);
                else AviMovie.ValidateHeader(stream);
            }
            catch (Exception error) when (OptionalMediaError(error))
            {
                warning($"跳过影片 {name}。{error.Message}");
                continue;
            }
            string path = $"shared/movies/{role}" + (mpeg ? ".mpg" : ".avi");
            movies.Movies.Add(role, path);
            index.Media(path, file);
        }
        index.Model(MovieCatalog.RelativePath, movies);
    }
}
