using San9.Content.Interface;
using San9.Content.Scenarios;
using San9.Content.Text;

namespace San9.Content.Packages;

/// <summary>Explicit catalog defaults. A package may instead own its own presentation and art files.</summary>
public sealed record SharedDisplayContent(string PresentationPath, CommandPresentation Presentation,
    string IllustrationsPath, Dictionary<string, string> Illustrations, string TextPath,
    Dictionary<string, string> Entries, IReadOnlyDictionary<string, string> MapLabels)
{
    internal static Dictionary<string, string> StaticEntries(TextCatalog text, IEnumerable<OfficerDefaults> people)
    {
        var entries = new Dictionary<string, string>(text.Entries, StringComparer.Ordinal);
        foreach (var person in people)
        {
            entries.Remove(person.NameKey);
            if (person.CourtesyNameKey is { } courtesy) entries.Remove(courtesy);
            if (person.BiographyKey is { } biography) entries.Remove(biography);
            entries.Remove($"officer-surname.{person.Id}");
            entries.Remove($"officer-given-name.{person.Id}");
        }
        return entries;
    }

    public static Dictionary<string, string> CommonEntries(TextCatalog text, IEnumerable<OfficerDefaults> people,
        IReadOnlyDictionary<string, string> mapLabels)
    {
        var entries = StaticEntries(text, people);
        entries.Remove(TextCatalog.ScenarioTitleKey);
        foreach (string key in mapLabels.Keys) entries.Remove(key);
        return entries.Where(p => !SharedCommandText.IsCommandKey(p.Key)).ToDictionary();
    }

    internal void RemoveInheritedEntries(Dictionary<string, string> local, bool hasLocations)
    {
        if (!hasLocations && MapLabels.Count != 0)
            throw new InvalidDataException("Shared map labels require a locations reference.");
        foreach (var (key, value) in Entries.Concat(MapLabels))
            if (local.TryGetValue(key, out var authored) && authored == value) local.Remove(key);
    }

    internal void ValidateBindings(CommandPresentation presentation, Dictionary<string, string> illustrations)
    {
        var common = presentation with { OpeningMovie = null };
        if (Presentation.OpeningMovie is not null || common != Presentation && !ContentComparison.Equal(common, Presentation))
            throw new InvalidDataException("Scenario presentation differs from its shared definition.");
        if (!ContentComparison.Equal(illustrations, Illustrations))
            throw new InvalidDataException("Scenario illustrations differ from their shared definition.");
    }

    public async Task StageAsync(string root, ContentPublication publication, CancellationToken token = default)
    {
        if (Presentation.OpeningMovie is not null || Entries.Keys.Any(k =>
            k == TextCatalog.ScenarioTitleKey || SharedCommandText.IsCommandKey(k) || MapLabels.ContainsKey(k)))
            throw new InvalidDataException("Invalid shared display defaults.");
        var options = ScenarioContentFiles.DataJsonOptions;
        await publication.StageAsync(PackageFiles.Resolve(root, PresentationPath), Presentation, options, token);
        await publication.StageAsync(PackageFiles.Resolve(root, IllustrationsPath), Illustrations, options, token);
        await publication.StageAsync(PackageFiles.Resolve(root, TextPath), Entries, options, token);
    }
}
