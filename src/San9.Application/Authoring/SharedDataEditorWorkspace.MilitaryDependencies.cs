using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.Authoring;

/// <summary>Approval applies the candidate already checked against the current draft.</summary>
public sealed record MilitaryEditConfirmation(string Message, Action Apply);

public sealed partial class SharedDataEditorWorkspace
{
    public IEnumerable<(int Id, string Name)> AutomaticTacticChoices(int formationId)
    {
        var assigned = GetFormation(formationId).Tactics?.AutomaticTactics ?? [];
        return (Definitions.Military?.Tactics ?? [])
            .Where(t => t.Effect == TacticEffect.Martial && (Catalog.TacticDefinitions.ContainsKey(t.Id) || assigned.Contains(t.Id)))
            .Select(t => (t.Id, MilitaryTacticName(t.Id)));
    }

    private string MilitaryFormationName(int id) => Catalog.FormationDefinitions.GetValueOrDefault(id)?.Name ?? $"阵形 ID {id}";
    private string MilitaryTacticName(int id) => Catalog.TacticDefinitions.GetValueOrDefault(id)?.Name ?? $"兵法 ID {id}";

    private static ImmutableArray<TacticRule> ChangeFormationCompatibility(ImmutableArray<TacticRule> tactics, int formationId,
        Func<TacticRule, bool> applies, bool enabled = true)
    {
        ImmutableArray<TacticRule>.Builder? updated = null;
        for (int i = 0; i < tactics.Length; i++)
        {
            var tactic = tactics[i];
            var compatible = tactic.CompatibleFormations;
            if (!applies(tactic) || compatible.Contains(formationId) == enabled) continue;
            updated ??= tactics.ToBuilder();
            updated[i] = tactic with { CompatibleFormations = enabled ? compatible.Add(formationId).Sort() : compatible.Remove(formationId) };
        }
        return updated?.MoveToImmutable() ?? tactics;
    }

    private MilitaryEditConfirmation? ApplyMilitaryEdit(ScenarioDefinitions candidate)
    {
        var military = candidate.Military!;
        if (military.CompanionTactics is not { } presets)
        {
            Definitions = candidate;
            return null;
        }
        var fallback = presets.NavalFallback;
        var suppressed = presets.SuppressedNavalTactic;
        FormationRule? Formation(int id) => military.Formations.FirstOrDefault(f => f.Id == id);
        TacticRule? Tactic(int id) => military.Tactics.FirstOrDefault(t => t.Id == id);
        List<string> conflicts = [];
        if (fallback is not null && !fallback.IsValidFor(Formation(fallback.FormationId), Tactic(fallback.PreferredTacticId), Tactic(fallback.FallbackTacticId)))
        {
            conflicts.Add($"「{MilitaryFormationName(fallback.FormationId)}」的水军后备预设（首选「{MilitaryTacticName(fallback.PreferredTacticId)}」，后备「{MilitaryTacticName(fallback.FallbackTacticId)}」）");
            fallback = null;
        }
        if (suppressed is not null && !suppressed.IsValidFor(Formation(suppressed.FormationId), Tactic(suppressed.TacticId)))
        {
            conflicts.Add($"「{MilitaryFormationName(suppressed.FormationId)}」的禁用自动兵法预设（「{MilitaryTacticName(suppressed.TacticId)}」）");
            suppressed = null;
        }
        if (conflicts.Count == 0)
        {
            Definitions = candidate;
            return null;
        }
        var opened = Definitions;
        var resolved = military with { CompanionTactics = presets with { NavalFallback = fallback, SuppressedNavalTactic = suppressed } };
        return new("这项修改与以下优化伴侣预设冲突：\n" + string.Join('\n', conflicts), () =>
        {
            if (!ReferenceEquals(opened, Definitions))
                throw new InvalidDataException("资料已改变，请重新应用这项修改。");
            Definitions = candidate with { Military = resolved };
        });
    }

