using Godot;
using San9.Core.Domain;

namespace San9.Client.Godot;

public partial class TacticEditorPage : SharedCatalogEditorPage
{
    private SharedCatalogActions _actions = null!;
    public override bool HasPendingChanges => _actions.Busy;
    public override bool CommitPending() => !_actions.Busy;
    protected override void BuildSidebarActions(VBoxContainer sidebar)
    {
        _actions = new()
        {
            Page = this, Subject = "兵法", Identity = "Tactic", Current = () => Current,
            CanDelete = Workspace.IsCreatedTactic, EntryName = id => Workspace.GetTacticCatalog(id).Name,
            Create = async (id, token) => (await Workspace.CreateTacticAsync(id, token)).Id,
            Delete = Workspace.DeleteTacticAsync, Select = SelectEntry,
            SuccessMessage = "已更新共享兵法草稿，尚未保存；新增兵法不会自动授予武将。"
        };
        sidebar.AddChild(_actions);
    }
    protected override void RefreshActions() => _actions.Refresh();
    protected override string Subject => "兵法";
    protected override IEnumerable<(int Id, string Name)> Entries => Workspace.Tactics.Select(t => (t.Id, Workspace.GetTacticCatalog(t.Id).Name));
    protected override Action<int, string> Rename => (id, value) => Workspace.SetTacticCatalog(Workspace.GetTacticCatalog(id) with { Name = value });
    protected override bool Changed(int id) => Workspace.IsTacticChanged(id);
    protected override void Restore(int id) =>
        ApplyMilitaryEdit(() => Workspace.RestoreTactic(id), CompleteRestore);
    protected override void RestoreSelected(int id) => Restore(id);

