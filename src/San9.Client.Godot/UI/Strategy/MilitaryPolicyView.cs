using Godot;
using San9.Application.Presentation;
using San9.Content.Text;
using San9.Content.Interface;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Client.Godot;

/// <summary>Edits local military intentions; command submission is a separate use case.</summary>
public partial class MilitaryPolicyView : FixedPage
{
    protected override Color PageBackground => new(0, 0, 0, .35f);
    public MilitaryTargets Selection { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public Func<CommandRejection> Submit { get; init; } = null!;
    public Action? SaveDefaults { get; init; }
    public Action Closed { get; init; } = null!;
    private readonly GameTextPresenter _text = new();
    private bool IsConstruction => Selection is SpecialDeploymentTargets { IsConstruction: true };
    private bool IsSpecial => Selection is SpecialDeploymentTargets or UnitCommandTargets { Purpose: not UnitPurpose.Combat };
    private bool ExtraRow => IsConstruction || Selection.CanStationOfficers;
    private Vector2 Origin => new(304, IsSpecial ? ExtraRow ? 304 : 320 : 224);
    private CommandWindow _window = null!;
    private StyleBoxTexture _field = null!;
    private Control? _child;
    private Label _delay = null!;
    private CommandArrivalField _arrival = null!;
    private GameMessageBar _message = null!;
    private string _policyHint = "";
    private float _facilityWidth;

    public override void _Ready()
    {
        Size = new(1024, 768); MouseFilter = MouseFilterEnum.Stop;
        _field = new StyleBoxTexture { Texture = Textures.Get("deployment-field", this),
            TextureMarginLeft = 16, TextureMarginRight = 16, TextureMarginTop = 8, TextureMarginBottom = 8,
            AxisStretchHorizontal = StyleBoxTexture.AxisStretchMode.Tile, AxisStretchVertical = StyleBoxTexture.AxisStretchMode.Tile };
        if (IsSpecial) BuildSpecial();
        else BuildCombat();
        _policyHint = _message.Text;
        if (SaveDefaults is { } save) AddSaveDefaults(save);
    }

    private void AddSaveDefaults(Action save)
    {
        const string hint = "保存本页全部方针";
        string previous = _policyHint;
        // Keep the plate below the label column, clear of the curved action frame.
        var button = new TextureButton
        {
            Position = new(0, _window.Size.Y + 8), Size = new(96, 26), FocusMode = FocusModeEnum.None,
            MouseDefaultCursorShape = CursorShape.PointingHand
        };
        var label = new Label
        {
            Text = "设为默认", Size = button.Size, MouseFilter = MouseFilterEnum.Ignore,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        _window.AddChild(button);
        button.AddChild(label);
        button.Draw += () => DrawDefaultsButton(button, label);
        void Highlight(bool hovered) => _text.Apply(label, new(16, new Color(hovered ? "ffe39a" : "ded9ca"),
            GameTextEffect.Outline, Colors.Black));
        Highlight(false);
        button.MouseEntered += () =>
        {
            Highlight(true);
            previous = _message.Text;
            _message.Text = hint;
        };
        button.MouseExited += () =>
        {
            Highlight(false);
            if (_message.Text == hint) _message.Text = previous;
        };
        button.Pressed += () =>
        {
            save();
            _message.Text = "已设为默认";
        };
    }

    private static void DrawDefaultsButton(TextureButton button, Label label)
    {
        bool pressed = button.GetDrawMode() is BaseButton.DrawMode.Pressed or BaseButton.DrawMode.HoverPressed;
        bool hovered = button.IsHovered();
        var bounds = new Rect2(Vector2.Zero, button.Size);
        var light = new Color(hovered ? "ebcc85" : "b49d70");
        var shade = new Color("59482f");
        button.DrawRect(bounds.GrowIndividual(0, -2, 0, -2), Colors.Black);
        button.DrawRect(bounds.GrowIndividual(-2, 0, -2, 0), Colors.Black);
        button.DrawRect(bounds.Grow(-1), pressed ? light : shade);
        button.DrawRect(bounds.Grow(-1).GrowIndividual(0, 0, -1, -1), pressed ? shade : light);
        button.DrawRect(bounds.Grow(-2), new Color(pressed ? "101826" : hovered ? "354c66" : "233046"));
        button.DrawRect(new(3, pressed ? bounds.Size.Y - 4 : 2, bounds.Size.X - 6, 2),
            new Color(hovered ? "698197" : "495970"));
        label.Position = pressed ? Vector2.One : Vector2.Zero;
    }

    private void BuildCombat()
    {
        _window = new CommandWindow { Texts = Texts, Textures = Textures, Position = Origin, Size = new(416, 320),
            Title = "决定方针", ShowBehindParent = true, Closed = Closed, Accepted = Execute,
            Help = () => Notice("决定部队的行动方针。金色为已选项。\n" +
                "迎敌选“攻击”、追击选“不许可”时，\n" +
                "部队可攻击射程内的退敌，但不改道追赶。\n" +
                "放弃追击主目标后，执行事后命令。\n" +
                "事后选“攻击”会另寻敌军，无合适目标则撤回。\n" +
                (Selection.IsDeployment ? "“设为默认”保存四项方针，不含出征时期（0至9日后）。\n" : "") +
                "到达预定按当前目标、中继点及阻挡预测行军时间。") };
        AddChild(_window);
        string facility = Selection is UnitGroupCommandTargets group ? $"命令部队　{group.Units.Length} 队" : Selection.Source.IsUnit
            ? "命令部队　" + UnitMapInteraction.Hover(Selection.View, Texts, Selection.Source.Id, MapInformationContext.Strategy)?.Name
            : "命令设施　" + Selection.View.Settlements.Single(s => s.Id == Selection.Source.Id).ResolveName(Texts);
        (facility, _facilityWidth) = CommandPanelArt.SourcePlate(facility);
        Label(facility, new(0, 0, _facilityWidth, 32));
        AddArrival();
        RefreshArrival();
        var target = Selection.Selected!.Value;
        var info = target.IsUnit ? UnitMapInteraction.Hover(Selection.View, Texts, target.Id, MapInformationContext.Strategy) : MapHoverInfo.Resolve(Selection.View, Texts, target.Id, MapInformationContext.Strategy);
        Label("命令", new(0, 48, 96, 32));
        Label(Selection.MarchRetreat ? CommandText.Resolve(Texts, "title.retreat") :
            Selection.Candidates[target] == MilitaryMarker.Enter ? "进军" : "攻击", new(104, 48, 48, 32));
        Label("目标", new(0, 88, 96, 32)); Label(info?.Name ?? "—", new(104, 88, 160, 32));
        Label("势力", new(272, 92, 48, 24)); Label(info?.Force is { } force ? Texts.Resolve(force.NameKey) : "—", new(328, 92, 80, 24));
        Choice("敌接近时", "攻击", "无视", 128, Selection.Policies.AttackApproachingEnemies,
            (p, value) => p with { AttackApproachingEnemies = value }, UnitPolicyField.AttackApproachingEnemies);
        Choice("自主撤退", "许可", "不许可", 168, Selection.Policies.AutonomousRetreat,
            (p, value) => p with { AutonomousRetreat = value }, UnitPolicyField.AutonomousRetreat);
        Choice("追击", "许可", "不许可", 208, Selection.Policies.Pursue,
            (p, value) => p with { Pursue = value }, UnitPolicyField.Pursue);
        Choice("事后命令", "攻击", "撤退", 248, Selection.Policies.AttackAfterAction,
            (p, value) => p with { AttackAfterAction = value }, UnitPolicyField.AttackAfterAction);
        if (Selection.IsDeployment)
        {
            _window.ActionButton("出征时期", "edit", new(0, 288, 104, 40), SelectDelay);
            _delay = Label($"{Selection.DepartureDelayDays}日后", new(104, 288, 64, 32));
        }
        if (Selection is UnitGroupCommandTargets)
            _window.ActionButton("部队明细", "edit", new(0, 288, 104, 40), ShowGroupSummary);
        _message = new GameMessageBar { Textures = Textures, Text = Selection is UnitGroupCommandTargets
            ? "整组共同下令，各队独立行军。“保持各队”保留原方针；可查看部队明细。" : Selection.Waypoint is { } via
            ? $"决定部队行动方针。中继点：({via.X}, {via.Y})。" : "决定部队行动方针。" };
        AddChild(_message);
    }
    private void BuildSpecial()
    {
        _window = new CommandWindow { Texts = Texts, Textures = Textures, Position = Origin, Size = new(416, ExtraRow ? 160 : 128),
            Title = "决定方针", ShowBehindParent = true, Closed = Closed, Accepted = Execute,
            Help = () => Notice("决定部队是否可以自主撤退。到达预定包含所选中继点。" +
                (Selection.CanStationOfficers ? "\n选择返回时，武将送达后返回原服务据点。" +
                    "\n接收地处于近距交战或混乱时，武将就地留下。\n君主留下时，接收地将转属君主军团。" : "") +
                (Selection.IsDeployment ? "\n“设为默认”只保存本类方针，不会执行命令。" : "")) };
        AddChild(_window);
        string home = Selection.Source.IsUnit
            ? "命令部队　" + UnitMapInteraction.Hover(Selection.View, Texts, Selection.Source.Id, MapInformationContext.Strategy)?.Name
            : "命令设施　" + Selection.View.Settlements.Single(s => s.Id == Selection.Source.Id).ResolveName(Texts);
        (home, _facilityWidth) = CommandPanelArt.SourcePlate(home); Label(home,new(0,0,_facilityWidth,32));
        AddArrival(); RefreshArrival();
        var target = Selection.Selected!.Value;
        string name = IsConstruction ? Texts.Resolve(Selection.View.RegionNameKeys[target.Id]) :
            Selection.View.Settlements.Single(s => s.Id == target.Id).ResolveName(Texts);
        int y = 48;
        if (Selection is SpecialDeploymentTargets { IsConstruction: true } special)
        {
            Label("工作物",new(0,y,96,32)); Label(special.Draft.FacilityName(special.Draft.FacilityId!.Value,Texts),new(104,y,80,32)); y+=40;
        }
        Label("目标",new(0,y,96,32)); Label(name,new(104,y,160,32)); y+=40;
        Choice("自主撤退","许可","不许可",y,Selection.Policies.AutonomousRetreat,(p,value)=>p with { AutonomousRetreat=value });
        if (Selection.CanStationOfficers)
        {
            y += 40;
            Label("输送武将", new(0, y, 96, 32));
            BinaryChoice("留下", "返回", y, Selection.StationOfficers, stay => Selection.SetStationOfficers(stay));
        }
        _message = new GameMessageBar { Textures = Textures, Text = Selection.CanStationOfficers
            ? "决定输送队的撤退方针和武将送达后的去留。" : Texts.ResolveRich(SpecialDeploymentText.Key("policy")) };
        AddChild(_message);
    }
    private Label Label(string text, Rect2 bounds)
    {
        var label = new Label { Text = text, Position = Origin + bounds.Position, Size = bounds.Size,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore, ClipText = true };
        AddChild(label); _text.Apply(label, GameTextStyles.CatalogRow); return label;
    }
    private void Choice(string caption, string yes, string no, int y, bool selected, Func<UnitPolicies, bool, UnitPolicies> change, UnitPolicyField? field = null)
    {
        Label(caption, new(0, y, 96, 32));
        if (Selection is UnitGroupCommandTargets batch)
        {
            var policyField = field ?? throw new InvalidOperationException("A group policy requires an explicit field.");
            bool? current = batch.Overrides.Get(policyField);
            var choices = new ButtonGroup { AllowUnpress = false };
            foreach (var (value, title, x) in new (bool?, string, int)[] { (null, "保持各队", 104), (true, yes, 192), (false, no, 280) })
            {
                var button = new CommandChoiceButton { Title = title, Textures = Textures,
                    Position = Origin + new Vector2(x, y), Size = new(80, 32), ToggleMode = true,
                    ButtonGroup = choices, ButtonPressed = current == value };
                button.Pressed += () => { batch.SetPolicy(policyField, value); RefreshArrival(); };
                AddChild(button);
            }
            return;
        }
        BinaryChoice(yes, no, y, selected, value =>
        {
            Selection.SetPolicies(change(Selection.Policies, value));
            RefreshArrival();
        });
    }
    private void BinaryChoice(string yes, string no, int y, bool selected, Action<bool> change)
    {
        var group = new ButtonGroup { AllowUnpress = false };
        foreach (bool value in new[] { true, false })
        {
            var button = new CommandChoiceButton { Title = value ? yes : no, Textures = Textures,
                Position = Origin + new Vector2(value ? 104 : 192, y), Size = new(80, 32),
                ToggleMode = true, ButtonGroup = group, ButtonPressed = selected == value };
            button.Pressed += () => { change(value); _message.Text = _policyHint; };
            AddChild(button);
        }
    }
    private void RefreshArrival()
    {
        var estimate = Selection.EstimateArrival();
        string value = estimate.Status switch
        {
            ArrivalEstimateStatus.Known => $"{estimate.Days,3}日　",
            ArrivalEstimateStatus.Waiting => "受阻",
            ArrivalEstimateStatus.Unreachable => "不可达",
            ArrivalEstimateStatus.Incomplete => "未能估算",
            _ => "—"
        };
        if (Selection is UnitGroupCommandTargets group && group.ArrivalEstimates() is { Count: > 0 } estimates &&
            estimates.All(e => e.Status == ArrivalEstimateStatus.Known))
        {
            int? min = estimates.Min(e => e.Days), max = estimates.Max(e => e.Days);
            value = min == max ? $"{max}日" : $"{min}～{max}日";
        }
        _arrival.Text = $"到达预定　{value}";
    }
    private void AddArrival()
    {
        _arrival = new CommandArrivalField { Textures = Textures, Position = Origin + new Vector2(256,0), Size = new(136,32) };
        AddChild(_arrival);
    }
    private void Execute()
    {
        if (!Selection.Reachable)
        { _message.SetMessage(Selection.Error ?? "存在无法到达目标的部队，整组尚未下令。", true); return; }
        var rejection = Submit();
        if (rejection == CommandRejection.None) return;
        _message.SetMessage(rejection == CommandRejection.NotStable && Selection is UnitGroupCommandTargets
            ? "局势已变化，整组尚未下令。请中止后重新选择部队。" : "命令条件已变化，请返回重新选择。", true);
    }
    private void ShowGroupSummary()
    {
        if (Selection is not UnitGroupCommandTargets group) return;
        var estimates = group.ArrivalEstimates();
        var rows = group.Units.Select((unit, i) =>
        {
            string name = UnitMapInteraction.Hover(group.View, Texts, unit.Id, MapInformationContext.Strategy)?.Name ?? $"部队 {unit.Id}";
            var policies = group.Overrides.Apply(unit.Policies);
            string days = estimates[i].Status == ArrivalEstimateStatus.Known ? $"{estimates[i].Days}日" : "未能估算";
            string retreat = group.ChangesFormation(unit.Id) ? "　变阵" : "";
            return $"{name}　兵力 {unit.Soldiers}　到达 {days}{retreat}\n" +
                $"敌接近：{(policies.AttackApproachingEnemies ? "攻击" : "无视")}　自主撤退：{(policies.AutonomousRetreat ? "许可" : "不许可")}\n" +
                $"追击：{(policies.Pursue ? "许可" : "不许可")}　事后：{(policies.AttackAfterAction ? "攻击" : "撤退")}";
        });
        Notice(string.Join("\n\n", rows));
    }
    private void SelectDelay()
    {
        _child = new NumberInputDialog { State = new(0, 9, (uint)Selection.DepartureDelayDays), Subject = "出征时期",
            Textures = Textures, Closed = CloseChild,
            Confirmed = days => { Selection.SetDepartureDelay((int)days); _delay.Text = $"{days}日后"; RefreshArrival(); CloseChild(); } };
        AddChild(_child);
    }
    private void Notice(string text)
    {
        var dialog = new GameDialog { Textures = Textures, Size = new(1024, 768) };
        dialog.Closed += CloseChild; _child = dialog; AddChild(dialog); dialog.SetNotice(text);
    }
    private void CloseChild()
    { if (_child is not null) { RemoveChild(_child); _child.QueueFree(); _child = null; } }
    public override void _Input(InputEvent input)
    {
        if (_child is not null) return;
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
        { GetViewport().SetInputAsHandled(); Closed(); }
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Right } mouse)
        { GetViewport().SetInputAsHandled(); if (mouse.Pressed) Closed(); }
    }
    public override void _Draw()
    {
        Strip("facility", new(0, 0, _facilityWidth, 32));
        if (IsSpecial)
        {
            int last = ExtraRow ? 128 : 88;
            for (int y = 48; y <= last; y += 40) Strip("label", new(0, y, 96, 32));
            List<Rect2> fields = [new(104,IsConstruction?88:48,160,32)];
            if (IsConstruction) fields.Add(new(104,48,80,32));
            foreach (var bounds in fields) DrawField(bounds);
            DrawLine(Origin+new Vector2(0,40),Origin+new Vector2(416,40),new Color("755635"),2);
            return;
        }
        foreach (int y in new[] { 48, 88, 128, 168, 208, 248 }) Strip("label", new(0, y, 96, 32));
        CommandPanelArt.Strip(this, Textures, "deployment-mode", new(Origin+new Vector2(272,92),new Vector2(48,24)));
        foreach (var bounds in new Rect2[] { new(104, 48, 48, 32), new(104, 88, 160, 32),
            new(328, 92, 80, 24), new(104, 288, 64, 32) })
        {
            if (!Selection.IsDeployment && bounds.Position.Y == 288) continue;
            DrawField(bounds);
        }
        DrawLine(Origin + new Vector2(0, 40), Origin + new Vector2(416, 40), new Color("755635"), 2);
    }
    private void DrawField(Rect2 bounds)
    {
        var rect = new Rect2(Origin+bounds.Position,bounds.Size); DrawStyleBox(_field,rect);
        SkinPainter.Tile(this,Textures.Get("deployment-field-rim", this),new(rect.Position,new(rect.Size.X-2,4)));
        SkinPainter.Tile(this,Textures.Get("deployment-field-rim", this),new(rect.Position+new Vector2(0,rect.Size.Y-4),new(rect.Size.X-2,4)));
    }
    private void Strip(string role, Rect2 bounds) => SkinPainter.Strip(this, Textures.Get("deployment-" + role + "-left", this),
        Textures.Get("deployment-" + role + "-middle", this), Textures.Get("deployment-" + role + "-right", this), new(Origin + bounds.Position, bounds.Size));
    public override void _ExitTree() { _text.Dispose(); _field.Dispose(); }
}
