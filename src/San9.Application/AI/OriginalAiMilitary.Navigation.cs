using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // Read effective orders independently of display settings. Never change the real order.
    private MilitaryOrder? ProjectedOrder(UnitState unit)
    {
        var order = unit.EffectiveOrder;
        if (!FieldUnit(unit) || unit.EngagementTargetId is not null || unit.ContactTarget is not null ||
            order?.Kind is not (MilitaryOrderKind.Move or MilitaryOrderKind.AttackUnit or MilitaryOrderKind.AttackSettlement) ||
            !StrategicOpponent(unit.OwnerId)) return order;
        if (orders.TryGetValue(unit.Id, out var cached)) return cached;
        return orders[unit.Id] = InterveningOrder(unit, order) ?? order;
    }

    private MilitaryOrder? InterveningOrder(UnitState unit, MilitaryOrder order)
    {
        MapOccupancy? destination = order.UnitId is int targetUnit
            ? engine.GetUnit(targetUnit) is { } unitTarget
                ? new(unitTarget.Position, rules.UnitFootprint(unitTarget)) : null
            : order.SettlementId is int targetId
                ? engine.GetSettlement(targetId) is { IsDestroyed: false, IsDormant: false } target
                    ? rules.SettlementArea(target) : null
                : order.Position is { } position ? new(position, new(1, 1)) : null;
        if (destination is null) return null;
        foreach (int id in Geography.Crossings(planning.TerrainRoutes, rules.Travel(unit), unit.Position,
            unit.ActiveWaypoint, destination.Value, order.Kind != MilitaryOrderKind.Move, ref paths))
        {
            if (engine.GetSettlement(id) is not { } building) continue;
            if (Obstacle(building) || id != order.SettlementId && building.OwnerId is int owner &&
                OriginalAiStrategy.IsOpponent(World, unit.OwnerId, owner))
                return new(MilitaryOrderKind.AttackSettlement, null, id);
        }
        return null;
    }

    private bool Obstacle(SettlementState s) => rules.TryPlace(s, out var place) &&
        place.FacilityTypeId is int type && Policy.RouteObstacleFacilityIds.Contains(type);

    private sealed record Route(int Days, ImmutableArray<MapCell> Cells, bool Slow, bool Water, bool Obstacle,
        SettlementState? Blocker, bool HostileRegion, bool EndsOnWater)
    {
        internal bool HostileBuilding => Blocker is not null;
        public int CellCount => Cells.Length;
        internal bool CrossesGarrison { get; init; }
    }

    private Route? RouteTo(UnitState unit, MilitaryOrder order, int? moving = null)
    {
        Refresh();
        var key = (unit, order, moving);
        if (routes.TryGetValue(key, out var cached)) return cached;
        paths++;
        var planned = unit.EffectiveOrder == order && unit.ActiveWaypoint is null
            ? unit : unit.WithMilitaryOrder(order, unit.Policies, null);
        var path = Navigation.Estimate(planned, moving);
        if (path.Status == RouteReachability.Incomplete) { incomplete = true; return null; }
        return routes[key] = path.Status == RouteReachability.Reachable && path.Days is int days
            ? InspectRoute(unit.OwnerId, order, path.Cells, days) : null;
    }

    private Route InspectRoute(int owner, MilitaryOrder order, ImmutableArray<MapCell> cells, int days)
    {
        var geography = Geography;
        bool slow = false, water = false, obstacle = false, hostileRegion = false;
        SettlementState? blocker = null;
        bool garrison = false;
        int? targetRegion = order.UnitId is int targetUnit
            ? engine.GetUnit(targetUnit) is { } target ? rules.RegionAt(target.Position) : null
            : order.SettlementId;
        bool Hostile(SettlementState s) => s.OwnerId is int other && other != owner &&
            (owner == Owner ? StrategicOpponent(other) : OriginalAiStrategy.IsOpponent(World, owner, other));
        foreach (var cell in cells)
        {
            var point = MapCoordinates.Center(cell);
            if (!slow && content.Military is { } map) slow = Policy.SlowTerrainIds.Contains(map.TerrainIds[cell.Y * map.Width + cell.X]);
            water |= rules.Map.IsWater(point);
            if (geography.BuildingAt(cell) is int id && engine.GetSettlement(id) is { } building)
            {
                obstacle |= Obstacle(building);
                if (blocker is null && id != targetRegion && Hostile(building)) blocker = building;
            }
            if (!hostileRegion && order.Kind is MilitaryOrderKind.Transport or MilitaryOrderKind.Return &&
                rules.RegionAt(point) is int region && engine.GetSettlement(region) is { IsDestroyed: false, IsDormant: false } place)
                hostileRegion = Hostile(place);
            if (!garrison && days + 9 > ReinforcementWindow && order.Kind == MilitaryOrderKind.AttackSettlement &&
                rules.RegionAt(point) is int district && district != targetRegion &&
                engine.GetSettlement(district) is { Soldiers: >= 20000 } guard && Hostile(guard) && Fortified(guard))
                garrison = true;
        }
        return new(days, cells, slow, water, obstacle, blocker, hostileRegion,
            water && rules.Map.IsWater(MapCoordinates.Center(cells[^1]))) { CrossesGarrison = garrison };
    }

    private Route? RouteFrom(SettlementState source, int land, int? naval, MilitaryOrder order,
        UnitPolicies? policies = null, uint soldiers = 1)
    {
        var unit = Departure(source, land, naval, policies ?? new(), soldiers);
        return unit is null ? null : RouteTo(unit, order);
    }

    private UnitState? Departure(SettlementState source, int land, int? naval, UnitPolicies policies, uint soldiers)
    {
        Refresh();
        // Different formations and troop counts can share exactly the same speed and movement geometry.
        var key = (source.Id, rules.Travel(land, naval, soldiers), policies);
        if (!departures.TryGetValue(key, out var unit))
        {
            var start = Navigation.DeploymentPosition(source, land, naval, Owner, policies, soldiers);
            unit = start is { } position ? new(0, Owner, position, soldiers)
                { FormationId = land, NavalFormationId = naval, Policies = policies } : null;
            departures.Add(key, unit);
        }
        return unit;
    }

    private int TravelEstimate(SettlementState source, SettlementState target, (int Land, int? Naval) pair) =>
        rules.Travel(pair.Land, pair.Naval).OptimisticDays(rules.SettlementArea(source), rules.SettlementArea(target));

    private RouteCostEstimate Connection(SettlementState source, SettlementState target, UnitTravel travel)
    {
        paths++;
        var connections = source.Facility is null && target.Facility is null
            ? scenarioRules.CampaignRoutes : planning.TerrainRoutes.TemporarySites;
        return connections.Between(travel, rules.Place(source).Position, rules.SettlementArea(target));
    }

    private bool ArrivesWithin(UnitState unit, MilitaryOrder order, int days)
    {
        if (unit.DepartureDaysRemaining > days) return false;
        // A return ends anywhere inside the destination cells. Even an
        // unobstructed route must reach that boundary before it can contribute.
        if (order.Kind is MilitaryOrderKind.Return or MilitaryOrderKind.Transport &&
            order.SettlementId is int id && engine.GetSettlement(id) is { } home)
        {
            var travel = rules.Travel(unit);
            if (travel.OptimisticDays(travel.AreaAt(unit.Position), rules.SettlementArea(home).CoveringCells()) >
                days - unit.DepartureDaysRemaining) return false;
        }
        if (unit.ActiveWaypoint is null)
            return RouteTo(unit, order, unit.Id) is { } route && route.Days <= days - unit.DepartureDaysRemaining;
        return WaypointArrival(unit) <= days;
    }

    // A new order forecast clears waypoints. Existing commitments must actually travel both legs.
    private int? WaypointArrival(UnitState unit)
    {
        Refresh();
        if (waypointArrivals.TryGetValue(unit.Id, out int? days)) return days;
        paths++;
        var arrival = new MilitaryArrivalForecast(World, rules).Estimate(unit.Id);
        if (arrival.Status == ArrivalEstimateStatus.Incomplete) incomplete = true;
        return waypointArrivals[unit.Id] = arrival.Status == ArrivalEstimateStatus.Known ? arrival.Days : null;
    }
}
