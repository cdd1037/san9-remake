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
    private readonly Dictionary<(int Owner, UnitPolicies Policies), IReadOnlyList<MapOccupancy>> deploymentOccupancy = [];
    private readonly Dictionary<RouteQuery, (RouteCostEstimate Route, int Budget)> completed = [];

    public MilitaryRouteQueryContext(WorldSnapshot snapshot, MilitaryRulebook rules)
    {
        this.snapshot = snapshot;
        this.rules = rules;
    }

    // A transaction can be queried between changes. The caller must discard this context before the next mutation.
    internal MilitaryRouteQueryContext(IWorldQuery world, MilitaryRulebook rules)
    {
        this.world = world;
        this.rules = rules;
    }

    // The coarse planner chooses cells using unscaled terrain costs. Keep both footprints, occupancy
    // inputs and arrival rules in the key. Daily movement still uses the actual travel profile.
    private readonly record struct RouteQuery(BattlefieldMap Map, WorldPosition Start, MapOccupancy Target,
        Footprint Shape, TravelMode Mode, int Owner, UnitPolicies Policies, int? MovingUnit,
        int? ConstructionRegion, NavigationArrival Arrival, int? MainEnemy, int? EffectiveEnemy);

    public MilitaryRoutePlan Plan(UnitState unit, int? movingUnit, int maximumDays = 4096, int maximumExpanded = 100000) =>
        MilitaryRouteQuery.Plan(World, rules, unit, movingUnit, maximumDays, maximumExpanded);

    /// <summary>At most one strategic search; frozen occupancy affects route selection, never adds to travel time.
    /// This estimate does not guarantee that daily movement will reach the destination on that day.</summary>
    public MilitaryRouteEstimate Estimate(UnitState unit, int? movingUnit, int maximumExpanded = 100000)
    {
        var travel = rules.Travel(unit);
        var route = FindRoute(unit, movingUnit, travel, maximumExpanded, connectivityOnly: false);
        int? days = route.Status == RouteReachability.Reachable
            ? (int)Math.Min(int.MaxValue, (route.Cost + travel.DailyBudget - 1) / travel.DailyBudget) : null;
        return new(route.Status, days, route.Cells);
    }

    /// <summary>Strategic connectivity only. Reuses completed estimates with identical passage conditions;
    /// neither this check nor an estimate guarantees footprint clearance during daily movement.</summary>
    public RouteReachability Reachability(UnitState unit, int? movingUnit, int maximumExpanded = 100000) =>
        FindRoute(unit, movingUnit, rules.Travel(unit), maximumExpanded, connectivityOnly: true).Status;

    private RouteCostEstimate FindRoute(UnitState unit, int? movingUnit, UnitTravel travel, int maximumExpanded,
        bool connectivityOnly)
    {
        if (travel.DailyBudget <= 0 || unit.EffectiveOrder is not { } order)
            return new(RouteReachability.Unreachable);
        var query = World;
        var target = order.IsAttack ? MilitaryCombat.TargetArea(query, order, rules) :
            order.Construction is { } construction ? rules.FacilityArea(construction.Position, construction.FacilityTypeId) :
            order.SettlementId is int home ? rules.SettlementArea(query.Settlements[home]) : new MapOccupancy(order.Position!.Value, new(1, 1));
        var arrival = MilitaryNavigation.Arrival(order);
        var key = new RouteQuery(travel.Map.PlanningMap(), unit.Position, target, travel.Shape, travel.Mode,
            unit.OwnerId, unit.Policies, movingUnit, order.Construction?.RegionId, arrival,
            MilitaryDiplomacy.TargetOwner(query, unit.Order), MilitaryDiplomacy.TargetOwner(query, order));
        if (completed.TryGetValue(key, out var cached))
        {
            if (connectivityOnly) return new(cached.Route.Status);
            // Preserve bounded estimates: a warm query must not bypass a smaller expansion limit.
            if (cached.Budget == maximumExpanded && !cached.Route.Cells.IsDefaultOrEmpty)
                return cached.Route with { Cost = travel.Map.Reweight(cached.Route.TerrainCost) };
        }
        var route = travel.Map.EstimateTravelCost(unit.Position, target, travel.Shape, travel.Mode,
            query.MovementOccupancy(rules, unit.OwnerId, unit.Policies, movingUnit, order.Construction?.RegionId, unit),
            new NavigationWorkBudget(maximumExpanded), arrival: arrival, includeCells: !connectivityOnly);
        if (route.Status != RouteReachability.Incomplete) completed[key] = (route, maximumExpanded);
        return route;
    }

    public WorldPosition? DeploymentPosition(SettlementState source, int land, int? naval, int owner, UnitPolicies policies,
        uint soldiers = 1)
    {
        var travel = rules.Travel(land, naval, soldiers);
        if (travel.DailyBudget <= 0 || !rules.TryPlace(source, out var place)) return null;
        var key = (owner, policies);
        if (!deploymentOccupancy.TryGetValue(key, out var occupancy))
        {
            occupancy = MovementOccupancy.ForBuildings(World, rules, owner, policies);
            deploymentOccupancy.Add(key, occupancy);
        }
        return MilitaryRouteQuery.DeploymentPosition(travel, rules.BuildingArea(place), occupancy);
    }
}
