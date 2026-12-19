using Godot;
using San9.Application.Presentation;
using San9.Core.Domain;
using static San9.Client.Godot.DeploymentPresetStyle;

namespace San9.Client.Godot;

/// <summary>Single-officer choices anchored beside the clicked card. Incompatible tactics remain selectable.</summary>
public partial class OfficerTacticMenu : ModalView
{
    public DeploymentDraft Draft { get; init; } = null!;
    public IReadOnlyList<TacticRule> Tactics { get; init; } = [];
    public int OfficerId { get; init; }
    public string OfficerName { get; init; } = "";
    public Action<int?> Selected { get; init; } = null!;
    public Action Details { get; init; } = null!;
    public Action Closed { get; init; } = null!;
    private readonly GameTextPresenter _text = new();
    private Rect2 _bounds;

    public override void _Ready()
    {
        GlobalPosition = Vector2.Zero;
        Size = GetViewportRect().Size;
        MouseFilter = MouseFilterEnum.Stop;
        var tactics = Tactics.OrderByDescending(Draft.FitsLandFormation)
            .ThenBy(t => t.Category).ThenBy(t => t.Id).ToArray();
        var proficiency = Draft.View.World.Officers.Single(o => o.Id == OfficerId).TacticProficiencies;
        var current = Draft.Tactics[OfficerId];
        const int width = 320, stride = 34;
        int visible = Math.Clamp((int)(Size.Y - 128) / stride, 1, 9);
        int height = Math.Min(visible, tactics.Length) * stride + 114;
        var mouse = GetLocalMousePosition();
        float x = mouse.X + 24 + width <= Size.X ? mouse.X + 24 : mouse.X - width - 24;
        _bounds = new(Math.Clamp(x, 0, Math.Max(0, Size.X - width)),
            Math.Clamp(mouse.Y - 48, 0, Math.Max(0, Size.Y - height)), width, height);
        var panel = new Panel { Position = _bounds.Position, Size = _bounds.Size };
        panel.AddThemeStyleboxOverride("panel", Surface("111e2d", "ad975e", 2));
        AddChild(panel);
        Caption(panel, $"{OfficerName}　个人兵法", new(10, 4, 300, 28), Gold);
        Columns(panel, "兵法", "类别", "熟练度", "陆阵", Muted, 32);
        var scroll = new ScrollContainer
        {
            Position = new(10, 60), Size = new(300, height - 114),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        panel.AddChild(scroll);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 2);
        scroll.AddChild(rows);
        foreach (var tactic in tactics)
        {
            bool compatible = Draft.FitsLandFormation(tactic);
            bool active = current == tactic.Id;
            string name = Draft.View.Information.Tactics.Single(t => t.Id == tactic.Id).Name;
            string category = tactic.Category is int c ? OfficerCatalog.TacticCategories[c] : "—";
            string value = tactic.Category is int index ? proficiency[index].ToString() : "—";
            var row = new Button
            {
                CustomMinimumSize = new(280, stride - 2),
                TooltipText = compatible ? name : $"{name} 不适配当前陆阵，仍可装备。"
            };
            StyleButton(row, selected: active);
            rows.AddChild(row);
            Columns(row, active ? $"◆ {name}" : name, category, value, compatible ? "适配" : "不适配",
                active ? Gold : compatible ? Ink : Muted, 2);
            row.Pressed += () => Selected(tactic.Id);
        }
        void ActionButton(string title, int left, Action pressed, bool active = false)
        {
            var button = new Button { Text = title, Position = new(left, height - 44), Size = new(146, 34) };
            StyleButton(button, selected: active);
            button.Pressed += pressed;
            panel.AddChild(button);
        }
        ActionButton("无兵法", 10, () => Selected(null), current is null);
        ActionButton("详细一览", 164, Details);
    }

    private void Columns(Control parent, string name, string category, string value, string fit, Color color, int y)
    {
        Caption(parent, name, new(0, y, 88, 28), color);
        Caption(parent, category, new(88, y, 60, 28), color);
        Caption(parent, value, new(148, y, 68, 28), color);
        Caption(parent, fit, new(216, y, 64, 28), color);
    }

    private void Caption(Control parent, string text, Rect2 bounds, Color color)
    {
        var label = new Label
        {
            Text = text, Position = bounds.Position, Size = bounds.Size, ClipText = true,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        parent.AddChild(label);
        _text.Apply(label, new(15, color, GameTextEffect.None, Colors.Transparent));
    }

    public override void _GuiInput(InputEvent input)
    {
        AcceptEvent();
        if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } &&
            !_bounds.HasPoint(GetLocalMousePosition())) Closed();
    }

    public override void _Input(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        { GetViewport().SetInputAsHandled(); Closed(); }
    }

    public override void _ExitTree() => _text.Dispose();
}
