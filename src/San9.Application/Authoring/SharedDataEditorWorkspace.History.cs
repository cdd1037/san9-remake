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
        Dictionary<int, int> OfficeOrder, Dictionary<int, int> RankOrder, TreasureIllustrationWorkspace.Draft? Images);

    private HistoryEntry CaptureHistory() => new(Definitions, OfficerCatalog, _changedOfficers, _removedOfficerIds,
        _removedTreasures, _officeOrderBaseline, _rankOrderBaseline, Illustrations?.Capture());

    private void RestoreHistory(HistoryEntry entry)
    {
        _definitions = entry.Definitions;
        _people = entry.People;
        _changedOfficers = entry.ChangedOfficers;
        _removedOfficerIds = entry.RemovedOfficers;
        _removedTreasures = entry.RemovedTreasures;
        _officeOrderBaseline = entry.OfficeOrder;
        _rankOrderBaseline = entry.RankOrder;
        if (entry.Images is { } images) Illustrations!.Restore(images);
    }

    public void ImportTreasureImage(int id, string name, PngImage image)
    {
        var treasure = GetTreasure(id);
        var illustrations = Illustrations ?? throw new InvalidDataException("插画目录未加载。");
        _history.Group(() => SetTreasure(treasure with { ImageKey = illustrations.Add(name, image).Key }));
    }
}
