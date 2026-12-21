using System.Collections.Immutable;

namespace San9.Core.Domain;

public sealed partial class MilitaryRulebook
{
    public FacilityTactics? FacilityTacticProfile(SettlementState settlement, CompanionSettings? companion = null)
    {
        if (!TryPlace(settlement, out var place) || place.FacilityTypeId is not int type) return null;
        return companion?.UseFacilityTacticPreset == true && CompanionTactics is { } presets &&
            presets.FacilityTactics.FirstOrDefault(p => p.FacilityTypeId == type) is { } preset
            ? preset.Tactics : Facilities[type].Tactics;
    }

    public ImmutableArray<int> AutomaticTacticIds(FormationRule formation, CompanionSettings companion)
    {
        var ids = formation.Tactics?.AutomaticTactics ?? [];
        if (companion.EnableNavalTacticFallback && CompanionTactics?.NavalFallback is { } fallback &&
            formation.Id == fallback.FormationId && !ids.Contains(fallback.FallbackTacticId))
            ids = ids.Add(fallback.FallbackTacticId);
        if (companion.SuppressAdvancedNavalTactic && CompanionTactics?.SuppressedNavalTactic is { } suppressed &&
            formation.Id == suppressed.FormationId)
            ids = ids.Remove(suppressed.TacticId);
        return ids;
    }

    public int TacticLinkMultiplier(FormationRule formation, CompanionSettings companion)
    {
        var exchange = companion.RedistributeFormationTacticBonuses ? CompanionCombat?.LinkBonusExchange : null;
        int? other = exchange is null ? null : formation.Id == exchange.FirstId ? exchange.SecondId :
            formation.Id == exchange.SecondId ? exchange.FirstId : null;
        return (other is int id ? Formations[id] : formation).Tactics?.LinkMultiplier ?? 0;
    }

    public bool SupportsTactic(TacticRule tactic, FormationRule formation, CompanionSettings companion) =>
        tactic.CompatibleFormations.Contains(formation.Id) || companion.EnableNavalTacticFallback &&
        CompanionTactics?.NavalFallback is { } fallback && fallback.FormationId == formation.Id && fallback.FallbackTacticId == tactic.Id;

    // Eligibility at the target. Unit contact distance still depends on the live attacker's footprint.
    public TacticRule? ResolveAttackTactic(TacticRule tactic, FormationRule formation, CompanionSettings companion,
        WorldPosition position, bool facility)
    {
        bool Allowed(TacticRule rule) => SupportsTactic(rule, formation, companion) && (!facility || rule.AffectsFacilities);
        if (!Allowed(tactic)) return null;
        if (tactic.Effect == TacticEffect.TrapSelection)
        {
            if (TrapAt(position) is not { } trap || !Allowed(trap)) return null;
            tactic = trap;
        }
        if (tactic.Category is null || tactic.Effect is not (TacticEffect.Martial or TacticEffect.Confusion or
            TacticEffect.Defection or TacticEffect.Illusion or TacticEffect.Taunt or TacticEffect.Sorcery or TacticEffect.Trap))
            return null;
        if (tactic.TargetTerrain != TacticTargetTerrain.Any &&
            (facility || Map.IsWater(position) != (tactic.TargetTerrain == TacticTargetTerrain.Water))) return null;
        return facility && TacticContactRange(tactic, formation, companion) is not null ? null : tactic;
    }

    public int? TacticContactRange(TacticRule tactic, FormationRule formation, CompanionSettings companion) =>
        companion.EnableNavalTacticFallback && CompanionTactics?.NavalFallback is { } fallback &&
        fallback.FormationId == formation.Id && fallback.PreferredTacticId == tactic.Id
            ? fallback.ContactRange : tactic.ContactRange;
}
