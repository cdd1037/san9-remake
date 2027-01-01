using Godot;
using San9.Application.Authoring;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Client.Godot;

public partial class ScenarioEditor
{
    private void BuildSettlementPage(int? selectedId)
    {
        var (side, search, form) = BuildBrowser(_pages, "据点", 320, scrollForm: true);
        if (selectedId is null && _selection.TryGetValue("据点", out int previous)) selectedId = previous;
        var workspace = _workspace!;
        var doc = workspace.Document;
        var tree = new Tree { Name = "据点列表", HideRoot = true, Columns = 3, ColumnTitlesVisible = true,
            SelectMode = Tree.SelectModeEnum.Row, SizeFlagsVertical = SizeFlags.ExpandFill };
        side.AddChild(tree);
        EditorListNavigation.Bind(tree);
        ContentEditorControls.ActionButton(side, "批量修改据点", () =>
            EditorBatchDialog.Show(this, "批量修改本剧本据点", workspace.SettlementBatchFields(), selectedId, BatchApplied),
            "BatchSettlements").SizeFlagsHorizontal = SizeFlags.Fill;
        tree.SetColumnTitle(0, "据点");
        tree.SetColumnTitle(1, "类型");
        tree.SetColumnTitle(2, "势力");
        tree.SetColumnExpandRatio(0, 2);
        var root = tree.CreateItem();
        var rows = new Dictionary<int, TreeItem>();
        var typeNames = workspace.Definitions.FacilityNameSuffixKeys;
        var places = doc.MilitaryPlaces.ToDictionary(p => p.Id);
        TreeItem Add(TreeItem parent, SettlementInitialState place)
        {
            var row = tree.CreateItem(parent);
            rows.Add(place.Id, row);
            row.SetMetadata(0, place.Id);
            string name = workspace.Name(place);
            row.SetText(0, name);
            row.SetTooltipText(0, $"{name} [{place.Id}]" + (place.IsDormant ? "（休眠）" : ""));
            row.SetText(1, place.Kind == SettlementKind.City ? "都市" :
                places.GetValueOrDefault(place.Id)?.FacilityTypeId is int type && typeNames.TryGetValue(type, out var key)
                    ? workspace.Name(key) : "设施");
            row.SetText(2, place.OwnerId is int owner ? ForceName(owner) : "无主");
            return row;
        }
        var settlements = workspace.Settlements.ToArray();
        var cities = settlements.Where(s => s.Kind == SettlementKind.City).ToDictionary(s => s.Id, s => Add(root, s));
        var facilities = settlements.Where(s => s.Kind != SettlementKind.City);
        foreach (var group in facilities.GroupBy(s => workspace.SettlementCity(s) is int city ? cities.GetValueOrDefault(city) : null))
        {
            var parent = group.Key;
            if (parent is null)
            {
                parent = tree.CreateItem(root);
                parent.SetText(0, "其他据点");
                for (int c = 0; c < tree.Columns; c++) parent.SetSelectable(c, false);
            }
            foreach (var place in group) Add(parent, place);
        }
        tree.ItemSelected += () =>
        {
            selectedId = tree.GetSelected().GetMetadata(0).AsInt32();
            _selection["据点"] = selectedId.Value;
            ContentEditorControls.ClearChildren(form);
            BuildSettlement(form, selectedId.Value);
        };
        void Filter()
        {
            var terms = ContentEditorControls.SearchTerms(search.Text);
            var matches = rows.Where(p => ContentEditorControls.Matches(terms, p.Key,
                $"{p.Value.GetText(0)} {p.Value.GetText(1)} {p.Value.GetText(2)}")).Select(p => p.Value).ToHashSet();
            foreach (var group in root.GetChildren())
            {
                bool groupMatch = matches.Contains(group);
                bool visible = groupMatch;
                foreach (var child in group.GetChildren())
                {
                    child.Visible = groupMatch || matches.Contains(child);
                    visible |= child.Visible;
                }
                group.Visible = visible;
                group.Collapsed = terms.Length == 0;
            }
            var target = selectedId is int id && rows.TryGetValue(id, out var current) && matches.Contains(current)
                ? current : rows.Values.FirstOrDefault(matches.Contains);
            if (target is null)
            {
                selectedId = null;
                _selection.Remove("据点");
                tree.DeselectAll();
                ContentEditorControls.ClearChildren(form);
                return;
            }
            if (target.GetParent() != root) target.GetParent().Collapsed = false;
            target.Select(0);
            tree.ScrollToItem(target);
        }
        search.TextChanged += _ => Filter();
        var requestedCity = selectedId is int requested ? cities.GetValueOrDefault(requested) : null;
        Filter();
        if (requestedCity is not null) requestedCity.Collapsed = false;
    }

