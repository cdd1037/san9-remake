using Godot;
using San9.Application.Presentation;
using static San9.Client.Godot.DeploymentPresetStyle;

namespace San9.Client.Godot;

internal partial class PersonnelPresetBar : PresetShortcutBar
{
    public PersonnelDraft Draft { get; init; } = null!;
    public PersonnelPreset[] Presets { get; init; } = [];
    public Action<Guid> Toggle { get; init; } = null!;

    protected override void Populate(VBoxContainer rows)
    {
        var names = Draft.View.Officers.ToDictionary(o => o.Id, o => o.NameKey);
        foreach (var item in Presets)
        {
            var preset = item.Preset;
            int count = item.Available.Length;
            int total = preset.Members.Length;
            var row = Slot(rows, new(112, 72), selected: item.Selected, warning: count > 0 && count < total);
            row.Disabled = count == 0;
            string action = item.Selected ? "点击取消此编队" : count > 0 ? "点击追加此编队" : "无人可调动";
            row.TooltipText = $"{preset.Name}　{action}";
            foreach (var member in preset.Members)
            {
                int id = member.OfficerId;
                string name = names.TryGetValue(id, out var key) ? Texts.Resolve(key) : "未知武将";
                string status = item.Skipped.TryGetValue(id, out var reason) ? reason
                    : Draft.Members.Contains(id) ? "已选" : "可调动";
                row.TooltipText += $"\n{name}　{status}";
            }
            Text(row, preset.Name, new(4, 3, 104, 22), 15, count == 0 ? Muted : item.Selected ? Gold : Ink);
            Portrait(row, count > 0 ? item.Available[0] : null, new(9, 26, 32, 40));
            Text(row, $"{count}/{total} 将", new(44, 25, 64, 21), 14,
                count == 0 ? Muted : count < total ? Warning : Ink);
            Text(row, item.Selected ? "已选" : count == 0 ? "不可用" : "可调动", new(44, 46, 64, 21),
                14, item.Selected ? Gold : Muted);
            row.Pressed += () => Toggle(preset.Id);
        }
    }
}
