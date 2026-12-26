using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.Authoring;

public sealed partial class ScenarioEditorWorkspace
{
    public IReadOnlyList<BatchField> SettlementBatchFields()
    {
        var forces = Document.Forces.ToDictionary(f => f.Id, Name);
        var settlements = Settlements.ToArray();
        var cities = settlements.Where(s => s.Kind == SettlementKind.City).ToDictionary(s => s.Id, Name);
        string Context(SettlementInitialState s)
        {
            string owner = s.OwnerId is int id ? forces.GetValueOrDefault(id, "") : "无主";
            string city = s.Kind == SettlementKind.City ? "都市" :
                "设施 " + (SettlementCity(s) is int parent ? cities.GetValueOrDefault(parent, "") : "");
            return $"{owner}　{city}　{(s.IsDormant ? "休眠" : "启用")}";
        }
        var batch = new EditorBatch<SettlementInitialState>(History, settlements, s => s.Id, Name, Context,
            changes =>
            {
                var places = Document.Settlements.ToArray();
                for (int i = 0; i < places.Length; i++)
                {
                    if (!changes.TryGetValue(places[i].Id, out var place)) continue;
                    ValidateSettlementEdit(places[i].Id, place);
                    places[i] = ScenarioSettlement.From(place, SharedCity(place.Id), places[i]);
                }
                ApplyOperation(Document with { Settlements = places });
            });
        batch.Add("兵力", s => s.Soldiers, (s, n) => WithSoldiers(s, (uint)n), limit: s => s.SoldierCapacity,
            note: (s, t) => s.Morale == t.Morale ? $"上限 {s.SoldierCapacity}" : $"士气 {s.Morale} → {t.Morale}");
        batch.Add("耐久", s => s.Durability, (s, n) => s with { Durability = (int)n }, limit: s => s.MaxDurability);
        batch.Add("商业", s => s.Commerce, (s, n) => s with { Commerce = (int)n }, limit: s => s.MaxCommerce);
        batch.Add("农业", s => s.Cultivation, (s, n) => s with { Cultivation = (int)n }, limit: s => s.MaxCultivation);
        batch.Add("士气", s => s.Morale, (s, n) => s with { Morale = (int)n }, limit: s => s.Soldiers == 0 ? 0 : 100);
        batch.Add("民心", s => s.PublicOrder, (s, n) => s with { PublicOrder = (int)n }, 1000);
        batch.Add("人口", s => s.Population, (s, n) => s with { Population = (uint)n }, 1000000);
        batch.Add("预备兵役", s => s.DraftPopulation, (s, n) => s with { DraftPopulation = (uint)n }, uint.MaxValue);
        batch.Add("伤兵", s => s.Wounded, (s, n) => s with { Wounded = (uint)n }, MilitaryRulebook.WoundedCapacity);
        return batch.Fields;
    }
}
