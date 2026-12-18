using Godot;
using San9.Core.Domain;
using San9.Content.Interface;

namespace San9.Client.Godot;

/// <summary>Pre-session settings draft; returning to force selection retains this page and its values.</summary>
public partial class OpeningSettingsView : ModalView
{
    public ScenarioSelectionPresentation Definition { get; init; } = null!;
    public OpeningTextures Opening { get; init; } = null!;
    public Action Closed { get; init; } = null!;
    public Action QuitRequested { get; init; } = null!;
    public Func<NewGameSettings, int, Task> Confirmed { get; init; } = null!;
    private bool _creating;
    private const string DefaultHint = "设定游戏环境。";
    private Label _hint = null!;
    public bool Advanced { get; private set; } = true;
    public bool Fictional { get; private set; }
    public bool AllowWorldEditing { get; private set; } = true;
    private int[] _values = new int[6];
    private readonly List<Label> _summary = [];
    private readonly GameTextPresenter _text = new();
    private OpeningCombatSettingsDialog? _dialog;
    private readonly List<(OpeningSettingButton Button, Func<bool> Selected)> _choices = [];
    private double _elapsed;
    public int MoneyBonus => _values[0];
    public int FoodBonus => _values[1];
    public int DomesticBonus => _values[2];
    public int SoldierBonus => _values[3];
    public int MoraleBonus => _values[4];
    public int DamageBonusPercent => _values[5];
    private OpeningSettingsPresentation Art => Definition.Settings;

