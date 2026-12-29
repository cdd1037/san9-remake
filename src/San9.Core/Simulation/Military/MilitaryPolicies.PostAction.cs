using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static partial class MilitaryPolicies
{
    private const int MaximumPostActionTravelDays = 8;

    internal static void ResolvePostAction(WorldMutation world, UnitState unit, MilitaryRulebook rules, List<DomainEvent> events,
        MapObjectReference? completedTarget)
    {
        if (!unit.AwaitingPostAction || unit.IsEmbedded || unit.IsPersonnel || unit.FormationId is null ||
            unit.Condition is not (UnitCondition.Normal or UnitCondition.HighSpirits)) return;
        if (Commander(world, unit) is not { } leader)
        {
            MilitaryOrders.ReturnAfterTask(world, unit, rules, events, "post-action-return");
            return;
        }
        DecidePostAction(world, unit, leader, rules, events, completedTarget is { IsSettlement: false } target ? target.Id : null);
    }

    // A declined pursuit completes a live attack. Replace it directly so the order change retains its previous target.
    private static void DecidePostAction(WorldMutation world, UnitState unit, OfficerState leader, MilitaryRulebook rules,
        List<DomainEvent> events, int? completedUnitId)
    {
        var route = new MilitaryRouteQueryContext(world, rules);
        // ChangeOrder discards the old march's remaining budget, including when pursuit ends mid-mission.
        var departure = unit.MovementRemainder == 0 ? unit : unit with { MovementRemainder = 0 };
        var area = MilitaryCombat.Area(unit, rules);
        var candidate = UnitPolicyQueries.ActiveFieldUnits(world)
            .Where(other => other.Id != unit.Id && other.Id != completedUnitId && CanSelectMarchTarget(unit, other) &&
                other.Soldiers > 0 && other.Morale > 0 && MilitaryDiplomacy.AutomaticEnemy(world, unit.OwnerId, other.OwnerId) &&
                area.IntersectsExpanded(MilitaryCombat.Area(other, rules), rules.PolicyRadius) &&
                MilitaryOrders.ValidMission(world, unit, Attack(other), rules))
            .OrderBy(other => area.DistanceTo(MilitaryCombat.Area(other, rules)))
            .FirstOrDefault(other => route.Estimate(departure.WithMilitaryOrder(Attack(other), unit.Policies, null), unit.Id)
                is { Status: RouteReachability.Reachable, Days: <= MaximumPostActionTravelDays });
        bool permitted = unit.Policies.AttackAfterAction;
        if (candidate is not null && UnitPolicyDecisions.Attack(permitted, leader.Personality,
            UnitPolicyQueries.StrengthRatio(world, unit, candidate)))
        {
            MilitaryOrders.ChangeOrder(world, unit, Attack(candidate), events, "post-action-attack");
            Respond(world, world.Units[unit.Id], permitted ? UnitPolicyResponse.PostActionAttackOrdered :
                UnitPolicyResponse.PostActionAttackDespiteOrders, candidate.CommanderId, events);
            return;
        }
        var response = candidate is null ? UnitPolicyResponse.PostActionNoTarget :
            permitted ? UnitPolicyResponse.PostActionAvoidDespiteOrders : UnitPolicyResponse.PostActionReturnOrdered;
        bool returned = MilitaryOrders.ReturnAfterTask(world, unit, rules, events, "post-action-return");
        RespondToReturn(world, unit.Id, response, candidate?.CommanderId, events, returned);
    }
}
