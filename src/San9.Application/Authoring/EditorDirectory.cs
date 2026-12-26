using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.Authoring;

public enum DraftChange { None, Added, Edited, Removed }

/// <summary>A navigation result. IDs are scoped to the page, including when two objects have the same name.</summary>
public sealed record EditorEntry(string Page, int? Id, string Name, string Detail = "", DraftChange Change = DraftChange.None)
{
    public int? Number { get; init; } = Id;
    public bool CanOpen { get; init; } = Change != DraftChange.Removed;
    public string Difference { get; init; } = "";
    public bool Matches(string[] terms) => terms.All(term =>
        int.TryParse(term.TrimStart('#'), out int number) ? Number == number :
        Page.Contains(term, StringComparison.OrdinalIgnoreCase) || Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        Detail.Contains(term, StringComparison.OrdinalIgnoreCase) || Difference.Contains(term, StringComparison.OrdinalIgnoreCase));

    internal static DraftChange Compare<T>(T? prior, T? current) where T : class => prior is null && current is not null
        ? DraftChange.Added : prior is not null && current is null ? DraftChange.Removed
        : ContentComparison.Equal(prior, current) ? DraftChange.None : DraftChange.Edited;
}

public sealed partial class SharedDataEditorWorkspace
{
    public IReadOnlyList<EditorEntry> DirectoryEntries()
    {
        var items = new List<EditorEntry>();
        void Add<T>(string page, IEnumerable<T> current, IEnumerable<T> saved, Func<T, int> identity,
            Func<T, string> name, Func<T, string> detail, Func<int, bool>? changed = null,
            Func<int, string>? related = null) where T : class
        {
            var previous = saved.ToDictionary(identity);
            foreach (var row in current)
            {
                int id = identity(row);
                previous.Remove(id, out var prior);
                var state = prior is null ? DraftChange.Added : (changed?.Invoke(id) ?? !ContentComparison.Equal(prior, row))
                    ? DraftChange.Edited : DraftChange.None;
                string summary = detail(row);
                if (prior is not null && name(row) != name(prior)) summary = $"原名 {name(prior)}　{summary}";
                string diff = state == DraftChange.Edited ? EditorChangeSummary.Join(
                    Numbers.Describe(prior, row), related?.Invoke(id) ?? "") : "";
                items.Add(new(page, id, name(row), summary, state) { Difference = diff });
            }
            foreach (var (id, prior) in previous) items.Add(new(page, id, name(prior), "保存前可撤销删除", DraftChange.Removed));
        }

        var info = _saved.Information;
        Add("都市", Definitions.Cities.Select(c => new { City = c, Name = CityName(c.Id) }),
            _saved.Cities.Select(c => new { City = c, Name = _savedCityNames.TryGetValue(c.Id, out var name) ? name : CityName(c.Id) }),
            c => c.City.Id, c => c.Name,
            c => $"驻兵上限 {c.City.SoldierCapacity}　耐久上限 {c.City.MaxDurability}　{string.Join('、', c.City.EnabledTacticIds.Select(MilitaryTacticName))}");
        Add("武将", Officers, _savedOfficers.Officers, o => o.Id, o => o.Name,
            o => $"{o.CourtesyName}　统 {o.Leadership}　武 {o.War}　智 {o.Intelligence}　政 {o.Politics}", IsOfficerChanged);
        Add("阵形", Formations, SavedCatalog.Formations, f => f.Id,
            f => (Catalog.FormationDefinitions.GetValueOrDefault(f.Id) ?? SavedCatalog.FormationDefinitions[f.Id]).Name,
            f => (f.TravelMode == TravelMode.Water ? "船型" : "陆阵") +
                (f.RequiredTacticId is int tech ? $"　需要 {MilitaryTacticName(tech)}" : "　无需技术"), IsFormationChanged,
            id => EditorChangeSummary.Join(
                Numbers.Describe(SavedCatalog.FormationDefinitions[id], GetFormationCatalog(id)),
                Numbers.Describe(new { NavalPriority = _saved.AiPolicy.Military.NavalPriority.IndexOf(id) + 1,
                    NavalTraining = _saved.Military?.CompanionCombat?.NavalTraining.FirstOrDefault(n => n.FormationId == id)?.LearnedTacticIds ?? [] },
                    new { NavalPriority = NavalPriority.IndexOf(id) + 1, NavalTraining = NavalTraining(id) })));
        Add("兵法", Definitions.Information.Tactics, info.Tactics, t => t.Id, t => t.Name, t =>
        {
            var rule = GetTactic(t.Id);
            return rule.Effect == TacticEffect.FormationTechnology ? "阵形技术" : rule.Selectable ? "可预选" : "不可预选";
        }, IsTacticChanged, id => Numbers.Describe(SavedCatalog.TacticRules.GetValueOrDefault(id), GetTactic(id)));
        Add("宝物", Treasures, info.Treasures, t => t.Id, t => t.Name,
            t => t.TacticId is int tactic ? $"持有兵法 {MilitaryTacticName(tactic)}" : $"忠诚加成 {t.LoyaltyBonus}");
        Add("官职", Offices, info.Offices, o => o.Id, o => o.Name, o => $"带兵 {o.CommandCapacity}　俸禄 {o.Salary}");
        Add("爵位", Ranks, info.Ranks, r => r.Id, r => r.Name, r => $"带兵 {r.CommandCapacity}　信望 {r.RequiredTrust}");
        bool rulesChanged = Definitions.DefaultLoyalty != _saved.DefaultLoyalty || Definitions.FoodExchangeRate != _saved.FoodExchangeRate ||
            !ContentComparison.Equal(Definitions.OfficerGrowth, _saved.OfficerGrowth) ||
            !ContentComparison.Equal(Definitions.Military?.LinkRules, _saved.Military?.LinkRules) ||
            !ContentComparison.Equal(Definitions.Military?.Facilities, _saved.Military?.Facilities) ||
            !ContentComparison.Equal(Definitions.Military?.CityInfluence, _saved.Military?.CityInfluence) ||
            Definitions.Military?.DefensiveTacticChance != _saved.Military?.DefensiveTacticChance;
        items.Add(new("基础规则", null, "基础规则", "资料集、默认忠诚、初始粮价、武将成长、兵法联携、都市地利、设施", rulesChanged ? DraftChange.Edited : DraftChange.None)
        {
            Difference = rulesChanged ? Numbers.Describe(
                new { _saved.DefaultLoyalty, _saved.FoodExchangeRate, _saved.OfficerGrowth, _saved.Military?.LinkRules, _saved.Military?.Facilities, _saved.Military?.CityInfluence, _saved.Military?.DefensiveTacticChance },
                new { Definitions.DefaultLoyalty, Definitions.FoodExchangeRate, Definitions.OfficerGrowth, Definitions.Military?.LinkRules, Definitions.Military?.Facilities, Definitions.Military?.CityInfluence, Definitions.Military?.DefensiveTacticChance }) : ""
        });
        if (Illustrations?.HasChanges == true)
        {
            string page = Definitions.Information.Formations.Any(f => f.Presentation?.PatternKey is { } key && Illustrations.IsPending(key))
                ? "阵形" : "宝物";
            items.Add(new(page, null, "共享图库", "新导入的图片", DraftChange.Edited));
        }
        if (OfficerCatalog.ContentSetId != _savedOfficers.ContentSetId) items.Add(new("基础规则", null, "资料集标识", OfficerCatalog.ContentSetId, DraftChange.Edited)
            { Difference = $"{_savedOfficers.ContentSetId} → {OfficerCatalog.ContentSetId}" });
        if (!items.Any(i => i.Change != DraftChange.None) && HasChanges)
            items.Add(new("基础规则", null, "身份分配记录", "已分配的编号保留，不会再次分配", DraftChange.Edited));
        return items.Select(entry => entry.Id is int id
            ? entry with { Number = Numbers.OnPage(entry.Page, id) } : entry).ToArray();
    }
}

