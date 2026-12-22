using San9.Application.AI.Military.Intelligence;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military;

// Strategic strength, minimum executable wave and desired commitment are separate percentages.
internal readonly record struct AssaultPolicy(int AdvantagePercent, int MinimumPercent,
    int DemandPercent, OfficerState? Leader = null)
{
    internal long Advantage(long defense) => defense * AdvantagePercent / 100 + 1;
    internal long MinimumWave(long defense) => (defense * MinimumPercent + 99) / 100;
}

// Keep the corps objectives from strategic preparation.
// Re-evaluate the commander, alliances and target ownership against the current snapshot.
internal sealed class OffensiveStrategy(CorpsForces forces, BattlefieldAssessment battlefield,
    AiCorpsState strategy)
{
    internal int? TargetForceId { get; } = strategy.TargetForceId;
    internal int? TargetSettlementId { get; } = strategy.TargetSettlementId;

    internal AssaultPolicy PolicyFor(SettlementState target)
    {
        if (target.Kind != SettlementKind.City && battlefield.Coalition(target) &&
            forces.World.Simulation.AttackRequests.Any(r => r.RequestedForceId == forces.Owner && r.RemainingXun > 0 &&
                r.TargetSettlementId == target.Id && r.TargetForceId == target.OwnerId))
            return new(75, 50, 200);
        if (forces.Force.IsBarbarian) return new(forces.Aggressive ? 100 : 125, 40, 200);
        var leader = forces.DecisionMaker;
        if (forces.Aggressive) return new(100, 40, 170, leader);
        AssaultPolicy policy = leader?.Personality switch
        {
            0 => new(105, 60, 170, leader),
            2 => new(125, 80, 190, leader),
            3 => new(140, 90, 220, leader),
            _ => new(115, 70, 200, leader)
        };
        int reduction = PlayerAttack(forces.Companion.PlayerAttackBias).AdvantageReduction;
        if (reduction == 0 || !forces.PlayerOpponent(target.OwnerId)) return policy;
        return policy with { AdvantagePercent = Math.Max(100, policy.AdvantagePercent - reduction) };
    }
}
