using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

/// <summary>One session operation shares immutable terrain routes and the current ownership graph across seats.</summary>
internal sealed class OriginalAiPlanningContext(ScenarioInitialState content, MilitaryRulebook? military)
{
    internal OriginalAiTerrainRoutes TerrainRoutes { get; } = new();
    private OriginalAiGeography? current;
    internal OriginalAiGeography Get(WorldSnapshot world)
    {
        if (current is null || !current.Matches(world)) current = new(content, military, world);
        return current;
    }
}

/// <summary>Public ownership/topology only; never inspects foreign tasks or unit orders.</summary>
internal sealed class OriginalAiGeography
{
    internal sealed record Place(int Id, int? OwnerId, int CityId, int? ProvinceId);
    internal ImmutableArray<Place> Places { get; }
    private readonly Dictionary<int, Place> _places;
    private readonly Dictionary<int, int[]> _neighbors;
    private readonly Dictionary<int, int[]> _cityNeighbors;
    private readonly Dictionary<int, int[]> _districts;
    private readonly Dictionary<MapCell, int> _buildings = [];
    private readonly record struct CrossingKey(UnitTravel Travel, WorldPosition Start, WorldPosition? Via,
        MapOccupancy Target, bool IntoRange);
    private readonly Dictionary<CrossingKey, int[]> _crossings = [];
    private readonly Dictionary<int, HashSet<int>> _frontierCities = [];
    private readonly Dictionary<int, HashSet<int>> _priority = [];
    private IReadOnlyList<SettlementState> _source;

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

