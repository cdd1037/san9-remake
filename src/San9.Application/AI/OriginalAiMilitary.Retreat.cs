using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private bool ClearRetreatPressureRoute(SettlementState home, UnitState unit)
    {
        var travel = rules.Travel(unit);
        paths++;
        var route = planning.TerrainRoutes.FindRouteIntoRange(travel.Map, rules.Place(home).Position,
            new(unit.Position, rules.UnitFootprint(unit)), travel.Shape, travel.Mode);
        if (!route.Reachable) return false;
        var geography = Geography;
        return !route.Steps.Any(point => geography.BuildingAt(MapCoordinates.Cell(point)) is int id &&
            engine.GetSettlement(id) is { } building && (Obstacle(building) || id != home.Id &&
                building.OwnerId is int owner && OriginalAiStrategy.IsOpponent(World, unit.OwnerId, owner)));
    }

    private SettlementState? RetreatBuildingTarget(UnitState unit)
    {
        SettlementState? Building(MilitaryOrder? order) => order?.SettlementId is int id &&
            engine.GetSettlement(id) is { IsDestroyed: false, IsDormant: false } place ? place : null;
        return Building(ProjectedOrder(unit)) ?? Building(unit.Order);
    }

    private bool BarbarianRecall(UnitState unit)
    {
        if (unit.Order?.Kind is not (MilitaryOrderKind.Move or MilitaryOrderKind.AttackUnit or MilitaryOrderKind.AttackSettlement)) return false;
        var target = RetreatBuildingTarget(unit);
        if (target is not null)
            return target.Kind == SettlementKind.City && target.Soldiers < 10000 &&
                !World.Simulation.Controls.Any(c => c.Kind == ControllerKind.Player && c.ForceId == target.OwnerId);
        return unit.Order?.UnitId is not int targetUnit || engine.GetUnit(targetUnit) is not { Soldiers: > 0 };
    }

    private void Retreat()
    {
        bool assisted = context.ControllerId == CorpsControl.ControllerId(corpsId) &&
            World.Simulation.Controls.Any(c => c.ForceId == Owner && c.Kind == ControllerKind.Player);
        var eligible = World.Units.Where(u => Direct(u) && Departed(u) && (!assisted || !u.CommandedThisXun) &&
            u.Condition is UnitCondition.Normal or UnitCondition.HighSpirits).ToArray();
        if (eligible.Length == 0) return;
        var processed = new HashSet<int>();
        foreach (var home in Places.Where(Fortified))
        {
            if (!More || processed.Count == eligible.Length) break;
            var available = processed.Count == 0 ? eligible : eligible.Where(u => !processed.Contains(u.Id)).ToArray();
            if (Force.IsBarbarian)
            {
                foreach (var unit in available.Where(BarbarianRecall).Where(u => UnitTo(u, home.Id) is not null).ToArray())
                {
                    if (!More) break;
                    Recall(unit, home.Id); processed.Add(unit.Id);
                }
                continue;
            }
            var p = Pressure(home.Id);
            // Extra troops cannot repair a breach. Leave nearby field teams on their targets.
            if (p.Any(u => Breaching(u.FormationId)) && Forecast(home) is { Breach: true, WallDays: <= 3 }) continue;
            if (EmergencyReturn(home, p, available) is { } defender)
            {
                processed.Add(defender.Id);
                Recall(defender, home.Id);
                if (!More) break;
                available = available.Where(u => u.Id != defender.Id).ToArray();
            }
            var pressure = p.Select(u => u.Id).ToHashSet();
            if (mainAttacks.TryGetValue(home.Id, out var actual))
                foreach (var attacker in actual) pressure.Add(attacker.Id);
            bool Protecting(UnitState unit) => unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackUnit, UnitId: int id } &&
                engine.GetUnit(id) is { } enemy && DeploymentCandidate(enemy) &&
                ProjectedOrder(enemy) is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int place } &&
                engine.GetSettlement(place)?.OwnerId == Owner && ArrivesWithin(unit, unit.EffectiveOrder, ResponseDays);
            MilitaryEngagementSnapshot? engagements = null;
            bool ThirdCandidate(UnitState unit) => unit.ServicePlaceId == home.Id &&
                unit.Order?.UnitId is int target && engine.GetUnit(target) is { IsEmbedded: false } &&
                !(engagements ??= MilitaryEngagementQuery.Capture(World, rules)).Units.Contains(unit.Id);
            // Only the third group can recall units once both garrison targets are met.
            long firstBudget = home.Soldiers, halfPressure = p.Sum(u => (long)u.Soldiers) / 2;
            bool needsFirst = firstBudget < halfPressure;
            bool needsMiddle = pressure.Count > 0 && home.Soldiers < 26000;
            bool FirstCandidate(UnitState u) => needsFirst && u.ServicePlaceId == home.Id &&
                !(ProjectedOrder(u)?.UnitId is int target && pressure.Contains(target));
            bool CouldReachSoon(UnitState u)
            {
                if (!needsMiddle) return false;
                var travel = rules.Travel(u);
                return travel.OptimisticDays(travel.AreaAt(u.Position), rules.SettlementArea(home)) < 10;
            }
            var candidates = available.Where(u => ((FirstCandidate(u) || CouldReachSoon(u)) &&
                    RetreatBuildingTarget(u)?.Id != home.Id) || ThirdCandidate(u))
                .Where(u => !Protecting(u))
                .Select(u => (Unit: u, Route: UnitTo(u, home.Id))).Where(c => c.Route is not null).ToArray();
            if (candidates.Length == 0) continue;
            var nearby = candidates.Where(c => needsMiddle && c.Route!.Days < 10 && RetreatBuildingTarget(c.Unit)?.Id != home.Id)
                .OrderBy(c => c.Route!.Days).ToArray();
            long threshold = nearby.Length == 0 ? 0 : 6000 + 4000L * p.Where(u =>
                ApproachDays(u, home.Id) < 5 && ClearRetreatPressureRoute(home, u)).Take(5).Count();
            var middle = home.Soldiers < threshold ? nearby : [];
            long middleBudget = home.Soldiers;
            if (middle.Length > 0)
                middleBudget += World.Units.Where(u => FieldUnit(u) && u.OwnerId == Owner &&
                    u.Condition is (UnitCondition.Normal or UnitCondition.HighSpirits) && u.Order?.Kind == MilitaryOrderKind.Return &&
                    RetreatBuildingTarget(u)?.Id == home.Id &&
                    UnitTo(u, home.Id) is { Days: < 10 }).Sum(u => u.Soldiers + (long)u.Wounded / 2);
            var third = candidates.Where(c => ThirdCandidate(c.Unit) && c.Route!.Days >= 10).ToArray();
            var middleIds = middle.Select(c => c.Unit.Id).ToHashSet();
            var first = candidates.Where(c => !middleIds.Contains(c.Unit.Id) && FirstCandidate(c.Unit) &&
                RetreatBuildingTarget(c.Unit)?.Id != home.Id)
                .OrderBy(c => c.Route!.Days).ToArray();
            foreach (var c in middle)
            {
                if (!More || middleBudget >= threshold) break;
                if (!processed.Add(c.Unit.Id)) continue;
                long troops = c.Unit.Soldiers + (long)c.Unit.Wounded / 2;
                if (Recall(c.Unit, home.Id)) middleBudget += troops;
            }
            foreach (var c in third)
            {
                if (!More) break;
                if (processed.Add(c.Unit.Id)) Recall(c.Unit, home.Id);
            }
            foreach (var c in first)
            {
                if (!More || firstBudget >= halfPressure) break;
                if (!processed.Add(c.Unit.Id)) continue;
                if (Recall(c.Unit, home.Id)) firstBudget += c.Unit.Soldiers + (long)c.Unit.Wounded / 2;
            }
        }
        if (Force.IsBarbarian) return;
        if (More) ReviewAttacks(eligible, processed);
        if (submitted > 0 && !Campaigns.IsEmpty)
            Campaigns = [.. Campaigns.Select(c => c.Underway ? c.FollowOrders(World, Corps) : c).OfType<OriginalAiCampaign>()];
    }

    private void ReviewAttacks(UnitState[] eligible, HashSet<int> processed)
    {
        foreach (var unit in eligible)
        {
            if (!More) break;
            if (processed.Contains(unit.Id) || unit.CommandedThisXun || unit.DepartureDaysRemaining > 0 ||
                unit.Order is not { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int id } order ||
                unit.EffectiveOrder != order || engine.GetSettlement(id) is not { } target ||
                !Target(target) || Coalition(target) ||
                World.Simulation.AttackRequests.Any(r => r.RequestedForceId == Owner && r.TargetSettlementId == id &&
                    r.RemainingXun > 0)) continue;

            if (unit.ContactTarget is null && !unit.ActiveEngagement && !unit.PassiveEngagement &&
                Campaigns.FirstOrDefault(c => c.Underway && c.TargetId == id && c.OpponentId == target.OwnerId) is { } operation &&
                ReconsiderApproach(unit, order, target, operation)) continue;
            if (target.OwnerId is null || target.Morale < 20 || target.Durability <= target.MaxDurability / 5) continue;

            // Use a lower threshold for breaking off than for starting an attack. A single siege force
            // that is already firing safely or an approaching relief wave can justify continuing.
            long defense = Defense(target);
            long floor = PolicyFor(target).MinimumWave(defense) * 3 / 5;
            floor += defense * (Math.Max(0, 50 - unit.Morale) / 5) / 100;
            if (unit.Soldiers >= floor || OrderQuery.IsUnansweredSiege(unit.Id, id)) continue;
            int eta = unit.ActiveWaypoint is null ? RouteTo(unit, order, unit.Id)?.Days ?? 0 : WaypointArrival(unit) ?? 0;
            if (Committed(target, eta + ReinforcementWindow).Total >= floor) continue;
            Withdraw(unit);
        }
    }

    private void Withdraw(UnitState unit)
    {
        var retreat = Navigation.AttackRetreat(unit with { Policies = Policies() },
            Corps.IsRoot ? Corps.Id : null, CanWithdrawTo, Geography.FireMap(rules));
        paths += retreat.Searches;
        incomplete |= retreat.Incomplete;
        if (retreat.Destination is int home) Recall(unit, home);
    }

    private bool CanWithdrawTo(SettlementState place, MilitaryRouteEstimate route)
    {
        if (route.Days is not int days || Withdrawing(place)) return false;
        if (Pressure(place.Id, Advanced).Length > 0 && Forecast(place).FallDays <=
            Math.Min(days, ReinforcementWindow)) return false;
        var order = new MilitaryOrder(MilitaryOrderKind.Return, null, place.Id);
        return InspectRoute(Owner, order, route.Cells, days) is { Obstacle: false, HostileBuilding: false };
    }

    private bool Recall(UnitState unit, int home) => Send(Command((id, owner, sequence) =>
        new OrderUnitCommand(id, owner, sequence, unit.Id, new(MilitaryOrderKind.Return, null, home)) { Policies = Policies() }));
}