    private void ValidateFormationEdit(MilitaryRulesDefinition military, FormationRule previous, FormationRule formation)
    {
        int id = formation.Id;
        string name = MilitaryFormationName(id);
        var companion = military.CompanionCombat;
        bool exchangesBonuses = UsesFormation(companion?.LinkBonusExchange, id) || UsesFormation(companion?.SnipingBonusExchange, id);
        bool siege = companion is not null && (companion.SiegeTowerFormationIds.Contains(id) ||
            companion.SiegeProficiency?.FormationIds.Contains(id) == true);
        if (formation.TravelMode != previous.TravelMode)
        {
            List<string> roles = [];
            if (military.BasicNavalFormationId == id) roles.Add("基础船型");
            if (military.DefaultDeploymentFormationId == id) roles.Add("默认出征阵形");
            if (UsesFormation(military.ConstructionFormations, id)) roles.Add("建设部队阵形");
            if (UsesFormation(military.TransportFormations, id)) roles.Add("运输部队阵形");
            if (companion?.NavalTraining.Any(t => t.FormationId == id) == true) roles.Add("优化伴侣水军训练");
            if (exchangesBonuses) roles.Add("优化伴侣阵形加成交换");
            if (siege) roles.Add("优化伴侣攻城规则");
            var ai = Definitions.OriginalAi.Military;
            if (ai.Formations.Values.Contains(id) || ai.NavalPriority.Contains(id)) roles.Add("电脑选阵策略");
            if (roles.Count > 0)
                throw new InvalidDataException($"阵形「{name}」用于{string.Join('、', roles)}，这些规则要求其当前行军方式。");
        }
        if (previous.Combat is not null && formation.Combat is null)
        {
            if (military.UnformedFormationId == id)
                throw new InvalidDataException($"阵形「{name}」用于无阵形作战，需要战斗系数。");
            if (siege)
                throw new InvalidDataException($"阵形「{name}」用于优化伴侣攻城规则，需要战斗系数。");
        }
        if (formation.Attack is not null && formation.Combat is null)
            throw new InvalidDataException($"阵形「{name}」的普通攻击需要战斗系数。");
        if (previous.Tactics is not null && formation.Tactics is null && exchangesBonuses)
            throw new InvalidDataException($"阵形「{name}」用于优化伴侣阵形加成交换，需要兵法发动配置。");
        if (formation.Tactics is { } profile)
        {
            if (!profile.AutomaticTactics.IsEmpty && profile.AutomaticOpportunityChance is null)
                throw new InvalidDataException($"请为阵形「{name}」启用自动兵法阶段并设置发动机会。");
            if (profile.AutomaticTactics.Distinct().Count() != profile.AutomaticTactics.Length)
                throw new InvalidDataException($"阵形「{name}」的自动兵法清单有重复项。");
            foreach (int tacticId in profile.AutomaticTactics)
                ValidateReference(tacticId, "自动兵法", t => t.Effect == TacticEffect.Martial);
        }
        ValidateReference(formation.RequiredTacticId, "前置阵形技术", t => t.Effect == TacticEffect.FormationTechnology);
        ValidateReference(formation.AutomaticTacticLearningId, "自动兵法学习", t => t.Category is not null);
        ValidateReference(formation.CaptureTacticLearningId, "俘获兵法学习", t => t.Category is not null);

        void ValidateReference(int? tacticId, string field, Func<TacticRule, bool> allowed)
        {
            if (tacticId is int value && !military.Tactics.Any(t => t.Id == value && allowed(t)))
                throw new InvalidDataException($"阵形「{name}」的{field}引用了已不存在或类型不符的「{MilitaryTacticName(value)}」。");
        }
    }

    private static bool UsesFormation(FormationBonusExchange? exchange, int id) => exchange?.FirstId == id || exchange?.SecondId == id;
    private static bool UsesFormation(FixedUnitFormations? formations, int id) => formations?.LandFormationId == id || formations?.NavalFormationId == id;
}
