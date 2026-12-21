using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record MilitaryRouteEstimate(RouteReachability Status, int? Days, ImmutableArray<MapCell> Cells);

/// <summary>Sequential route queries over a fixed set of routing inputs.</summary>
public sealed partial class MilitaryRouteQueryContext
{
    private readonly WorldSnapshot? snapshot;
    private readonly MilitaryRulebook rules;
    private IWorldQuery? world;
    private IWorldQuery World => world ??= new WorldQuery(snapshot!);
    private readonly Dictionary<int, IReadOnlyList<MapOccupancy>> deploymentOccupancy = [];
    private readonly Dictionary<RouteQuery, Leg> completed;
    public int Searches { get; private set; }

    public MilitaryRouteQueryContext(WorldSnapshot snapshot, MilitaryRulebook rules,
        MilitaryRouteQueryContext? previous = null)
    {
        this.snapshot = snapshot;
        this.rules = rules;
        // Share only the coarse paths. Combat, deployment, and retreat all read
        // this revision's world, even when an unrelated economic order intervened.
        completed = previous?.snapshot is { } prior && previous.rules == rules &&
            SameBuildingsAndDiplomacy(prior, snapshot) ? previous.ReusableRoutes(prior.Units, snapshot.Units) : [];
    }

    private Dictionary<RouteQuery, Leg> ReusableRoutes(IReadOnlyList<UnitState> before, IReadOnlyList<UnitState> after)
    {
        if (before == after) return completed;
        if (after.Count < before.Count || completed.Count == 0) return [];
        for (int i = 0; i < before.Count; i++)
            if (!ReferenceEquals(before[i], after[i])) return [];
        if (after.Count == before.Count) return completed;

        // New units add a penalty at their center cell only. Preserve even the
        // expansion count by excluding the whole search area, not just the path.
        var retained = new Dictionary<RouteQuery, Leg>();
        foreach (var (query, leg) in completed)
        {
            if (!leg.Reachable) continue;
            int i = before.Count;
            for (; i < after.Count; i++)
                if (query.Order.UnitId == after[i].Id || leg.Area.Contains(MapCoordinates.Cell(after[i].Position))) break;
            if (i == after.Count) retained.Add(query, leg);
        }
        return retained;
    }

    private static bool SameBuildingsAndDiplomacy(WorldSnapshot a, WorldSnapshot b)
    {
        if (a.Forces.Count != b.Forces.Count || a.Relations != b.Relations ||
            a.Simulation.Alliance != b.Simulation.Alliance ||
            a.Simulation.AttackRequests != b.Simulation.AttackRequests ||
            a.Settlements.Count != b.Settlements.Count) return false;
        if (a.Forces != b.Forces)
            for (int i = 0; i < a.Forces.Count; i++)
                if (a.Forces[i].Id != b.Forces[i].Id || a.Forces[i].IsEliminated != b.Forces[i].IsEliminated)
                    return false;
        if (a.Settlements == b.Settlements) return true;
        for (int i = 0; i < a.Settlements.Count; i++)
        {
            var left = a.Settlements[i];
            var right = b.Settlements[i];
            if (ReferenceEquals(left, right)) continue;
            if (left.Id != right.Id || left.OwnerId != right.OwnerId || left.Kind != right.Kind ||
                left.IsDormant != right.IsDormant || left.IsDestroyed != right.IsDestroyed ||
                left.Facility != right.Facility || FacilityCombat.Active(left) != FacilityCombat.Active(right))
                return false;
        }
        return true;
    }

    // A transaction can be queried between changes. The caller must discard this context before the next mutation.
    internal MilitaryRouteQueryContext(IWorldQuery world, MilitaryRulebook rules)
    {
        this.world = world;
        this.rules = rules;
        completed = [];
    }

    // The effective mission and waypoint determine which allies share the route.
    // Enemy units have the same coarse penalty regardless of the close-combat policy.
    private readonly record struct RouteQuery(BattlefieldMap Map, TravelMode Mode, WorldPosition Start,
        int Owner, int? MovingUnit, MilitaryOrder? Intent, MilitaryOrder Order, WorldPosition? Waypoint, bool FirstLeg);

    // Retain the full path even if the first request is a ranged attack.
    private sealed class Leg(ImmutableArray<MapCell> cells, int expanded, BattlefieldPathSearch.SearchArea area)
    {
        public BattlefieldPathSearch.SearchArea Area => area;
        public int Expanded => expanded;
        public bool Reachable => !cells.IsEmpty;
        // Equal maximum ranges need not produce the same endpoint on the shore.
        private ((Footprint Land, Footprint Water) Shapes, int Land, int? Ship, bool Ranged) profile;
        private RouteCostEstimate? measured;

        public RouteCostEstimate Measure(UnitState unit, UnitTravel travel, WorldPosition start, NavigationGoal end,
            Func<WorldPosition, bool> arrived, bool ranged)
        {
            // Both siege and construction stop against a fixed footprint.
            bool contact = end.Arrival == NavigationArrival.Range && !end.MovingTarget;
            var approach = contact ? (travel.Map.Shapes(travel.Shape), unit.FormationId!.Value, unit.NavalFormationId, ranged) : default;
            if (measured is { } cost && profile == approach)
                return cost with { Cost = travel.Map.Reweight(cost.TerrainCost) };
            var result = travel.Map.Measure(cells, start, end.Target, travel.Mode,
                contact || end.Arrival == NavigationArrival.Region ? arrived : null,
                (long)end.MaximumRange + Math.Max(travel.Shape.Width, travel.Shape.Height));
            profile = approach;
            measured = result;
            return result;
        }
    }

