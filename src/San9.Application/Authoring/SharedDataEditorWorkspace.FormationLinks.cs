using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.Authoring;

public enum FormationTacticRole { Deployment, AutomaticLearning, CaptureLearning, AutomaticAttack, NavalTraining }

public sealed partial class SharedDataEditorWorkspace
{
    private static bool AcceptsTactic(FormationTacticRole role, TacticRule tactic) => role switch
    {
        FormationTacticRole.Deployment or FormationTacticRole.NavalTraining => tactic.Effect == TacticEffect.FormationTechnology,
        FormationTacticRole.AutomaticLearning or FormationTacticRole.CaptureLearning => tactic.Category is not null,
        FormationTacticRole.AutomaticAttack => tactic.Effect == TacticEffect.Martial,
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    public IEnumerable<(int Id, string Name)> FormationTacticChoices(FormationTacticRole role) =>
        Tactics.Where(t => AcceptsTactic(role, t)).Select(t => (t.Id, MilitaryTacticName(t.Id)));

    public ImmutableArray<int> NavalTraining(int formationId) =>
        Definitions.Military?.CompanionCombat?.NavalTraining.FirstOrDefault(n => n.FormationId == formationId)?.LearnedTacticIds ?? [];

    public void SetNavalTraining(int formationId, int tacticId, bool enabled)
    {
        var military = Definitions.Military!;
        if (GetFormation(formationId).TravelMode != TravelMode.Water || military.CompanionCombat is not { } companion)
            throw new InvalidDataException("当前船型没有可编辑的水军训练规则。");
        if (!Catalog.TacticRules.TryGetValue(tacticId, out var tactic) || !AcceptsTactic(FormationTacticRole.NavalTraining, tactic))
            throw new InvalidDataException("水军训练须选择阵形技术。");
        var ids = NavalTraining(formationId);
        if (ids.Contains(tacticId) == enabled) return;
        ids = enabled ? ids.Add(tacticId) : ids.Remove(tacticId);
        var rows = companion.NavalTraining;
        var current = rows.FirstOrDefault(t => t.FormationId == formationId);
        var next = new NavalTacticTraining(formationId, ids);
        rows = current is null ? rows.Add(next) : ids.IsEmpty ? rows.Remove(current) : rows.Replace(current, next);
        Definitions = Definitions with { Military = military with { CompanionCombat = companion with { NavalTraining = rows } } };
    }

    public ImmutableArray<int> NavalPriority => Definitions.OriginalAi.Military.NavalPriority;

    private ScenarioDefinitions RestoreFormationLinks(int id)
    {
        var result = Definitions;
        int position = _openedDefinitions.OriginalAi.Military.NavalPriority.IndexOf(id);
        if (position != NavalPriority.IndexOf(id))
        {
            var order = NavalPriority.Remove(id);
            if (position >= 0) order = order.Insert(Math.Min(position, order.Length), id);
            var ai = result.OriginalAi;
            result = result with { OriginalAi = ai with { Military = ai.Military with { NavalPriority = order } } };
        }
        if (result.Military is not { CompanionCombat: { } companion } military) return result;
        var opened = _openedDefinitions.Military?.CompanionCombat?.NavalTraining ?? [];
        var baseline = opened.FirstOrDefault(n => n.FormationId == id);
        var rows = companion.NavalTraining.RemoveAll(n => n.FormationId == id);
        if (baseline is not null)
        {
            foreach (int technique in baseline.LearnedTacticIds)
                if (!military.Tactics.Any(t => t.Id == technique))
                    throw new InvalidDataException($"无法恢复水军训练，技术 {technique} 已删除。请先撤销删除。");
            rows = rows.Insert(Math.Min(opened.IndexOf(baseline), rows.Length), baseline);
        }
        return result with { Military = military with { CompanionCombat = companion with { NavalTraining = rows } } };
    }

    public bool CanPrioritizeShip(int formationId)
    {
        var military = Definitions.Military!;
        return GetFormation(formationId).TravelMode == TravelMode.Water && !UsesFormation(military.TransportFormations, formationId) &&
            !UsesFormation(military.ConstructionFormations, formationId) && military.UnformedFormationId != formationId;
    }

    public void SetNavalPriority(int formationId, int? position)
    {
        if (!CanPrioritizeShip(formationId)) throw new InvalidDataException("电脑选船顺序只能配置作战船型。");
        var order = NavalPriority.Remove(formationId);
        if (position is int index)
        {
            if (index < 0 || index > order.Length) throw new InvalidDataException("选船顺序超出范围。");
            order = order.Insert(index, formationId);
        }
        if (order.SequenceEqual(NavalPriority)) return;
        var ai = Definitions.OriginalAi;
        Definitions = Definitions with { OriginalAi = ai with { Military = ai.Military with { NavalPriority = order } } };
    }
}
