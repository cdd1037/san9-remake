using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static partial class MilitaryPolicies
{
    internal static void ResolveRetreat(WorldMutation world, MilitaryRulebook rules, List<DomainEvent> events)
    {
        MilitaryThreatMap? buildings = null;
        foreach (int id in world.OrderedUnits.Select(unit => unit.Id).ToArray())
        {
            var unit = world.Units[id];
            if (unit.IsEmbedded || unit.IsPersonnel || unit.FormationId is null || unit.Order is null ||
                unit.AutonomousReturn || unit.Condition is not (UnitCondition.Normal or UnitCondition.HighSpirits) ||
                !MilitaryOrders.HasReturnObject(world, unit) || Commander(world, unit) is not { } leader) continue;
            if (unit.Order.Kind is MilitaryOrderKind.Return or MilitaryOrderKind.Transport &&
                unit.EngagementTargetId is null && unit.ContactTarget is null)
                continue;
            long opposingSoldiers = UnitPolicyQueries.Combatants(world, rules)
                .Where(source => (!source.IsSettlement || world.Settlements[source.Id] is { OwnerId: not null, CanHostPersons: true } &&
                    !MilitaryDiplomacy.Work(world, source.Id, rules)) &&
                    IsThreat(world, source, unit, rules) && Threatens(world, source, unit, rules))
                .Sum(source => (long)source.Soldiers(world));
            if (!UnitPolicyDecisions.Retreat(unit.Policies.AutonomousRetreat, leader.Personality, unit.Morale,
                    unit.Soldiers, opposingSoldiers)) continue;
            var response = unit.Policies.AutonomousRetreat
                ? unit.Morale < 4 * leader.Personality + 25 ? UnitPolicyResponse.RetreatOrdered : UnitPolicyResponse.RetreatOutnumbered
                : unit.Morale < 4 * (leader.Personality - 2) + 25 ? UnitPolicyResponse.RetreatLowMorale : UnitPolicyResponse.RetreatDespiteOrders;
            var retreat = RetreatFormation.Project(world, rules, unit, automatic: true);
            int? destination = null;
            if (unit.Order.Kind == MilitaryOrderKind.AttackSettlement && !world.Forces[unit.OwnerId].IsBarbarian)
            {
                var routes = new MilitaryRouteQueryContext(world, rules);
                buildings ??= new(rules, world.Settlements.Values);
                int? root = world.Corps.Values.SingleOrDefault(c => c.OwnerId == unit.OwnerId && c.IsRoot)?.Id;
                destination = routes.AttackRetreat(retreat, root, geography: buildings).Destination;
            }
            else if (unit.Order.Kind == MilitaryOrderKind.Return && rules.Purpose(unit.FormationId.Value) == UnitPurpose.Combat &&
                CorpsControl.IsPlayerRoot(world, unit.OwnerId, unit.CorpsId) && MilitaryOrders.ValidMission(world, retreat, unit.Order, rules))
            {
                // Breaking a temporary engagement must not redirect a player column away from its chosen refuge.
                destination = unit.Order.SettlementId;
            }
            bool returned = MilitaryOrders.Return(world, unit, rules, events, "autonomous-retreat", destination);
            if (returned) RetreatFormation.Apply(world, retreat, events);
            RespondToReturn(world, unit.Id, response, null, events, returned);
        }
    }

    private static bool IsThreat(WorldMutation world, BattleSource source, UnitState unit, MilitaryRulebook rules)
    {
        int owner = source.Owner(world);
        if (owner == unit.OwnerId) return false;
        if (MilitaryDiplomacy.AutomaticEnemy(world, unit.OwnerId, owner)) return true;
        var engagements = world.Engagements(rules);
        var subject = new BattleSource(unit.Id, false);
        return engagements.Target(source) == subject || engagements.Target(subject) == source;
    }

    private static bool Threatens(WorldMutation world, BattleSource source, UnitState target, MilitaryRulebook rules)
    {
        if (source.Soldiers(world) == 0) return false;
        int range = source.IsSettlement
            ? MilitaryCombat.FacilityRange(world, world.Settlements[source.Id], target, rules)
            : MilitaryCombat.UnitRange(world, world.Units[source.Id], Attack(target), rules);
        return range > 0 && source.Area(world, rules).IntersectsExpanded(MilitaryCombat.Area(target, rules), range);
    }
}
