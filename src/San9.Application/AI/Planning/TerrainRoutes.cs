using San9.Core.Domain;

namespace San9.Application.AI.Planning;

/// <summary>Terrain-only routes shared for one session operation. Dynamic world decisions remain with each caller.</summary>
internal sealed class TerrainRoutes
{
    private readonly record struct Key(BattlefieldMap Map, WorldPosition Start, MapOccupancy Target, TravelMode Mode);

    private readonly Dictionary<Key, MovementRoute> routes = [];
    private BaseRoutes? temporary;
    internal BaseRoutes TemporarySites => temporary ??= new();

    internal MovementRoute FindRoute(BattlefieldMap map, WorldPosition start, WorldPosition destination,
        Footprint shape, TravelMode mode) => Get(map, start, new(destination, new(1, 1)), mode);

    internal MovementRoute FindRouteIntoRange(BattlefieldMap map, WorldPosition start, MapOccupancy target,
        Footprint shape, TravelMode mode) => Get(map, start, target, mode);

    private MovementRoute Get(BattlefieldMap map, WorldPosition start, MapOccupancy target, TravelMode mode)
    {
        var key = new Key(map.PlanningMap(), start, target, mode);
        if (!routes.TryGetValue(key, out var route))
            routes[key] = route = key.Map.FindRouteIntoRange(start, target, new(1, 1), mode, []);
        return route.ForTravel(map);
    }
}
