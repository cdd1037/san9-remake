using Godot;
using static San9.Core.Domain.ForceColors;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Client.Godot;

public partial class ScenarioEditor
{
    private int _forceTab;

    private void BuildForce(VBoxContainer host, int id)
    {
        var workspace = _workspace!;
        void Change(Func<ForceInitialState, ForceInitialState> update) => workspace.EditForce(id, update);
        var force = workspace.Document.Forces.Single(f => f.Id == id);
        _browsedForce = id;
        var tabs = new TabContainer { Name = "ForceTabs", SizeFlagsVertical = SizeFlags.ExpandFill };
        host.AddChild(tabs);
        var body = FormTab(tabs, "势力资料");
        var roster = new MarginContainer { Name = "据点与武将" };
        foreach (string edge in new[] { "left", "top", "right", "bottom" }) roster.AddThemeConstantOverride("margin_" + edge, 12);
        tabs.AddChild(roster);
        BuildForceRoster(roster, force);
        BuildTacticChecklist(FormTab(tabs, "势力兵法"), workspace.Name(force),
            "本势力的武将共享所选兵法，离开势力后失去这一来源。", "ForceTactic",
            force.ProvidedTactics, ids => workspace.SetForceTactics(id, ids));
        BuildFormationGrants(FormTab(tabs, "阵形与船型"), force);
        tabs.CurrentTab = _forceTab;
        tabs.TabChanged += tab => _forceTab = (int)tab;
        var grid = Grid(body, workspace.Name(force));
        void FitFields() => grid.Columns = grid.Size.X >= 580 ? 4 : 2;
        grid.Resized += FitFields;
        Number(grid, "信望", force.Trust, 0, 1000, value => Change(f => f with { Trust = (int)value }));
        Number(grid, "基础信望", force.BaseTrust, 0, 1000, value => Change(f => f with { BaseTrust = (int)value }));
        var officers = workspace.Document.Officers.Where(o => o.OwnerId == id && o.Status <= OfficerStatus.Serving && o.IsDormant == force.IsDormant
            && !workspace.Document.Information.Corps.Any(c => !c.IsRoot && c.LeaderId == o.Id)).Select(o => (o.Id, Name: workspace.OfficerName(o.Id))).ToArray();
        Reference(grid, "君主", force.LeaderId, officers.Where(o => o.Id != force.AdviserId),
            value => RunChange(() => workspace.SetForceOffice(id, value, true), id), allowNone: force.IsDormant || force.IsBarbarian, displayNumber: workspace.Numbers.Officer);
        Reference(grid, "军师", force.AdviserId, officers.Where(o => o.Id != force.LeaderId),
            value => RunChange(() => workspace.SetForceOffice(id, value, false), id), displayNumber: workspace.Numbers.Officer);
        Reference(grid, "爵位", force.RankId, workspace.Definitions.Information.Ranks.Select(r => (r.Id, r.Name)), value => Change(f => f with { RankId = value }), displayNumber: n => workspace.Numbers.OnPage("爵位", n));
        Reference(grid, "国号", force.CountryTitleId, workspace.Definitions.Information.CountryTitles.Select(c => (c.Id, workspace.Name(c.NameKey))),
            value => Change(f => f with { CountryTitleId = value }));
        var flags = ContentEditorControls.ButtonGroup(body);
        ContentEditorControls.Toggle(flags, "休眠势力", force.IsDormant, value => Change(f => f with { IsDormant = value }));
        ContentEditorControls.Toggle(flags, "曾废帝", force.HasDeposedEmperor, value => Change(f => f with { HasDeposedEmperor = value }),
            "HasDeposedEmperor", "只修改本势力的废帝记录。汉室是否已终结可在剧本设置中修改。");
        BuildForceColors(body, force);
        foreach (var corps in workspace.Document.Information.Corps.Where(c => c.OwnerId == id))
        {
            var treasury = Grid(body, corps.IsRoot ? $"直属军团 [{corps.Id}]" : $"军团 [{corps.Id}]");
            void ChangeTreasury(Func<CorpsTreasury, CorpsTreasury> update) => workspace.Update(workspace.Document with
            { Information = workspace.Document.Information with { Corps = workspace.Document.Information.Corps.Select(c => c.Id == corps.Id ? c with { Treasury = update(c.Treasury) } : c).ToArray() } });
            Number(treasury, "资金", corps.Treasury.Money, 0, uint.MaxValue, value => ChangeTreasury(t => t with { Money = (uint)value }));
            Number(treasury, "兵粮", corps.Treasury.Food, 0, uint.MaxValue, value => ChangeTreasury(t => t with { Food = (uint)value }));
        }
        ContentEditorControls.ActionButton(body, "删除势力", () => EditOperation("删除势力", form =>
        {
            ContentEditorControls.Caption(form, $"从当前剧本删除「{workspace.Name(force)}」？\n所属据点转为无主，在职武将就地转为在野。\n军团及其物资一并移除，相关外交配置随之调整。");
            return () => workspace.DeleteForce(id);
        }));
    }

