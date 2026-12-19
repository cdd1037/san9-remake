using System.Collections.Immutable;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Navigation;

internal sealed class MilitaryNavigation(CorpsForces forces, TurnPlanningContext planning,
    ScenarioRules scenarioRules)
{
    private MilitaryRouteQueryContext? navigation;
    private MilitaryOrderQuery? orderQuery;
    private ConvoyCorridors? corridors;
    private readonly Dictionary<int, int?> waypointArrivals = [];
    private readonly Dictionary<(UnitState Unit, MilitaryOrder Order, int? MovingUnit), Route?> routes = [];
    private readonly Dictionary<(int Source, UnitTravel Travel, UnitPolicies Policies), UnitState?> departures = [];
    private readonly Dictionary<int, MilitaryOrder?> orders = [];

    private int paths;
    internal int PathQueries => paths;
    internal bool Incomplete { get; private set; }

    internal void BeginWork()
    {
        paths = 0;
        Incomplete = false;
    }

    internal void Invalidate(MilitaryChanges changes)
    {
        if (!changes.Routes) return;
        if (changes.Diplomacy || changes.Owner) corridors = null;
        navigation = null;
        orderQuery = null;
        waypointArrivals.Clear();
        routes.Clear();
        departures.Clear();
        orders.Clear();
    }

    internal int? RetreatDestination(UnitState unit, UnitPolicies policies, Func<SettlementState, Route, bool> accept)
    {
        var retreat = Navigation.AttackRetreat(unit with { Policies = policies },
            forces.Corps.IsRoot ? forces.Corps.Id : null, CanReach, forces.Geography.FireMap(forces.Rules));
        paths += retreat.Searches;
        Incomplete |= retreat.Incomplete;
        return retreat.Destination;

        bool CanReach(SettlementState place, MilitaryRouteEstimate path)
        {
            if (path.Days is not int days) return false;
            var route = InspectRoute(unit.OwnerId, new(MilitaryOrderKind.Return, null, place.Id), path.Cells, days);
            return !route.Obstacle && !route.HostileBuilding && accept(place, route);
        }
    }

    internal MilitaryOrderQuery OrderQuery => orderQuery ??= new(forces.World, forces.Rules);

    internal IReadOnlyList<RouteThreat> Threats(Route route, int target, int land, int? naval, uint soldiers,
        bool entering, int departureDelay) =>
        Navigation.Threats(forces.Owner, land, naval, soldiers, target, route.Cells, route.Days, entering,
            forces.Geography.FireMap(forces.Rules), departureDelay);

    private MilitaryRouteQueryContext Navigation => navigation ??= new(forces.World, forces.Rules);

    // Read effective orders independently of display settings. Never change the real order.
    internal MilitaryOrder? ProjectedOrder(UnitState unit)
    {
        var order = unit.EffectiveOrder;
        if (!FieldUnit(unit) || unit.EngagementTargetId is not null || unit.ContactTarget is not null ||
            order?.Kind is not (MilitaryOrderKind.Move or MilitaryOrderKind.AttackUnit or MilitaryOrderKind.AttackSettlement) ||
            !forces.StrategicOpponent(unit.OwnerId)) return order;
        if (orders.TryGetValue(unit.Id, out var cached)) return cached;
        return orders[unit.Id] = InterveningOrder(unit, order) ?? order;
    }

    internal MilitaryOrder? InterveningOrder(UnitState unit, MilitaryOrder order)
    {
        MapOccupancy? destination = order.UnitId is int targetUnit
            ? forces.GetUnit(targetUnit) is { } unitTarget
                ? new(unitTarget.Position, forces.Rules.UnitFootprint(unitTarget)) : null
            : order.SettlementId is int targetId
                ? forces.GetSettlement(targetId) is { IsDestroyed: false, IsDormant: false } target
                    ? forces.Rules.SettlementArea(target) : null
                : order.Position is { } position ? new(position, new(1, 1)) : null;
        if (destination is null) return null;
        foreach (int id in forces.Geography.Crossings(planning.TerrainRoutes, forces.Rules.Travel(unit), unit.Position,
            unit.ActiveWaypoint, destination.Value, order.Kind != MilitaryOrderKind.Move, ref paths))
        {
            if (forces.GetSettlement(id) is not { } building) continue;
            if (Obstacle(building) || id != order.SettlementId && building.OwnerId is int owner &&
                StrategyPlanner.IsOpponent(forces.World, unit.OwnerId, owner))
                return new(MilitaryOrderKind.AttackSettlement, null, id);
        }
        return null;
    }

    internal bool Obstacle(SettlementState s) => forces.Rules.TryPlace(s, out var place) &&
        place.FacilityTypeId is int type && forces.Policy.RouteObstacleFacilityIds.Contains(type);

    internal Route? RouteTo(UnitState unit, MilitaryOrder order, int? moving = null)
    {
        var key = (unit, order, moving);
        if (routes.TryGetValue(key, out var cached)) return cached;
        paths++;
        var planned = unit.EffectiveOrder == order && unit.ActiveWaypoint is null
            ? unit : unit.WithMilitaryOrder(order, unit.Policies, null);
        var path = Navigation.Estimate(planned, moving);
        if (path.Status == RouteReachability.Incomplete) { Incomplete = true; return null; }
        return routes[key] = path.Status == RouteReachability.Reachable && path.Days is int days
            ? InspectRoute(unit.OwnerId, order, path.Cells, days) : null;
    }

    internal Route InspectRoute(int owner, MilitaryOrder order, ImmutableArray<MapCell> cells, int days)
    {
        var geography = forces.Geography;
        bool slow = false, water = false, obstacle = false, hostileRegion = false;
        SettlementState? blocker = null;
        bool garrison = false;
        int? targetRegion = order.UnitId is int targetUnit
            ? forces.GetUnit(targetUnit) is { } target ? forces.Rules.RegionAt(target.Position) : null
            : order.SettlementId;
        bool Hostile(SettlementState s) => s.OwnerId is int other && other != owner &&
            (owner == forces.Owner ? forces.StrategicOpponent(other) : StrategyPlanner.IsOpponent(forces.World, owner, other));
        foreach (var cell in cells)
        {
            var point = MapCoordinates.Center(cell);
            if (!slow && forces.Content.Military is { } map) slow = forces.Policy.SlowTerrainIds.Contains(map.TerrainIds[cell.Y * map.Width + cell.X]);
            water |= forces.Rules.Map.IsWater(point);
            if (geography.BuildingAt(cell) is int id && forces.GetSettlement(id) is { } building)
            {
                obstacle |= Obstacle(building);
                if (blocker is null && id != targetRegion && Hostile(building)) blocker = building;
            }
            if (!hostileRegion && order.Kind is MilitaryOrderKind.Transport or MilitaryOrderKind.Return &&
                forces.Rules.RegionAt(point) is int region && forces.GetSettlement(region) is { IsDestroyed: false, IsDormant: false } place)
                hostileRegion = Hostile(place);
            if (!garrison && days + 9 > ReinforcementWindow && order.Kind == MilitaryOrderKind.AttackSettlement &&
                forces.Rules.RegionAt(point) is int district && district != targetRegion &&
                forces.GetSettlement(district) is { Soldiers: >= 20000 } guard && Hostile(guard) && forces.Fortified(guard))
                garrison = true;
        }
        return new(days, cells, slow, water, obstacle, blocker, hostileRegion,
            water && forces.Rules.Map.IsWater(MapCoordinates.Center(cells[^1]))) { CrossesGarrison = garrison };
    }

    internal Route? RouteFrom(SettlementState source, int land, int? naval, MilitaryOrder order,
        UnitPolicies? policies = null, uint soldiers = 1)
    {
        var unit = Departure(source, land, naval, policies ?? new(), soldiers);
        return unit is null ? null : RouteTo(unit, order);
    }

    private UnitState? Departure(SettlementState source, int land, int? naval, UnitPolicies policies, uint soldiers)
    {
        // Different formations and troop counts can share exactly the same speed and movement geometry.
        var key = (source.Id, forces.Rules.Travel(land, naval, soldiers), policies);
        if (!departures.TryGetValue(key, out var unit))
        {
            var start = Navigation.DeploymentPosition(source, land, naval, forces.Owner, policies, soldiers);
            unit = start is { } position ? new(0, forces.Owner, position, soldiers)
                { FormationId = land, NavalFormationId = naval, Policies = policies } : null;
            departures.Add(key, unit);
        }
        return unit;
    }

    internal bool ExposedConvoy(SettlementState source, SettlementState destination)
    {
        var geography = forces.Geography;
        if (corridors?.Geography != geography) corridors = new(forces, geography);
        return corridors.Exposed(source, destination);
    }

    internal int TravelEstimate(SettlementState source, SettlementState target, (int Land, int? Naval) pair) =>
        forces.Rules.Travel(pair.Land, pair.Naval).OptimisticDays(forces.Rules.SettlementArea(source), forces.Rules.SettlementArea(target));

    internal RouteCostEstimate Connection(SettlementState source, SettlementState target, UnitTravel travel)
    {
        paths++;
        var connections = source.Facility is null && target.Facility is null
            ? scenarioRules.CampaignRoutes : planning.TerrainRoutes.TemporarySites;
        return connections.Between(travel, forces.Rules.Place(source).Position, forces.Rules.SettlementArea(target));
    }

    internal bool ArrivesWithin(UnitState unit, MilitaryOrder order, int days)
    {
        if (unit.DepartureDaysRemaining > days) return false;
        // A return ends anywhere inside the destination cells. Even an
        // unobstructed route must reach that boundary before it can contribute.
        if (order.Kind is MilitaryOrderKind.Return or MilitaryOrderKind.Transport &&
            order.SettlementId is int id && forces.GetSettlement(id) is { } home)
        {
            var travel = forces.Rules.Travel(unit);
            if (travel.OptimisticDays(travel.AreaAt(unit.Position), forces.Rules.SettlementArea(home).CoveringCells()) >
                days - unit.DepartureDaysRemaining) return false;
        }
        if (unit.ActiveWaypoint is null)
            return RouteTo(unit, order, unit.Id) is { } route && route.Days <= days - unit.DepartureDaysRemaining;
        return WaypointArrival(unit) <= days;
    }

    // A new order forecast clears waypoints. Existing commitments must actually travel both legs.
    internal int? WaypointArrival(UnitState unit)
    {
        if (waypointArrivals.TryGetValue(unit.Id, out int? days)) return days;
        paths++;
        var arrival = new MilitaryArrivalForecast(forces.World, forces.Rules).Estimate(unit.Id);
        if (arrival.Status == ArrivalEstimateStatus.Incomplete) Incomplete = true;
        return waypointArrivals[unit.Id] = arrival.Status == ArrivalEstimateStatus.Known ? arrival.Days : null;
    }

    internal Route? UnitTo(UnitState unit, int home) =>
        RouteTo(unit, new(MilitaryOrderKind.Return, null, home), unit.Id);

    internal int? ApproachDays(UnitState unit, int home)
    {
        if (unit.ActiveWaypoint is not null && unit.EffectiveOrder?.SettlementId == home)
            return WaypointArrival(unit);
        var route = unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } attack &&
            attack.SettlementId == home ? RouteTo(unit, attack, unit.Id) : UnitTo(unit, home);
        return route is null ? null : (int)Math.Min(int.MaxValue, (long)route.Days + unit.DepartureDaysRemaining);
    }

    internal int? OpenRoadDays(int owner, SettlementState start, SettlementState target, UnitTravel travel, int deadline)
    {
        var path = Connection(start, target, travel);
        if (path.Status != RouteReachability.Reachable || path.Cost > (long)deadline * travel.DailyBudget) return null;
        var geography = forces.Geography;
        foreach (var cell in path.Cells)
            if (geography.BuildingAt(cell) is int id && id != target.Id &&
                forces.GetSettlement(id) is { } building && (Obstacle(building) ||
                    building.OwnerId is int other && owner != other && StrategyPlanner.IsOpponent(forces.World, owner, other))) return null;
        return (int)((path.Cost + travel.DailyBudget - 1) / travel.DailyBudget);
    }

    internal bool ClearRetreatPressureRoute(SettlementState home, UnitState unit)
    {
        var travel = forces.Rules.Travel(unit);
        paths++;
        var route = planning.TerrainRoutes.FindRouteIntoRange(travel.Map, forces.Rules.Place(home).Position,
            new(unit.Position, forces.Rules.UnitFootprint(unit)), travel.Shape, travel.Mode);
        if (!route.Reachable) return false;
        var geography = forces.Geography;
        return !route.Steps.Any(point => geography.BuildingAt(MapCoordinates.Cell(point)) is int id &&
            forces.GetSettlement(id) is { } building && (Obstacle(building) || id != home.Id &&
                building.OwnerId is int owner && StrategyPlanner.IsOpponent(forces.World, unit.OwnerId, owner)));
    }

    // The public order has one waypoint. Reuse the ordinary deployment, movement
    // and attack queries for both legs, including the final formation check.
    internal Route? Via(SettlementState home, int land, int? ship, MilitaryOrder order, uint soldiers, WorldPosition via)
    {
        if (Departure(home, land, ship, forces.Policies(), soldiers) is not { } unit) return null;
        return RouteVia(unit, order, via) is { HostileBuilding: false, Obstacle: false } path ? path : null;
    }

    internal Route? RouteVia(UnitState unit, MilitaryOrder order, WorldPosition via, int? moving = null)
    {
        if (RouteTo(unit, new(MilitaryOrderKind.Move, via, null), moving) is not { } first ||
            RouteTo(unit with { Position = via }, order, moving) is not { } last) return null;
        var cells = first.Cells;
        if (!last.Cells.IsDefaultOrEmpty)
            cells = cells.AddRange(!cells.IsDefaultOrEmpty && cells[^1] == last.Cells[0] ? last.Cells[1..] : last.Cells);
        return InspectRoute(forces.Owner, order, cells, checked(first.Days + last.Days));
    }
}
