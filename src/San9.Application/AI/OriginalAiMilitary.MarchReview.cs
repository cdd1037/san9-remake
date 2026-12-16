using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private Route? MarchRoute(UnitState unit, MilitaryOrder order) => unit.ActiveWaypoint is { } via
        ? RouteVia(unit, order, via, unit.Id) : RouteTo(unit, order, unit.Id);

    private MarchRisk? FieldRisk(UnitState unit, int target, Route route) =>
        AssessMarch(unit.Morale, target, route, unit.FormationId!.Value, unit.NavalFormationId, unit.Soldiers,
            unit.CommanderId is int id && Abilities.TryGetValue(id, out var skill) ? skill.Leadership : 0,
            departureDelay: unit.DepartureDaysRemaining);

    private bool CanPass(UnitState unit, SettlementState target, Route path, MarchRisk? risk)
    {
        if (risk is null) return true;
        if (risk.Loss >= unit.Soldiers) return false;
        var exposure = new WaveExposure();
        exposure.Add(risk, 0, unit.Soldiers);
        var policy = PolicyFor(target);
        if (exposure.EffectiveCredit(unit.Soldiers, policy, ApproachingCover) > 0) return true;
        foreach (var escort in World.Units)
        {
            if (escort.Id == unit.Id || !Active(escort) || !Direct(escort) || escort.ContactTarget is not null ||
                escort.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackSettlement } order ||
                order.SettlementId != target.Id || MarchRoute(escort, order) is not { Obstacle: false, HostileBuilding: false } route ||
                Math.Abs(route.Days + escort.DepartureDaysRemaining - path.Days) > ReinforcementWindow ||
                FieldRisk(escort, target.Id, route) is not { } other) continue;
            exposure.Add(other, escort.DepartureDaysRemaining, Math.Max(0, escort.Soldiers - other.Loss), escort: true);
        }
        return exposure.EffectiveCredit(unit.Soldiers, policy, ApproachingCover) > 0;
    }

    // Only an advancing column in a live campaign reaches this point, after emergency returns.
    // Daily reactions, contact and an explicit order this turn take precedence.
    private bool ReconsiderApproach(UnitState unit, MilitaryOrder order, SettlementState target, OriginalAiCampaign operation)
    {
        var path = MarchRoute(unit, order);
        SettlementState? blocker = null;
        MarchRisk? risk = null;
        // The formation was selected for a planned breach. An ordinary obstacle
        // on that route does not invalidate it. A hostile garrison still can.
        if (path is { HostileBuilding: false } && (!path.Obstacle || Breaching(unit.FormationId) ||
            HasRole(unit.FormationId, OriginalAiFormationRole.Catapult)))
        {
            risk = FieldRisk(unit, target.Id, path);
            if (CanPass(unit, target, path, risk)) return false;
            blocker = risk?.Strongest?.Battery.Site;
        }
        else if (InterveningOrder(unit, order)?.SettlementId is int id)
            blocker = engine.GetSettlement(id);
        else if (path is null) return false; // Congestion or an incomplete estimate alone does not justify recall.

        if (Obstruction(blocker, risk) is { } danger)
        {
            // A previous waypoint may itself be the blocked leg. Compare an ordinary direct order as well.
            var end = rules.SettlementArea(target);
            var alternatives = Flanks(unit.Position, end.Position, danger.Area, danger.Reach, rules.Travel(unit));
            GameCommand? best = null;
            int earliest = int.MaxValue;
            void Consider(WorldPosition? via)
            {
                if (unit.ActiveWaypoint == via) return;
                var route = via is { } point ? RouteVia(unit, order, point, unit.Id) : RouteTo(unit, order, unit.Id);
                if (route is not { Obstacle: false, HostileBuilding: false } || route.Days >= earliest ||
                    !CanPass(unit, target, route, FieldRisk(unit, target.Id, route))) return;
                var command = Redirect(order, via);
                if (!Legal(command)) return;
                best = command;
                earliest = route.Days;
            }
            if (unit.ActiveWaypoint is not null) Consider(null);
            foreach (var point in alternatives) Consider(point);
            if (best is not null) { Send(best); return true; }
        }

        // Open the road only against the original opponent. A moving column cannot
        // silently change a different column's objective or inherit a third party war.
        if (blocker is { OwnerId: not null } && blocker.OwnerId == target.OwnerId && Target(blocker) &&
            !Obstacle(blocker) && !World.Units.Any(u => u.Id != unit.Id && Direct(u) && Active(u) && u.Order == order))
        {
            var step = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, blocker.Id);
            if (RouteTo(unit, step, unit.Id) is { Obstacle: false, HostileBuilding: false } route &&
                unit.Soldiers + Committed(blocker, route.Days + ReinforcementWindow).Total >=
                    PolicyFor(blocker).MinimumWave(Defense(blocker)) &&
                CanPass(unit, blocker, route, FieldRisk(unit, blocker.Id, route)) && Legal(Redirect(step, null)))
            {
                if (Send(Redirect(step, null)))
                    Campaigns = Campaigns.Replace(operation, operation with { TargetId = blocker.Id });
                return true;
            }
        }
        Withdraw(unit);
        return true;

        GameCommand Redirect(MilitaryOrder objective, WorldPosition? via) => Command((key, owner, sequence) =>
            new OrderUnitCommand(key, owner, sequence, unit.Id, objective) { Waypoint = via, ConfirmAttack = true });
    }
}