    private void BuildForceColors(Node body, ForceInitialState force)
    {
        var workspace = _workspace!;
        int selected = force.ColorCode;
        var current = new Label { Text = $"当前 {Label(selected)}" };
        var section = ContentEditorControls.Section(body, "势力颜色", header => header.AddChild(current));
        var actions = new HBoxContainer();
        section.AddChild(actions);
        var preview = new OpeningColorButton { Name = "CustomForceColor", CustomMinimumSize = new(96, 34),
            TooltipText = "自定义势力颜色，可输入六位十六进制色值" };
        preview.ShowColor(selected, ForceColorEditor.Resolve(_cityMap, selected));
        actions.AddChild(preview);
        var palette = ContentEditorControls.ButtonGroup(section);
        var group = new ButtonGroup();
        var used = workspace.Document.Forces.Where(f => f.Id != force.Id).ToLookup(f => f.ColorCode, f => workspace.Name(f));
        void Apply(int code)
        {
            workspace.EditForce(force.Id, f => f with { ColorCode = code });
            selected = code;
            if (IsRgb(code) && group.GetPressedButton() is { } pressed) pressed.ButtonPressed = false;
            current.Text = $"当前 {Label(code)}";
            preview.ShowColor(code, ForceColorEditor.Resolve(_cityMap, code));
        }
        void EditColor()
        {
            var dialog = new ConfirmationDialog { Title = "自定义势力颜色", OkButtonText = "应用自定义色",
                CancelButtonText = "取消", Exclusive = true };
            var picker = new ForceColorEditor { Geography = _cityMap, Current = selected, Used = used.Select(g => g.Key) };
            dialog.AddChild(picker);
            dialog.GetOkButton().Name = "ApplyCustomForceColor";
            dialog.Confirmed += () => { Apply(picker.Code); dialog.QueueFree(); };
            dialog.Canceled += () => dialog.QueueFree();
            ContentEditorControls.AttachDialog(preview, dialog);
            dialog.PopupCenteredClamped(new(560, 580), 0.9f);
        }
        preview.Pressed += EditColor;
        ContentEditorControls.ActionButton(actions, "自定义", EditColor);
        var highlight = new StyleBoxFlat { BgColor = ContentEditorStyle.Accent };
        highlight.SetCornerRadiusAll(5);
        foreach (int code in Enumerable.Range(0, 51))
        {
            string key = $"color-{code}";
            bool neutral = key == (_cityMap?.NeutralColor ?? "color-50");
            if (code != force.ColorCode && (neutral || _cityMap is not null && !_cityMap.Colors.ContainsKey(key))) continue;
            var swatch = new Button { Name = $"ForceColor{code}", ToggleMode = true, ButtonGroup = group,
                ButtonPressed = force.ColorCode == code, CustomMinimumSize = new(36, 32),
                TooltipText = $"颜色 {code}" + (used.Contains(code) ? " · " + string.Join("、", used[code]) : "") };
            if (_cityMap is { } map && map.Colors.TryGetValue(key, out var color))
            {
                swatch.AddThemeStyleboxOverride("pressed", highlight);
                swatch.AddThemeStyleboxOverride("hover_pressed", highlight);
                var sample = new ColorRect { Color = new Color(color.Rgb), MouseFilter = MouseFilterEnum.Ignore };
                swatch.AddChild(sample);
                sample.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, margin: 5);
            }
            else swatch.Text = code.ToString();
            swatch.Pressed += () => Apply(code);
            palette.AddChild(swatch);
        }
    }

    private void BuildFormationGrants(Node body, ForceInitialState force)
    {
        var workspace = _workspace!;
        var section = ContentEditorControls.Section(body, workspace.Name(force));
        section.AddChild(new Label { Text = "通用阵形无需授权。选择“始终授权”可供普通势力使用，所需兵法仍须满足。“仅异民族”在玩家控制时不生效。",
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        var choices = workspace.FormationGrantChoices.ToArray();
        if (choices.Length == 0) ContentEditorControls.Caption(section, "当前剧本没有可授权的阵形或船型。");
        FormationGrantCondition?[] conditions = [null, FormationGrantCondition.Always, FormationGrantCondition.Barbarian];
        foreach (var group in choices.GroupBy(t => t.Rule.TravelMode))
        {
            var grid = Grid(section, group.Key == TravelMode.Water ? "船型" : "陆上阵形");
            foreach (var (rule, catalog) in group)
            {
                var current = force.FormationGrants.SingleOrDefault(g => g.FormationId == rule.Id)?.Condition;
                string name = catalog.Name;
                if (rule.RequiredTacticId is int required)
                    name += $"（需要{workspace.Definitions.Information.Tactics.Single(t => t.Id == required).Name}）";
                ContentEditorControls.Choices(grid, name, ["不授权", "始终授权", "仅异民族"], Array.IndexOf(conditions, current),
                    index => workspace.SetFormationGrant(force.Id, rule.Id, conditions[index]),
                    $"FormationGrant{rule.Id}", catalog.Description);
            }
        }
    }

    private void BuildForceRoster(MarginContainer body, ForceInitialState force)
    {
        var workspace = _workspace!;
        var doc = workspace.Document;
        var corps = doc.Information.Corps.Where(c => c.OwnerId == force.Id).OrderByDescending(c => c.IsRoot).ThenBy(c => c.Id).ToArray();
        int? rootId = corps.FirstOrDefault(c => c.IsRoot)?.Id;
        var places = doc.Settlements.Where(s => s.OwnerId == force.Id).OrderBy(s => s.Kind != SettlementKind.City).ThenBy(s => s.Id).ToArray();
        var people = doc.Officers.Where(o => o.OwnerId == force.Id && o.Status != OfficerStatus.Dead)
            .OrderBy(o => o.Status).ThenBy(o => o.Id).ToArray();
        var placed = people.Where(o => o.Status <= OfficerStatus.Serving && o.UnitId is null && o.SettlementId.HasValue)
            .ToLookup(o => o.SettlementId!.Value);
        var section = ContentEditorControls.Section(body, $"{workspace.Name(force)} · {places.Length} 处据点 · {people.Length} 名武将");
        var tree = new Tree { Name = "ForceRoster", HideRoot = true, Columns = 3, ColumnTitlesVisible = true,
            SelectMode = Tree.SelectModeEnum.Row, SizeFlagsVertical = SizeFlags.ExpandFill };
        section.AddChild(tree);
        EditorListNavigation.Bind(tree, tree.HasFocus);
        tree.SetColumnTitle(0, "军团 / 据点 / 武将");
        tree.SetColumnTitle(1, "兵力");
        tree.SetColumnTitle(2, "驻将");
        tree.SetColumnExpandRatio(0, 3);
        tree.SetColumnTitleAlignment(0, HorizontalAlignment.Left);
        var root = tree.CreateItem();
        var destinations = new Dictionary<TreeItem, (string Page, int Id)>();
        var shown = new HashSet<int>();
        void AddOfficer(TreeItem parent, ScenarioOfficerState officer)
        {
            var item = tree.CreateItem(parent);
            item.SetText(0, $"{workspace.OfficerName(officer.Id)}　{OfficerStatusNames[(int)officer.Status]}" + (officer.IsDormant ? "（休眠）" : ""));
            destinations[item] = ("武将安置", officer.Id);
        }
        void AddGroup(string label, ScenarioSettlement[] members)
        {
            var group = tree.CreateItem(root);
            group.SetText(0, label);
            group.SetTextAlignment(1, HorizontalAlignment.Center);
            group.SetTextAlignment(2, HorizontalAlignment.Center);
            group.SetText(1, members.Sum(s => (long)s.Soldiers).ToString("N0"));
            group.SetText(2, members.Sum(s => placed[s.Id].Count()).ToString());
            foreach (var place in members)
            {
                var item = tree.CreateItem(group);
                item.SetText(0, workspace.Name(place) + (place.IsDormant ? "（休眠）" : ""));
                item.SetTextAlignment(1, HorizontalAlignment.Center);
                item.SetTextAlignment(2, HorizontalAlignment.Center);
                item.SetText(1, place.Soldiers.ToString("N0"));
                item.SetText(2, placed[place.Id].Count().ToString());
                destinations[item] = (place.Kind == SettlementKind.City && !place.IsDormant ? "开局地图" : "据点", place.Id);
                foreach (var officer in placed[place.Id]) { AddOfficer(item, officer); shown.Add(officer.Id); }
                item.Collapsed = true;
            }
        }
        foreach (var c in corps)
            AddGroup(c.IsRoot ? $"直属军团 [{c.Id}]" : $"军团 [{c.Id}]", places.Where(s => (s.CorpsId ?? rootId) == c.Id).ToArray());
        var unassigned = places.Where(s => !corps.Any(c => c.Id == (s.CorpsId ?? rootId))).ToArray();
        if (unassigned.Length > 0) AddGroup("待分配军团", unassigned);
        var other = people.Where(o => !shown.Contains(o.Id)).ToArray();
        if (other.Length > 0)
        {
            var group = tree.CreateItem(root);
            group.SetText(0, $"其他所属武将（{other.Length}）");
            foreach (var officer in other) AddOfficer(group, officer);
            group.Collapsed = true;
        }
        tree.ItemSelected += () =>
        {
            if (!destinations.TryGetValue(tree.GetSelected(), out var destination)) return;
            Callable.From(() =>
            {
                if (!IsInstanceValid(tree) || !tree.IsInsideTree()) return;
                if (destination.Page == "开局地图") _selectedCity = destination.Id;
                if (destination.Page == "武将安置") _officerTab = 0;
                BuildPages(_pages.GetNode<Control>(destination.Page).GetIndex(), destination.Id);
            }).CallDeferred();
        };
    }
}
