using System.Text.Json;
using Godot;
using San9.Content.Mods;

namespace San9.Client.Godot;

public partial class ModManagerView
{
    private readonly VBoxContainer _settingsPage = new();
    private readonly ScrollContainer _scroll = new() { SizeFlagsVertical = SizeFlags.ExpandFill,
        HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
    private readonly VBoxContainer _fields = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private Label _detailTitle = null!, _settingsTitle = null!, _settingsHint = null!;
    private Button _settingsToggle = null!;

    private void BuildSettings(Control parent)
    {
        parent.AddChild(_settingsPage);
        _settingsPage.AddThemeConstantOverride("separation", 12);
        _settingsTitle = Caption(_settingsPage, "", 20, ContentEditorStyle.Accent);
        _settingsTitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _settingsPage.AddChild(_scroll);
        _fields.AddThemeConstantOverride("separation", 14);
        var margin = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        margin.AddThemeConstantOverride("margin_right", 10);
        _scroll.AddChild(margin);
        margin.AddChild(_fields);
        var footer = Row(_settingsPage);
        _settingsHint = Caption(footer, "", 14, Jade);
        _settingsHint.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _settingsHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        ButtonFor(footer, "恢复默认值", () =>
        {
            if (Selected is not { } id || !_draft.Settings.Remove(id)) return;
            Invalidate();
            DescribeSelected();
        });
    }

    private void ShowSettings(InstalledMod? mod)
    {
        _settingsToggle.Visible = mod is not null && (mod.Schema.Count > 0 || _draft.Settings.ContainsKey(mod.Manifest.Id));
        if (!_settingsToggle.Visible) _settingsToggle.ButtonPressed = false;
        _settingsPage.Visible = _settingsToggle.ButtonPressed;
        _detail.Visible = !_settingsPage.Visible;
        _detailTitle.Text = _settingsPage.Visible ? "参数设置" : "模组详情";
        _settingsToggle.Text = _settingsPage.Visible ? "返回详情" : "参数设置";
        ContentEditorControls.ClearChildren(_fields);
        if (!_settingsPage.Visible || mod is null) return;

        string id = mod.Manifest.Id;
        _settingsTitle.Text = mod.Manifest.Name;
        _scroll.ScrollVertical = 0;
        UpdateSettingsHint(id);
        Dictionary<string, JsonElement> values;
        try { values = ModSettings.Resolve(mod, _draft.Settings.GetValueOrDefault(id)); }
        catch (InvalidDataException error)
        {
            Caption(_fields, error.Message, 16, Warning).AutowrapMode = TextServer.AutowrapMode.WordSmart;
            return;
        }
        foreach (var group in mod.Schema.GroupBy(p => p.Value.Group))
        {
            if (group.Key.Length > 0)
                Caption(_fields, group.Key, 16, Jade).AutowrapMode = TextServer.AutowrapMode.WordSmart;
            foreach (var (key, field) in group)
            {
                var section = new VBoxContainer();
                section.AddThemeConstantOverride("separation", 6);
                _fields.AddChild(section);
                var row = Row(section);
                var title = Caption(row, field.Label, 16, new("e8edf3"));
                title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                AddSetting(section, row, field, values[key], value =>
                {
                    if (_busy) return;
                    ModSettings.SetOverride(_draft.Settings, mod, key, value);
                    Invalidate();
                    UpdateSettingsHint(id);
                });
                if (field.Description.Length > 0)
                    Caption(section, field.Description, 14, ContentEditorStyle.Muted).AutowrapMode = TextServer.AutowrapMode.WordSmart;
            }
        }
    }

    private void UpdateSettingsHint(string id) => _settingsHint.Text = _draft.Settings.TryGetValue(id, out var saved)
        ? $"自定义 {saved.Count} 项 · 随方案保存" : "使用默认值";

    private void CommitFocusedSetting()
    {
        // Esc and window close can run before the spin box loses focus.
        if (GetViewport().GuiGetFocusOwner() is LineEdit field && field.GetParent() is SpinBox number)
            number.Apply();
    }

    private static void AddSetting(Control section, Control row, ModSetting field, JsonElement current, Action<JsonElement> change)
    {
        switch (field.Type)
        {
            case "bool":
                var toggle = new CheckBox { ButtonPressed = current.GetBoolean() };
                row.AddChild(toggle);
                toggle.Toggled += value => change(JsonSerializer.SerializeToElement(value));
                break;
            case "choice":
                var choices = new OptionButton { FitToLongestItem = false, ClipText = true, CustomMinimumSize = new(152, 34) };
                row.AddChild(choices);
                foreach (string option in field.Options) choices.AddItem(option);
                choices.Select(Array.IndexOf(field.Options, current.GetString()));
                choices.ItemSelected += i => change(JsonSerializer.SerializeToElement(field.Options[i]));
                break;
            case "text":
                var text = new LineEdit { Text = current.GetString()!, MaxLength = field.MaxLength };
                section.AddChild(text);
                text.TextChanged += value => change(JsonSerializer.SerializeToElement(value));
                break;
            default:
                decimal min = field.Min!.Value, max = field.Max!.Value;
                var number = new SpinBox { MinValue = (double)min, MaxValue = (double)max, Step = (double)field.Step,
                    Value = current.GetDouble(), CustomMinimumSize = new(140, 34),
                    Suffix = field.Type == "percent" ? "%" : field.Unit, TooltipText = $"{min} – {max}，步长 {field.Step}" };
                row.AddChild(number);
                var slider = new HSlider { MinValue = number.MinValue, MaxValue = number.MaxValue,
                    Step = number.Step, Value = number.Value, Scrollable = false };
                slider.AddThemeStyleboxOverride("slider", ContentEditorStyle.Surface("111a24", "354658", 3));
                var fill = ContentEditorStyle.Surface("538a80", "538a80", 3);
                slider.AddThemeStyleboxOverride("grabber_area", fill);
                slider.AddThemeStyleboxOverride("grabber_area_highlight", fill);
                section.AddChild(slider);
                number.Share(slider);
                number.ValueChanged += value =>
                {
                    // Reconstruct the selected step instead of persisting a floating-point approximation.
                    decimal steps = (decimal)Math.Round((value - (double)min) / (double)field.Step);
                    change(JsonSerializer.SerializeToElement(min + steps * field.Step));
                };
                break;
        }
    }
}
