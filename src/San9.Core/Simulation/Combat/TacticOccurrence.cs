using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Combat identities and response inputs at activation, before damage, growth or removal.</summary>
public sealed record TacticOccurrence(BattleObjectContext Source, BattleObjectContext Target,
    int? SourceFormationId, int? TargetFormationId, UnitCondition TargetCondition,
    int? ResistanceOfficerId, int? IntelligenceOfficerId, int? CounterOfficerId, bool DefensiveFormation)
{
    [System.Text.Json.Serialization.JsonRequired]
    public ImmutableArray<int> SourceMemberIds { get; init; } = [];

    internal static TacticOccurrence Capture(WorldMutation world, BattleSource source, MilitaryOrder target,
        TacticRule tactic, MilitaryRulebook military, TreasureRulebook? treasures = null)
    {
        var (defenders, formation, _, counterId) = IntelligenceTactics.Defense(world, target, tactic.Effect, military,
            treasures ?? TreasureRulebook.Empty);
        var targetSource = new BattleSource(target.UnitId ?? target.SettlementId!.Value, target.UnitId is null);
        var sourceUnit = source.IsSettlement ? null : world.Units[source.Id];
        var targetUnit = target.UnitId is int id ? world.Units[id] : null;
        var condition = targetUnit?.Condition ?? (world.Settlements[target.SettlementId!.Value].ConfusionDaysRemaining > 0
            ? UnitCondition.Confused : UnitCondition.Normal);
        var sourceContext = BattleObjectContext.Capture(world, source);
        return new(sourceContext, BattleObjectContext.Capture(world, targetSource),
            sourceUnit is null ? null : military.Formation(sourceUnit).Id,
            targetUnit is null ? null : military.Formation(targetUnit).Id, condition,
            defenders.MaxBy(p => tactic.Category is int category ? p.TacticProficiencies[category] : 0)?.Id,
            defenders.MaxBy(p => world.Abilities(p).Intelligence)?.Id,
            counterId, formation?.ConfusionResistanceChance > 0)
        {
            SourceMemberIds = source.IsSettlement ? sourceContext.CommanderId is int commander ? [commander] : [] :
                world.ServingUnitMembers(source.Id).OrderBy(p => p.Id).Select(p => p.Id).ToImmutableArray()
        };
    }
}
