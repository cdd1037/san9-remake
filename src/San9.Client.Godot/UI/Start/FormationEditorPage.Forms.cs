using System.Collections.Immutable;
using System.Text.Json;
using Godot;
using San9.Application.Authoring;
using San9.Core.Domain;

namespace San9.Client.Godot;

public partial class FormationEditorPage
{
    private static GridContainer Section(Node parent, string title, string tooltip = "") =>
        ContentEditorControls.ProfileGrid(parent, title, tooltip: tooltip);

    private void Number(Node parent, string title, double value, double min, double max, Action<double> changed, string name = "")
    {
        ContentEditorControls.Caption(parent, title);
        ContentEditorControls.NumericInput(parent, value, min, max, Guard(changed), name);
    }

    private Button Toggle(Node parent, string title, bool value, Action<bool> changed, string tooltip = "") =>
        ContentEditorControls.Toggle(parent, title, value, Guard(changed), tooltip: tooltip);

    private void BuildBasics(FormationRule f, VBoxContainer page)
    {
        int id = f.Id;
        var catalog = Workspace.GetFormationCatalog(id);
        var description = ContentEditorControls.TextArea(page, "描述", catalog.Description, Guard<string>(v =>
        {
            Workspace.SetFormationCatalog(Workspace.GetFormationCatalog(id) with { Description = v });
            RefreshList(); UpdateHeading();
        }));
        description.CustomMinimumSize = new(0, 68);
        var appearances = Workspace.FormationAppearances;
        var grid = Section(page, "行军与编制", "距离与占地以细单位计，5单位为1地图格；普通陆地每格基础消耗50移动力。");
        Number(grid, "每日移动力", f.MovementBudget, 1, int.MaxValue, v => Edit(id, p => p with { MovementBudget = (int)v }), "FormationMovement");
        Number(grid, "出征费用", f.DeploymentCost, 0, int.MaxValue, v => Edit(id, p => p with { DeploymentCost = (int)v }), "FormationCost");
        Number(grid, "兵力上限", f.SoldierCapacity, 1, uint.MaxValue, v => Edit(id, p => p with { SoldierCapacity = (uint)v }), "FormationSoldiers");
        Capacity(grid, f);
        Number(grid, "基础占地宽", f.Footprint.Width, 1, int.MaxValue, v => Edit(id, p => p with { Footprint = p.Footprint with { Width = (int)v } }));
        Number(grid, "基础占地高", f.Footprint.Height, 1, int.MaxValue, v => Edit(id, p => p with { Footprint = p.Footprint with { Height = (int)v } }));
        grid.AddChild(new Label { Text = "行军方式" });
        var travel = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill }; travel.AddItem("陆上"); travel.AddItem("水上"); travel.Select((int)f.TravelMode);
        var choose = Guard<long>(v => Edit(id, p => p with { TravelMode = (TravelMode)v }, rebuild: true)); travel.ItemSelected += v => choose(v); grid.AddChild(travel);
        TechnologyField(grid, "出征所需技术", FormationTacticRole.Deployment, f.RequiredTacticId,
            value => Edit(id, p => p with { RequiredTacticId = value }, rebuild: true), "FormationRequiredTactic",
            "出征队员、所属势力或队员持有的宝物须提供此技术。选“无”只取消技术要求，不改变通用或势力授权。");
        var flags = new HBoxContainer(); flags.AddThemeConstantOverride("separation", 12); page.AddChild(flags);
        if (appearances.Count > 0)
            ContentEditorControls.Choices(flags, "部队外观", appearances.Select(a => a.Name).ToArray(),
                appearances.ToList().FindIndex(a => a.MapAppearanceId == catalog.MapAppearanceId),
                Guard<int>(index => Workspace.SetFormationCatalog(Workspace.GetFormationCatalog(id) with { MapAppearanceId = appearances[index].MapAppearanceId })))
                .FitToLongestItem = false;
        Toggle(flags, "通用阵形", f.IsCommon, v => Edit(id, p => p with { IsCommon = v }));
        Toggle(flags, "提供视野", f.Vision is not null, v => Edit(id, p => p with { Vision = v ? p.Vision ?? new(15, 180) : null }, true));
        if (f.Vision is { } vision)
        {
            var view = Section(page, "视野");
            Number(view, "视野半径", vision.Radius, 0, int.MaxValue, v => Edit(id, p => p with { Vision = p.Vision! with { Radius = (int)v } }));
            Number(view, "视野角度", vision.ArcDegrees, 0, 360, v => Edit(id, p => p with { Vision = p.Vision! with { ArcDegrees = (int)v } }));
        }
        ContentEditorControls.AlignCaptions(page, [.. flags.GetChildren().OfType<Label>()]);
    }

    private void BuildCombat(FormationRule f, VBoxContainer page)
    {
        int id = f.Id;
        Toggle(page, "启用战斗系数", f.Combat is not null, v => Edit(id, p => p with
        {
            Combat = v ? p.Combat ?? new(10, 10, 10, 10, 50) : null,
            Attack = v ? p.Attack : null
        }, rebuild: true, message: !v && f.Attack is not null ? "已同时关闭普通攻击。" : null),
            tooltip: "关闭战斗系数也会关闭普通攻击。");
        if (f.Combat is { } combat)
        {
            var grid = Section(page, "攻防系数");
            Number(grid, "对部队攻击", combat.AgainstUnits, 0, int.MaxValue, v => Edit(id, p => p with { Combat = p.Combat! with { AgainstUnits = (int)v } }), "FormationAttack");
            Number(grid, "对守兵攻击", combat.AgainstGarrison, 0, int.MaxValue, v => Edit(id, p => p with { Combat = p.Combat! with { AgainstGarrison = (int)v } }));
            Number(grid, "对城墙攻击", combat.AgainstWalls, 0, int.MaxValue, v => Edit(id, p => p with { Combat = p.Combat! with { AgainstWalls = (int)v } }));
            Number(grid, "防御系数", combat.Defense, 0, int.MaxValue, v => Edit(id, p => p with { Combat = p.Combat! with { Defense = (int)v } }), "FormationDefense");
            Number(grid, "伤兵比例 %", combat.WoundedPercent, 0, 100, v => Edit(id, p => p with { Combat = p.Combat! with { WoundedPercent = (int)v } }));
        }
        Toggle(page, "启用普通攻击", f.Attack is not null, v => Edit(id, p => p with
        { Attack = v ? p.Attack ?? new(10, false) : null }, true), tooltip: "普通攻击需要战斗系数。").Disabled = f.Combat is null;
        if (f.Attack is { } attack)
        {
            var grid = Section(page, "普通攻击");
            Number(grid, "攻击距离", attack.Range, 1, int.MaxValue, v => Edit(id, p => p with { Attack = p.Attack! with { Range = (int)v } }));
            Number(grid, "每级高差加成", attack.ElevationBonusPerLevel, 0, int.MaxValue, v => Edit(id, p => p with { Attack = p.Attack! with { ElevationBonusPerLevel = (int)v } }));
            Number(grid, "高差加成上限", attack.MaximumElevationBonus, 0, int.MaxValue, v => Edit(id, p => p with { Attack = p.Attack! with { MaximumElevationBonus = (int)v } }));
            var checks = ContentEditorControls.ButtonGroup(page);
            Toggle(checks, "可以削减城墙耐久", attack.DamagesWalls, v => Edit(id, p => p with { Attack = p.Attack! with { DamagesWalls = v } }));
            Toggle(checks, "攻击要求水域接触", attack.RequiresWaterContact, v => Edit(id, p => p with { Attack = p.Attack! with { RequiresWaterContact = v } }));
            Toggle(checks, "远距攻城", attack.RangedSiege, v => Edit(id, p => p with { Attack = p.Attack! with { RangedSiege = v } }));
        }
    }

    private void BuildTactics(FormationRule f, VBoxContainer page)
    {
        int id = f.Id;
        Toggle(page, "启用兵法发动配置", f.Tactics is not null, v => Edit(id, p => p with
        { Tactics = v ? p.Tactics ?? new(15, 2, [], []) : null }, true));
        if (f.Tactics is { } tactics)
        {
            var grid = Section(page, "兵法机会与联动");
            Number(grid, "个人发动机会 %", tactics.OpportunityChance, 0, 100, v => Edit(id, p => p with { Tactics = p.Tactics! with { OpportunityChance = (int)v } }));
            Number(grid, "联动倍率", tactics.LinkMultiplier, 1, int.MaxValue, v => Edit(id, p => p with { Tactics = p.Tactics! with { LinkMultiplier = (int)v } }));
            Toggle(page, "启用自动兵法阶段", tactics.AutomaticOpportunityChance is not null, v => Edit(id, p => p with
            {
                Tactics = p.Tactics! with
                {
                    AutomaticOpportunityChance = v ? 10 : null,
                    AutomaticTactics = v ? p.Tactics.AutomaticTactics : []
                }
            }, rebuild: true), tooltip: "关闭自动阶段会移除阵形的自动兵法。");
            if (tactics.AutomaticOpportunityChance is int chance)
            {
                Number(grid, "自动兵法机会 %", chance, 0, 100, v => Edit(id, p => p with { Tactics = p.Tactics! with { AutomaticOpportunityChance = (int)v } }));
                var automatic = ContentEditorControls.ButtonGroup(page, "自动发动的兵法",
                    tooltip: "加入自动兵法也会将本阵形加入该兵法的适配阵形。");
                foreach (var (tacticId, name) in Workspace.AutomaticTacticChoices(id))
                    Toggle(automatic, name, tactics.AutomaticTactics.Contains(tacticId), enabled => Edit(id, p => p with
                    {
                        Tactics = p.Tactics! with { AutomaticTactics = enabled
                            ? p.Tactics.AutomaticTactics.Add(tacticId)
                            : p.Tactics.AutomaticTactics.Remove(tacticId) }
                    }, rebuild: true));
            }
            var favored = ContentEditorControls.ButtonGroup(page, "优势兵法类别");
            var categories = TacticCategoryLabels.Names;
            for (int category = 0; category < categories.Length; category++)
            {
                int selected = category;
                if (!tactics.FavoredCategories.Contains(selected) &&
                    !Workspace.Tactics.Any(t => t.Effect == TacticEffect.Martial && t.Category == selected)) continue;
                Toggle(favored, categories[selected], tactics.FavoredCategories.Contains(selected), enabled => Edit(id, p => p with
                { Tactics = p.Tactics! with { FavoredCategories = enabled
                    ? p.Tactics.FavoredCategories.Add(selected).Distinct().Order().ToImmutableArray()
                    : p.Tactics.FavoredCategories.Remove(selected) } }));
            }
        }
        var resistance = Section(page, "抗性与狙击");
        Number(resistance, "混乱抵抗 %", f.ConfusionResistanceChance, 0, 100, v => Edit(id, p => p with { ConfusionResistanceChance = (int)v }));
        Number(resistance, "狙击机会加成", f.SnipingChanceBonus, 0, 100, v => Edit(id, p => p with { SnipingChanceBonus = (int)v }));
        var flags = ContentEditorControls.ButtonGroup(page, "阵形特性");
        Toggle(flags, "忽略被动反制", f.BypassesPassiveCounters, v => Edit(id, p => p with { BypassesPassiveCounters = v }));
        Toggle(flags, "俘获效果翻倍", f.DoublesCapture, v => Edit(id, p => p with { DoublesCapture = v }));
        Toggle(flags, "阻止兵法救援", f.PreventsTacticRescue, v => Edit(id, p => p with { PreventsTacticRescue = v }));
        Toggle(flags, "近战阵亡按行位计算", f.MeleeDeathUsesRanks, v => Edit(id, p => p with { MeleeDeathUsesRanks = v }));
        Toggle(flags, "单挑机会翻倍", f.DoublesDuelChance, v => Edit(id, p => p with { DoublesDuelChance = v }));
        Toggle(flags, "每日获得战斗熟练度", f.GainsDailyCombatProficiency, v => Edit(id, p => p with { GainsDailyCombatProficiency = v }));
        Toggle(flags, "受到的敌方计略机会减半", f.HalvesHostileStrategyChance, v => Edit(id, p => p with { HalvesHostileStrategyChance = v }));
        Toggle(flags, "免疫扰乱", f.ImmuneToDisorder, v => Edit(id, p => p with { ImmuneToDisorder = v }));
    }

    private void TechnologyField(Node parent, string title, FormationTacticRole role, int? current,
        Action<int?> set, string name, string tooltip)
    {
        var options = Workspace.FormationTacticChoices(role).Select(t => ($"{t.Name} [{Workspace.Numbers.Tactic(t.Id)}]", (int?)t.Id))
            .Prepend(("无", (int?)null)).ToArray();
        SearchableReferenceField.Add(parent, title, options, current, Guard(set), name, tooltip,
            current is int id ? $"未列入目录 [{id}]" : "无", displayNumber: Workspace.Numbers.Tactic);
    }

    private void BuildLinks(FormationRule formation, VBoxContainer page)
    {
        int id = formation.Id;
        if (formation.RequiredTacticId is int techId && Workspace.HasEditableTechnology(id))
        {
            var tools = ContentEditorControls.ButtonGroup(page, "出征所需技术");
            string name = Workspace.GetTacticCatalog(techId).Name;
            Button(tools, $"{name}  #{Workspace.Numbers.Tactic(techId)}", () => Navigate(new("兵法", techId, name)), "OpenRequiredTactic");
            AddTeachingTools(tools, techId);
        }
        else Note(formation.RequiredTacticId is int missing ? $"出征所需技术 #{missing} 未列入目录。" : "此阵形出征无需技术。");
        var learning = Section(page, "战斗学习");
        TechnologyField(learning, "自动发动后", FormationTacticRole.AutomaticLearning, formation.AutomaticTacticLearningId,
            value => Edit(id, f => f with { AutomaticTacticLearningId = value }), "AutomaticLearning",
            "发动不可预选的自动武力兵法时，关联到此兵法的学习判定。");
        TechnologyField(learning, "攻占据点后", FormationTacticRole.CaptureLearning, formation.CaptureTacticLearningId,
            value => Edit(id, f => f with { CaptureTacticLearningId = value }), "CaptureLearning",
            "攻占据点后尝试学习的兵法。学习条件与出征所需技术分别设置。");
        Note("学习目标不会改变出征条件。请在“基础”页选择出征技术，在“兵法与特性”页配置自动发动。");
        var compatible = Workspace.FormationCompatibilityNames(id);
        var compatibility = ContentEditorControls.Section(page, $"适配兵法（{compatible.Length}）");
        compatibility.AddChild(new Label { Text = compatible.Length == 0 ? "无" : string.Join('、', compatible),
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        if (!Workspace.CanPrioritizeShip(id)) return;
        var priority = Workspace.NavalPriority;
        var options = priority.Remove(id);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        page.AddChild(row);
        string Ship(int ship) => Workspace.FormationNames.GetValueOrDefault(ship, $"船型 {ship}");
        ContentEditorControls.Choices(row, "电脑选船顺序",
            ["不加入", .. options.Select((ship, i) => $"第 {i + 1} 位 · {Ship(ship)} 之前"), $"第 {options.Length + 1} 位 · 末尾"],
            priority.IndexOf(id) + 1, Guard<int>(index =>
            {
                Workspace.SetNavalPriority(id, index == 0 ? null : index - 1);
                RefreshList(); ShowCurrent();
            }), "NavalPriority", "电脑优先选船时按此顺序检查符合条件的船型，仍要满足技术、资金和容量限制。")
            .FitToLongestItem = false;
        Note($"当前顺序　{(priority.IsEmpty ? "无" : string.Join(" → ", priority.Select(Ship)))}");
        if (Workspace.Definitions.Military?.CompanionCombat is null) return;
        var training = ContentEditorControls.ButtonGroup(page, "优化伴侣 · 水军训练");
        var ids = Workspace.NavalTraining(id);
        foreach (var (tech, label) in Workspace.FormationTacticChoices(FormationTacticRole.NavalTraining))
            Toggle(training, label, ids.Contains(tech), enabled =>
            {
                Workspace.SetNavalTraining(id, tech, enabled);
                RefreshList(); UpdateHeading();
            }, $"技术 ID {tech}");
        Note("启用水军训练限制时，主发动者具备任一勾选技术即可通过训练检查。清空表示该船不检查。");

        void Note(string text) => page.AddChild(new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Modulate = ContentEditorStyle.Muted });
    }

    private void Capacity(Node parent, FormationRule formation)
    {
        if (!FormationLayout.CanArrange(formation))
        {
            ContentEditorControls.Caption(parent, "武将上限");
            parent.AddChild(new Label { Text = formation.OfficerCapacity.ToString() });
            return;
        }
        int limit = FormationLayout.Columns(formation) * 3;
        var choices = Enumerable.Range(1, limit).Select(i => $"{i} 人").ToArray();
        ContentEditorControls.Choices(parent, "武将上限", choices, formation.OfficerCapacity <= limit ? formation.OfficerCapacity - 1 : -1,
            Guard<int>(i =>
            {
                if (!CanEditPositions()) { ShowCapacity(); return; }
                Edit(formation.Id, rule => FormationLayout.Resize(rule, i + 1), rebuild: true);
            }), "FormationCapacity", "减少时从末尾移除阵位，增加时优先填入中排。出征时陆阵和船型都必须容纳所选成员。");

        void ShowCapacity()
        {
            if (parent.GetNodeOrNull<OptionButton>("FormationCapacity") is { } options)
                options.Select(formation.OfficerCapacity <= limit ? formation.OfficerCapacity - 1 : -1);
        }
    }

    private bool CanEditPositions()
    {
        if (!_rawDirty) return true;
        Status("请先应用或放弃完整数据中的输入，再调整阵位。", true);
        return false;
    }

    private void BuildPositions(FormationRule f, VBoxContainer page)
    {
        int id = f.Id;
        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 10);
        page.AddChild(actions);
        Capacity(actions, f);
        if (FormationLayout.CanArrange(f))
        {
            void Flip(bool horizontal)
            {
                if (CanEditPositions()) Edit(id, rule => FormationLayout.Flip(rule, horizontal));
            }
            Button(actions, "左右翻转", () => Flip(true), "MirrorFormation");
            Button(actions, "前后翻转", () => Flip(false), "ReverseFormation");
        }
        page.AddChild(new Label { Text = "拖动编号调整位置，放到已有阵位可交换。减少人数会从末尾移除阵位。", Modulate = ContentEditorStyle.Muted,
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        _positionEditor = new FormationEditorPreview
        {
            Name = "FormationPositionEditor", Editable = true, Rule = f,
            CustomMinimumSize = new(0, 220), SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill,
            PositionMoved = (index, destination) =>
            {
                if (CanEditPositions()) Edit(id, p => FormationLayout.Move(p, index, destination));
            }
        };
        page.AddChild(_positionEditor);
    }

    private void BuildJson(FormationRule f, VBoxContainer page)
    {
        var tools = new HBoxContainer();
        page.AddChild(tools);
        tools.AddChild(new Label { Text = "完整数据（JSON）", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _json = EditorJsonField.Add(page, "FormationJson", JsonSerializer.Serialize(f, EditorJson));
        _json.CustomMinimumSize = new(0, 200);
        var field = _json; field.TooltipText = "保持阵形 ID 不变，武将上限须与阵位数一致。";
        field.TextChanged += () => { if (!_building) { _rawDirty = true; UpdateHeading(); } };
        var apply = Guard<bool>(_ => { if (CommitJson()) ShowCurrent(); });
        Button(tools, "放弃文本修改", () =>
        {
            if (!_rawDirty) return;
            _rawDirty = false;
            ShowCurrent();
            Status("已重新载入草稿中的阵形数据。");
        }, "DiscardFormationJson");
        CompanionPanelStyle.Primary(Button(tools, "应用数据", () => apply(true), "ApplyFormationJson"));
    }
}
