using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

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

    internal static int TravelDays(UnitTravel travel, long cost, int remainder) =>
        (int)Math.Min(int.MaxValue, (Math.Max(0, cost - remainder) + travel.DailyBudget - 1) / travel.DailyBudget);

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
