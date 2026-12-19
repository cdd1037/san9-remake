using San9.Content.Scenarios;

namespace San9.Application.Authoring;

internal static class OfficerBatch
{
    public static void AddFields(EditorBatch<OfficerDefaults> batch, IEnumerable<(int Id, string Name)> tactics, EditorNumbers numbers)
    {
        batch.Add("统率", p => p.Leadership, (p, v) => p with { Leadership = (int)v });
        batch.Add("武力", p => p.War, (p, v) => p with { War = (int)v });
        batch.Add("智力", p => p.Intelligence, (p, v) => p with { Intelligence = (int)v });
        batch.Add("政治", p => p.Politics, (p, v) => p with { Politics = (int)v });
        foreach (var (id, name) in tactics) AddTactic(batch, id, name, numbers);
    }

    public static void AddTactic(EditorBatch<OfficerDefaults> batch, int id, string name, EditorNumbers numbers) =>
        batch.Add($"{name}  #{numbers.Tactic(id)}", p => p.LearnedTactics.Contains(id) ? 1 : 0, (p, v) =>
            p with { LearnedTactics = v == 1 ? p.LearnedTactics.Add(id) : p.LearnedTactics.Remove(id) }, toggle: true);
}

public sealed partial class SharedDataEditorWorkspace
{
    private EditorBatch<OfficerDefaults> SharedOfficerBatch() =>
        new(History, Officers, p => p.Id, p => p.Name,
            p => $"{p.CourtesyName}　{(_baseOfficerIds.Contains(p.Id) ? "基础" : "新建")}　{(p.IsFemale ? "女" : "男")}",
            ApplyOfficerBatch, Numbers.Officer);

    public BatchField OfficerTacticBatchField(int tacticId)
    {
        if (!Tactics.Any(t => t.Id == tacticId && t.IsOfficerTactic))
            throw new InvalidDataException("请选择武将可以学习的兵法。");
        var batch = SharedOfficerBatch();
        OfficerBatch.AddTactic(batch, tacticId, MilitaryTacticName(tacticId), Numbers);
        return batch.Fields.Single();
    }

    public IReadOnlyList<BatchField> OfficerBatchFields()
    {
        var batch = SharedOfficerBatch();
        OfficerBatch.AddFields(batch, Tactics.Where(t => t.IsOfficerTactic).Select(t => (t.Id, MilitaryTacticName(t.Id))), Numbers);
        batch.Add("兵法连携加成", p => p.TacticLinkBonus, (p, v) => p with { TacticLinkBonus = (int)v }, 100);
        return batch.Fields;
    }

    private void ApplyOfficerBatch(IReadOnlyDictionary<int, OfficerDefaults> edits)
    {
        var changed = _changedOfficers.ToBuilder();
        var saved = _savedOfficers.Officers.ToDictionary(p => p.Id);
        var entries = Officers.ToArray();
        for (int i = 0; i < entries.Length; i++)
        {
            if (!edits.TryGetValue(entries[i].Id, out var value)) continue;
            ValidateOfficerEdit(entries[i], value);
            if (ContentComparison.Equal(saved.GetValueOrDefault(value.Id), value)) changed.Remove(value.Id);
            else changed.Add(value.Id);
            entries[i] = value;
        }
        OfficerCatalog = OfficerCatalog with { Officers = entries };
        _changedOfficers = changed.ToImmutable();
    }
}

public sealed partial class ScenarioEditorWorkspace
{
    public IReadOnlyList<BatchField> OfficerBatchFields()
    {
        var forces = Document.Forces.ToDictionary(f => f.Id, Name);
        var places = Document.Settlements.ToDictionary(s => s.Id, Name);
        var placements = Document.Officers.ToDictionary(p => p.Id);
        string Context(OfficerDefaults person)
        {
            var p = placements[person.Id];
            string force = p.OwnerId is int id ? forces.GetValueOrDefault(id, "") : "无所属";
            string location = p.SettlementId is int place ? places.GetValueOrDefault(place, "") :
                p.RegionId is int region ? RegionName(region) : "";
            return $"{force}　{location}　{(p.IsDormant ? "休眠" : "启用")}";
        }
        var batch = new EditorBatch<OfficerDefaults>(History,
            Document.Officers.Select(p => p.Overrides.Apply(OfficerBaseline(p.Id))), p => p.Id, p => p.Name,
            Context, ApplyOfficerBatch, Numbers.Officer);
        OfficerBatch.AddFields(batch, OfficerTacticChoices.Select(t => (t.Rule.Id, t.Catalog.Name)), Numbers);
        return batch.Fields;
    }

    private void ApplyOfficerBatch(IReadOnlyDictionary<int, OfficerDefaults> edits)
    {
        var people = Document.Officers.ToArray();
        for (int i = 0; i < people.Length; i++)
        {
            var person = people[i];
            if (!edits.TryGetValue(person.Id, out var next)) continue;
            var defaults = OfficerBaseline(person.Id);
            var original = person.Overrides.Apply(defaults);
            var changes = person.Overrides;
            // Unrelated overrides may deliberately pin a value identical to the current shared default.
            changes = changes with
            {
                Leadership = next.Leadership == original.Leadership ? changes.Leadership : Difference(next.Leadership, defaults.Leadership),
                War = next.War == original.War ? changes.War : Difference(next.War, defaults.War),
                Intelligence = next.Intelligence == original.Intelligence ? changes.Intelligence : Difference(next.Intelligence, defaults.Intelligence),
                Politics = next.Politics == original.Politics ? changes.Politics : Difference(next.Politics, defaults.Politics),
                LearnedTactics = next.LearnedTactics.SetEquals(original.LearnedTactics) ? changes.LearnedTactics :
                    next.LearnedTactics.SetEquals(defaults.LearnedTactics) ? null : new(next.LearnedTactics)
            };
            people[i] = person with { Overrides = changes };
        }
        ApplyOperation(Document with { Officers = people });
    }
}
