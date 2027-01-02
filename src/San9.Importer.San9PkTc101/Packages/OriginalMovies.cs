using San9.Content.Packages;

namespace San9.Importer.San9PkTc101.Packages;

public enum MovieLibraryGroup { Events, Scenarios, Startup, All }

internal static class OriginalMovies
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

    internal static string? OpeningFor(ushort scenarioId) =>
        scenarioId < Interface.ScenarioSelectionPresentationCompiler.ScenarioCount ? ScenarioOpeningRole(scenarioId) : null;

    internal static string ScenarioOpeningRole(int scenarioId)
    {
        if (scenarioId is < 0 or >= Interface.ScenarioSelectionPresentationCompiler.ScenarioCount) throw new ArgumentOutOfRangeException(nameof(scenarioId));
        return "scenario-opening-" + scenarioId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static Dictionary<string, string> Sources(MovieLibraryGroup group)
    {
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
            for (int index = 0; index < Interface.ScenarioSelectionPresentationCompiler.ScenarioCount; index++)
            {
                string source = index < 10 ? $"Sop_h{index:D2}.mpg" : $"Sop_v{index - 10:D2}.mpg";
                sources.Add(ScenarioOpeningRole(index), source);
            }
        return sources;
    }

    internal static string Locate(string directory, string source)
    {
        string input = Path.Combine(directory, source);
        if (!File.Exists(input))
            input = Directory.EnumerateFiles(directory, source, new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive })
                .SingleOrDefault() ?? input;
        return input;
    }
}
