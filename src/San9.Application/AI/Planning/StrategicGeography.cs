using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Planning;

/// <summary>Public ownership/topology only; never inspects foreign tasks or unit orders.</summary>
internal sealed class StrategicGeography
{
    internal sealed record Place(int Id, int? OwnerId, int CityId, int? ProvinceId);
    internal ImmutableArray<Place> Places { get; }
    private readonly Dictionary<int, Place> _places;
    private readonly Dictionary<int, int[]> _neighbors;
    private readonly Dictionary<int, int[]> _cityNeighbors;
    private readonly ImmutableArray<TerritoryConnection> _territoryLinks = [];
    private ILookup<int, int>? _incomingRegions;
    internal IEnumerable<int> IncomingRegions(int region) => (_incomingRegions ??=
        _territoryLinks.ToLookup(edge => edge.ToRegionId, edge => edge.FromRegionId))[region];
    private readonly Dictionary<int, int> _cityCounts = [];
    internal int CityCount(int owner) => _cityCounts.GetValueOrDefault(owner);
    private readonly Dictionary<MapCell, int> _buildings = [];
    private readonly record struct CrossingKey(UnitTravel Travel, WorldPosition Start, WorldPosition? Via,
        MapOccupancy Target, bool IntoRange);
    private readonly Dictionary<CrossingKey, int[]> _crossings = [];
    private readonly Dictionary<int, HashSet<int>> _frontierCities = [];
    private readonly Dictionary<int, HashSet<int>> _priority = [];
    private IReadOnlyList<SettlementState> _source;
    private readonly MilitaryRulebook? _military;

    internal int JourneyDays(SettlementState from, SettlementState to) =>
        _military is not null && _military.TryPlace(from, out var a) && _military.TryPlace(to, out var b)
            ? PersonnelRulebook.JourneyDays(a.Position, b.Position) : 0;

    internal bool Matches(WorldSnapshot world)
    {
        if (ReferenceEquals(_source, world.Settlements)) return true;
        if (_source.Count != world.Settlements.Count) return false;
        for (int i = 0; i < _source.Count; i++)
        {
            var before = _source[i];
            var after = world.Settlements[i];
            if (before.Id != after.Id || before.OwnerId != after.OwnerId || before.Kind != after.Kind ||
                before.IsDormant != after.IsDormant || before.IsDestroyed != after.IsDestroyed || before.Facility != after.Facility ||
                before.EnabledTacticIds != after.EnabledTacticIds)
                return false;
        }
        // Resource, durability and action-flag changes do not change ownership or topology.
        _source = world.Settlements;
        return true;
    }