public sealed partial class ScenarioEditorWorkspace
{
    public IReadOnlyList<EditorEntry> DirectoryEntries()
    {
        var saved = _savedState;
        var items = new List<EditorEntry>();
        var forces = Document.Forces.ToDictionary(f => f.Id, Name);
        var places = Document.Settlements.ToDictionary(s => s.Id, Name);
        string Owner(int? id) => id is int value ? forces.GetValueOrDefault(value, $"势力 {value}") : "无所属";
        var officers = _shared.Officers.Officers.Concat(Document.AdditionalOfficerDefaults).ToDictionary(o => o.Id);
        var previousPeople = saved.Officers.ToDictionary(o => o.Id);
        foreach (var person in Document.Officers)
        {
            previousPeople.Remove(person.Id, out var prior);
            string label = officers.TryGetValue(person.Id, out var defaults) ? person.Overrides.Apply(defaults).Name : $"武将 {person.Id}";
            string location = person.SettlementId is int place ? places.GetValueOrDefault(place, "") :
                person.RegionId is int region ? RegionName(region) : "";
            var state = EditorEntry.Compare(prior, person);
            items.Add(new("武将安置", person.Id, label, $"{Owner(person.OwnerId)}　{location}", state)
            { Difference = state == DraftChange.Edited ? Numbers.Describe(prior, person) : "" });
        }
        foreach (var (id, _) in previousPeople)
            items.Add(new("武将安置", id, officers.GetValueOrDefault(id)?.Name ?? $"武将 {id}", "撤回安置", DraftChange.Removed));
        var previousPlaces = saved.Settlements.ToDictionary(p => p.Id);
        var previousTactics = saved.MilitaryPlaces.ToDictionary(p => p.Id, p => p.EnabledTacticIds);
        var tactics = Document.MilitaryPlaces.ToDictionary(p => p.Id, p => p.EnabledTacticIds);
        foreach (var place in Document.Settlements)
        {
            var prior = previousPlaces.GetValueOrDefault(place.Id);
            var oldTactics = previousTactics.GetValueOrDefault(place.Id);
            var newTactics = tactics.GetValueOrDefault(place.Id);
            var state = oldTactics == newTactics || oldTactics is { } old && newTactics is { } current && old.SequenceEqual(current)
                ? EditorEntry.Compare(prior, place) : DraftChange.Edited;
            items.Add(new("据点", place.Id, places[place.Id], $"{Owner(place.OwnerId)}　驻兵 {place.Soldiers}", state)
            { Difference = state == DraftChange.Edited ? EditorChangeSummary.Join(Numbers.Describe(prior, place),
                Numbers.Describe(new { EnabledTacticIds = oldTactics }, new { EnabledTacticIds = newTactics })) : "" });
        }
        var previousForces = saved.Forces.ToDictionary(f => f.Id);
        foreach (var force in Document.Forces)
        {
            previousForces.Remove(force.Id, out var prior);
            var state = EditorEntry.Compare(prior, force);
            if (state == DraftChange.None && !ContentComparison.Equal(saved.Information.Corps.Where(c => c.OwnerId == force.Id),
                Document.Information.Corps.Where(c => c.OwnerId == force.Id))) state = DraftChange.Edited;
            items.Add(new("势力", force.Id, forces[force.Id], $"信望 {force.Trust}", state)
            { Difference = state == DraftChange.Edited ? EditorChangeSummary.Join(Numbers.Describe(prior, force),
                Numbers.Describe(new { Corps = saved.Information.Corps.Where(c => c.OwnerId == force.Id) },
                    new { Corps = Document.Information.Corps.Where(c => c.OwnerId == force.Id) })) : "" });
        }
        foreach (var force in previousForces.Values) items.Add(new("势力", force.Id, Name(force), "已移除", DraftChange.Removed));
        var previousItems = saved.Information.TreasureStates.ToDictionary(t => t.Id);
        var treasures = Document.Information.TreasureStates.ToDictionary(t => t.Id);
        foreach (var item in Definitions.Information.Treasures)
        {
            var state = treasures.GetValueOrDefault(item.Id);
            string detail = state?.HolderId is int holder ? OfficerName(holder) : state?.RegionId is int region ? RegionName(region) : "未单独安置";
            var changed = !ContentComparison.Equal(previousItems.GetValueOrDefault(item.Id), state);
            items.Add(new("宝物", item.Id, item.Name, detail, changed ? DraftChange.Edited : DraftChange.None)
            { Difference = changed ? Numbers.Describe(previousItems.GetValueOrDefault(item.Id), state) : "" });
        }
        bool diplomacy = !ContentComparison.Equal(Document.Alliance, saved.Alliance) ||
            !ContentComparison.Equal(Document.AttackRequests, saved.AttackRequests) ||
            !ContentComparison.Equal(Document.Information.Relations, saved.Information.Relations);
        items.Add(new("外交", null, "外交", "关系、联盟与委托", diplomacy ? DraftChange.Edited : DraftChange.None)
        { Difference = diplomacy ? Numbers.Describe(new { saved.Alliance, saved.AttackRequests, saved.Information.Relations },
            new { Document.Alliance, Document.AttackRequests, Document.Information.Relations }) : "" });
        var settings = Document with { Forces = saved.Forces, Settlements = saved.Settlements, Officers = saved.Officers,
            Information = saved.Information with { ShowOfficerAges = Document.Information.ShowOfficerAges },
            Alliance = saved.Alliance, AttackRequests = saved.AttackRequests };
        bool general = !ContentComparison.Equal(Preview, _savedPreview) || !ContentComparison.Equal(settings, saved);
        items.Add(new("剧本设置", null, Preview.Title, $"{Document.Year} 年　剧本设置及其他初始状态",
            general ? DraftChange.Edited : DraftChange.None)
        { Difference = general ? EditorChangeSummary.Join(Numbers.Describe(_savedPreview, Preview),
            Numbers.Describe(saved, settings)) : "" });
        return items.Select(entry => entry.Id is int id
            ? entry with { Number = Numbers.OnPage(entry.Page, id) } : entry).ToArray();
    }
}
