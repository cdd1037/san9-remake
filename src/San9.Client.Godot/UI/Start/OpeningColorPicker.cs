using Godot;
using San9.Core.Domain;
using San9.Content.Authoring;
using San9.Content.Interface;

namespace San9.Client.Godot;

/// <summary>One click picks a palette entry. Only the parent window can publish it to the draft.</summary>
public partial class OpeningColorPicker : ModalView
{
    public OpeningTextures Opening { get; init; } = null!;
    public OpeningMapDefinition Geography { get; init; } = null!;
    public int? Current { get; init; }
    public IReadOnlySet<int> Used { get; init; } = null!;
    public Action<int?> Confirmed { get; init; } = null!;
    public Action Closed { get; init; } = null!;
    private static readonly Rect2 Body = new(212, 168, 600, 432);
    private readonly GameTextPresenter _text = new();
    private Label _hint = null!;

    public override void _Ready()
    {
        Size = new(1024, 768); MouseFilter = MouseFilterEnum.Stop;
        Label("势力颜色", OpeningWindowPainter.TitleBounds, 24);
        Label("请选择颜色，金点表示已有势力使用。", new(40, 60, 520, 28), 18);
        _hint = Label("", new(40, 334, 520, 28), 18);
        var custom = new ColorPickerButton { Name = "CustomRgb", EditAlpha = false,
            AccessibilityName = "选择自定义颜色", TooltipText = "选择颜色或输入六位十六进制色值",
            Color = new Color(Geography.ResolveRgb($"color-{Current ?? 0}") ?? "21B697"),
            Position = Body.Position + new Vector2(43, 375), Size = new(96, 38) };
        AddChild(custom);
        var apply = new InformationActionButton { Name = "ApplyRgb", Title = "自定义", Textures = Opening.Skin,
            Position = Body.Position + new Vector2(155, 370), Size = new(88, 48) };
        AddChild(apply);
        int Code() => ForceColors.FromRgb((int)(custom.Color.ToRgba32() >> 8));
        void Describe() => _hint.Text = $"自定义 {ForceColors.Label(Code())}　" +
            (Used.Any(code => string.Equals(Geography.ResolveRgb($"color-{code}"), custom.Color.ToHtml(false),
                StringComparison.OrdinalIgnoreCase)) ? "已有其他势力使用。" : "点击自定义确认。");
        custom.ColorChanged += _ => Describe();
        custom.MouseEntered += Describe;
        apply.FocusEntered += Describe;
        apply.MouseEntered += Describe;
        apply.Pressed += () => Confirmed(Code());
        var automatic = new InformationActionButton { Name = "Automatic", Title = "自动", Textures = Opening.Skin,
            Position = Body.End - new Vector2(248, 48), Size = new(80, 48),
            SkinPrefix = "catalog-accept-", TextRole = GameButtonTextRole.ConfirmYes };
        automatic.Pressed += () => Confirmed(null);
        automatic.FocusEntered += () => _hint.Text = "优先选择未使用的内置色，用尽后自动分配新色。";
        automatic.MouseEntered += () => automatic.GrabFocus();
        AddChild(automatic);
        var cancel = new InformationActionButton { Name = "Cancel", Title = "中止", Textures = Opening.Skin,
            Position = Body.End - new Vector2(160, 48), Size = new(80, 48) };
        cancel.Pressed += Closed;
        cancel.FocusEntered += () => _hint.Text = "保留当前颜色。";
        cancel.MouseEntered += () => cancel.GrabFocus();
        AddChild(cancel);
        Control focus = Current is int selected && ForceColors.IsRgb(selected) ? custom : automatic;
        foreach (int code in Enumerable.Range(0, CreatedForce.ColorCount))
        {
            string key = $"color-{code}";
            if (key == Geography.NeutralColor || !Geography.Colors.TryGetValue(key, out var color)) continue;
            var button = Swatch(code, new Color(color.Rgb));
            AddChild(button);
            if (Current == code) focus = button;
        }
        focus.GrabFocus();
        if (focus == custom) Describe();
    }

    private Button Swatch(int code, Color color)
    {
        bool used = Used.Contains(code) || Used.Any(other => ForceColors.IsRgb(other) &&
            ForceColors.Rgb(other) == (int)(color.ToRgba32() >> 8));
        string description = $"颜色 {code}　" + (used ? "已有其他势力使用，仍可选择。" : "尚未使用。");
        var button = new Button { Name = $"Color{code}", AccessibilityName = description,
            Position = Body.Position + new Vector2(43 + code % 10 * 52, 98 + code / 10 * 46), Size = new(46, 38) };
        var style = new StyleBoxFlat { BgColor = color, BorderColor = new Color("07112b") };
        style.SetBorderWidthAll(2);
        foreach (string state in new[] { "normal", "hover", "pressed" }) button.AddThemeStyleboxOverride(state, style);
        var focus = new StyleBoxFlat { DrawCenter = false, BorderColor = new Color("ffed83") };
        focus.SetBorderWidthAll(2);
        button.AddThemeStyleboxOverride("focus", focus);
        button.Draw += () =>
        {
            if (used)
            {
                button.DrawCircle(new(37, 9), 5, new Color("201600"));
                button.DrawCircle(new(37, 9), 3, new Color("ffda68"));
            }
            if (Current != code) return;
            Vector2[] check = [new(12, 19), new(20, 26), new(33, 12)];
            button.DrawPolyline(check, Colors.Black, 6, true);
            button.DrawPolyline(check, Colors.White, 3, true);
        };
        button.MouseEntered += () => button.GrabFocus();
        button.FocusEntered += () => _hint.Text = description;
        button.Pressed += () => Confirmed(code);
        return button;
    }
    private Label Label(string title, Rect2 bounds, int size)
    {
        var label = new Label { Text = title, Position = Body.Position + bounds.Position, Size = bounds.Size,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore };
        AddChild(label);
        _text.Apply(label, new(size, Colors.White, GameTextEffect.Outline, Colors.Black));
        return label;
    }
    public override void _Input(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        { GetViewport().SetInputAsHandled(); Closed(); }
    }
    public override void _Draw()
    {
        DrawRect(new(Vector2.Zero, Size), new(0, 0, 0, .45f));
        OpeningWindowPainter.Draw(this, Opening.Skin, Body);
    }
    public override void _ExitTree() => _text.Dispose();
}
