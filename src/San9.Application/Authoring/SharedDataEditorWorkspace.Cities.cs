using System.Collections.Immutable;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Application.Authoring;

public sealed partial class SharedDataEditorWorkspace
{
    private SharedMapSites? _openedSites;
    private ImmutableDictionary<int, string> _cityNames = ImmutableDictionary<int, string>.Empty;
    private ImmutableDictionary<int, string> _savedCityNames = ImmutableDictionary<int, string>.Empty;
    public string? PlayerSitesPath { get; private set; }

    public CityDefaults GetCity(int id) => Definitions.Cities.Single(c => c.Id == id);
    public bool CanRenameCity(int id) => _cityNames.ContainsKey(id);
    public string CityName(int id) => _cityNames.TryGetValue(id, out var name) ? name : RegionNames.GetValueOrDefault(id) ?? $"都市 {id}";
    public bool IsCityChanged(int id) => _cityNames.GetValueOrDefault(id) != _savedCityNames.GetValueOrDefault(id) ||
        !ContentComparison.Equal(GetCity(id), _saved.Cities.Single(c => c.Id == id));

    public void RenameCity(int id, string name)
    {
        if (!CanRenameCity(id)) throw new InvalidDataException("此都市没有共享地图名称。");
        if (_cityNames[id] == name) return;
        _history.Record();
        _cityNames = _cityNames.SetItem(id, name);
    }

    public void RestoreCity(int id) => _history.Group(() =>
    {
        SetCity(_openedDefinitions.Cities.Single(c => c.Id == id));
        if (CanRenameCity(id)) RenameCity(id, _openedSites!.SiteName(id));
    });

    private bool NamesChanged(ImmutableDictionary<int, string> names) =>
        names != _savedCityNames && names.Any(p => p.Value != _savedCityNames[p.Key]);

    private SharedMapSites WithCityNames(ImmutableDictionary<int, string> names)
    {
        var sites = _openedSites!;
        var labels = new Dictionary<string, string>(sites.Labels);
        foreach (var (id, name) in names)
            if (name != sites.SiteName(id)) labels[sites.Sites[id].NameKey] = MessageMarkup.Escape(name);
        return sites with { Labels = labels };
    }

    public void SetCity(CityDefaults value)
    {
        value.Validate();
        var previous = GetCity(value.Id);
        if (!ContentComparison.Equal(value, previous))
            Definitions = Definitions with { Cities = Definitions.Cities.Replace(previous, value) };
    }
}

public static class CityTacticsEditor
{
    public static IEnumerable<(int Id, string Name, bool Feature)> Choices(ScenarioDefinitions definitions, IEnumerable<int> enabled)
    {
        var military = definitions.Military;
        var priority = (military?.Facilities ?? []).Where(f => f.Tactics?.RequiresEnabledTactic == true)
            .SelectMany(f => f.Tactics!.TacticPriority).Distinct();
        var features = (military?.Tactics ?? []).Where(t => t.Effect == TacticEffect.FacilityAttack).Select(t => t.Id).ToHashSet();
        foreach (int id in priority.Concat(features.Order()).Concat(enabled).Distinct())
            yield return (id, definitions.Information.Tactics.FirstOrDefault(t => t.Id == id)?.Name ?? $"兵法 {id}", features.Contains(id));
    }
}
