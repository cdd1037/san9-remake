using San9.Application.AI.Military;
using San9.Core.Domain;

namespace San9.Application.AI.Strategy;

internal sealed partial class StrategyActions
{
    private sealed record Front(HashSet<int> Incoming, HashSet<int> Outgoing);

    private IEnumerable<UnitState> Assaults() => World.Units.Where(u => MilitaryCriteria.Active(u) && u.Soldiers > 0 &&
        u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: not null });

    private Front Fighting(AiState state)
    {
        var front = new Front([], []);
        foreach (var unit in Assaults())
        {
            int? target = World.Settlements.FirstOrDefault(s => s.Id == unit.EffectiveOrder!.SettlementId)?.OwnerId;
            if (target == Owner && unit.OwnerId != Owner) front.Incoming.Add(unit.OwnerId);
            if (unit.OwnerId == Owner && target is int other && other != Owner) front.Outgoing.Add(other);
        }
        foreach (var campaign in state.Campaigns)
            if (campaign.ForceId == Owner && campaign.Underway && campaign.OpponentId is int opponent)
                front.Outgoing.Add(opponent);
        return front;
    }

    private bool NeedsHelp(int enemy, Front front)
    {
        // MissionOpponents has already restricted explicit orders to their lawful target.
        if (World.Simulation.Tasks.Any(t => t.ForceId == Owner && t.Gift?.TargetForceId == enemy)) return false;
        return front.Incoming.Contains(enemy) || front.Outgoing.Contains(enemy) ||
            Corps.Delegation is DefeatForceDelegation or CaptureSettlementDelegation ||
            World.Simulation.Alliance is { } alliance && alliance.TargetForceId == enemy && alliance.MemberForceIds.Contains(Owner);
    }

    private bool AlreadyAttacking(int force, int target) =>
        Assaults().Any(u => u.OwnerId == force && u.EffectiveOrder!.SettlementId == target);

    private bool NegotiatingPeace(int recipient) => World.Simulation.Tasks.Any(t => t.ForceId == Owner &&
        (t.Gift?.TargetForceId == recipient || t.Surrender?.TargetForceId == recipient));

    private int GiftPriority(int recipient, Front front)
    {
        if (front.Incoming.Contains(recipient)) return 3;
        if (World.Simulation.Alliance is { } alliance && alliance.LeaderForceId == recipient &&
            alliance.MemberForceIds.Contains(Owner) && Assaults().Any(u => u.OwnerId == alliance.TargetForceId &&
                World.Settlements.Any(s => s.Id == u.EffectiveOrder!.SettlementId && s.OwnerId == recipient))) return 2;
        if (front.Incoming.Count == 0 && front.Outgoing.Count == 0) return 0;

        // Only buy a quiet flank when the neighbor has a local advantage and
        // enough troops for a city garrison and a sortie.
        return World.Settlements.Any(s => s.OwnerId == recipient && s.Kind == SettlementKind.City &&
            !s.IsDormant && !s.IsDestroyed && s.Soldiers >= 20000 && Geography.Neighbors(s.Id).Any(n =>
                n.OwnerId == Owner && World.Settlements.Any(home => home.Id == n.Id && home.Soldiers < s.Soldiers))) ? 1 : 0;
    }
}
