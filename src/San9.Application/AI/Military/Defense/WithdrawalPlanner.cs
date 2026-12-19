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
    MarchRiskEvaluator risks, BattlefieldAssessment battlefield, SiegeAssessment sieges, DefenseAssignments defenses, AssaultEstimate estimates,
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
            AiPermissions.PlayerForce(forces.World, forces.Owner);
        var eligible = forces.Recallable(assisted).ToArray();
        if (eligible.Length == 0) return;
        if (forces.Force.IsBarbarian)
        {
            foreach (var home in forces.Places.Where(forces.Fortified))
                foreach (var unit in eligible)
                {
                    if (!orders.More) return;
                    if (!_recalled.Contains(unit.Id) && BarbarianRecall(unit) && navigation.UnitTo(unit, home.Id) is not null)
                        Recall(unit, home.Id);
                }
            return;
        }

        // A returning column can only fill one shortage. Consider the earliest losses first,
        // then read the current balance after each accepted change of orders.
        var threatened = forces.Places.Where(h => (forces.Fortified(h) || defenses.HarborStronghold(h)) &&
            battlefield.Pressure(h.Id).Length > 0)
            .OrderBy(h => sieges.Forecast(h).FallDays).ThenBy(h => h.Id).ToArray();
        foreach (var home in threatened)
        {
            if (!orders.More) break;
            var attackers = battlefield.Pressure(home.Id);
            if (sieges.Withdrawing(home) || sieges.Forecast(home) is { Breach: true, WallDays: <= 3 }) continue;
            if (sieges.EmergencyReturn(home, attackers, eligible) is { } defender) Recall(defender, home.Id);
            if (!orders.More || defenses.NeedAt(home) is not { } need) continue;
            foreach (var candidate in Reinforcements(eligible, need))
            {
                if (!orders.More || defenses.NeedAt(home) is not { } current) break;
                if (candidate.Days <= current.Deadline && candidate.Unit.Soldiers + (long)candidate.Unit.Wounded <= current.Space)
                    Recall(candidate.Unit, home.Id);
            }
        }
        if (orders.More) EndDistantPursuits(eligible);
        if (orders.More) ReviewAttacks(eligible);
        if (orders.Submitted > 0 && !orders.Campaigns.IsEmpty)
            orders.Campaigns = [.. orders.Campaigns.Select(c => c.Underway ? c.FollowOrders(forces.World, forces.Corps) : c).OfType<Campaign>()];
    }

    private bool Protecting(UnitState unit) =>
        unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackUnit, UnitId: int id } order &&
        forces.GetUnit(id) is { } enemy && forces.DeploymentCandidate(enemy) &&
        navigation.ProjectedOrder(enemy) is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int place } &&
        forces.GetSettlement(place)?.OwnerId == forces.Owner && navigation.ArrivesWithin(unit, order, ResponseDays);

    private IEnumerable<(UnitState Unit, int Days)> Reinforcements(UnitState[] eligible, ReliefNeed need)
    {
        var options = new List<(UnitState Unit, int Days)>();
        foreach (var unit in eligible)
        {
            if (_recalled.Contains(unit.Id) || unit.Order?.Kind is MilitaryOrderKind.Return or MilitaryOrderKind.Transport ||
                RetreatBuildingTarget(unit)?.Id == need.Place.Id || Protecting(unit)) continue;
            var travel = forces.Rules.Travel(unit);
            if (travel.OptimisticDays(travel.AreaAt(unit.Position), forces.Rules.SettlementArea(need.Place)) > need.Deadline ||
                navigation.UnitTo(unit, need.Place.Id) is not { HostileBuilding: false, Obstacle: false } route ||
                route.Days > need.Deadline) continue;
            options.Add((unit, route.Days));
        }
        return options.OrderBy(c => c.Days).ThenByDescending(c => c.Unit.ServicePlaceId == need.Place.Id)
            .ThenByDescending(c => Math.Min(c.Unit.Soldiers, need.Shortage)).ThenBy(c => c.Unit.Id);
    }

    private void EndDistantPursuits(UnitState[] eligible)
    {
        MilitaryEngagementSnapshot? engagements = null;
        foreach (var unit in eligible)
        {
            if (!orders.More) return;
            if (_recalled.Contains(unit.Id) || unit.ServicePlaceId is not int id ||
                forces.GetSettlement(id) is not { } home || !forces.Direct(home) || !CanReceive(home) || !forces.Fortified(home) ||
                unit.Order?.UnitId is not int target || forces.GetUnit(target) is not { IsEmbedded: false } ||
                Protecting(unit) || sieges.Withdrawing(home) ||
                (engagements ??= MilitaryEngagementQuery.Capture(forces.World, forces.Rules)).Units.Contains(unit.Id)) continue;
            if (navigation.UnitTo(unit, id) is { Days: >= ReinforcementWindow }) Recall(unit, id);
        }
    }

    private void ReviewAttacks(UnitState[] eligible)
    {
        var attacks = new SortedDictionary<int, List<int>>();
        foreach (var unit in eligible.OrderBy(u => u.Id))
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

            if (!attacks.TryGetValue(id, out var columns)) attacks.Add(id, columns = []);
            columns.Add(unit.Id);
        }

        foreach (var (id, columns) in attacks)
        {
            if (!orders.More) break;
            var target = forces.GetSettlement(id)!;
            var review = new SiegeReview(forces, navigation, battlefield, sieges, target,
                sieges.GarrisonStrength(target), estimates.PolicyFor(target));
            review.Run(columns, orders, Withdraw);
        }
    }

    private bool Withdraw(UnitState unit, int target)
    {
        if (navigation.RetreatDestination(unit, forces.Policies(), CanWithdrawTo) is not int home ||
            !Recall(unit, home)) return false;
        if (!forces.World.Units.Any(u => forces.Direct(u) && Active(u) &&
            u.Order is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == target))
            orders.AbandonedTargets = orders.AbandonedTargets.Add(target);
        return true;

        bool CanWithdrawTo(SettlementState place, Route route) =>
            !_attempted.Contains((unit.Id, place.Id)) && !sieges.Withdrawing(place) &&
            (battlefield.Pressure(place.Id).Length == 0 ||
                sieges.Forecast(place).FallDays > Math.Min(route.Days, ReinforcementWindow));
    }

    private bool Recall(UnitState unit, int home)
    {
        if (_recalled.Contains(unit.Id) || !_attempted.Add((unit.Id, home))) return false;
        if (!orders.Redirect(unit.Id, new(MilitaryOrderKind.Return, null, home), forces.Policies())) return false;
        _recalled.Add(unit.Id);
        return true;
    }

    private Route? MarchRoute(UnitState unit, MilitaryOrder order) => unit.ActiveWaypoint is { } via
        ? navigation.RouteVia(unit, order, via, unit.Id) : navigation.RouteTo(unit, order, unit.Id);

    private MarchRisk? FieldRisk(UnitState unit, int target, Route route) =>
        risks.AssessMarch(unit.Morale, target, route, unit.FormationId!.Value, unit.NavalFormationId, unit.Soldiers,
            unit.CommanderId is int id && forces.Abilities.TryGetValue(id, out var skill) ? skill.Leadership : 0,
            departureDelay: unit.DepartureDaysRemaining);

    private bool CanOpenRoad(UnitState unit, SettlementState blocker, int arrival)
    {
        var need = estimates.Assess(blocker, estimates.PolicyFor(blocker), arrival);
        return unit.Soldiers >= need.Minimum && !need.TooLate(arrival, directed: false);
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
        Withdraw(unit, target.Id);
        return true;

        GameCommand Redirect(MilitaryOrder objective, WorldPosition? via) => orders.Command((key, owner, sequence) =>
            new OrderUnitCommand(key, owner, sequence, unit.Id, objective) { Waypoint = via, ConfirmAttack = true });
    }
}
