using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Shared building geometry and local unit positions. Passage depends on the current world.</summary>
internal sealed class MovementOccupancy
{
    internal MilitaryRulebook Rules { get; }
    private BuildingLayout layout;
    private readonly SortedDictionary<int, MapOccupancy> units = [];

    internal MovementOccupancy(IWorldQuery world, MilitaryRulebook rules, bool includeUnits = true)
    {
        Rules = rules;
        layout = rules.Buildings(world.Settlements);
        if (includeUnits)
            foreach (var unit in world.Units.Values) Set(unit);
    }

    internal bool BlocksContact(WorldPosition position, int? target) => layout.BlocksContact(position, target);

    internal static IReadOnlyList<MapOccupancy> Snapshot(WorldSnapshot world, MilitaryRulebook rules, int owner, UnitPolicies policies, bool includeUnits,
        int? movingUnit = null)
    {
        var query = new WorldQuery(world);
        return new MovementOccupancy(query, rules, includeUnits).Query(query, owner, policies, movingUnit);
    }

    internal static IReadOnlyList<MapOccupancy> ForBuildings(IWorldQuery world, MilitaryRulebook rules, int owner, UnitPolicies policies) =>
        new MovementOccupancy(world, rules, includeUnits: false).Query(world, owner, policies);

    internal void RefreshBuilding(IWorldQuery world, SettlementState place)
    {
        if (!layout.Matches(place)) layout = Rules.Buildings(world.Settlements);
    }

    internal void Set(UnitState unit)
    {
        if (unit.FormationId is null) RemoveUnit(unit.Id);
        else units[unit.Id] = new(unit.Position, Rules.UnitFootprint(unit)) { Object = new(unit.Id, false) };
    }

    internal void RemoveUnit(int id) => units.Remove(id);

    internal IReadOnlyList<MapOccupancy> Query(IWorldQuery world, int owner, UnitPolicies policies, int? movingUnit = null, int? entry = null, UnitState? mover = null)
    {
        mover ??= movingUnit is int moving ? world.Units.GetValueOrDefault(moving) : null;
        var mission = mover?.EffectiveOrder;
        var result = new List<MapOccupancy>(layout.Buildings.Length + units.Count);
        foreach (var (id, area, work) in layout.Buildings)
        {
            if (id == entry) continue;
            var place = world.Settlements[id];
            if (work || place.OwnerId is not null && MilitaryDiplomacy.AutomaticEnemy(world, owner, place.OwnerId))
                result.Add(area with { Avoidance = NavigationAvoidance.Facility });
            else result.Add(area with { Hard = false, Avoidance = NavigationAvoidance.None });
        }
        foreach (var (id, area) in units)
        {
            if (id == movingUnit) continue;
            var unit = world.Units[id];
            if (unit.IsEmbedded || unit.IsPersonnel) continue;
            bool enemy = unit.OwnerId != owner;
            if (!enemy && unit.DepartureDaysRemaining > 0) continue;
            bool hard = enemy && policies.AttackApproachingEnemies && (mover is null
                ? MilitaryDiplomacy.AutomaticEnemy(world, owner, unit.OwnerId)
                : MilitaryDiplomacy.ApproachEnemy(world, mover, unit.OwnerId));
            result.Add(area with { Hard = hard,
                SharesDestination = !enemy && mission is not null && mission == unit.EffectiveOrder &&
                    mover!.ActiveWaypoint == unit.ActiveWaypoint,
                Avoidance = enemy ? NavigationAvoidance.Hostile : NavigationAvoidance.Friendly });
        }
        return result;
    }
}

public sealed record MilitaryRoutePlan(NavigationStatus Status, ImmutableArray<WorldPosition> Steps)
{
    public int? Days { get; init; }
}

/// <summary>Read-only intention routes share the coarse planner with daily movement.</summary>
public static class MilitaryRouteQuery
{
    /// <summary>Plans coarse route segments through the player waypoint without simulating future days.</summary>
    public static MilitaryRoutePlan Plan(WorldSnapshot snapshot, MilitaryRulebook rules, UnitState unit, int? movingUnit,
        int maximumDays = 4096, int maximumExpanded = 100000)
        => new MilitaryRouteQueryContext(snapshot, rules).Plan(unit, movingUnit, maximumDays, maximumExpanded);

