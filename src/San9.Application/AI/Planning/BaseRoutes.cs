using System.Collections.Concurrent;
using San9.Core.Domain;

namespace San9.Application.AI.Planning;

/// <summary>Cache the terrain between two posts. Fixed posts share a cache
/// across turns. A constructed site uses the current operation's cache.</summary>
internal sealed class BaseRoutes
{
    private readonly record struct Link(BattlefieldMap Map, WorldPosition Start, MapOccupancy Target,
        Footprint Shape, TravelMode Mode);
    private readonly ConcurrentDictionary<Link, RouteCostEstimate> links = new();

    internal RouteCostEstimate Between(UnitTravel travel, WorldPosition from, MapOccupancy target)
    {
        var key = new Link(travel.Map.PlanningMap(), from, target, travel.Shape, travel.Mode);
        var route = links.GetOrAdd(key, Search);
        return route with { Cost = travel.Map.Reweight(route.TerrainCost) };
    }

    private static RouteCostEstimate Search(Link key) =>
        key.Map.EstimateTravelCost(key.Start, key.Target, key.Shape, key.Mode, [],
            new(int.MaxValue), NavigationArrival.Point, includeCells: true);
}
