using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Core.Domain;

public sealed record FacilityAttackModifier(bool UsesRockfallPower, int RangeBonus);
public sealed record FacilityAttackProfile(OrdinaryAttack? Attack, bool UsesRockfallPower);

public enum TacticTargetTerrain { Any, Land, Water }
public enum TacticAreaMode { FootprintDistance, ExpandedSourceFootprint, SourceCellDistance }

public readonly record struct TacticEffectArea(
    [property: JsonRequired] TacticAreaMode Mode,
    [property: JsonRequired] int Radius,
    [property: JsonRequired] int FacilityOpportunityBonus = 0);


public enum TacticEffect
{
    Martial, FormationTechnology, Construction, StoneFormation, CounterConfusion, CounterTrap,
    Confusion, TrapSelection, Trap, Defection, Illusion, Taunt, Inspire, Heal, Sorcery, FacilityAttack
}

public sealed record TacticRule(int Id, int? Category, TacticEffect Effect, int Power, int MinimumInterval,
    int TrainingRequirement, bool Selectable, bool AffectsFacilities, ImmutableArray<int> CompatibleFormations)
{
    [JsonIgnore] public bool IsOfficerTactic => Category is not null &&
        (Selectable || Effect is TacticEffect.FormationTechnology or TacticEffect.Construction or TacticEffect.StoneFormation);

    [JsonIgnore] public bool SupportsPreselection => Effect is TacticEffect.Martial or TacticEffect.Confusion or
        TacticEffect.TrapSelection or TacticEffect.Defection or TacticEffect.Illusion or TacticEffect.Taunt or
        TacticEffect.Inspire or TacticEffect.Heal or TacticEffect.Sorcery or TacticEffect.CounterConfusion or TacticEffect.CounterTrap;

    [JsonIgnore] public int MaximumPower => Effect switch
    {
        TacticEffect.Taunt => 9, TacticEffect.Defection => 29, TacticEffect.Illusion or TacticEffect.Sorcery => 32,
        TacticEffect.Trap or TacticEffect.Heal => 19, TacticEffect.Inspire => 14, _ => int.MaxValue
    };

    [JsonRequired, JsonPropertyName("effectRadius"), JsonConverter(typeof(TacticEffectAreaJsonConverter))]
    public TacticEffectArea EffectArea { get; init; }
    [JsonRequired] public bool CanRescuePrisoners { get; init; }
    [JsonRequired] public int? SnipingProficiencyCategory { get; init; }
    [JsonRequired] public int? ContactRange { get; init; }
    [JsonRequired] public TacticTargetTerrain TargetTerrain { get; init; }
    [JsonRequired] public FacilityAttackModifier? FacilityAttack { get; init; }
    internal void Validate(IReadOnlyDictionary<int, FormationRule> formations)
    {
        if (SnipingProficiencyCategory is < 0 or > 8 || SnipingProficiencyCategory is not null && Effect != TacticEffect.Martial)
            throw new ArgumentException("Invalid sniping proficiency category.");
        if (!Enum.IsDefined(TargetTerrain) || TargetTerrain != TacticTargetTerrain.Any && (Effect != TacticEffect.Martial || AffectsFacilities))
            throw new ArgumentException("Terrain restrictions require a martial unit target and a valid terrain setting.");
        if (!Enum.IsDefined(EffectArea.Mode) || EffectArea.Radius < 0 || EffectArea.FacilityOpportunityBonus < 0 ||
            EffectArea.FacilityOpportunityBonus > int.MaxValue - EffectArea.Radius ||
            EffectArea.FacilityOpportunityBonus != 0 && EffectArea.Mode != TacticAreaMode.SourceCellDistance ||
            EffectArea.Mode == TacticAreaMode.SourceCellDistance && Effect != TacticEffect.Heal ||
            EffectArea.Mode == TacticAreaMode.ExpandedSourceFootprint && Effect is not (TacticEffect.Illusion or TacticEffect.Sorcery))
            throw new ArgumentException("Invalid tactic effect area.");
        if (Id < 0 || CanRescuePrisoners && Effect != TacticEffect.Martial || ContactRange is <= 0 || ContactRange is not null && Effect != TacticEffect.Martial || Category is < 0 or > 8 || !Enum.IsDefined(Effect) || Power < 0 || MinimumInterval < 0 ||
            TrainingRequirement < 0 || CompatibleFormations.IsDefault ||
            CompatibleFormations.Distinct().Count() != CompatibleFormations.Length ||
            CompatibleFormations.Any(id => !formations.ContainsKey(id)) ||
            (Effect == TacticEffect.FacilityAttack) != (Category is null) ||
            (Effect == TacticEffect.FacilityAttack) != (FacilityAttack is not null) || FacilityAttack is { RangeBonus: < 0 } ||
            Selectable && !SupportsPreselection)
            throw new ArgumentException("Invalid tactic definition.");
        if (Power > MaximumPower)
            throw new ArgumentException("Tactic power produces an undefined effect divisor.");
    }
}