    internal OriginalAiGeography(ScenarioInitialState content, MilitaryRulebook? military, WorldSnapshot world)
    {
        _source = world.Settlements;
        var places = new List<Place>();
        var settlements = world.Settlements.ToDictionary(s => s.Id);
        foreach (var s in world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed))
        {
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
        // Keep IDs only. Personnel and garrisons are always read from the latest world.
        _districts = world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed)
            .GroupBy(s => content.RegionCityIds.GetValueOrDefault(s.Id, s.Id))
            .ToDictionary(g => g.Key, g => g.Select(s => s.Id).ToArray());
        _cityNeighbors = content.CityConnections.GroupBy(c => c.FromCityId).ToDictionary(g => g.Key, g => g.Select(c => c.ToCityId).Distinct().ToArray());
        if (military is null)
            _neighbors = _cityNeighbors;
        else
        {
            var regionPlaces = places.GroupBy(p => settlements.GetValueOrDefault(p.Id) is { } s && military.TryPlace(s, out var actual)
                    ? military.RegionAt(actual.Position) ?? p.Id : p.Id)
                .ToDictionary(g => g.Key, g => g.Select(p => p.Id).ToArray());
            _neighbors = military.TerritoryConnections(world.Settlements)
                .SelectMany(edge => regionPlaces.GetValueOrDefault(edge.FromRegionId, [])
                    .SelectMany(from => regionPlaces.GetValueOrDefault(edge.ToRegionId, []).Select(to => (From: from, To: to))))
                .GroupBy(p => p.From).ToDictionary(g => g.Key, g => g.Select(p => p.To).Distinct().ToArray());
        }
    }

    internal IEnumerable<Place> Neighbors(int id) => _neighbors.GetValueOrDefault(id, [])
        .Select(id => _places.GetValueOrDefault(id)).OfType<Place>();
    internal bool Borders(int from, int to) => _neighbors.TryGetValue(from, out var ids) && ids.Contains(to);
    internal int? BuildingAt(MapCell cell) => _buildings.TryGetValue(cell, out int id) ? id : null;

    private MilitaryThreatMap? fire;
    internal MilitaryThreatMap FireMap(MilitaryRulebook rules) => fire ??= new(rules, _source);
    // Different forces can observe the same route. Only terrain and actual building footprints are
    // shared here. A caller must check present ownership, diplomacy and the intended target itself.
    internal int[] Crossings(OriginalAiTerrainRoutes routes, UnitTravel travel, WorldPosition start, WorldPosition? via,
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

    internal int[] District(int city) => _districts.GetValueOrDefault(city, []);
    internal IEnumerable<int> NearbyCities(int city) => new[] { city }.Concat(_cityNeighbors.GetValueOrDefault(city, []));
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

internal sealed class OriginalAiProjection(SimulationEngine engine, ScenarioInitialState content, int corpsId,
    OriginalAiGeography geography, bool recruitmentAllowed)
{
    private readonly Dictionary<int, int> salaries = content.Information.Offices.ToDictionary(o => o.Id, o => o.Salary);
    private WorldSnapshot? projected;
    private OriginalDomesticInputs? inputs;
    private ImmutableDictionary<int, OfficerAbilities>? abilitySource;
    private ImmutableDictionary<int, OfficerAbilities> ownAbilities = ImmutableDictionary<int, OfficerAbilities>.Empty;
    private HashSet<int> ownPeople = [];
    private int? abilityOwner;

    internal OriginalDomesticInputs Domestic()
    {
        var world = engine.Snapshot;
        if (ReferenceEquals(projected, world)) return inputs!;
        var corps = world.Corps.Single(c => c.Id == corpsId);
        var accountPlaces = world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed && s.OwnerId == corps.OwnerId &&
            corps.Includes(s.CorpsId)).ToArray();
        var places = accountPlaces.Where(s => s.CanHostPersons && engine.CanStartSettlementWork(s.Id)).ToArray();
        var busy = world.Simulation.Tasks.Where(t => t.ForceId == corps.OwnerId).Select(t => t.OfficerId).ToHashSet();
        var available = world.Officers.Where(o => !o.IsDormant && o.OwnerId == corps.OwnerId && o.IsServing && !o.Acted &&
            o.UnitId is null && o.SettlementId is not null && !busy.Contains(o.Id)).ToLookup(o => o.SettlementId!.Value);
        int root = world.Corps.Single(c => c.OwnerId == corps.OwnerId && c.IsRoot).Id;
        var units = world.Units.Where(u => u.OwnerId == corps.OwnerId).ToDictionary(u => u.Id);
        var settlementCorps = world.Settlements.Where(s => !s.IsDestroyed && s.OwnerId == corps.OwnerId).ToDictionary(s => s.Id, s => s.CorpsId ?? root);
        int foodDays = (180 - ((world.Clock.Month - 1) * 30 + (world.Clock.Day - 1) / 10 * 10) + 360) % 360;
        if (foodDays == 0) foodDays = 360;
        // Round each consuming object before summing, as in public daily settlement.
        long dailyFood = accountPlaces.Where(s => s.ConsumesFood)
            .Sum(s => FoodSupplyForecast.GarrisonConsumption(s.Soldiers, s.Wounded)) +
            units.Values.Where(u => (u.CorpsId ?? root) == corps.Id)
                .Sum(u => FoodSupplyForecast.FieldConsumption(u.Soldiers, u.Wounded));
        foreach (var task in world.Simulation.Tasks.Where(t => t.ForceId == corps.OwnerId && t.Reinforcements is not null))
            if (settlementCorps.GetValueOrDefault(task.OriginSettlementId, root) == corps.Id)
                dailyFood += FoodSupplyForecast.FieldConsumption(task.Reinforcements!.Soldiers, task.Reinforcements.Wounded);
        long foodNeed = foodDays * dailyFood;
        var source = engine.GetAbilities(world);
        int ownCount = 0;
        bool membershipChanged = abilityOwner != corps.OwnerId;
        foreach (var person in world.Officers)
            if (person.OwnerId == corps.OwnerId)
            {
                ownCount++;
                membershipChanged |= !ownPeople.Contains(person.Id);
            }
        membershipChanged |= ownCount != ownPeople.Count;
        if (membershipChanged)
            ownPeople = world.Officers.Where(o => o.OwnerId == corps.OwnerId).Select(o => o.Id).ToHashSet();
        if (membershipChanged || !ReferenceEquals(abilitySource, source))
            ownAbilities = source.Where(p => ownPeople.Contains(p.Key)).ToImmutableDictionary();
        abilityOwner = corps.OwnerId;
        abilitySource = source;
        projected = world;
        return inputs = new(corps.OwnerId, corps.Treasury.Money, corps.Treasury.Food, SalaryDemand(world, corps, salaries, root, units, settlementCorps), foodNeed, recruitmentAllowed,
            places.Select(s => new OriginalDomesticSite(DomesticObservation.Settlement(s, corps.Id, corps.Treasury.Money, corps.Treasury.Food,
                available[s.Id].Select(o => o.Id).ToImmutableArray()), s.Kind == SettlementKind.City,
                geography.HasFrontierInCity(s.Id, corps.OwnerId), geography.Priority(s.Id, corps.OwnerId))).ToImmutableArray(), ownAbilities);
    }

    internal DomesticSettlementObservation? Observe(int id)
    {
        var corps = engine.GetCorps(corpsId) ?? throw new InvalidOperationException("Unknown corps.");
        if (engine.GetSettlement(id) is not { IsDormant: false, IsDestroyed: false, CanHostPersons: true } place ||
            place.OwnerId != corps.OwnerId || !corps.Includes(place.CorpsId) ||
            !engine.CanStartSettlementWork(id))
            return null;
        return DomesticObservation.Settlement(place, corpsId, corps.Treasury.Money, corps.Treasury.Food, []);
    }

    internal static long SalaryDemand(WorldSnapshot world, CorpsState corps, IReadOnlyDictionary<int, int> salaries)
    {
        int root = world.Corps.Single(c => c.OwnerId == corps.OwnerId && c.IsRoot).Id;
        var units = world.Units.Where(u => u.OwnerId == corps.OwnerId).ToDictionary(u => u.Id);
        var accounts = world.Settlements.Where(s => !s.IsDestroyed && s.OwnerId == corps.OwnerId)
            .ToDictionary(s => s.Id, s => s.CorpsId ?? root);
        return SalaryDemand(world, corps, salaries, root, units, accounts);
    }

    private static long SalaryDemand(WorldSnapshot world, CorpsState corps, IReadOnlyDictionary<int, int> salaries,
        int root, IReadOnlyDictionary<int, UnitState> units, IReadOnlyDictionary<int, int> accounts)
    {
        long payroll = 0;
        foreach (var officer in world.Officers)
        {
            if (officer.IsDormant || officer.OwnerId != corps.OwnerId || !officer.IsServing || officer.Status == OfficerStatus.Ruler) continue;
            int account = officer.UnitId is int unit && units.TryGetValue(unit, out var u) ? u.CorpsId ?? root :
                officer.SettlementId is int home ? accounts.GetValueOrDefault(home, root) : root;
            if (account == corps.Id) payroll += officer.OfficeId is int office ? salaries[office] : 1;
        }
        int days = 90 - ((world.Clock.Month - 1) % 3 * 30 + (world.Clock.Day - 1) / 10 * 10);
        return payroll * (days / 10);
    }
}
