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
    private readonly Dictionary<int, (int? Days, WorldPosition End)> arrivals = [];
    private readonly Dictionary<(int Owner, MilitaryOrder Order, ImmutableArray<MapCell> Cells, int Days), Route> inspections = [];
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
        arrivals.Clear();
        inspections.Clear();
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

    private MilitaryRouteQueryContext Navigation => navigation ??= planning.Routes(forces.World, forces.Rules);

    // Read effective orders independently of display settings. Never change the real order.
    internal MilitaryOrder? ProjectedOrder(UnitState unit)
    {
        var order = unit.EffectiveOrder;
        if (!FieldUnit(unit) || unit.EngagementTargetId is not null || unit.ContactTarget is not null ||
            order?.Kind is not (MilitaryOrderKind.Move or MilitaryOrderKind.AttackUnit or MilitaryOrderKind.AttackSettlement))
            return order;
        bool attacksUs = unit.OwnerId != forces.Owner && order.Kind == MilitaryOrderKind.AttackSettlement &&
            order.SettlementId is int home && forces.GetSettlement(home)?.OwnerId == forces.Owner;
        if (!attacksUs && !forces.StrategicOpponent(unit.OwnerId)) return order;
        if (orders.TryGetValue(unit.Id, out var cached)) return cached;
        // Follow the moving army's order, including both legs and the same occupied
        // cells and fire avoidance used by deployment. A partial route proves nothing.
        var path = Estimate(unit, order, unit.Id, unit.ActiveWaypoint);
        return orders[unit.Id] = path.Days is not null && InterveningSite(unit.OwnerId, order, path.Cells) is { } site
            ? new(MilitaryOrderKind.AttackSettlement, null, site.Id) : order;
    }

    internal SettlementState? InterveningSite(int ownerId, MilitaryOrder order, ImmutableArray<MapCell> cells)
    {
        foreach (var cell in cells)
        {
            if (forces.Geography.BuildingAt(cell) is not int id) continue;
            if (forces.GetSettlement(id) is not { } building) continue;
            if (Obstacle(building) || id != order.SettlementId && building.OwnerId is int owner &&
                StrategyPlanner.IsOpponent(forces.World, ownerId, owner)) return building;
        }
        return null;
    }

    internal bool Obstacle(SettlementState s) => forces.Rules.TryPlace(s, out var place) &&
        place.FacilityTypeId is int type && forces.Policy.RouteObstacleFacilityIds.Contains(type);

    private MilitaryRouteEstimate Estimate(UnitState unit, MilitaryOrder order, int? moving, WorldPosition? waypoint)
    {
        int before = Navigation.Searches;
        var planned = unit.EffectiveOrder == order && unit.ActiveWaypoint == waypoint
            ? unit : unit.WithMilitaryOrder(order, unit.Policies, waypoint);
        var path = Navigation.Estimate(planned, moving);
        paths += Navigation.Searches - before;
        Incomplete |= path.Status == RouteReachability.Incomplete;
        return path;
    }

    internal Route? RouteTo(UnitState unit, MilitaryOrder order, int? moving = null, WorldPosition? waypoint = null)
    {
        var path = Estimate(unit, order, moving, waypoint);
        if (path.Days is not int days) return null;
        if (path.Cells.IsDefaultOrEmpty)
        {
            bool afloat = unit.NavalFormationId is not null && forces.Rules.Map.IsWater(unit.Position);
            return new(days, [], afloat, false, null, false, afloat);
        }
        var key = (unit.OwnerId, order, path.Cells, days);
        if (!inspections.TryGetValue(key, out var result))
            inspections[key] = result = InspectRoute(unit.OwnerId, order, path.Cells, days);
        return result;
    }

    internal Route InspectRoute(int owner, MilitaryOrder order, ImmutableArray<MapCell> cells, int days)
    {
        var geography = forces.Geography;
        bool water = false, obstacle = false, hostileRegion = false;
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
            water |= forces.Rules.Map.IsWater(point);
            if (geography.BuildingAt(cell) is int id && forces.GetSettlement(id) is { } building)
            {
                obstacle |= Obstacle(building);
                if (blocker is null && id != targetRegion && Hostile(building)) blocker = building;
            }
            if (!hostileRegion && order.Kind is MilitaryOrderKind.Transport or MilitaryOrderKind.Return &&
                forces.Rules.RegionAt(point) is int region && forces.GetSettlement(region) is { IsDestroyed: false, IsDormant: false } place)
                hostileRegion = Hostile(place);
            if (!garrison && days > 0 && order.Kind == MilitaryOrderKind.AttackSettlement &&
                forces.Rules.RegionAt(point) is int district && district != targetRegion &&
                forces.GetSettlement(district) is { Soldiers: > 0 } guard && Hostile(guard) && forces.Fortified(guard))
                garrison = true;
        }
        return new(days, cells, water, obstacle, blocker, hostileRegion,
            water && forces.Rules.Map.IsWater(MapCoordinates.Center(cells[^1]))) { CrossesGarrison = garrison };
    }

    internal Route? RouteFrom(SettlementState source, int land, int? naval, MilitaryOrder order,
        UnitPolicies? policies = null, uint soldiers = 1)
    {
        var unit = Departure(source, land, naval, policies ?? new(), soldiers);
        return unit is null ? null : RouteTo(unit, order);
    }

    internal UnitState? Departure(SettlementState source, int land, int? naval, UnitPolicies policies, uint soldiers)
    {
        var start = Navigation.DeploymentPosition(source, land, naval, forces.Owner, policies, soldiers);
        return start is { } position ? new(0, forces.Owner, position, soldiers)
            { FormationId = land, NavalFormationId = naval, Policies = policies } : null;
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

    internal bool ArrivesWithin(UnitState unit, MilitaryOrder order, int days) => OrderDays(unit, order, days) <= days;

    internal int? OrderDays(UnitState unit, MilitaryOrder order, int deadline = int.MaxValue) =>
        Arrival(unit, order, deadline).Days;

    internal int? DirectAssaultDays(UnitState unit, MilitaryOrder order)
    {
        var route = RouteTo(unit, order, unit.Id, unit.ActiveWaypoint);
        if (route is not { HostileBuilding: false } || route.Obstacle && !forces.Breaching(unit.FormationId) &&
            !forces.HasRole(unit.FormationId, San9.Content.Scenarios.AiFormationRole.Catapult)) return null;
        return (int)Math.Min(int.MaxValue, (long)route.Days + unit.DepartureDaysRemaining);
    }

    // A ship already firing at the objective uses its current water position.
    // Otherwise the last reachable cell determines which formation will fight.
    internal WorldPosition AssaultPosition(UnitState unit, int target)
    {
        if (unit.NavalFormationId is null || unit.ContactTarget is { IsSettlement: true } hit && hit.Id == target ||
            unit.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackSettlement } order || order.SettlementId != target)
            return unit.Position;
        var arrival = Arrival(unit, order, int.MaxValue);
        return arrival.Days.HasValue ? arrival.End : unit.Position;
    }

    internal FormationRule AssaultFormation(UnitState unit, int target) =>
        forces.Rules.Formation(unit, AssaultPosition(unit, target));

    private (int? Days, WorldPosition End) Arrival(UnitState unit, MilitaryOrder order, int deadline)
    {
        if (unit.DepartureDaysRemaining > deadline) return default;
        bool active = unit.EffectiveOrder == order;
        if (active && arrivals.TryGetValue(unit.Id, out var cached)) return cached;
        // A return ends anywhere inside the destination cells. Even an
        // unobstructed route must reach that boundary before it can contribute.
        if (deadline < int.MaxValue && order.Kind is MilitaryOrderKind.Return or MilitaryOrderKind.Transport &&
            order.SettlementId is int id && forces.GetSettlement(id) is { } home)
        {
            var travel = forces.Rules.Travel(unit);
            if (travel.OptimisticDays(travel.AreaAt(unit.Position), forces.Rules.SettlementArea(home).CoveringCells()) >
                deadline - unit.DepartureDaysRemaining) return default;
        }
        var path = Estimate(unit, order, unit.Id, active ? unit.ActiveWaypoint : null);
        int? days = path.Days is int travelDays
            ? (int)Math.Min(int.MaxValue, (long)travelDays + unit.DepartureDaysRemaining) : null;
        var end = path.Cells.IsDefaultOrEmpty ? unit.Position : MapCoordinates.Center(path.Cells[^1]);
        if (active) arrivals[unit.Id] = (days, end);
        return (days, end);
    }

    internal Route? UnitTo(UnitState unit, int home) =>
        RouteTo(unit, new(MilitaryOrderKind.Return, null, home), unit.Id);

    internal int? ApproachDays(UnitState unit, int home) =>
        OrderDays(unit, unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement or
            MilitaryOrderKind.Transport or MilitaryOrderKind.Return } order && order.SettlementId == home
            ? order : new(MilitaryOrderKind.Return, null, home));

    internal int? OpenRoadDays(int owner, SettlementState start, SettlementState target, UnitTravel travel, int deadline)
    {
        if (travel.DailyBudget <= 0) return null;
        var path = Connection(start, target, travel);
        if (path.Status != RouteReachability.Reachable || path.Cost > (long)deadline * travel.DailyBudget) return null;
        var geography = forces.Geography;
        foreach (var cell in path.Cells)
            if (geography.BuildingAt(cell) is int id && id != target.Id &&
                forces.GetSettlement(id) is { } building && (Obstacle(building) ||
                    building.OwnerId is int other && owner != other && StrategyPlanner.IsOpponent(forces.World, owner, other))) return null;
        return (int)((path.Cost + travel.DailyBudget - 1) / travel.DailyBudget);
    }

    // The public order has one waypoint. Reuse the ordinary deployment, movement
    // and attack queries for both legs, including the final formation check.
    internal Route? Via(SettlementState home, int land, int? ship, MilitaryOrder order, uint soldiers, WorldPosition via,
        UnitPolicies policies)
    {
        if (Departure(home, land, ship, policies, soldiers) is not { } unit) return null;
        return RouteTo(unit, order, waypoint: via) is { HostileBuilding: false, Obstacle: false } path ? path : null;
    }
}
