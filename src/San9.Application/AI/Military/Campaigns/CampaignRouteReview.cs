using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Military.Offense;
using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Campaigns;

internal sealed class CampaignRouteReview(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, AssaultEstimate estimates, MarchApproach approaches, AiGroup group)
{
    private Route? MarchRoute(UnitState unit, MilitaryOrder order) => unit.ActiveWaypoint is { } via
        ? navigation.RouteVia(unit, order, via, unit.Id) : navigation.RouteTo(unit, order, unit.Id);

    private MarchRisk? FieldRisk(UnitState unit, int target, Route route) =>
        risks.AssessMarch(unit.Morale, target, route, unit.FormationId!.Value, unit.NavalFormationId, unit.Soldiers,
            unit.CommanderId is int id && forces.Abilities.TryGetValue(id, out var skill) ? skill.Leadership : 0,
            departureDelay: unit.DepartureDaysRemaining);

    private bool CanOpenRoad(UnitState unit, SettlementState blocker, int arrival)
    {
        var need = estimates.Assess(blocker, estimates.PolicyFor(blocker, group), arrival, opening: true);
        return need.Satisfied(unit.Soldiers, unit.Soldiers, arrival, directed: false);
    }

    private bool CanPass(UnitState unit, SettlementState target, Route path, MarchRisk? risk)
    {
        if (risk is null) return true;
        if (risk.Loss >= unit.Soldiers) return false;
        var exposure = new WaveExposure();
        exposure.Add(risk, 0, unit.Soldiers);
        var policy = estimates.PolicyFor(target);
        if (exposure.EffectiveCredit(unit.Soldiers, policy, approaches.ApproachingCover) > 0) return true;
        foreach (var escort in forces.World.Units)
        {
            if (escort.Id == unit.Id || !Active(escort) || !forces.Direct(escort) || escort.ContactTarget is not null ||
                escort.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackSettlement } order ||
                order.SettlementId != target.Id || MarchRoute(escort, order) is not { Obstacle: false, HostileBuilding: false } route ||
                Math.Abs(route.Days + escort.DepartureDaysRemaining - path.Days) > ReinforcementWindow ||
                FieldRisk(escort, target.Id, route) is not { } other) continue;
            exposure.Add(other, escort.DepartureDaysRemaining, Math.Max(0, escort.Soldiers - other.Loss), escort: true);
        }
        return exposure.EffectiveCredit(unit.Soldiers, policy, approaches.ApproachingCover) > 0;
    }

    // Only an advancing column in a live campaign reaches this point, after emergency returns.
    // Daily reactions, contact and an explicit order this turn take precedence.
    internal bool Reconsider(UnitState unit, MilitaryOrder order, SettlementState target, Campaign operation,
        Func<UnitState, int, bool> withdraw)
    {
        var path = MarchRoute(unit, order);
        SettlementState? blocker = null;
        MarchRisk? risk = null;
        // The formation was selected for a planned breach. An ordinary obstacle
        // on that route does not invalidate it. A hostile garrison still can.
        if (path is { HostileBuilding: false } && (!path.Obstacle || forces.Breaching(unit.FormationId) ||
            forces.HasRole(unit.FormationId, AiFormationRole.Catapult)))
        {
            risk = FieldRisk(unit, target.Id, path);
            if (CanPass(unit, target, path, risk)) return false;
            blocker = risk?.Strongest?.Battery.Site;
        }
        else if (navigation.InterveningOrder(unit, order)?.SettlementId is int id)
            blocker = forces.GetSettlement(id);
        else if (path is null) return false; // Congestion or an incomplete estimate alone does not justify recall.

        if (approaches.Obstruction(blocker, risk) is { } danger)
        {
            // A previous waypoint may itself be the blocked leg. Compare an ordinary direct order as well.
            var end = forces.Rules.SettlementArea(target);
            var alternatives = approaches.Flanks(unit.Position, end.Position, danger.Area, danger.Reach, forces.Rules.Travel(unit));
            GameCommand? best = null;
            int earliest = int.MaxValue;
            void Consider(WorldPosition? via)
            {
                if (unit.ActiveWaypoint == via) return;
                var route = via is { } point ? navigation.RouteVia(unit, order, point, unit.Id) : navigation.RouteTo(unit, order, unit.Id);
                if (route is not { Obstacle: false, HostileBuilding: false } || route.Days >= earliest ||
                    !CanPass(unit, target, route, FieldRisk(unit, target.Id, route))) return;
                var command = Redirect(order, via);
                if (!orders.Legal(command)) return;
                best = command;
                earliest = route.Days;
            }
            if (unit.ActiveWaypoint is not null) Consider(null);
            foreach (var point in alternatives) Consider(point);
            if (best is not null) { orders.Send(best); return true; }
        }

        // Open the road only against the original opponent. A moving column cannot
        // silently change a different column's objective or inherit a third party war.
        if (operation.Pending.IsEmpty && blocker is { OwnerId: not null } && blocker.OwnerId == target.OwnerId && forces.Target(blocker) &&
            !orders.AbandonedTargets.Contains(blocker.Id) && !navigation.Obstacle(blocker) &&
            !forces.World.Units.Any(u => u.Id != unit.Id && forces.Direct(u) && Active(u) && u.Order == order))
        {
            var step = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, blocker.Id);
            if (navigation.RouteTo(unit, step, unit.Id) is { Obstacle: false, HostileBuilding: false } route &&
                CanOpenRoad(unit, blocker, route.Days) &&
                CanPass(unit, blocker, route, FieldRisk(unit, blocker.Id, route)) && orders.Legal(Redirect(step, null)))
            {
                if (orders.Send(Redirect(step, null)))
                    orders.Campaigns = orders.Campaigns.Replace(operation, operation with { TargetId = blocker.Id });
                return true;
            }
        }
        withdraw(unit, target.Id);
        return true;

        GameCommand Redirect(MilitaryOrder objective, WorldPosition? via) => orders.Command((key, owner, sequence) =>
            new OrderUnitCommand(key, owner, sequence, unit.Id, objective) { Waypoint = via, ConfirmAttack = true });
    }
}