    private void BuildSettlement(VBoxContainer body, int id)
    {
        var workspace = _workspace!; var settlement = workspace.Settlement(id);
        void Change(Func<SettlementInitialState, SettlementInitialState> update) => workspace.EditSettlement(id, update);
        var grid = Grid(body, workspace.Name(settlement));
        ContentEditorControls.Caption(grid, "所属势力");
        ContentEditorControls.ActionButton(grid, (settlement.OwnerId is int owner ? ForceName(owner) : "无主") + " · 移交",
            () => TransferDialog(settlement)).Disabled = settlement.IsDormant;
        Reference(grid, "所属军团", settlement.CorpsId, workspace.Document.Information.Corps.Where(c => c.OwnerId == settlement.OwnerId).Select(c => (c.Id, $"{c.Id} · {ForceName(c.OwnerId)}")), value => Change(s => s with { CorpsId = value }));
        if (settlement.Kind == SettlementKind.City)
            Number(grid, "商人出现概率（%）", settlement.MerchantPresenceChance, 0, 100,
                value => Change(s => s with { MerchantPresenceChance = (int)value }), "MerchantPresenceChance");
        var limits = Grid(body, "现值与上限");
        limits.Resized += () => limits.Columns = limits.Size.X >= 580 ? 4 : 2;
        void Pair(string label, string limitLabel, double current, double limit, int minimum, int maximum,
            Action<double> setCurrent, Action<double> setLimit)
        {
            var field = Number(limits, label, current, 0, limit, setCurrent);
            var cap = Number(limits, limitLabel, limit, Math.Max(minimum, current), maximum, setLimit);
            field.ValueChanged += value => cap.MinValue = Math.Max(minimum, value);
            cap.ValueChanged += value => field.MaxValue = value;
            cap.TooltipText = $"上限不能低于当前{label}。如需降低，请先调整{label}。";
        }
        SpinBox morale = null!;
        Pair("兵力", "驻兵上限", settlement.Soldiers, settlement.SoldierCapacity, 1, 500000, value =>
        {
            var updated = workspace.SetSettlementSoldiers(id, (uint)value);
            morale.SetValueNoSignal(updated.Morale);
            morale.Editable = updated.Soldiers > 0;
        }, value => Change(s => s with { SoldierCapacity = (uint)value }));
        Pair("耐久", "耐久上限", settlement.Durability, settlement.MaxDurability, 1, int.MaxValue,
            value => Change(s => s with { Durability = (int)value }), value => Change(s => s with { MaxDurability = (int)value }));
        Pair("商业", "商业上限", settlement.Commerce, settlement.MaxCommerce, 0, 2500,
            value => Change(s => s with { Commerce = (int)value }), value => Change(s => s with { MaxCommerce = (int)value }));
        Pair("农业", "农业上限", settlement.Cultivation, settlement.MaxCultivation, 0, 4000,
            value => Change(s => s with { Cultivation = (int)value }), value => Change(s => s with { MaxCultivation = (int)value }));
        if (settlement.Kind == SettlementKind.City && workspace.SharedCity(id) is { } city)
        {
            var defaults = $"共享值　驻兵 {city.SoldierCapacity}　耐久 {city.MaxDurability}　商业 {city.MaxCommerce}　农业 {city.MaxCultivation}　商人 {city.MerchantPresenceChance}%";
            ContentEditorControls.Caption(body, defaults);
            if (workspace.Document.MilitaryPlaces.FirstOrDefault(p => p.Id == id) is { } place)
            {
                var enabled = place.EnabledTacticIds ?? city.EnabledTacticIds;
                var group = ContentEditorControls.ButtonGroup(body, "都市兵法与特性" + (place.EnabledTacticIds is null ? "（跟随共享）" : "（本剧本指定）"));
                foreach (var choice in CityTacticsEditor.Choices(workspace.Definitions, enabled))
                    ContentEditorControls.Toggle(group, choice.Name, enabled.Contains(choice.Id),
                        value => RunChange(() => workspace.SetCityTactic(id, choice.Id, value), id));
            }
            ContentEditorControls.ActionButton(body, "恢复共享上限、商人概率与兵法特性", () => RunChange(() => workspace.RestoreSharedCity(id), id));
        }
        var state = Grid(body, "驻军与人口");
        Number(state, "伤兵", settlement.Wounded, 0, MilitaryRulebook.WoundedCapacity, value => Change(s => s with { Wounded = (uint)value }));
        morale = Number(state, "士气", settlement.Morale, 0, 100, value => workspace.SetSettlementMorale(id, (int)value));
        morale.Editable = settlement.Soldiers > 0;
        Number(state, "民心", settlement.PublicOrder, 0, 1000, value => Change(s => s with { PublicOrder = (int)value }));
        Number(state, "人口", settlement.Population, 0, 1000000, value => Change(s => s with { Population = (uint)value }));
        Number(state, "预备兵役", settlement.DraftPopulation, 0, uint.MaxValue, value => Change(s => s with { DraftPopulation = (uint)value }));
        ContentEditorControls.Toggle(body, "休眠据点", settlement.IsDormant, value => RunChange(() => workspace.SetSettlementDormancy(id, value), id));
    }
}
