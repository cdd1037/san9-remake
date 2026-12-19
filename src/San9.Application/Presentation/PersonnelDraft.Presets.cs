using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Application.Presentation;

public sealed record PersonnelPreset(DeploymentPreset Preset, ImmutableArray<int> Available,
    ImmutableDictionary<int, string> Skipped, bool Selected);

public sealed partial class PersonnelDraft
{
    // Each source owns its selections. Removing one source must not remove another source's officers.
    private readonly Dictionary<Guid, HashSet<int>> _presetSelections = [];
    private readonly HashSet<int> _manualMembers = [];
    private bool IsRelocation => Kind is "summon" or "move";

    public IEnumerable<PersonnelPreset> PersonnelPresets()
    {
        if (!IsRelocation || !IsCurrent) return [];
        return _session.DeploymentPresets.Where(p => p.ForceId == Home.OwnerId)
            .Select(CheckPersonnelPreset).OrderBy(p => p.Available.IsEmpty).ThenBy(p => p.Skipped.Count != 0);
    }

    private PersonnelPreset CheckPersonnelPreset(DeploymentPreset preset)
    {
        var available = ImmutableArray.CreateBuilder<int>();
        var skipped = ImmutableDictionary.CreateBuilder<int, string>();
        foreach (var member in preset.Members)
        {
            int id = member.OfficerId;
            if (Candidates.Contains(id) && CanTravel(id))
                available.Add(id);
            else skipped.Add(id, UnavailableMemberReason(id));
        }
        bool selected = _presetSelections.TryGetValue(preset.Id, out var selection) &&
            available.Count != 0 && selection.SetEquals(available);
        return new(preset, available.ToImmutable(), skipped.ToImmutable(), selected);
    }

    private string UnavailableMemberReason(int id)
    {
        var person = View.World.Officers.Single(o => o.Id == id);
        if (person.Status == OfficerStatus.Dead) return "已死亡";
        if (person.Status == OfficerStatus.Captive) return "被俘";
        if (person.OwnerId != Home.OwnerId) return "已转属";
        if (person.UnitId is not null) return "正在部队中";
        if (View.World.Simulation.Tasks.Any(t => t.OfficerId == id)) return "正在执行任务";
        if (TargetId is int target && person.SettlementId == target) return "已在目的地";
        if (Kind == "move" && person.SettlementId != Home.Id) return "不在出发据点";
        if (person.Acted) return "已行动";
        if (person.SettlementId is not int origin) return "不在据点";
        if (View.IsSettlementEngaged(origin)) return "出发据点交战中";
        if (View.World.Settlements.Single(s => s.Id == origin).ConfusionDaysRemaining > 0) return "出发据点混乱";
        if (Kind == "summon" && person.Status == OfficerStatus.Governor) return "都督不能召来";
        return Candidates.Contains(id) ? "无法前往目的地" : "当前不可调动";
    }

    public bool TogglePersonnelPreset(Guid id)
    {
        if (!IsCurrent || !IsRelocation ||
            _session.DeploymentPresets.FirstOrDefault(p => p.Id == id && p.ForceId == Home.OwnerId) is not { } preset)
            return false;
        var check = CheckPersonnelPreset(preset);
        if (check.Available.IsEmpty) return false;
        var next = _manualMembers.ToHashSet();
        foreach (var (key, members) in _presetSelections)
            if (key != id) next.UnionWith(members);
        if (!check.Selected) next.UnionWith(check.Available);
        if (!ApplySelection(next, manual: false)) return false;

        if (check.Selected) _presetSelections.Remove(id);
        else _presetSelections[id] = check.Available.ToHashSet();
        return true;
    }

    private void TrackManualSelection(HashSet<int> retained)
    {
        _manualMembers.IntersectWith(retained);
        foreach (var (key, members) in _presetSelections.ToArray())
        {
            members.IntersectWith(retained);
            if (members.Count == 0) _presetSelections.Remove(key);
        }
        _manualMembers.UnionWith(retained.Except(_presetSelections.Values.SelectMany(ids => ids)));
    }
}