    private void Edit(int id, Func<TacticRule, TacticRule> change, bool rebuild = false, string? message = null)
    {
        var edited = change(Workspace.GetTactic(id));
        ApplyMilitaryEdit(() => Workspace.SetTactic(edited), () =>
        {
            if (rebuild) Rebuild();
            if (message is not null) Status(message);
        }, Rebuild);
    }
    protected override void BuildForm(int id)
    {
        var t = Workspace.GetTactic(id); var catalog = Workspace.GetTacticCatalog(id);
        TextField("描述", catalog.Description, v => Workspace.SetTacticCatalog(Workspace.GetTacticCatalog(id) with { Description = v }), true);
        var summary = new HFlowContainer();
        summary.AddThemeConstantOverride("h_separation", 12);
        Form.AddChild(summary);
        summary.AddChild(new Label { Text = "效果　" + EffectLabel(t.Effect), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        if (t.IsOfficerTactic) AddTeachingTools(summary, id);
        if (t.Effect == TacticEffect.FormationTechnology)
        {
            var learning = Section("技术学习");
            Choice(learning, "熟练类别", TacticCategoryLabels.Names, t.Category ?? 0, v => Edit(id, x => x with { Category = v }));
            Number(learning, "学习熟练度门槛", t.TrainingRequirement, 0, int.MaxValue, v => Edit(id, x => x with { TrainingRequirement = (int)v }));
            var required = Options("出征需要此技术");
            foreach (var formation in Workspace.Formations.Where(f => f.RequiredTacticId == id))
            {
                string label = Workspace.FormationNames[formation.Id];
                ContentEditorControls.ActionButton(required, $"{label}  #{Workspace.Numbers.OnPage("阵形", formation.Id)}", () => Navigate(new("阵形", formation.Id, label)),
                    "OpenFormation" + formation.Id);
            }
            if (required.GetChildCount() == 0) required.AddChild(new Label { Text = "当前没有阵形或船型要求此技术。" });
            Form.AddChild(new Label { Text = "请在“阵形 → 基础 → 出征所需技术”设置。适配记录和学习门槛不改变出征条件。",
                Modulate = ContentEditorStyle.Muted, AutowrapMode = TextServer.AutowrapMode.WordSmart });
            var advanced = new VBoxContainer { Visible = false };
            Toggle(Form, "显示适配记录", false, show => advanced.Visible = show);
            Form.AddChild(advanced);
            BuildCompatibility(advanced, t, "适配记录（不决定出征资格）");
            return;
        }
        var appearances = Workspace.TacticAppearances(t.Effect);
        Choice(Form, "战斗表现", new[] { "无" }.Concat(appearances.Select(a => a.Name)).ToArray(),
            appearances.ToList().FindIndex(a => a.BattleAppearanceId == catalog.BattleAppearanceId) + 1,
            index => Workspace.SetTacticCatalog(Workspace.GetTacticCatalog(id) with { BattleAppearanceId = index == 0 ? null : appearances[index - 1].BattleAppearanceId }));
        var basics = Section("基本参数");
        if (t.Effect != TacticEffect.FacilityAttack)
            Choice(basics, "熟练类别", TacticCategoryLabels.Names, t.Category ?? 0, v => Edit(id, x => x with { Category = v }));
        Number(basics, "威力／效果参数", t.Power, 0, t.MaximumPower, v => Edit(id, x => x with { Power = (int)v }));
        Number(basics, "最小发动间隔", t.MinimumInterval, 0, int.MaxValue, v => Edit(id, x => x with { MinimumInterval = (int)v }));
        Number(basics, "学习熟练度门槛", t.TrainingRequirement, 0, int.MaxValue, v => Edit(id, x => x with { TrainingRequirement = (int)v }));
        if (t.Effect is TacticEffect.Illusion or TacticEffect.Sorcery or TacticEffect.Heal)
            BuildEffectArea(basics, t);
        var flags = Options("使用资格");
        if (t.SupportsPreselection)
            Toggle(flags, "允许武将预选", t.Selectable, v => Edit(id, x => x with { Selectable = v }, rebuild: true));
        Toggle(flags, "可作用于设施", t.AffectsFacilities, v => Edit(id, x => x with
        { AffectsFacilities = v, TargetTerrain = v ? TacticTargetTerrain.Any : x.TargetTerrain }, rebuild: true,
            message: v && t.TargetTerrain != TacticTargetTerrain.Any ? "已同时取消部队目标地形限制。" : null),
            tooltip: t.Effect == TacticEffect.Martial ? "开启后会取消部队目标地形限制。" : "");
        if (t.Effect == TacticEffect.Martial)
        {
            Choice(flags, "部队目标地形", ["不限", "仅陆地", "仅水域"], (int)t.TargetTerrain,
                v => Edit(id, x => x with { TargetTerrain = (TacticTargetTerrain)v, AffectsFacilities = v == 0 && x.AffectsFacilities },
                    rebuild: true, message: v != 0 && t.AffectsFacilities ? "已同时取消「可作用于设施」。" : null));
            Toggle(flags, "可解救俘虏", t.CanRescuePrisoners, v => Edit(id, x => x with { CanRescuePrisoners = v }));
            Toggle(flags, "限制近距发动", t.ContactRange is not null, v => Edit(id, x => x with { ContactRange = v ? 5 : null }, rebuild: true));
            if (t.ContactRange is int range) Number(basics, "近距范围", range, 1, int.MaxValue, v => Edit(id, x => x with { ContactRange = (int)v }));
            Choice(basics, "狙击熟练类别", new[] { "不进行狙击" }.Concat(TacticCategoryLabels.Names).ToArray(), (t.SnipingProficiencyCategory ?? -1) + 1,
                v => Edit(id, x => x with { SnipingProficiencyCategory = v == 0 ? null : v - 1 }));
        }
        if (t.FacilityAttack is { } attack)
        {
            Number(basics, "设施射程加成", attack.RangeBonus, 0, int.MaxValue, v => Edit(id, x => x with { FacilityAttack = x.FacilityAttack! with { RangeBonus = (int)v } }));
            Toggle(flags, "使用落石威力", attack.UsesRockfallPower, v => Edit(id, x => x with { FacilityAttack = x.FacilityAttack! with { UsesRockfallPower = v } }));
        }
        BuildCompatibility(Form, t, "适配阵形与船型");
    }

    private void BuildCompatibility(Node parent, TacticRule t, string title)
    {
        int id = t.Id;
        var catalog = Workspace.GetTacticCatalog(id);
        var compatible = ContentEditorControls.ButtonGroup(parent, title);
        foreach (var formation in Workspace.Formations)
        {
            int f = formation.Id;
            string name = Workspace.GetFormationCatalog(f).Name;
            Toggle(compatible, name, t.CompatibleFormations.Contains(f), v =>
            {
                bool automatic = Workspace.GetFormation(f).Tactics?.AutomaticTactics.Contains(id) == true;
                Edit(id, x => x with
                { CompatibleFormations = v ? x.CompatibleFormations.Add(f).Sort() : x.CompatibleFormations.Remove(f) },
                    rebuild: automatic, message: !v && automatic ? $"已同时从「{name}」移除自动兵法「{catalog.Name}」。" : null);
            }, tooltip: formation.Tactics?.AutomaticTactics.Contains(id) == true ? "本阵形会自动发动此兵法，取消适配也会解除自动发动。" : "");
        }
    }
    private void BuildEffectArea(GridContainer basics, TacticRule tactic)
    {
        var area = tactic.EffectArea;
        bool healing = tactic.Effect == TacticEffect.Heal;
        bool cells = area.Mode == TacticAreaMode.SourceCellDistance;
        Choice(basics, "范围判定",
            [healing ? "发动方占地间距" : "主目标占地间距", healing ? "发动方地图格直线距离" : "发动方占地外扩"],
            area.Mode == TacticAreaMode.FootprintDistance ? 0 : 1, index =>
            {
                var mode = index == 0 ? TacticAreaMode.FootprintDistance :
                    healing ? TacticAreaMode.SourceCellDistance : TacticAreaMode.ExpandedSourceFootprint;
                Edit(tactic.Id, x =>
                {
                    int radius = x.EffectArea.Radius;
                    if (mode == TacticAreaMode.SourceCellDistance) radius /= MapCoordinates.UnitsPerCell;
                    else if (x.EffectArea.Mode == TacticAreaMode.SourceCellDistance)
                        radius = (int)Math.Min(int.MaxValue, (long)radius * MapCoordinates.UnitsPerCell);
                    return x with { EffectArea = new(mode, radius) };
                }, rebuild: true);
            });
        Number(basics, cells ? "作用半径（地图格）" :
                area.Mode == TacticAreaMode.ExpandedSourceFootprint ? "每边外扩（细坐标）" : "占地间距（细坐标）",
            area.Radius, 0, int.MaxValue - area.FacilityOpportunityBonus,
            v => Edit(tactic.Id, x => x with { EffectArea = x.EffectArea with { Radius = (int)v } }, rebuild: cells));
        if (cells)
            Number(basics, "设施发动搜索加成（地图格）", area.FacilityOpportunityBonus, 0, int.MaxValue - area.Radius,
                v => Edit(tactic.Id, x => x with { EffectArea = x.EffectArea with { FacilityOpportunityBonus = (int)v } }, rebuild: true));
    }

    private static string EffectLabel(TacticEffect effect) => effect switch
    {
        TacticEffect.Martial => "武力", TacticEffect.FormationTechnology => "阵形技术", TacticEffect.Construction => "造营", TacticEffect.StoneFormation => "石兵",
        TacticEffect.CounterConfusion => "教谕", TacticEffect.CounterTrap => "破陷", TacticEffect.Confusion => "混乱", TacticEffect.TrapSelection => "陷阱选择",
        TacticEffect.Trap => "具体陷阱", TacticEffect.Defection => "攻心", TacticEffect.Illusion => "幻术", TacticEffect.Taunt => "辱骂",
        TacticEffect.Inspire => "鼓舞", TacticEffect.Heal => "治疗", TacticEffect.Sorcery => "妖术", TacticEffect.FacilityAttack => "设施攻击", _ => throw new ArgumentOutOfRangeException(nameof(effect))
    };
}
