using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static partial class MilitaryPolicies
{
    // Newly selected enemies are distinct from an explicit attack or a commander's decision to keep chasing.
    private static bool CanSelectMarchTarget(UnitState unit, UnitState other) => unit.Policies.Pursue || !other.AutonomousReturn;

    internal static void ResolvePursuit(WorldMutation world, MilitaryRulebook rules, List<DomainEvent> events)
    {
        foreach (int id in world.OrderedUnits.Select(u => u.Id).ToArray())
        {
            var unit = world.Units[id];
            if (unit.EffectiveOrder?.UnitId is not int targetId || !world.Units.TryGetValue(targetId, out var target) ||
                !target.AutonomousReturn || !CanRespond(unit, rules)) continue;
            bool primary = unit.Order?.UnitId == targetId;
            // A policy change can also end an existing interception after the one-time response has expired.
            bool cancelInterception = !primary && unit.EngagementTargetId == targetId && !unit.Policies.Pursue;
            if (!target.PursuitResponsePending && !cancelInterception) continue;
            if (unit.ContactTarget is null && unit.EngagementTargetId is null &&
                MilitaryEngagements.FindTarget(world, unit, rules) is null) continue;
            if (Commander(world, unit) is not { } leader) continue;
            bool reckless = leader.Personality == 0;
            bool pursue = unit.Policies.Pursue ? primary || reckless :
                primary && reckless && !UnitPolicyQueries.NearbyEnemies(world, unit, rules, rules.PolicyRadius)
                    .Any(other => other.IsSettlement || other.Id != targetId);
            if (pursue)
                Respond(world, unit, unit.Policies.Pursue ? UnitPolicyResponse.PursueOrdered :
                    UnitPolicyResponse.PursueDespiteOrders, target.CommanderId, events);
            else if (primary)
                DecidePostAction(world, unit, leader, rules, events, targetId);
            else
            {
                Engage(world, unit, null, events, "pursuit-resume");
                Respond(world, unit, UnitPolicyResponse.ResumeOrders, target.CommanderId, events);
            }
        }
    }
}
