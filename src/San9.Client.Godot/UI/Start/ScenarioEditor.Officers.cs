using Godot;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Client.Godot;

public partial class ScenarioEditor
{
    private static readonly string[] OfficerStatusNames = ["君主", "太守", "军师", "一般", "俘虏", "在野", "未发现", "未登场", "死亡", "特殊"];
    private int _officerTab;

    private void BuildOfficerPage(int? selectedId)
    {
        var side = BuildListPage("武将安置", OfficerChoices, BuildOfficer, selectedId, scrollForm: false);
        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 8);
        side.AddChild(actions);
        var deploy = ContentEditorControls.ActionButton(actions, "批量安置", () => DeploymentDialog(false), "AddSharedOfficer");
        var withdraw = ContentEditorControls.ActionButton(actions, "撤回安置", () => DeploymentDialog(true));
        deploy.SizeFlagsHorizontal = withdraw.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        ContentEditorControls.ActionButton(side, "批量修改能力与兵法", () =>
            EditorBatchDialog.Show(this, "批量修改本剧本武将", _workspace!.OfficerBatchFields(),
                _selection.TryGetValue("武将安置", out int id) ? id : null, BatchApplied), "BatchScenarioOfficers").SizeFlagsHorizontal = SizeFlags.Fill;
    }

    private void BatchApplied(int count)
    {
        BuildPages(_pages.CurrentTab);
        Status($"已修改 {count} 项，仅影响当前剧本，尚未保存。");
    }

    private void BuildOfficer(VBoxContainer host, int id)
    {
        var tabs = new TabContainer { Name = "OfficerTabs", SizeFlagsVertical = SizeFlags.ExpandFill };
        host.AddChild(tabs);
        BuildPlacement(FormTab(tabs, "身份与安置"), id);
        var workspace = _workspace!;
        var profile = workspace.OfficerProfile(id);
        var details = FormTab(tabs, "能力与登场");
        var settings = ContentEditorControls.Section(details, profile.Name);
        settings.AddChild(new Label { Text = "修改只对本剧本生效。恢复默认后将继续跟随人物资料。",
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        var summary = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        settings.AddChild(summary);
        void RefreshOverrides()
        {
            var changes = workspace.Document.Officers.Single(o => o.Id == id).Overrides;
            var fields = new List<string>();
            if (changes.Leadership is not null) fields.Add("统率");
            if (changes.War is not null) fields.Add("武力");
            if (changes.Intelligence is not null) fields.Add("智力");
            if (changes.Politics is not null) fields.Add("政治");
            if (changes.AppearanceYear is not null) fields.Add("登场年");
            if (changes.LearnedTactics is not null) fields.Add("已学兵法");
            summary.Text = fields.Count == 0 ? "能力、登场年和已学兵法均使用默认值" : "本剧本单独设置了" + string.Join("、", fields);
        }
        RefreshOverrides();
        var abilities = new OfficerAbilities(profile.War, profile.Intelligence, profile.Politics, profile.Leadership);
        OfficerEditorFields.Abilities(settings, abilities, change =>
        {
            abilities = change(abilities);
            workspace.SetOfficerAbilities(id, abilities);
            RefreshOverrides();
        }, 0);
        ContentEditorControls.ActionButton(settings, "恢复默认能力", () => RunChange(() => workspace.SetOfficerAbilities(id, null), id));
        var years = Grid(settings, "登场");
        ContentEditorControls.Caption(years, "登场年");
        ContentEditorControls.YearInput(years, profile.AppearanceYear,
            value => { workspace.SetOfficerAppearanceYear(id, value); RefreshOverrides(); }, "AppearanceYear");
        ContentEditorControls.ActionButton(settings, "恢复默认登场年", () => RunChange(() => workspace.SetOfficerAppearanceYear(id, null), id));
        settings.AddChild(new Label { Text = "登场年用于未登场武将的年度登场判定。开局身份请在「身份与安置」中设置。",
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        var tactics = FormTab(tabs, "已学兵法");
        BuildTacticChecklist(tactics, profile.Name, "仅修改本剧本中该武将已学的兵法，不包括势力和宝物提供的兵法。",
            "LearnedTactic", profile.LearnedTactics, ids => { workspace.SetOfficerLearnedTactics(id, ids); RefreshOverrides(); });
        ContentEditorControls.ActionButton(tactics, "恢复默认已学兵法", () => RunChange(() => workspace.SetOfficerLearnedTactics(id, null), id));
        tabs.CurrentTab = _officerTab;
        tabs.TabChanged += tab => _officerTab = (int)tab;
    }

    private void BuildPlacement(VBoxContainer body, int id)
    {
        var workspace = _workspace!; var officer = workspace.Document.Officers.Single(o => o.Id == id);
        void Change(Func<ScenarioOfficerState, ScenarioOfficerState> update) => workspace.Update(workspace.Document with
        { Officers = workspace.Document.Officers.Select(o => o.Id == id ? update(o) : o).ToArray() });
        var grid = Grid(body, workspace.OfficerName(id));
        Reference(grid, "所属势力", officer.OwnerId, ForceChoices(), value =>
        {
            if (value == officer.OwnerId) return;
            if (value is int owner && officer.Status <= OfficerStatus.Serving && officer.UnitId is null)
                Callable.From(() => ReassignOfficer(id, owner)).CallDeferred();
            else RunChange(() => workspace.SetOfficerAffiliation(id, value), id);
        });
        Reference(grid, "所在据点", officer.SettlementId, workspace.OfficerResidences(id, officer.OwnerId).Select(s => (s.Id, workspace.Name(s))),
            value => RunChange(() => workspace.SetOfficerSettlement(id, value), id), allowNone: officer.Status > OfficerStatus.Serving);
        Reference(grid, "所在地域", officer.RegionId, RegionChoices(),
            value => RunChange(() => workspace.SetOfficerRegion(id, value), id));
        ContentEditorControls.Choices(grid, "身份", OfficerStatusNames, (int)officer.Status,
            index => RunChange(() => workspace.SetOfficerStatus(id, (OfficerStatus)index), id));
        ContentEditorControls.Caption(grid, "身份起始年");
        var year = new HBoxContainer();
        grid.AddChild(year);
        var specified = new CheckBox { Text = "指定", ButtonPressed = officer.StatusStartYear.HasValue };
        year.AddChild(specified);
        var start = ContentEditorControls.YearInput(year, officer.StatusStartYear ?? workspace.Document.Year,
            value => Change(o => o with { StatusStartYear = value }), "StatusStartYear");
        start.Editable = specified.ButtonPressed;
        specified.Toggled += enabled =>
        {
            start.Editable = enabled;
            Change(o => o with { StatusStartYear = enabled ? (int)start.Value : null });
        };
        Reference(grid, "官职", officer.OfficeId, workspace.Definitions.Information.Offices.Select(o => (o.Id, o.Name)), value => Change(o => o with { OfficeId = value }), displayNumber: n => workspace.Numbers.OnPage("官职", n));
        Number(grid, "伤病", officer.Injury, 0, 14, value => Change(o => o with { Injury = (int)value }));
        ContentEditorControls.Toggle(body, "休眠武将", officer.IsDormant, value => RunChange(() => workspace.SetOfficerDormancy(id, value), id));
        ContentEditorControls.Toggle(body, "本旬已行动", officer.Acted, value => Change(o => o with { Acted = value }));
        ContentEditorControls.Toggle(body, "军团长", officer.IsCommander, value => Change(o => o with { IsCommander = value }));
        if (officer.OwnerId is int owner)
        {
            Number(grid, "对所属势力忠诚", officer.ForceLoyalties.GetValueOrDefault(owner, workspace.Definitions.DefaultLoyalty), 0, 255, value => Change(o => o with
            { ForceLoyalties = (int)value == workspace.Definitions.DefaultLoyalty ? o.ForceLoyalties.Remove(owner) : o.ForceLoyalties.SetItem(owner, (int)value) }));
        }
        if (officer.UnitId is int unit) ContentEditorControls.Caption(body, $"当前属于部队 [{unit}]，部队引用可在完整初始状态页编辑。");
    }
}
