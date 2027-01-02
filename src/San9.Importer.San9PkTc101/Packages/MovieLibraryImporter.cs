using San9.Content.Media;
using San9.Content.Packages;

namespace San9.Importer.San9PkTc101.Packages;

/// <summary>Converts original clips directly into the optional movie library.</summary>
public static class MovieLibraryImporter
{
    internal static IReadOnlyList<(string Role, string File)> GallerySources => OriginalMovies.GallerySources;
    internal static string ScenarioOpeningRole(int scenarioId) => OriginalMovies.ScenarioOpeningRole(scenarioId);

    public static async Task<bool> ImportAsync(string gameDirectory, string output,
        MovieLibraryGroup group = MovieLibraryGroup.All, Action<string>? progress = null, CancellationToken token = default, string? ffmpegPath = null)
    {
        using var operation = ImportOperation.Acquire(output);
        await ImportCoreAsync(operation, gameDirectory, output, group, progress, token, ffmpegPath);
        return true;
    }

    internal static async Task ImportCoreAsync(ImportOperation operation, string gameDirectory, string output,
        MovieLibraryGroup group = MovieLibraryGroup.All, Action<string>? progress = null, CancellationToken token = default, string? ffmpegPath = null)
    {
        operation.RequireOutput(output);
        if (!Enum.IsDefined(group)) throw new ArgumentOutOfRangeException(nameof(group));
        var encoder = ffmpegPath is null ? null : new FfmpegEncoder(Path.GetFullPath(ffmpegPath));
        await ImportAsync(gameDirectory, output, group, encoder, progress, token);
    }

    internal static async Task ImportAsync(string gameDirectory, string output, MovieLibraryGroup group,
        IMediaEncoder? encoder, Action<string>? progress = null, CancellationToken token = default)
    {
        if (!Enum.IsDefined(group)) throw new ArgumentOutOfRangeException(nameof(group));
        var sources = OriginalMovies.Sources(group);
        var existing = await MovieCatalogFiles.ReadManifestAsync(output, token);
        var movies = new Dictionary<string, string>(existing.Movies);
        var conversion = encoder is null ? null : new MediaConversion(output, encoder);
        string directory = Path.Combine(gameDirectory, "MOVIE");
        foreach (var (role, source) in sources)
        {
            token.ThrowIfCancellationRequested();
            string input = OriginalMovies.Locate(directory, source);
            bool mpeg = conversion is null && MpegMovie.IsMpeg(input);
            string path = $"shared/movies/{role}" + (conversion is not null ? ".ogv" : mpeg ? ".mpg" : ".avi");
            if (conversion is null)
            {
                await MediaCopy.CopyAsync(input, output, path, mpeg ? MpegMovie.ValidateHeader : AviMovie.ValidateHeader, token);
                progress?.Invoke("Copied: " + path);
            }
            else await conversion.ConvertAsync(input, path, FfmpegEncoder.MovieOptions, progress, token);
            movies[role] = path;
        }
        await MovieCatalogFiles.WriteAsync(output, new(MovieCatalog.CurrentSchemaVersion, movies), token);
    }
}
