using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Military.Offense;
using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Defense;

internal sealed class WithdrawalPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, BattlefieldAssessment battlefield, SiegeAssessment sieges, AssaultEstimate estimates,
    MarchApproach approaches)
{
    private readonly HashSet<int> _recalled = [];
    private readonly HashSet<(int UnitId, int HomeId)> _attempted = [];

    private SettlementState? RetreatBuildingTarget(UnitState unit)
    {
        SettlementState? Building(MilitaryOrder? order) => order?.SettlementId is int id &&
            forces.GetSettlement(id) is { IsDestroyed: false, IsDormant: false } place ? place : null;
        return Building(navigation.ProjectedOrder(unit)) ?? Building(unit.Order);
    }

    private bool BarbarianRecall(UnitState unit)
    {
        if (unit.Order?.Kind is not (MilitaryOrderKind.Move or MilitaryOrderKind.AttackUnit or MilitaryOrderKind.AttackSettlement)) return false;
        var target = RetreatBuildingTarget(unit);
        if (target is not null)
            return target.Kind == SettlementKind.City && target.Soldiers < 10000 &&
                !forces.World.Simulation.Controls.Any(c => c.Kind == ControllerKind.Player && c.ForceId == target.OwnerId);
        return unit.Order?.UnitId is not int targetUnit || forces.GetUnit(targetUnit) is not { Soldiers: > 0 };
    }

    internal void Retreat()
    {
        bool assisted = orders.Context.ControllerId == CorpsControl.ControllerId(forces.CorpsId) &&
            forces.World.Simulation.Controls.Any(c => c.ForceId == forces.Owner && c.Kind == ControllerKind.Player);
        var eligible = forces.World.Units.Where(u => forces.Direct(u) && Departed(u) && (!assisted || !u.CommandedThisXun) &&
            u.Condition is UnitCondition.Normal or UnitCondition.HighSpirits).ToArray();
        if (eligible.Length == 0) return;
        foreach (var home in forces.Places.Where(forces.Fortified))
        {
            if (!orders.More || _recalled.Count == eligible.Length) break;
            var available = _recalled.Count == 0 ? eligible : eligible.Where(u => !_recalled.Contains(u.Id)).ToArray();
            if (forces.Force.IsBarbarian)
            {
                foreach (var unit in available.Where(BarbarianRecall).Where(u => navigation.UnitTo(u, home.Id) is not null).ToArray())
                {
                    if (!orders.More) break;
                    Recall(unit, home.Id);
                }
                continue;
            }
            var p = battlefield.Pressure(home.Id);
            // Extra troops cannot repair a breach. Leave nearby field teams on their targets.
            if (p.Any(u => forces.Breaching(u.FormationId)) && sieges.Forecast(home) is { Breach: true, WallDays: <= 3 }) continue;
            // Keep both kinds of pressure from the same revision, even if the recall succeeds.
            var main = battlefield.MainAttackers(home.Id);
            if (sieges.EmergencyReturn(home, p, available) is { } defender)
            {
                Recall(defender, home.Id);
                if (!orders.More) break;
                available = available.Where(u => u.Id != defender.Id).ToArray();
            }
            var pressure = p.Select(u => u.Id).ToHashSet();
            foreach (var attacker in main) pressure.Add(attacker.Id);
            bool Protecting(UnitState unit) => unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackUnit, UnitId: int id } &&
                forces.GetUnit(id) is { } enemy && forces.DeploymentCandidate(enemy) &&
                navigation.ProjectedOrder(enemy) is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int place } &&
                forces.GetSettlement(place)?.OwnerId == forces.Owner && navigation.ArrivesWithin(unit, unit.EffectiveOrder, ResponseDays);
            MilitaryEngagementSnapshot? engagements = null;
            bool ThirdCandidate(UnitState unit) => unit.ServicePlaceId == home.Id &&
                unit.Order?.UnitId is int target && forces.GetUnit(target) is { IsEmbedded: false } &&
                !(engagements ??= MilitaryEngagementQuery.Capture(forces.World, forces.Rules)).Units.Contains(unit.Id);
            // Only the third group can recall units once both garrison targets are met.
            long firstBudget = home.Soldiers, halfPressure = p.Sum(u => (long)u.Soldiers) / 2;
            bool needsFirst = firstBudget < halfPressure;
            bool needsMiddle = pressure.Count > 0 && home.Soldiers < 26000;
            bool FirstCandidate(UnitState u) => needsFirst && u.ServicePlaceId == home.Id &&
                !(navigation.ProjectedOrder(u)?.UnitId is int target && pressure.Contains(target));
            bool CouldReachSoon(UnitState u)
            {
                if (!needsMiddle) return false;
                var travel = forces.Rules.Travel(u);
                return travel.OptimisticDays(travel.AreaAt(u.Position), forces.Rules.SettlementArea(home)) < 10;
            }
            var candidates = available.Where(u => ((FirstCandidate(u) || CouldReachSoon(u)) &&
                    RetreatBuildingTarget(u)?.Id != home.Id) || ThirdCandidate(u))
                .Where(u => !Protecting(u))
                .Select(u => (Unit: u, Route: navigation.UnitTo(u, home.Id))).Where(c => c.Route is not null).ToArray();
            if (candidates.Length == 0) continue;
            var nearby = candidates.Where(c => needsMiddle && c.Route!.Days < 10 && RetreatBuildingTarget(c.Unit)?.Id != home.Id)
                .OrderBy(c => c.Route!.Days).ToArray();
            long threshold = nearby.Length == 0 ? 0 : 6000 + 4000L * p.Where(u =>
                navigation.ApproachDays(u, home.Id) < 5 && navigation.ClearRetreatPressureRoute(home, u)).Take(5).Count();
            var middle = home.Soldiers < threshold ? nearby : [];
            long middleBudget = home.Soldiers;
            if (middle.Length > 0)
                middleBudget += forces.World.Units.Where(u => FieldUnit(u) && u.OwnerId == forces.Owner &&
                    u.Condition is (UnitCondition.Normal or UnitCondition.HighSpirits) && u.Order?.Kind == MilitaryOrderKind.Return &&
                    RetreatBuildingTarget(u)?.Id == home.Id &&
                    navigation.UnitTo(u, home.Id) is { Days: < 10 }).Sum(u => u.Soldiers + (long)u.Wounded / 2);
            var third = candidates.Where(c => ThirdCandidate(c.Unit) && c.Route!.Days >= 10).ToArray();
            var middleIds = middle.Select(c => c.Unit.Id).ToHashSet();
            var first = candidates.Where(c => !middleIds.Contains(c.Unit.Id) && FirstCandidate(c.Unit) &&
                RetreatBuildingTarget(c.Unit)?.Id != home.Id)
                .OrderBy(c => c.Route!.Days).ToArray();
            foreach (var c in middle)
            {
                if (!orders.More || middleBudget >= threshold) break;
                long troops = c.Unit.Soldiers + (long)c.Unit.Wounded / 2;
                if (Recall(c.Unit, home.Id)) middleBudget += troops;
            }
            foreach (var c in third)
            {
                if (!orders.More) break;
                Recall(c.Unit, home.Id);
            }
            foreach (var c in first)
            {
                if (!orders.More || firstBudget >= halfPressure) break;
                if (Recall(c.Unit, home.Id)) firstBudget += c.Unit.Soldiers + (long)c.Unit.Wounded / 2;
            }
        }
        if (forces.Force.IsBarbarian) return;
        if (orders.More) ReviewAttacks(eligible);
        if (orders.Submitted > 0 && !orders.Campaigns.IsEmpty)
            orders.Campaigns = [.. orders.Campaigns.Select(c => c.Underway ? c.FollowOrders(forces.World, forces.Corps) : c).OfType<Campaign>()];
    }

    private void ReviewAttacks(UnitState[] eligible)
    {
        foreach (var unit in eligible)
        {
            if (!orders.More) break;
            if (_recalled.Contains(unit.Id) || unit.CommandedThisXun || unit.DepartureDaysRemaining > 0 ||
                unit.Order is not { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int id } order ||
                unit.EffectiveOrder != order || forces.GetSettlement(id) is not { } target ||
                !forces.Target(target) || battlefield.Coalition(target) ||
                forces.World.Simulation.AttackRequests.Any(r => r.RequestedForceId == forces.Owner && r.TargetSettlementId == id &&
                    r.RemainingXun > 0)) continue;

            if (unit.ContactTarget is null && !unit.ActiveEngagement && !unit.PassiveEngagement &&
                orders.Campaigns.FirstOrDefault(c => c.Underway && c.TargetId == id && c.OpponentId == target.OwnerId) is { } operation &&
                ReconsiderApproach(unit, order, target, operation)) continue;
            if (target.OwnerId is null || target.Morale < 20 || target.Durability <= target.MaxDurability / 5) continue;

            // Use a lower threshold for breaking off than for starting an attack. A single siege force
            // that is already firing safely or an approaching relief wave can justify continuing.
            long defense = battlefield.Defense(target);
            long floor = estimates.PolicyFor(target).MinimumWave(defense) * 3 / 5;
            floor += defense * (Math.Max(0, 50 - unit.Morale) / 5) / 100;
            if (unit.Soldiers >= floor || navigation.OrderQuery.IsUnansweredSiege(unit.Id, id)) continue;
            int eta = unit.ActiveWaypoint is null ? navigation.RouteTo(unit, order, unit.Id)?.Days ?? 0 : navigation.WaypointArrival(unit) ?? 0;
            if (battlefield.Committed(target, eta + ReinforcementWindow).Total >= floor) continue;
            Withdraw(unit);
        }
    }

    private void Withdraw(UnitState unit)
    {
        if (navigation.RetreatDestination(unit, (place, route) =>
            !_attempted.Contains((unit.Id, place.Id)) && CanWithdrawTo(place, route)) is int home) Recall(unit, home);
    }

    private bool CanWithdrawTo(SettlementState place, MilitaryRouteEstimate route)
    {
        if (route.Days is not int days || sieges.Withdrawing(place)) return false;
        if (battlefield.Pressure(place.Id, forces.Advanced).Length > 0 && sieges.Forecast(place).FallDays <=
            Math.Min(days, ReinforcementWindow)) return false;
        var order = new MilitaryOrder(MilitaryOrderKind.Return, null, place.Id);
        return navigation.InspectRoute(forces.Owner, order, route.Cells, days) is { Obstacle: false, HostileBuilding: false };
    }

    private bool Recall(UnitState unit, int home)
    {
        if (_recalled.Contains(unit.Id) || !_attempted.Add((unit.Id, home))) return false;
        if (!orders.Send(orders.Command((id, owner, sequence) =>
            new OrderUnitCommand(id, owner, sequence, unit.Id, new(MilitaryOrderKind.Return, null, home)) { Policies = forces.Policies() })))
            return false;
        _recalled.Add(unit.Id);
        return true;
    }

    private Route? MarchRoute(UnitState unit, MilitaryOrder order) => unit.ActiveWaypoint is { } via
        ? navigation.RouteVia(unit, order, via, unit.Id) : navigation.RouteTo(unit, order, unit.Id);

    private MarchRisk? FieldRisk(UnitState unit, int target, Route route) =>
        risks.AssessMarch(unit.Morale, target, route, unit.FormationId!.Value, unit.NavalFormationId, unit.Soldiers,
            unit.CommanderId is int id && forces.Abilities.TryGetValue(id, out var skill) ? skill.Leadership : 0,
            departureDelay: unit.DepartureDaysRemaining);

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
    private bool ReconsiderApproach(UnitState unit, MilitaryOrder order, SettlementState target, Campaign operation)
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
        if (blocker is { OwnerId: not null } && blocker.OwnerId == target.OwnerId && forces.Target(blocker) &&
            !navigation.Obstacle(blocker) && !forces.World.Units.Any(u => u.Id != unit.Id && forces.Direct(u) && Active(u) && u.Order == order))
        {
            var step = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, blocker.Id);
            if (navigation.RouteTo(unit, step, unit.Id) is { Obstacle: false, HostileBuilding: false } route &&
                unit.Soldiers + battlefield.Committed(blocker, route.Days + ReinforcementWindow).Total >=
                    estimates.PolicyFor(blocker).MinimumWave(battlefield.Defense(blocker)) &&
                CanPass(unit, blocker, route, FieldRisk(unit, blocker.Id, route)) && orders.Legal(Redirect(step, null)))
            {
                if (orders.Send(Redirect(step, null)))
                    orders.Campaigns = orders.Campaigns.Replace(operation, operation with { TargetId = blocker.Id });
                return true;
            }
        }
        Withdraw(unit);
        return true;

        GameCommand Redirect(MilitaryOrder objective, WorldPosition? via) => orders.Command((key, owner, sequence) =>
            new OrderUnitCommand(key, owner, sequence, unit.Id, objective) { Waypoint = via, ConfirmAttack = true });
    }
}
