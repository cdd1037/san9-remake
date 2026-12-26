using System.Collections.Immutable;
using Godot;
using San9.Application.Authoring;
using San9.Content.Authoring;
using San9.Application.Presentation;
using San9.Content.Interface;

namespace San9.Client.Godot;

/// <summary>Pre-session force choices. Confirmation is a draft; world creation belongs to the next startup step.</summary>
public partial class ForceSelectionView : ModalView
{
    public ScenarioSelectionPresentation Definition { get; init; } = null!;
    public ScenarioPreviewEntry Entry { get; init; } = null!;
    public OpeningAvailability Availability { get; init; }
    public Func<CancellationToken, Task<NewGameDraft>> LoadScenario { get; init; } = null!;
    private ScenarioPreparation<NewGameDraft> _preparation = null!;
    private bool _preparing;
    private Action<NewGameDraft>? _pendingAction;
    private NewGameDraft? _draft;
    private OpeningSetupDialog? _setupDialog;
    private OpeningShuffleDialog? _shuffleDialog;
    private Label _shuffleSummary = null!;
    public NewGameSetup Setup => _draft?.Setup ?? NewGameSetup.Empty;
    private Label _hint = null!;
    private Label _createdCount = null!;
    private Label _assignmentCount = null!;
    private Label _manualCount = null!;
    private Label _randomCount = null!;
    private Label _cancelCount = null!;
    public OpeningTextures Opening { get; init; } = null!;
    public Action Closed { get; init; } = null!;
    public Action QuitRequested { get; init; } = null!;
    public Action Confirmed { get; init; } = null!;
    public ImmutableArray<int> Selected => _draft?.PlayerForceIds ?? [];
    private bool HasDialog => _dialog is not null || _setupDialog is not null || _shuffleDialog is not null;
    private readonly GameTextPresenter _text = new();
    private ForceSelectionMapView? _dialog;
    private readonly List<Label> _names = [];
    private readonly List<AsyncPortrait> _portraits = [];
    public override void _Ready()
    {
        Size = new(1024, 768); MouseFilter = MouseFilterEnum.Stop;
        _preparation = new(LoadScenario);
        OpeningPageHeading.Add(this, _text, "选择势力");
        Label($"{CalendarText.Year(Entry.Year)}{Entry.Month}月 {Entry.Title}", new(32, 108), new(960, 28), new("00f878"));
        Button(Definition.Forces.Choose, "ChooseForces", "选择势力", () => OpenPrepared(OpenMap));
        var manual = Definition.Forces.DeployOfficers;
        int stride = Definition.Forces.CancelDeployment.Y - manual.Y;
        var random = manual with { Y = manual.Y + stride };
        var cancel = Definition.Forces.CancelDeployment with { Y = random.Y + stride };
        Label Count(StartMenuSprite row) => Label("", new(268, row.Y + 10), new(200, 16), font: 16);
        Button(Definition.Forces.CreateForces, "CreateForces", "创作新势力", () => OpenSetup(OpeningAction.Create));
        _createdCount = Count(Definition.Forces.CreateForces);
        _assignmentCount = Label("", new(100, manual.Y - stride + 6), new(380, 24), new("00f878"), 16);
        Button(manual, "DeployOfficers", "指定部署", () => OpenSetup(OpeningAction.Manual));
        _manualCount = Count(manual);
        Button(random, "RandomDeployment", "随机部署", () => OpenSetup(OpeningAction.Random));
        _randomCount = Count(random);
        Button(cancel, "CancelDeployment", "取消部署", () => OpenSetup(OpeningAction.Cancel));
        _cancelCount = Count(cancel);
        var shuffle = Definition.Forces.Choose with { Y = cancel.Y + stride };
        Button(shuffle, "Shuffle", "国替／将替", () => OpenPrepared(OpenShuffle));
        _shuffleSummary = Label("", new(100, shuffle.Y + 41), new(380, 24), new("00f878"), 16);
        Button(Definition.Forces.Back, "Back", "返回", Return);
        Button(Definition.Forces.Confirm, "Confirm", "决定", () =>
        {
            if (!HasDialog && !Selected.IsEmpty) Confirmed();
        }).Disabled = true;
        Button(Opening.Help, "Help", "", null);
        Button(Opening.Close, "Close", "", QuitRequested);
        Vector2[] slots = [new(536, 152), new(672, 152), new(808, 152), new(640, 304), new(776, 304), new(600, 456), new(736, 456), new(872, 456)];
        foreach (var p in slots)
        {
            _names.Add(Label("", p + new Vector2(0, 96), new(64, 16), Colors.White, 16, HorizontalAlignment.Center));
            var portrait = new AsyncPortrait { Service = Opening.Service, View = San9.Content.Images.PortraitView.Face,
                Position = p, Size = new(64, 80), MouseFilter = MouseFilterEnum.Ignore };
            AddChild(portrait); _portraits.Add(portrait);
        }
        _hint = Label("", new(0, 736), new(1024, 24), Colors.White, 16, HorizontalAlignment.Center);
        RefreshSetup(Availability);
        GetNode<StartMenuButton>("ChooseForces").GrabFocus();
        PrepareDraft();
    }
    private async void PrepareDraft()
    {
        if (_preparing) return;
        _preparing = true;
        var token = _preparation.Token;
        try
        {
            var task = _preparation.PrepareAsync();
            await PagePreparation.WaitAsync(task, () => _hint.Text = "正在准备势力数据…", token);
            var draft = await task;
            token.ThrowIfCancellationRequested();
            RefreshDraft(draft);
            if (IsVisibleInTree()) _pendingAction?.Invoke(draft);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (token.IsCancellationRequested) return;
            _hint.Text = "剧本数据读取失败，请点击选择势力重试。";
            GD.PushError($"Failed to prepare selected scenario {Entry.Id}: {error}");
        }
        finally { _pendingAction = null; _preparing = false; }
    }
    private void OpenPrepared(Action<NewGameDraft> open)
    {
        if (HasDialog || _pendingAction is not null) return;
        if (_draft is not null) { open(_draft); return; }
        _pendingAction = open;
        PrepareDraft();
    }
    private void Return()
    {
        _preparation.Dispose();
        Closed();
    }
    private Label Label(string title, Vector2 p, Vector2 size, Color? color = null, int font = 24,
        HorizontalAlignment alignment = HorizontalAlignment.Left)
    {
        var label = new Label { Text = title, Position = p, Size = size, ClipText = true,
            HorizontalAlignment = alignment, VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(label); _text.Apply(label, new(font, color ?? Colors.White, GameTextEffect.Outline, Colors.Black)); return label;
    }
    private StartMenuButton Button(StartMenuSprite sprite, string name, string title, Action? pressed)
    {
        var image = Opening.Art.Assets[sprite.Asset];
        var button = new StartMenuButton { Name = name, Textures = Opening.Art, Sprite = sprite,
            Title = title, TextRole = name == "Back" ? GameButtonTextRole.ConfirmNo : name == "Confirm" ? GameButtonTextRole.ConfirmYes : null,
            Position = new(sprite.X, sprite.Y), Size = new(image.Width / sprite.Columns, image.Height) };
        AddChild(button);
        if (pressed is not null) button.Pressed += pressed;
        return button;
    }
    private void OpenShuffle(NewGameDraft draft)
    {
        _hint.Hide();
        _shuffleDialog = new OpeningShuffleDialog { Name = "OpeningShuffle", Draft = draft, Opening = Opening,
            Geography = Definition.Map, Closed = result =>
            {
                RemoveChild(_shuffleDialog!);
                _shuffleDialog!.QueueFree();
                _shuffleDialog = null;
                _hint.Show();
                if (result is not null) RefreshDraft(result);
            } };
        AddChild(_shuffleDialog);
    }
    private void OpenMap(NewGameDraft draft)
    {
        _dialog = new ForceSelectionMapView { Name = "ForceMap", Definition = Definition.Map, Scenario = draft.Selection(), Opening = Opening,
            InitialSelection = draft.PlayerForceIds, Closed = CloseMap, Confirmed = selected =>
            {
                try { draft.SetPlayerForces(selected); }
                catch (InvalidDataException error)
                {
                    CloseMap();
                    _hint.Text = error.Message;
                    return;
                }
                RefreshDraft(draft);
                CloseMap();
            } };
        AddChild(_dialog);
    }
    private void OpenSetup(OpeningAction action) => OpenPrepared(draft =>
    {
        if (SetupUnavailable(OpeningAvailability.From(draft), action) is { } reason)
        {
            _hint.Text = reason;
            return;
        }
        if (action == OpeningAction.Create) foreach (var child in GetChildren().OfType<CanvasItem>()) child.Hide();
        _setupDialog = new OpeningSetupDialog { Name = "OpeningSetup", Draft = draft, Opening = Opening, Definition = Definition.Forces, Geography = Definition.Map,
            QuitRequested = QuitRequested,
            Mode = action, Closed = CloseSetup,
            Changed = () => RefreshDraft(draft) };
        AddChild(_setupDialog);
        QueueRedraw();
    });
    private static string? Reason(OpeningRestriction restriction) => restriction switch
    {
        OpeningRestriction.NoCandidates => "当前剧本没有待部署武将，可返回主菜单选择「登录新武将」。",
        OpeningRestriction.Age => "没有15至90岁的新武将，请检查人物出生年。",
        OpeningRestriction.AppearanceAge => "新武将均已超过90岁，无法部署。",
        OpeningRestriction.NoVacantCity => "没有可用于创作新势力的空白都市。",
        OpeningRestriction.AlreadyDeployed => "符合条件的新武将均已安排。",
        _ => null
    };
    internal static string? SetupUnavailable(OpeningAvailability availability, OpeningAction action) => action switch
    {
        OpeningAction.Create => Reason(availability.Create),
        OpeningAction.Manual when availability.OnlyRandomRemaining =>
            "剩余新武将未满15岁，请选择「随机部署」。",
        OpeningAction.Manual or OpeningAction.Random => Reason(availability.Random),
        OpeningAction.Cancel => availability.CancelCount > 0 ? null : availability.AssignedCount > 0
            ? "君主请在「创作新势力」中调整。" : "尚未部署新武将。",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };
    private void RefreshSetup(OpeningAvailability availability)
    {
        void UpdateButton(string name, OpeningAction action)
        {
            var button = GetNode<StartMenuButton>(name);
            var reason = SetupUnavailable(availability, action);
            button.Disabled = reason is not null;
            button.TooltipText = reason ?? "";
        }
        UpdateButton("CreateForces", OpeningAction.Create);
        UpdateButton("DeployOfficers", OpeningAction.Manual);
        UpdateButton("RandomDeployment", OpeningAction.Random);
        UpdateButton("CancelDeployment", OpeningAction.Cancel);
        _createdCount.Text = $"{availability.CreatedCount}/{NewGameSetup.MaximumCreatedForces}";
        _assignmentCount.Text = $"新武将　已安排 {availability.AssignedCount}/{availability.EligibleCount}人";
        _manualCount.Text = $"可选 {availability.ManualCount}人";
        _randomCount.Text = $"可选 {availability.RandomCount}人";
        _cancelCount.Text = $"可选 {availability.CancelCount}人";
        _hint.Text = availability.OnlyRandomRemaining
            ? SetupUnavailable(availability, OpeningAction.Manual)! : Reason(availability.Create) ?? "请选择势力。";
    }
    private void CloseSetup()
    {
        RemoveChild(_setupDialog!); _setupDialog!.QueueFree(); _setupDialog = null;
        foreach (var child in GetChildren().OfType<CanvasItem>()) child.Show();
        QueueRedraw();
    }
    private void RefreshDraft(NewGameDraft draft)
    {
        _draft = draft;
        // An empty player selection needs neither force totals nor economic forecasts.
        var forces = Selected.IsEmpty ? [] : draft.Selection().Forces.Where(f => Selected.Contains(f.Id)).ToArray();
        RefreshSetup(OpeningAvailability.From(draft));
        GetNode<StartMenuButton>("Confirm").Disabled = Selected.IsEmpty;
        for (int i = 0; i < _names.Count; i++)
        {
            _names[i].Text = i < forces.Length ? forces[i].Name : "";
            _portraits[i].Role = i < forces.Length ? forces[i].Portrait : null;
        }
        _shuffleSummary.Text = OpeningShuffleDialog.Summary(Setup.Shuffle);
    }
    private void CloseMap()
    {
        RemoveChild(_dialog!); _dialog!.QueueFree(); _dialog = null;
    }
    public override void _Input(InputEvent input)
    {
        if (!IsVisibleInTree() || HasDialog) return;
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        { GetViewport().SetInputAsHandled(); Return(); }
    }
    public override void _Draw()
    {
        if (_setupDialog is { Mode: OpeningAction.Create }) return;
        foreach (var sprite in Definition.Forces.Foreground.Concat([Definition.Forces.Heading, Definition.Forces.PortraitSlots]))
            DrawTexture(Opening.Art.Get(sprite.Asset, this), new(sprite.X, sprite.Y));
    }
    public override void _ExitTree()
    {
        _preparation.Dispose();
        _text.Dispose();
    }
}
