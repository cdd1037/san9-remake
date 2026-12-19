using Godot;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Client.Godot;

public partial class ScenarioEditor
{
    private void BuildOverview()
    {
        var mapPage = new MarginContainer { Name = "开局地图" };
        foreach (string edge in new[] { "left", "right", "top", "bottom" }) mapPage.AddThemeConstantOverride("margin_" + edge, 16);
        _pages.AddChild(mapPage);
        BuildCityOverview(mapPage);

        var scroll = new ScrollContainer { Name = "剧本设置", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _pages.AddChild(scroll);
        var body = ContentEditorControls.PageBody(scroll);
        var columns = new GridContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("h_separation", 24);
        columns.AddThemeConstantOverride("v_separation", 16);
        body.AddChild(columns);
        void FitColumns() => columns.Columns = columns.Size.X >= 740 ? 2 : 1;
        columns.Resized += FitColumns;
        FitColumns();
        var text = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var rules = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        text.AddThemeConstantOverride("separation", 12);
        rules.AddThemeConstantOverride("separation", 12);
        columns.AddChild(text); columns.AddChild(rules);
        var workspace = _workspace!;
        var heading = Grid(text, "剧本信息");
        ContentEditorControls.TextField(heading, "标题", workspace.Preview.Title,
            value => workspace.SetDescription(value, workspace.Preview.Description), "ScenarioTitle");
        var description = ContentEditorControls.TextArea(text, "简介", workspace.Preview.Description,
            value => workspace.SetDescription(workspace.Preview.Title, value), "ScenarioDescription");
        description.CustomMinimumSize = new(0, 200);
        var date = Grid(rules, "开局日期");
        ContentEditorControls.Caption(date, "年份");
        ContentEditorControls.YearInput(date, workspace.Document.Year,
            value => workspace.Update(workspace.Document with { Year = value }), "ScenarioYear");
        Number(date, "月份", workspace.Document.Month, 1, 12, value => workspace.Update(workspace.Document with { Month = (int)value }), "ScenarioMonth");
        ContentEditorControls.Choices(date, "旬", ["上旬（1日）", "中旬（11日）", "下旬（21日）"], (workspace.Document.Day - 1) / 10,
            index => workspace.Update(workspace.Document with { Day = index * 10 + 1 }), "ScenarioXun");
        Reference(date, "默认玩家势力", workspace.Document.PlayerForceId, ForceChoices(),
            id => workspace.Update(workspace.Document with { PlayerForceId = id }));
        var settings = ContentEditorControls.ButtonGroup(rules, "初始规则");
        void Toggle(string title, bool value, Func<ScenarioDocument, bool, ScenarioDocument> update) =>
            ContentEditorControls.Toggle(settings, title, value, enabled => workspace.Update(update(workspace.Document, enabled)));
        var document = workspace.Document;
        Toggle("每年登场", document.AnnualAppearancesEnabled, (d, value) => d with { AnnualAppearancesEnabled = value });
        Toggle("自然死亡", document.NaturalDeathsEnabled, (d, value) => d with { NaturalDeathsEnabled = value });
        Toggle("在野迁移", document.FreeOfficerMigrationEnabled, (d, value) => d with { FreeOfficerMigrationEnabled = value });
        Toggle("官职请求", document.OfficeRequestsEnabled, (d, value) => d with { OfficeRequestsEnabled = value });
        Toggle("部队叛变", document.UnitDefectionsEnabled, (d, value) => d with { UnitDefectionsEnabled = value });
        Toggle("据点叛变", document.SettlementDefectionsEnabled, (d, value) => d with { SettlementDefectionsEnabled = value });
        Toggle("都市独立", document.CityIndependenceEnabled, (d, value) => d with { CityIndependenceEnabled = value });
        Toggle("势力兴起", document.ForceEmergenceEnabled, (d, value) => d with { ForceEmergenceEnabled = value });
        Toggle("势力合并", document.ForceConsolidationEnabled, (d, value) => d with { ForceConsolidationEnabled = value });
        ContentEditorControls.Toggle(settings, "汉室已终结", document.ImperialCourtEnded,
            value => workspace.Update(workspace.Document with { ImperialCourtEnded = value }), "ImperialCourtEnded",
            "只设置汉室的开局状态，不改变皇帝所在、势力爵位或废帝记录。");
        var sources = ContentEditorControls.Section(text, "共享与剧本规则", header =>
            ContentEditorControls.ActionButton(header, "规则来源", ShowRuleSources, "ShowRuleSources"));
        string Value(int value, bool inherited) => $"{value}（{(inherited ? "共享" : "本剧本")}）";
        var definitions = workspace.Definitions;
        var overrides = document.DefinitionOverrides;
        sources.AddChild(new Label { Text = $"默认忠诚 {Value(definitions.DefaultLoyalty, overrides.DefaultLoyalty is null)}　" +
            $"初始粮价 {Value(definitions.FoodExchangeRate, overrides.FoodExchangeRate is null)}",
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
    }

    private (VBoxContainer Side, LineEdit Search, VBoxContainer Form) BuildBrowser(
        TabContainer parent, string name, int width, bool scrollForm)
    {
        var split = new HSplitContainer { Name = name, SplitOffsets = [width] };
        parent.AddChild(split);
        var side = ContentEditorControls.Sidebar(split);
        var search = new LineEdit { Name = name + "搜索", PlaceholderText = "搜索名称或 ID", ClearButtonEnabled = true,
            Text = _queries.GetValueOrDefault(name, "") };
        search.TextChanged += value => _queries[name] = value;
        side.AddChild(search);
        if (scrollForm)
        {
            var scroll = new ScrollContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
            split.AddChild(scroll);
            return (side, search, ContentEditorControls.PageBody(scroll));
        }
        var form = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        split.AddChild(form);
        return (side, search, form);
    }

    private VBoxContainer BuildListPage(string name, Func<IEnumerable<(int Id, string Name)>> entries,
        Action<VBoxContainer, int> build, int? selectedId, TabContainer? parent = null, bool scrollForm = true)
    {
        var (side, search, form) = BuildBrowser(parent ?? _pages, name, 245, scrollForm);
        if (selectedId is null && _selection.TryGetValue(name, out int previous)) selectedId = previous;
        var list = new ItemList { Name = name + "列表", SizeFlagsVertical = SizeFlags.ExpandFill };
        side.AddChild(list);
        void Select(int row)
        {
            selectedId = row < 0 ? null : list.GetItemMetadata(row).AsInt32();
            ContentEditorControls.ClearChildren(form);
            if (selectedId is int id) { _selection[name] = id; build(form, id); }
            else _selection.Remove(name);
        }
        void Filter(string query)
        {
            list.Clear();
            int selectedRow = 0;
            var terms = ContentEditorControls.SearchTerms(query);
            foreach (var (id, label) in entries())
            {
                int number = _workspace!.Numbers.OnPage(name, id);
                if (!ContentEditorControls.Matches(terms, number, label)) continue;
                int row = list.AddItem($"{label}　[{number}]");
                list.SetItemMetadata(row, id);
                if (id == selectedId) selectedRow = row;
            }
            if (list.ItemCount > 0) { list.Select(selectedRow); list.EnsureCurrentIsVisible(); }
            Select(list.ItemCount > 0 ? selectedRow : -1);
        }
        list.ItemSelected += row => Select((int)row);
        ContentEditorControls.BindListKeys(search, list, Select);
        search.TextSubmitted += _ => { if (list.ItemCount > 0) list.GrabFocus(); };
        search.TextChanged += Filter;
        Filter(search.Text);
        return side;
    }

    private static VBoxContainer FormTab(TabContainer tabs, string title)
    {
        var scroll = new ScrollContainer { Name = title, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        tabs.AddChild(scroll);
        return ContentEditorControls.PageBody(scroll);
    }

    private void BuildTacticChecklist(Node body, string title, string hint, string prefix,
        IReadOnlyCollection<int> initial, Action<IEnumerable<int>> write)
    {
        var workspace = _workspace!;
        var tactics = workspace.OfficerTacticChoices.ToArray();
        if (tactics.Length == 0)
        {
            ContentEditorControls.Caption(ContentEditorControls.Section(body, title), "当前剧本没有可选兵法。");
            return;
        }
        var boxes = new Dictionary<int, CheckBox>();
        var count = new Label { VerticalAlignment = VerticalAlignment.Center };
        void RefreshCount() => count.Text = $"已选 {boxes.Values.Count(b => b.ButtonPressed)} / {boxes.Count}";
        void Apply()
        {
            write(boxes.Where(pair => pair.Value.ButtonPressed).Select(pair => pair.Key));
            RefreshCount();
        }
        void SelectAll(bool selected)
        {
            foreach (var box in boxes.Values) box.SetPressedNoSignal(selected);
            Apply();
        }
        var section = ContentEditorControls.Section(body, title, header =>
        {
            header.AddChild(count);
            ContentEditorControls.ActionButton(header, "全选", () => SelectAll(true));
            ContentEditorControls.ActionButton(header, "清空", () => SelectAll(false));
        });
        section.AddChild(new Label { Text = hint,
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        foreach (var group in tactics.GroupBy(t => t.Rule.Category!.Value))
        {
            var row = new HBoxContainer();
            section.AddChild(row);
            ContentEditorControls.Caption(row, TacticCategoryLabels.Names[group.Key]);
            var choices = ContentEditorControls.ButtonGroup(row);
            foreach (var (rule, catalog) in group)
            {
                var box = new CheckBox
                {
                    Name = $"{prefix}{rule.Id}", Text = catalog.Name,
                    TooltipText = $"{catalog.Name} [{workspace.Numbers.Tactic(rule.Id)}]\n{catalog.Description}".TrimEnd(),
                    ButtonPressed = initial.Contains(rule.Id)
                };
                boxes.Add(rule.Id, box);
                choices.AddChild(box);
                box.Toggled += _ => Apply();
            }
        }
        RefreshCount();
    }

    private void BuildTreasure(VBoxContainer body, int id)
    {
        var workspace = _workspace!;
        var definition = workspace.Definitions.Information.Treasures.Single(t => t.Id == id);
        var placement = workspace.GetTreasurePlacement(id);
        var grid = Grid(body, definition.Name);
        ContentEditorControls.Caption(grid, "当前安置");
        grid.AddChild(new Label { Text = (placement is null && definition.DefaultPlacement is not null ? "共享默认 · " : "") + ((placement ?? definition.DefaultPlacement) switch
        {
            OfficerTreasurePlacement held => "武将持有 · " + workspace.OfficerName(held.OfficerId),
            RegionTreasurePlacement buried => "地域埋藏 · " + workspace.RegionName(buried.RegionId),
            _ => "未投放"
        }) });
        void Place(TreasurePlacement? value)
        {
            workspace.SetTreasurePlacement(id, value);
            ContentEditorControls.ClearChildren(body);
            BuildTreasure(body, id);
        }
        var actions = ContentEditorControls.ButtonGroup(body, "安置宝物");
        var officers = workspace.Document.Officers.Where(o => o.Status != OfficerStatus.Dead)
            .Select(o => ($"{workspace.OfficerName(o.Id)} [{workspace.Numbers.Officer(o.Id)}]", o.Id)).ToArray();
        var holder = SearchableReferenceField.Add(actions, "持有武将", officers,
            (placement as OfficerTreasurePlacement)?.OfficerId ?? -1, person => Place(new OfficerTreasurePlacement(person)),
            "TreasureHolder", "按姓名或 ID 搜索本剧本存活武将。", "投放到武将", showCaption: false, keepFirstVisible: false, displayNumber: workspace.Numbers.Officer);
        holder.Text = "投放到武将";
        var regions = workspace.RegionIds.Select(region => ($"{workspace.RegionName(region)} [{region}]", region)).ToArray();
        var regionButton = SearchableReferenceField.Add(actions, "埋藏地域", regions,
            (placement as RegionTreasurePlacement)?.RegionId ?? -1, region => Place(new RegionTreasurePlacement(region)),
            "TreasureRegion", "按名称或 ID 搜索埋藏地域。", "埋藏到地域", showCaption: false, keepFirstVisible: false);
        regionButton.Text = "埋藏到地域";
        ContentEditorControls.ActionButton(actions, "清除剧本安置", () => Place(null), "RemoveTreasurePlacement").Disabled = placement is null;
    }

    private IEnumerable<(int Id, string Name)> ForceChoices() => _workspace!.Document.Forces.Select(f => (f.Id, _workspace.Name(f)));
    private IEnumerable<(int Id, string Name)> OfficerChoices() => _workspace!.Document.Officers.Select(o => (o.Id, _workspace.OfficerName(o.Id)));
    private IEnumerable<(int Id, string Name)> RegionChoices() => _workspace!.Document.UnbuiltPlaces.Select(p => (p.Id, _workspace.RegionName(p.Id)));
    private string ForceName(int id) => _workspace!.Name(_workspace.Document.Forces.Single(f => f.Id == id));

    private static GridContainer Grid(Node parent, string title)
    {
        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 16); grid.AddThemeConstantOverride("v_separation", 8);
        ContentEditorControls.Section(parent, title).AddChild(grid); return grid;
    }

    private static SpinBox Number(Node parent, string title, double value, double min, double max, Action<double> changed, string name = "")
    {
        ContentEditorControls.Caption(parent, title);
        return ContentEditorControls.NumericInput(parent, value, min, max, changed, name);
    }

    private static void Reference(Node parent, string title, int? selected, IEnumerable<(int Id, string Name)> choices, Action<int?> changed, bool allowNone = true, Func<int, int>? displayNumber = null)
    {
        var values = choices.ToList();
        if (selected is int id && values.All(v => v.Id != id)) values.Add((id, $"未知引用 {id}"));
        var candidates = values.Select(v => ($"{v.Name} [{displayNumber?.Invoke(v.Id) ?? v.Id}]", (int?)v.Id));
        if (allowNone) candidates = candidates.Prepend(("无", (int?)null));
        SearchableReferenceField.Add(parent, title, candidates.ToArray(), selected, changed,
            "ScenarioReference" + title, "按名称或 ID 搜索。", $"未知引用 {selected}", displayNumber: displayNumber);
    }
}