    public override void _Ready()
    {
        Size = new(1024, 768); MouseFilter = MouseFilterEnum.Stop;
        OpeningPageHeading.Add(this, _text, "开局设定", OpeningSettingsTextStyles.Heading);
        Label("难度", new(100, 156), new(360, 24), OpeningSettingsTextStyles.Field);
        Choice("Beginner", "初级", new(80, 175), () => Advanced = false, () => !Advanced);
        Choice("Advanced", "高级", new(200, 175), () => Advanced = true, () => Advanced);
        Label("模式", new(100, 240), new(360, 24), OpeningSettingsTextStyles.Field);
        Choice("Historical", "史实", new(80, 259), () => Fictional = false, () => !Fictional);
        Choice("Fictional", "虚拟", new(200, 259), () => Fictional = true, () => Fictional);
        Button(Art.Combat, "Combat", "电脑的战力设定", EditCombat, textStyle: OpeningSettingsTextStyles.Combat);
        for (int i = 0; i < OpeningCombatSettingsDialog.Fields.Length; i++)
        {
            int x = i < 3 ? 118 : 298, y = 384 + i % 3 * 30;
            Label(OpeningCombatSettingsDialog.Fields[i].Title, new(x, y), new(72, 24), OpeningSettingsTextStyles.Field);
            _summary.Add(Label("", new(x + 56, y), new(108, 24), OpeningSettingsTextStyles.Value, HorizontalAlignment.Right));
        }
        int editBarY = Art.Bars[2].Y;
        Label("游戏中的编辑", new(100, editBarY - 24), new(360, 24), OpeningSettingsTextStyles.Field);
        Choice("EditingOn", "可", new(80, editBarY - 5), () => AllowWorldEditing = true, () => AllowWorldEditing,
            "在游戏中可以使用编辑功能。");
        Choice("EditingOff", "不可", new(200, editBarY - 5), () => AllowWorldEditing = false, () => !AllowWorldEditing,
            "在游戏中不能使用编辑功能。");
        Button(Art.Confirm, "Confirm", "决定", Confirm, GameButtonTextRole.ConfirmYes, OpeningSettingsTextStyles.Confirm);
        Button(Art.Back, "Back", "返回", Closed, GameButtonTextRole.ConfirmNo);
        Button(Opening.Help, "Help", "", null);
        Button(Opening.Close, "Close", "", QuitRequested);
        _hint = Label(DefaultHint, new(0, 736), new(1024, 24), GameTextStyles.For(GameTextRole.Message), HorizontalAlignment.Center);
        Refresh();
    }
    private async void Confirm()
    {
        if (_creating) return;
        _creating = true;
        foreach (var button in GetChildren().OfType<BaseButton>()) button.Disabled = true;
        _hint.Text = "正在创建新游戏…";
        try
        {
            await Confirmed(new NewGameSettings
            {
                Difficulty = Advanced ? GameDifficulty.Advanced : GameDifficulty.Beginner,
                Mode = Fictional ? GameMode.Fictional : GameMode.Historical,
                AllowWorldEditing = AllowWorldEditing,
                MoneyBonus = MoneyBonus, FoodBonus = FoodBonus, DomesticBonus = DomesticBonus,
                SoldierBonus = SoldierBonus, MoraleBonus = MoraleBonus
            }, DamageBonusPercent);
        }
        catch (OperationCanceledException) when (!IsInstanceValid(this) || !IsInsideTree()) { }
        catch (Exception error)
        {
            GD.PushError($"创建新游戏失败：{error}");
            if (IsInstanceValid(this) && IsInsideTree()) _hint.Text = $"创建失败：{error.Message}。请重试。";
        }
        finally
        {
            if (IsInstanceValid(this) && IsInsideTree())
            {
                _creating = false;
                foreach (var button in GetChildren().OfType<BaseButton>()) button.Disabled = false;
            }
        }
    }
    public void FocusDefault() => GetNode<OpeningSettingButton>(Advanced ? "Advanced" : "Beginner").GrabFocus();
    private void Choice(string name, string title, Vector2 position, Action choose, Func<bool> selected, string? hint = null)
    {
        var image = Opening.Art.Assets[Art.ChoiceHighlight];
        var button = new OpeningSettingButton { Name = name, Textures = Opening.Art, Highlight = Art.ChoiceHighlight,
            Title = title, Position = position, Size = new(image.Width, image.Height) };
        button.MouseEntered += () => { if (!button.Disabled) button.GrabFocus(); };
        if (hint is not null)
        {
            button.FocusEntered += () => { if (!_creating) _hint.Text = hint; };
            button.FocusExited += () => { if (!_creating) _hint.Text = DefaultHint; };
        }
        button.Pressed += () => { choose(); Refresh(); };
        AddChild(button); _choices.Add((button, selected));
    }
    private void Refresh()
    {
        foreach (var (button, selected) in _choices) button.Selected = selected();
        for (int i = 0; i < _summary.Count; i++) _summary[i].Text = $"+{_values[i]}{(i == 5 ? "%" : "")}";
    }
    private void EditCombat()
    {
        if (_dialog is not null) return;
        _dialog = new OpeningCombatSettingsDialog { Name = "CombatSettings", Opening = Opening, Background = Art.CombatDialog, Initial = _values, Closed = CloseCombat, Confirmed = values =>
            { _values = values; Refresh(); CloseCombat(); } };
        AddChild(_dialog);
    }
    private void CloseCombat()
    {
        RemoveChild(_dialog!); _dialog!.QueueFree(); _dialog = null;
    }
    private Label Label(string value, Vector2 position, Vector2 size, GameTextStyle style,
        HorizontalAlignment alignment = HorizontalAlignment.Left)
    {
        var label = new Label { Text = value, Position = position, Size = size,
            HorizontalAlignment = alignment, VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(label); _text.Apply(label, style);
        return label;
    }
    private StartMenuButton Button(StartMenuSprite sprite, string name, string title, Action? action, GameButtonTextRole? role = null,
        Func<bool, bool, bool, GameTextStyle>? textStyle = null)
    {
        var image = Opening.Art.Assets[sprite.Asset];
        var button = new StartMenuButton { Name = name, Textures = Opening.Art, Sprite = sprite, Title = title,
            TextRole = role, TextStyle = textStyle, Position = new(sprite.X, sprite.Y), Size = new(image.Width / sprite.Columns, image.Height) };
        AddChild(button); if (action is not null) button.Pressed += action; return button;
    }
    public override void _Input(InputEvent input)
    {
        if (!IsVisibleInTree() || _dialog is not null || _creating) return;
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        { GetViewport().SetInputAsHandled(); Closed(); }
    }
    public override void _Process(double delta)
    {
        if (!IsVisibleInTree()) return;
        _elapsed += delta; QueueRedraw();
    }
    public override void _Draw()
    {
        foreach (var sprite in Art.Foreground.Concat(Art.Bars))
            DrawTexture(Opening.Art.Get(sprite.Asset, this), new(sprite.X, sprite.Y));
        StartMenuArtwork.PaintAnimation(this, Opening.Art, Art.Illustration, _elapsed);
    }
    public override void _ExitTree() => _text.Dispose();
}
