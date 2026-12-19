using Godot;
using San9.Core.Domain;
using San9.Content.Authoring;
using San9.Content.Interface;

namespace San9.Client.Godot;

/// <summary>Palette choices apply immediately. Custom edits stay local until confirmed.</summary>
public partial class OpeningColorPicker : ModalView
{
    public OpeningTextures Opening { get; init; } = null!;
    public OpeningMapDefinition Geography { get; init; } = null!;
    public int Current { get; init; }
    public bool IsAutomatic { get; init; }
    public IReadOnlySet<int> Used { get; init; } = null!;
    public Action<int?> Confirmed { get; init; } = null!;
    public Action Closed { get; init; } = null!;
    private static readonly Rect2 PaletteBody = new(212, 168, 600, 432);
    private static readonly Rect2 EditorBody = new(212, 72, 600, 624);
    private readonly GameTextPresenter _text = new();
    private readonly Control _palette = new() { Position = PaletteBody.Position, Size = PaletteBody.Size };
    private Control? _editor;
    private Control _custom = null!;
    private Label _hint = null!;

    public override void _Ready()
    {
        Size = new(1024, 768); MouseFilter = MouseFilterEnum.Stop;
        AddChild(_palette);
        Label(_palette, "势力颜色", OpeningWindowPainter.TitleBounds, 24);
        Label(_palette, "点击内置色直接选用，金点表示已有势力使用。", new(40, 60, 520, 28), 18);
        _hint = Label(_palette, "", new(40, 334, 520, 28), 18);
        var preview = new OpeningColorButton { Name = "CurrentColor", Position = new(43, 375), Size = new(96, 38) };
        preview.ShowColor(IsAutomatic ? null : Current, ForceColorEditor.Resolve(Geography, Current));
        preview.Pressed += EditColor;
        _palette.AddChild(preview);
        _custom = ActionButton(_palette, "CustomRgb", "自定义", new(155, 370, 88, 48), EditColor);
        string current = IsAutomatic ? "自动" : ForceColors.Label(Current);
        void Describe() => _hint.Text = $"当前颜色 {current}　点击自定义调色。";
        preview.FocusEntered += Describe;
        preview.MouseEntered += () => preview.GrabFocus();
        _custom.FocusEntered += Describe;
        var automatic = ActionButton(_palette, "Automatic", "自动", new(352, 384, 80, 48), () => Confirmed(null), true);
        automatic.FocusEntered += () => _hint.Text = "优先选择未使用的内置色，用尽后自动分配新色。";
        var cancel = ActionButton(_palette, "Cancel", "中止", new(440, 384, 80, 48), Closed);
        cancel.FocusEntered += () => _hint.Text = "保留当前颜色。";
        Control focus = IsAutomatic ? automatic : _custom;
        foreach (int code in Enumerable.Range(0, CreatedForce.ColorCount))
        {
            string key = $"color-{code}";
            if (key == Geography.NeutralColor || !Geography.Colors.TryGetValue(key, out var color)) continue;
            var button = Swatch(code, new Color(color.Rgb));
            _palette.AddChild(button);
            if (!IsAutomatic && Current == code) focus = button;
        }
        focus.GrabFocus();
    }

    private void EditColor()
    {
        _palette.Hide();
        var editor = new Control { Position = EditorBody.Position, Size = EditorBody.Size };
        _editor = editor;
        AddChild(editor);
        Label(editor, "自定义颜色", OpeningWindowPainter.TitleBounds, 24);
        var picker = new ForceColorEditor { Geography = Geography, Current = Current, Used = Used,
            Position = new(42, 60), Size = new(516, 484) };
        editor.AddChild(picker);
        Label(editor, "可输入六位十六进制色值。", new(42, 570, 256, 32), 18);
        var apply = ActionButton(editor, "ApplyRgb", "确定", new(352, 576, 80, 48), () => Confirmed(picker.Code), true);
        ActionButton(editor, "Back", "返回", new(440, 576, 80, 48), Back);
        apply.GrabFocus();
        QueueRedraw();
    }

    private void Back()
    {
        if (_editor is null) { Closed(); return; }
        RemoveChild(_editor);
        _editor.QueueFree();
        _editor = null;
        _palette.Show();
        _custom.GrabFocus();
        QueueRedraw();
    }

    private Button Swatch(int code, Color color)
    {
        bool used = Used.Contains(code) || Used.Any(other => ForceColors.IsRgb(other) &&
            ForceColors.Rgb(other) == (int)(color.ToRgba32() >> 8));
        string description = $"颜色 {code}　" + (used ? "已有其他势力使用，仍可选择。" : "尚未使用。");
        var button = new Button { Name = $"Color{code}", AccessibilityName = description,
            Position = new(43 + code % 10 * 52, 98 + code / 10 * 46), Size = new(46, 38) };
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
            if (IsAutomatic || Current != code) return;
            Vector2[] check = [new(12, 19), new(20, 26), new(33, 12)];
            button.DrawPolyline(check, Colors.Black, 6, true);
            button.DrawPolyline(check, Colors.White, 3, true);
        };
        button.MouseEntered += () => button.GrabFocus();
        button.FocusEntered += () => _hint.Text = description;
        button.Pressed += () => Confirmed(code);
        return button;
    }

    private InformationActionButton ActionButton(Control page, string name, string title, Rect2 bounds, Action action,
        bool accept = false)
    {
        var button = new InformationActionButton { Name = name, Title = title, Textures = Opening.Skin,
            Position = bounds.Position, Size = bounds.Size, SkinPrefix = accept ? "catalog-accept-" : null,
            TextRole = accept ? GameButtonTextRole.ConfirmYes : GameButtonTextRole.ConfirmNo };
        button.Pressed += action;
        if (page == _palette) button.MouseEntered += () => button.GrabFocus();
        page.AddChild(button);
        return button;
    }

    private Label Label(Control page, string title, Rect2 bounds, int size)
    {
        var label = new Label { Text = title, Position = bounds.Position, Size = bounds.Size,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore };
        page.AddChild(label);
        _text.Apply(label, new(size, Colors.White, GameTextEffect.Outline, Colors.Black));
        return label;
    }
    public override void _Input(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        { GetViewport().SetInputAsHandled(); Back(); }
    }
    public override void _Draw()
    {
        DrawRect(new(Vector2.Zero, Size), new(0, 0, 0, .45f));
        OpeningWindowPainter.Draw(this, Opening.Skin, _editor is null ? PaletteBody : EditorBody);
    }
    public override void _ExitTree() => _text.Dispose();
}
