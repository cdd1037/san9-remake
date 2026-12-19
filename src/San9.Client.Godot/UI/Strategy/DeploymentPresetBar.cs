using Godot;
using San9.Application;
using San9.Application.Presentation;
using static San9.Client.Godot.DeploymentPresetStyle;

namespace San9.Client.Godot;

/// <summary>A view of the campaign's presets; shortcut slots own no saved state or resource reservations.</summary>
public partial class DeploymentPresetBar : PresetShortcutBar
{
    public DeploymentDraft Draft { get; init; } = null!;
    public IReadOnlyList<DeploymentPreset> Presets { get; init; } = [];
    public Action<DeploymentPreset> Activated { get; init; } = null!;
    public Action SaveRequested { get; init; } = null!;
    public Action<DeploymentPreset> UpdateRequested { get; init; } = null!;

    private const int SlotWidth = 72;
    private const int SaveHeight = 28;
    protected override int BottomInset => SaveHeight + 10;

    protected override void Populate(VBoxContainer rows)
    {
        foreach (var (preset, check) in Draft.OrderedPresets(Presets)) AddPreset(rows, preset, check);
        var save = Slot(this, new(SlotWidth, SaveHeight));
        save.Size = save.CustomMinimumSize;
        save.Position = new((Size.X - SlotWidth) / 2, Size.Y - SaveHeight - 4);
        save.Disabled = !Draft.CanProceed;
        save.TooltipText = Draft.CanProceed
            ? "保存当前编队，使用当前兵力。\n名称、兵力偏好及其他管理可在“常用编队”中调整。"
            : "完成武将、阵形和兵力配置后，可保存当前编队。";
        Text(save, "＋ 另存", new(0, 0, SlotWidth, SaveHeight), 14, Draft.CanProceed ? Gold : Muted);
        save.Pressed += () => SaveRequested();
    }

    private void AddPreset(Control rows, DeploymentPreset preset, DeploymentPresetCheck check)
    {
        int? commander = Draft.PresetCommanderId(preset);
        bool source = preset.Id == Draft.SourcePresetId;
        bool modified = source && Draft.HasPresetChanges;
        var group = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        group.AddThemeConstantOverride("separation", 2); rows.AddChild(group);
        var slot = Slot(group, new(SlotWidth, 114), source && !modified, check.HasMissingMembers);
        slot.Disabled = !check.CanApply;
        if (modified)
        {
            slot.AddThemeStyleboxOverride("normal", Surface("183047", "84c5fa", 2));
            slot.AddThemeStyleboxOverride("hover", Surface("234360", "a8dcff", 2));
        }
        string name = commander is int id ? Person(id) : "无可用主将";
        string soldiers = preset.SoldierMode == DeploymentSoldierMode.Maximum ? "当前最大兵力" : $"{preset.Soldiers}人";
        string formation = Draft.View.Information.Formations.FirstOrDefault(f => f.Id == preset.FormationId) is { } info
            ? info.Name : "无";
        string status = check.DescribeAvailability(preset, Draft.View, Texts);
        slot.TooltipText = $"{preset.Name}\n主将：{name}\n{preset.Members.Length - check.MissingMembers.Length}/{preset.Members.Length}将 · {formation} · {soldiers}\n{status}";
        if (check.CanApply) slot.TooltipText += $"\n套用兵力：{check.EffectiveSoldiers}";
        if (modified) slot.TooltipText += "\n当前配置已修改，点击下方“更新”覆盖此编队。";
        Portrait(slot, commander, new(18, 4, 36, 45));
        int total = preset.Members.Length;
        string count = $"{total - check.MissingMembers.Length}/{total}";
        Text(slot, preset.Name, new(2, 49, 68, 22), 13,
            !check.CanApply ? Muted : modified ? new Color("a8dcff") : source ? Gold : Ink);
        Text(slot, $"{formation} {count}", new(1, 71, 70, 20), 12,
            !check.CanApply ? Muted : check.HasMissingMembers ? Warning : Ink);
        Text(slot, check.CanApply ? $"{check.EffectiveSoldiers}兵" : "不可用", new(1, 91, 70, 20), 13,
            check.CanApply ? Ink : Muted);
        slot.Pressed += () => Activated(preset);
        if (modified)
        {
            var update = Slot(group, new(SlotWidth, 28), warning: check.HasMissingMembers);
            update.Disabled = !Draft.CanProceed;
            update.TooltipText = $"用当前出征配置更新“{preset.Name}”，保留名称和兵力偏好。"
                + check.MissingWarning(Draft.View, Texts);
            Text(update, "更新", new(0, 0, SlotWidth, 28), 14, Draft.CanProceed ? new Color("a8dcff") : Muted);
            update.Pressed += () => UpdateRequested(preset);
        }
    }

    private string Person(int id) => Texts.Resolve(Draft.View.Officers.Single(o => o.Id == id).NameKey);
}
