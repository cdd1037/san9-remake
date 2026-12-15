using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.Authoring;

public sealed partial class ScenarioEditorWorkspace
{
    private OfficerDefaults[]? _indexedDefaults;
    private ScenarioOfficerState[]? _indexedPlacements;
    private Dictionary<int, OfficerDefaults> _profiles = [];
    private Dictionary<int, ScenarioOfficerState> _placements = [];

    private void EnsurePeopleIndex()
    {
        if (!ReferenceEquals(_indexedDefaults, Document.AdditionalOfficerDefaults))
        {
            _profiles = _shared.Officers.Officers.Concat(Document.AdditionalOfficerDefaults).ToDictionary(p => p.Id);
            _indexedDefaults = Document.AdditionalOfficerDefaults;
        }
        if (!ReferenceEquals(_indexedPlacements, Document.Officers))
        {
            _placements = Document.Officers.ToDictionary(p => p.Id);
            _indexedPlacements = Document.Officers;
        }
    }

    private OfficerDefaults OfficerBaseline(int id)
    {
        EnsurePeopleIndex();
        return _profiles[id];
    }

    public OfficerDefaults OfficerProfile(int id) =>
        Document.Officers.Single(o => o.Id == id).Overrides.Apply(OfficerBaseline(id));

    private void EditOverrides(int id, Func<OfficerDefaultsOverrides, OfficerDefaults, OfficerDefaultsOverrides> change)
    {
        var officer = Document.Officers.Single(o => o.Id == id);
        Update(WithOfficer(officer with { Overrides = change(officer.Overrides, OfficerBaseline(id)) }));
    }

    private static ContentOverride<int>? Difference(int? value, int baseline) =>
        value is int number && number != baseline ? new(number) : null;

    public void SetOfficerAbilities(int id, OfficerAbilities? abilities)
    {
        if (abilities is { IsNonnegative: false }) throw new InvalidDataException("武将能力不能为负数。");
        EditOverrides(id, (changes, defaults) => changes with
        {
            War = Difference(abilities?.War, defaults.War),
            Intelligence = Difference(abilities?.Intelligence, defaults.Intelligence),
            Politics = Difference(abilities?.Politics, defaults.Politics),
            Leadership = Difference(abilities?.Leadership, defaults.Leadership)
        });
    }

    public void SetOfficerAppearanceYear(int id, int? year)
    {
        EditOverrides(id, (changes, defaults) => changes with { AppearanceYear = Difference(year, defaults.AppearanceYear) });
    }

    public void SetOfficerLearnedTactics(int id, IEnumerable<int>? ids)
    {
        EditOverrides(id, (changes, defaults) =>
        {
            if (ids is null) return changes with { LearnedTactics = null };
            var selected = ReplaceVisibleTactics(changes.Apply(defaults).LearnedTactics, ids);
            return changes with { LearnedTactics = selected.SetEquals(defaults.LearnedTactics) ? null : new(selected) };
        });
    }
}