    internal StrategicGeography(ScenarioInitialState content, MilitaryRulebook? military, WorldSnapshot world)
    {
        _source = world.Settlements;
        _military = military;
        var places = new List<Place>();
        var settlements = world.Settlements.ToDictionary(s => s.Id);
        foreach (var s in world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed))
        {
            if (s.Kind == SettlementKind.City && s.OwnerId is int cityOwner)
                _cityCounts[cityOwner] = _cityCounts.GetValueOrDefault(cityOwner) + 1;
            int? region = null;
            if (military is not null && military.TryPlace(s, out var p))
            {
                region = military.RegionAt(p.Position);
                // A route samples cell centers. A building need not be at its territory's center.
                var area = military.BuildingArea(p);
                int scale = MapCoordinates.UnitsPerCell;
                for (int y = (int)Math.Max(0, area.Top / scale); y <= Math.Min(military.Map.Height - 1, (area.Bottom - 1) / scale); y++)
                for (int x = (int)Math.Max(0, area.Left / scale); x <= Math.Min(military.Map.Width - 1, (area.Right - 1) / scale); x++)
                {
                    var cell = new MapCell(x, y);
                    if (area.Contains(MapCoordinates.Center(cell))) _buildings.TryAdd(cell, s.Id);
                }
            }
            int? city = s.Kind == SettlementKind.City ? s.Id : region is int r && content.RegionCityIds.TryGetValue(r, out int c) ? c :
                content.RegionCityIds.TryGetValue(s.Id, out int home) ? home : null;
            if (city is int id) places.Add(new(s.Id, s.OwnerId, id, content.CityProvinceIds.TryGetValue(id, out int province) ? province : null));
        }
        foreach (var p in content.UnbuiltPlaces.Where(p => !settlements.TryGetValue(p.Id, out var existing) || existing.IsDestroyed))
            if (content.RegionCityIds.TryGetValue(p.Id, out int city))
                places.Add(new(p.Id, null, city, content.CityProvinceIds.TryGetValue(city, out int province) ? province : null));
        Places = places.ToImmutableArray();
        _places = places.ToDictionary(p => p.Id);
        _cityNeighbors = content.CityConnections.GroupBy(c => c.FromCityId).ToDictionary(g => g.Key, g => g.Select(c => c.ToCityId).Distinct().ToArray());
        if (military is null)
            _neighbors = _cityNeighbors;
        else
        {
            var regionPlaces = places.GroupBy(p => settlements.GetValueOrDefault(p.Id) is { } s && military.TryPlace(s, out var actual)
                    ? military.RegionAt(actual.Position) ?? p.Id : p.Id)
                .ToDictionary(g => g.Key, g => g.Select(p => p.Id).ToArray());
            _territoryLinks = military.TerritoryConnections(world.Settlements);
            _neighbors = _territoryLinks
                .SelectMany(edge => regionPlaces.GetValueOrDefault(edge.FromRegionId, [])
                    .SelectMany(from => regionPlaces.GetValueOrDefault(edge.ToRegionId, []).Select(to => (From: from, To: to))))
                .GroupBy(p => p.From).ToDictionary(g => g.Key, g => g.Select(p => p.To).Distinct().ToArray());
        }
    }

    private Military.Navigation.MarchRanges.Layout? layout;
    internal IReadOnlyDictionary<int, int> Approaches(Military.Navigation.MarchRanges ranges, SettlementState source) =>
        (layout ??= ranges.For(_source)).From(source.Id);

    internal IEnumerable<Place> Neighbors(int id) => _neighbors.GetValueOrDefault(id, [])
        .Select(id => _places.GetValueOrDefault(id)).OfType<Place>();
    internal bool Borders(int from, int to) => _neighbors.TryGetValue(from, out var ids) && ids.Contains(to);
    internal int? BuildingAt(MapCell cell) => _buildings.TryGetValue(cell, out int id) ? id : null;

    private MilitaryThreatMap? fire;
    internal MilitaryThreatMap FireMap(MilitaryRulebook rules) => fire ??= new(rules, _source);
    // Different forces can observe the same route. Only terrain and actual building footprints are
    // shared here. A caller must check present ownership, diplomacy and the intended target itself.
    internal int[] Crossings(TerrainRoutes routes, UnitTravel travel, WorldPosition start, WorldPosition? via,
        MapOccupancy target, bool intoRange, ref int queries)
    {
        var key = new CrossingKey(travel, start, via, target, intoRange);
        if (_crossings.TryGetValue(key, out var result)) return result;
        MovementRoute? first = null;
        if (via is { } waypoint)
        {
            queries++;
            first = routes.FindRoute(travel.Map, start, waypoint, travel.Shape, travel.Mode);
            if (!first.Reachable) return _crossings[key] = [];
            start = waypoint;
        }
        queries++;
        var last = intoRange ? routes.FindRouteIntoRange(travel.Map, start, target, travel.Shape, travel.Mode)
            : routes.FindRoute(travel.Map, start, target.Position, travel.Shape, travel.Mode);
        // A failed second leg must not invent an intermediate target on the first.
        if (!last.Reachable) return _crossings[key] = [];
        List<int> ids = [];
        void Scan(MovementRoute route)
        {
            foreach (var point in route.Steps)
                if (BuildingAt(MapCoordinates.Cell(point)) is int id && (ids.Count == 0 || ids[^1] != id))
                    ids.Add(id);
        }
        if (first is not null) Scan(first);
        Scan(last);
        return _crossings[key] = ids.ToArray();
    }

    internal IEnumerable<int> NearbyCities(int city) => new[] { city }.Concat(_cityNeighbors.GetValueOrDefault(city, []));
    // A place enclosed by friendly holdings is a possible donor. Actual attacks
    // and assigned missions take precedence over this peacetime distinction.
    internal bool Sheltered(int place, int owner) =>
        _neighbors.TryGetValue(place, out var ids) && ids.Length > 0 && !Frontier(place, owner);

    internal bool Frontier(int place, int owner) => Neighbors(place).Any(p => p.OwnerId != owner);
    private HashSet<int> FrontierCities(int owner)
    {
        if (!_frontierCities.TryGetValue(owner, out var cities))
            _frontierCities[owner] = cities = Places.Where(p => p.OwnerId == owner && Frontier(p.Id, owner))
                .Select(p => p.CityId).ToHashSet();
        return cities;
    }
    internal bool HasFrontierInCity(int place, int owner) => _places.TryGetValue(place, out var own) &&
        FrontierCities(owner).Contains(own.CityId);
    internal bool Priority(int place, int owner)
    {
        var own = _places.GetValueOrDefault(place);
        if (own is null) return false;
        if (!_priority.TryGetValue(owner, out var cities))
            _priority[owner] = cities = FrontierCities(owner).SelectMany(NearbyCities).ToHashSet();
        return cities.Contains(own.CityId);
    }
}
