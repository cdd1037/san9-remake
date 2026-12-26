using San9.Application.Authoring;
using San9.Content.Scenarios;

namespace San9.Client.Godot;

public partial class CityEditorPage : SharedCatalogEditorPage
{
    protected override string Subject => "都市";
    protected override IEnumerable<(int Id, string Name)> Entries =>
        Workspace.Definitions.Cities.Select(city => (city.Id, Workspace.CityName(city.Id)));
    protected override Action<int, string> Rename => Workspace.RenameCity;
    protected override bool CanRename(int id) => Workspace.CanRenameCity(id);
    protected override bool Changed(int id) => Workspace.IsCityChanged(id);
    protected override void Restore(int id) => Workspace.RestoreCity(id);

    protected override void BuildForm(int id)
    {
        var city = Workspace.GetCity(id);
        void Edit(Func<CityDefaults, CityDefaults> change) => Workspace.SetCity(change(Workspace.GetCity(id)));
        var grid = Section("共享上限与商人", "剧本指定的字段保留独立值。上限不能低于继承本项的剧本开局现值。");
        Number(grid, "驻兵上限", city.SoldierCapacity, 1, 500000, v => Edit(c => c with { SoldierCapacity = (uint)v }));
        Number(grid, "耐久上限", city.MaxDurability, 1, int.MaxValue, v => Edit(c => c with { MaxDurability = (int)v }));
        Number(grid, "商业上限", city.MaxCommerce, 0, 2500, v => Edit(c => c with { MaxCommerce = (int)v }));
        Number(grid, "农业上限", city.MaxCultivation, 0, 4000, v => Edit(c => c with { MaxCultivation = (int)v }));
        Number(grid, "商人出现概率（%）", city.MerchantPresenceChance, 0, 100, v => Edit(c => c with { MerchantPresenceChance = (int)v }));

        foreach (var group in CityTacticsEditor.Choices(Workspace.Definitions, city.EnabledTacticIds).GroupBy(t => t.Feature))
        {
            var options = Options(group.Key ? "都市特性" : "都市兵法", group.Key ? "影响据点攻击。" : "发动顺序由设施兵法优先级决定。");
            foreach (var tactic in group)
                Toggle(options, tactic.Name, city.EnabledTacticIds.Contains(tactic.Id), enabled => Edit(c => c with
                {
                    EnabledTacticIds = enabled ? c.EnabledTacticIds.Add(tactic.Id).Sort() : c.EnabledTacticIds.Remove(tactic.Id)
                }));
        }
    }
}
