using System.Collections.Immutable;
using San9.Content.Images;
using San9.Content.Packages;
using San9.Content.Scenarios;

namespace San9.Application.Authoring;

public sealed partial class SharedDataEditorWorkspace
{
    private readonly EditorHistory<HistoryEntry> _history;
    public IEditorHistory History => _history;

    // Editors replace records and their changed arrays. The untouched subtrees and image bytes
    // can be shared; publication state and creation baselines stay outside the history.
    private sealed record HistoryEntry(ScenarioDefinitions Definitions, OfficerDefaultsCatalog People,
        ImmutableHashSet<int> ChangedOfficers, ImmutableHashSet<int> RemovedOfficers, ImmutableHashSet<int> RemovedTreasures,
        Dictionary<int, int> OfficeOrder, Dictionary<int, int> RankOrder, SharedIllustrationWorkspace.Draft? Images,
        ImmutableDictionary<int, string> CityNames);

    private HistoryEntry CaptureHistory() => new(Definitions, OfficerCatalog, _changedOfficers, _removedOfficerIds,
        _removedTreasures, _officeOrderBaseline, _rankOrderBaseline, Illustrations?.Capture(), _cityNames);

    private void RestoreHistory(HistoryEntry entry)
    {
        _cityNames = entry.CityNames;
        _definitions = entry.Definitions;
        _people = entry.People;
        _changedOfficers = entry.ChangedOfficers;
        _removedOfficerIds = entry.RemovedOfficers;
        _removedTreasures = entry.RemovedTreasures;
        _officeOrderBaseline = entry.OfficeOrder;
        _rankOrderBaseline = entry.RankOrder;
        if (entry.Images is { } images) Illustrations!.Restore(images);
    }

    private void ImportImage(string name, PngImage image, Action<string> assign)
    {
        var gallery = Illustrations ?? throw new InvalidDataException("共享图库未加载。");
        _history.Group(() => assign(gallery.Add(name, image).Key));
    }

    public void ImportFormationPattern(int id, string name, PngImage image)
    {
        _ = GetFormationCatalog(id);
        ImportImage(name, FormationPattern.Prepare(image), key => SetFormationPattern(id, key));
    }

    public void ImportTreasureImage(int id, string name, PngImage image)
    {
        var treasure = GetTreasure(id);
        ImportImage(name, image, key => SetTreasure(treasure with { ImageKey = key }));
    }
}
