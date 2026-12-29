using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static partial class MilitaryPolicies
{
    internal static void ApproachDay(WorldMutation world, MilitaryRulebook? rules, List<DomainEvent> events,
        IReadOnlyList<MilitaryMovement.Arrival>? arrivals = null)
    {
        if (rules is null) return;
        foreach (int id in world.OrderedUnits.Select(u => u.Id).ToArray())
        {
            var unit = world.Units[id];
            if (unit.IsEmbedded || unit.IsPersonnel || unit.FormationId is null) continue;
            var visible = UnitPolicyQueries.VisibleForeignCombatants(world, unit, rules).ToArray();
            var enemies = visible.Where(actor => !actor.IsSettlement).Select(actor => world.Units[actor.Id])
                .Where(other => MilitaryDiplomacy.ApproachEnemy(world, unit, other.OwnerId) &&
                    (CanSelectMarchTarget(unit, other) || MilitaryContacts.CanStrike(world, unit, other, rules))).ToArray();
            bool newlyVisible = unit.ApproachNotificationPending;
            bool pending = enemies.Length == 0;
            if (newlyVisible != pending)
            {
                unit = unit with { ApproachNotificationPending = pending };
                world.Replace(unit);
            }
            if (enemies.Length == 0 || !CanRespond(unit, rules) || Commander(world, unit) is not { } leader ||
                MilitaryEngagements.Engaged(world, unit, rules)) continue;

            // A visible objective prevents redirection, but still allows a passing shot.
            bool keepCourse = UnitPolicyQueries.Target(world, unit.Order, rules) is { } primary && visible.Contains(primary) ||
                UnitPolicyQueries.Target(world, unit.EffectiveOrder, rules) is { } current && visible.Contains(current);
            var candidates = keepCourse ? enemies.Where(other => !CanSelectMarchTarget(unit, other)) : enemies;
            var candidate = candidates.MaxBy(other => CombatMath.PolicyTargetPriority(
                MilitaryCombat.Strength(world, other), Commander(world, other)?.Status == OfficerStatus.Ruler));
            if (candidate is null) continue;
            bool contactOnly = !CanSelectMarchTarget(unit, candidate);
            if (contactOnly && (MilitaryContacts.HasAttack(world, unit, rules) || arrivals?.Any(a => a.UnitId == id) == true)) continue;
            bool permitted = unit.Policies.AttackApproachingEnemies;
            if (!UnitPolicyDecisions.Attack(permitted, leader.Personality, UnitPolicyQueries.StrengthRatio(world, unit, candidate)))
            {
                if (newlyVisible) Respond(world, unit, permitted ? UnitPolicyResponse.AvoidDespiteOrders :
                    UnitPolicyResponse.AvoidOrdered, candidate.CommanderId, events);
                continue;
            }
            if (contactOnly) MilitaryContacts.StartPassingAttack(world, unit, candidate);
            else Engage(world, unit, candidate.Id, events, "enemy-approach");
            if (!contactOnly || newlyVisible) Respond(world, unit, permitted ? UnitPolicyResponse.AttackOrdered :
                UnitPolicyResponse.AttackDespiteOrders, candidate.CommanderId, events);
        }
    }
}