    public MilitaryRoutePlan Plan(UnitState unit, int? movingUnit, int maximumDays = 4096, int maximumExpanded = 100000)
    {
        var route = FindRoute(unit, movingUnit, maximumExpanded, preview: true);
        return new(route.Status switch
        {
            RouteReachability.Reachable => NavigationStatus.Arrived,
            RouteReachability.Incomplete => NavigationStatus.Planning,
            _ => NavigationStatus.Unreachable
        }, route.Cells.Select(MapCoordinates.Center).ToImmutableArray());
    }

    /// <summary>Travel days exclude departure delay. Frozen obstacles affect route choice, never the march cost.</summary>
    public MilitaryRouteEstimate Estimate(UnitState unit, int? movingUnit, int maximumExpanded = 100000)
    {
        var route = FindRoute(unit, movingUnit, maximumExpanded);
        int? days = route.Status == RouteReachability.Reachable
            ? MilitaryRouteQuery.TravelDays(rules.Travel(unit), route.Cost, unit.MovementRemainder) : null;
        return new(route.Status, days, route.Cells);
    }

    public RouteReachability Reachability(UnitState unit, int? movingUnit, int maximumExpanded = 100000) =>
        FindRoute(unit, movingUnit, maximumExpanded, connectivityOnly: true).Status;

    private RouteCostEstimate FindRoute(UnitState unit, int? movingUnit, int remaining,
        bool preview = false, bool connectivityOnly = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(remaining);
        var travel = rules.Travel(unit);
        if (travel.DailyBudget <= 0 || unit.EffectiveOrder is not { } order)
            return new(RouteReachability.Unreachable);
        var goal = MilitaryNavigation.Destination(World, rules, unit, travel, forecast: true);
        if (preview && goal.Attack) goal = new(goal.Target, NavigationArrival.Point);
        var waypoint = unit.ActiveWaypoint;
        var map = travel.Map.PlanningMap();
        var key = new RouteQuery(map, travel.Mode, unit.Position, unit.OwnerId, movingUnit, unit.Order, order, waypoint, false);
        if (waypoint is not { } via) return Segment(key, goal);

        var first = Segment(key with { FirstLeg = true }, NavigationGoal.Point(via),
            order.SettlementId is not null ? goal.Target : null);
        if (first.Status != RouteReachability.Reachable) return first;
        var last = Segment(key with { Start = via }, goal);
        if (last.Status != RouteReachability.Reachable) return last with { Cells = first.Cells };
        if (connectivityOnly) return last;
        // Round only after combining both legs, preserving the rest of the waypoint day.
        return new(RouteReachability.Reachable, first.Cost + last.Cost)
        {
            TerrainCost = first.TerrainCost + last.TerrainCost,
            Cells = first.Cells.AddRange(last.Cells.AsSpan()[1..])
        };

        RouteCostEstimate Segment(RouteQuery query, NavigationGoal end, MapOccupancy? excluded = null)
        {
            var start = query.Start;
            var target = end.Target;
            if (!map.Contains(start) || !map.Contains(target.Position)) return new(RouteReachability.Unreachable);
            var arrived = travel.Map.ArrivalTest(end, travel.Shape, []);
            // A zero-length approach is specific to this body. Never cache it as the common route.
            if (arrived(start)) return new(RouteReachability.Reachable) { Cells = [MapCoordinates.Cell(start)] };
            if (!completed.TryGetValue(query, out var leg))
            {
                if (remaining <= 0) return new(RouteReachability.Incomplete);
                var work = new NavigationWorkBudget(remaining);
                var objects = World.MovementOccupancy(rules, unit.OwnerId, unit.Policies, movingUnit,
                    order.Construction?.RegionId, unit);
                using var search = BattlefieldPathSearch.Rent(map);
                Searches++;
                var cells = search.FindCells(start, target, travel.Mode, objects, work, excluded);
                if (work.Exhausted) return new(RouteReachability.Incomplete);
                completed[query] = leg = new(cells, work.Expanded, search.Inspected);
            }
            // A cached route must respect the same work limit across both legs.
            remaining -= leg.Expanded;
            if (!connectivityOnly && remaining < 0) return new(RouteReachability.Incomplete);
            if (!leg.Reachable) return new(RouteReachability.Unreachable);
            if (connectivityOnly) return new(RouteReachability.Reachable);
            // A reused path can cross the artillery threshold between snapshots.
            bool ranged = end.Attack && order.SettlementId is int id &&
                CombatMath.StopsAtRange(rules.Formations[unit.FormationId!.Value], World.Settlements[id]);
            return leg.Measure(unit, travel, start, end, arrived, ranged);
        }
    }

    public WorldPosition? DeploymentPosition(SettlementState source, int land, int? naval, int owner, UnitPolicies policies,
        uint soldiers = 1)
    {
        var travel = rules.Travel(land, naval, soldiers);
        if (travel.DailyBudget <= 0 || !rules.TryPlace(source, out var place)) return null;
        if (!deploymentOccupancy.TryGetValue(owner, out var occupancy))
        {
            occupancy = MovementOccupancy.ForBuildings(World, rules, owner, policies);
            deploymentOccupancy.Add(owner, occupancy);
        }
        return MilitaryRouteQuery.DeploymentPosition(travel, rules.BuildingArea(place), occupancy);
    }
}