    internal static MilitaryRoutePlan Plan(IWorldQuery world, MilitaryRulebook rules, UnitState unit, int? movingUnit,
        int maximumDays, int maximumExpanded)
    {
        var route = Estimate(world, rules, unit, movingUnit, new(maximumExpanded));
        return new(route.Status switch
        {
            RouteReachability.Reachable => NavigationStatus.Arrived,
            RouteReachability.Incomplete => NavigationStatus.Planning,
            _ => NavigationStatus.Unreachable
        }, route.Cells.Select(MapCoordinates.Center).ToImmutableArray());
    }

    /// <summary>One search per active route segment; avoidance affects routing, never adds elapsed days.</summary>
    internal static RouteCostEstimate Estimate(IWorldQuery world, MilitaryRulebook rules, UnitState unit, int? movingUnit,
        NavigationWorkBudget work)
    {
        var travel = rules.Travel(unit);
        var order = unit.EffectiveOrder!;
        var target = order.IsAttack ? MilitaryCombat.TargetArea(world, order, rules) :
            order.Construction is { } site ? rules.FacilityArea(site.Position, site.FacilityTypeId) :
            order.SettlementId is int home ? rules.SettlementArea(world.Settlements[home]) : new MapOccupancy(order.Position!.Value, new(1, 1));
        var occupancy = world.MovementOccupancy(rules, unit.OwnerId, unit.Policies, movingUnit, order.Construction?.RegionId, unit);
        var cells = ImmutableArray.CreateBuilder<MapCell>();
        long cost = 0;
        WorldPosition start = unit.Position;
        RouteCostEstimate Segment(MapOccupancy end, NavigationArrival arrival, MapOccupancy? excluded = null) => travel.Map.EstimateTravelCost(start, end,
            travel.Shape, travel.Mode, occupancy, work, arrival: arrival, includeCells: true, excluded: excluded);
        var waypoint = unit.ActiveWaypoint;
        if (waypoint is { } via)
        {
            var first = Segment(new(via, new(1, 1)), NavigationArrival.Point, order.SettlementId is not null ? target : null);
            if (first.Status != RouteReachability.Reachable)
                return first;
            cells.AddRange(first.Cells);
            cost = first.Cost;
            start = via;
        }
        var last = Segment(target, MilitaryNavigation.Arrival(order),
            waypoint is not null && order.SettlementId is not null ? target : null);
        if (last.Status != RouteReachability.Reachable)
            return last with { Cells = cells.ToImmutable() };
        foreach (var cell in last.Cells)
        {
            if (cells.Count == 0 || cells[^1] != cell) cells.Add(cell);
        }
        return new(RouteReachability.Reachable, cost + last.Cost) { Cells = cells.ToImmutable() };
    }

    public static IReadOnlyList<MapOccupancy> Occupancy(WorldSnapshot snapshot, MilitaryRulebook rules, int owner, UnitPolicies policies,
        bool includeUnits = true, int? movingUnit = null) => MovementOccupancy.Snapshot(snapshot, rules, owner, policies, includeUnits, movingUnit);

    public static WorldPosition? DeploymentPosition(UnitTravel travel, MapOccupancy place, IReadOnlyList<MapOccupancy> occupancy)
    {
        var area = new MapOccupancy(place.Position, travel.Map.ShapeAt(place.Position, travel.Shape));
        if (travel.Map.EndpointPassageCost(place.Position, travel.Mode) is not null &&
            !occupancy.Any(o => o.Hard && area.Overlaps(o))) return place.Position;
        // Water-only formations can require an actual shoreline entrance instead of a land facility's center.
        return travel.Entrances(place).Cast<WorldPosition?>().FirstOrDefault(p =>
            travel.Map.PassageCost(p!.Value, travel.Shape, travel.Mode, occupancy) is not null);
    }
}
