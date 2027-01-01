using San9.Content.Media;
using San9.Content.Packages;

namespace San9.Importer.San9PkTc101.Packages;

public enum MovieLibraryGroup { Events, Scenarios, Startup, All }

/// <summary>Converts original clips directly into the optional movie library.</summary>
public static class MovieLibraryImporter
{
    internal static IReadOnlyList<(string Role, string File)> GallerySources { get; } =
    [
        ("chained-prelude", "Event00.mpg"),
        ("chained-coup", "Event01.mpg"),
        ("three-visits-first", "Event02.mpg"),
        ("three-visits-recruitment", "Event03.mpg"),
        ("guandu", "Event04.mpg"),
        ("red-cliffs", "Event05.mpg"),
        ("force-activation", "Event06.mpg"),
        ("imperial-ceremony", "Event07.mpg"),
        ("hanzhong", "Event08.mpg"),
        ("emperor-restoration", "Event09.mpg"),
        ("expedition-memorial", "Event10.mpg"),
        ("five-tigers", "Event11.mpg"),
        ("qiao-marriage", "Event12.mpg"),
        ("sun-marriage", "Event13.mpg"),
        (MovieCatalog.EndingRole, "ed_pk.mpg"),
    ];

    internal static string ScenarioOpeningRole(int scenarioId)
    {
        if (scenarioId is < 0 or >= 20) throw new ArgumentOutOfRangeException(nameof(scenarioId));
        return "scenario-opening-" + scenarioId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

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
        Dictionary<string, string> sources = [];
        if (group is MovieLibraryGroup.Startup or MovieLibraryGroup.All)
        {
            sources.Add(MovieCatalog.StartupThemeRole, "theme.mpg");
            sources.Add(MovieCatalog.StartupOpeningRole, "op_pk.mpg");
        }
        if (group is MovieLibraryGroup.Events or MovieLibraryGroup.All)
        {
            foreach (var (role, file) in GallerySources) sources.Add(role, file);
        }
        if (group is MovieLibraryGroup.Scenarios or MovieLibraryGroup.All)
            for (int index = 0; index < 20; index++)
            {
                string source = index < 10 ? $"Sop_h{index:D2}.mpg" : $"Sop_v{index - 10:D2}.mpg";
                sources.Add(ScenarioOpeningRole(index), source);
            }
        var existing = await MovieCatalogFiles.ReadManifestAsync(output, token);
        var movies = new Dictionary<string, string>(existing.Movies);
        var conversion = encoder is null ? null : new MediaConversion(output, encoder);
        string directory = Path.Combine(gameDirectory, "MOVIE");
        foreach (var (role, source) in sources)
        {
            token.ThrowIfCancellationRequested();
            string input = Path.Combine(directory, source);
            if (!File.Exists(input))
                input = Directory.EnumerateFiles(directory, source, new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive })
                    .SingleOrDefault() ?? input;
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
