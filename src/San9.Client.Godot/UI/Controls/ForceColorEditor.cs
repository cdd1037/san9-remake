using Godot;
using San9.Content.Interface;
using San9.Core.Domain;

namespace San9.Client.Godot;

/// <summary>Edits an opaque RGB preview. The host decides when to apply it.</summary>
internal partial class ForceColorEditor : PanelContainer
{
    public OpeningMapDefinition? Geography { get; init; }
    public int Current { get; init; }
    public IEnumerable<int> Used { get; init; } = [];
    private static readonly Color Fallback = new("142342");
    private readonly ColorPicker _picker = new() { Name = "RgbPicker", EditAlpha = false, EditIntensity = false,
        PresetsVisible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
    public int Code => ForceColors.FromRgb((int)(_picker.Color.ToRgba32() >> 8));

    private static Color? TryResolve(OpeningMapDefinition? geography, int code)
    {
        if (ForceColors.IsRgb(code)) return new Color(ForceColors.Label(code));
        return geography?.ResolveRgb($"color-{code}") is { } rgb ? new Color(rgb) : null;
    }

    public static Color Resolve(OpeningMapDefinition? geography, int code) =>
        TryResolve(geography, code) ?? Fallback;

    public override void _Ready()
    {
        AddThemeStyleboxOverride("panel", ContentEditorStyle.Surface("101b2b", "947447", 12));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 20);
        AddChild(row);
        var current = TryResolve(Geography, Current);
        _picker.Color = current ?? Fallback;
        row.AddChild(_picker);

        var comparison = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center,
            CustomMinimumSize = new(164, 0) };
        comparison.AddThemeConstantOverride("separation", 10);
        row.AddChild(comparison);
        Label Caption(string text)
        {
            var label = new Label { Text = text, HorizontalAlignment = HorizontalAlignment.Center };
            comparison.AddChild(label);
            return label;
        }
        ColorRect Sample(string title)
        {
            Caption(title);
            var sample = new ColorRect { CustomMinimumSize = new(0, 80), Color = _picker.Color };
            sample.Draw += () => sample.DrawRect(new(Vector2.Zero, sample.Size), new Color("8795a8"), false, 1);
            comparison.AddChild(sample);
            return sample;
        }
        Sample("当前颜色").Visible = current.HasValue;
        Caption(current.HasValue ? ForceColors.Label(Code) : $"色号 {Current}（无预览）");
        comparison.AddChild(new Control { CustomMinimumSize = new(0, 12) });
        var preview = Sample("新颜色");
        var value = Caption("");
        var usage = Caption("");
        usage.CustomMinimumSize = new(0, 52);
        var used = Used.Select(code => TryResolve(Geography, code)).OfType<Color>()
            .Select(color => color.ToRgba32()).ToHashSet();
        void Preview(Color color)
        {
            preview.Color = color;
            value.Text = ForceColors.Label(Code);
            usage.Text = used.Contains(color.ToRgba32()) ? "已有其他势力使用\n仍可选择" : "尚未使用";
        }
        _picker.ColorChanged += Preview;
        Preview(_picker.Color);
    }
}
