using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Core.Domain;

public sealed record FacilityTacticPreset(int FacilityTypeId, FacilityTactics Tactics);
public sealed record NavalTacticReference(int FormationId, int TacticId)
{
    public bool IsValidFor(FormationRule? formation, TacticRule? tactic) =>
        formation is { TravelMode: TravelMode.Water, Tactics.AutomaticOpportunityChance: not null } &&
        tactic is { Effect: TacticEffect.Martial };
}

public sealed record NavalTacticFallback(int FormationId, int PreferredTacticId, int FallbackTacticId, int ContactRange)
{
    public bool IsValidFor(FormationRule? formation, TacticRule? preferred, TacticRule? fallback) =>
        ContactRange > 0 && PreferredTacticId != FallbackTacticId &&
        formation is { TravelMode: TravelMode.Water, Tactics.AutomaticOpportunityChance: not null } &&
        preferred is { Effect: TacticEffect.Martial } && formation.Tactics.AutomaticTactics.Contains(PreferredTacticId) &&
        fallback is { Effect: TacticEffect.Martial, AffectsFacilities: true };
}

/// <summary>Optional authored facility and ship tactics, selected without changing the base definitions.</summary>
public sealed record CompanionTacticPresets(
    [property: JsonRequired] ImmutableArray<FacilityTacticPreset> FacilityTactics,
    [property: JsonRequired] NavalTacticFallback? NavalFallback,
    [property: JsonRequired] NavalTacticReference? SuppressedNavalTactic)
{
    internal void Validate(IReadOnlyDictionary<int, FacilityRule> facilities,
        IReadOnlyDictionary<int, FormationRule> formations, IReadOnlyDictionary<int, TacticRule> tactics)
    {
        if (FacilityTactics.IsDefault || FacilityTactics.Select(p => p.FacilityTypeId).Distinct().Count() != FacilityTactics.Length)
            throw new ArgumentException("Invalid companion facility tactic presets.");
        foreach (var preset in FacilityTactics)
        {
            if (!facilities.TryGetValue(preset.FacilityTypeId, out var facility) || !facility.CanHostPersons || preset.Tactics is null)
                throw new ArgumentException("Invalid companion facility tactic reference.");
            preset.Tactics.Validate(tactics);
        }
        if (NavalFallback is { } fallback && !fallback.IsValidFor(formations.GetValueOrDefault(fallback.FormationId),
            tactics.GetValueOrDefault(fallback.PreferredTacticId), tactics.GetValueOrDefault(fallback.FallbackTacticId)))
            throw new ArgumentException("Invalid companion naval tactic fallback.");
        if (SuppressedNavalTactic is { } suppressed && !suppressed.IsValidFor(
            formations.GetValueOrDefault(suppressed.FormationId), tactics.GetValueOrDefault(suppressed.TacticId)))
            throw new ArgumentException("Invalid companion suppressed naval tactic.");
    }
}
